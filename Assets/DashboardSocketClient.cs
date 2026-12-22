using UnityEngine;
using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

/// <summary>
/// 대시보드가 쓰는 것과 같은 웹소켓(/ws/sensor-stream)을 구독해서, 투기 이벤트에
/// 실려오는 증거 사진 URL 을 받아 EvidencePhotoPanel 로 넘긴다.
///
/// UDP(JsonLidarReceiver)와는 완전히 독립된 경로다 — UDP는 애니메이션용,
/// 웹소켓은 사진용. 한쪽이 죽어도 다른 쪽은 계속 동작한다.
///
/// 서버 실제 스펙 (api.ecowarden.systems 대시보드에서 확인):
///   · 인증: 헤더가 아니라 서브프로토콜 ["bearer", "<API키>"]
///   · 하트비트: 서버가 {"type":"ping"} → 클라이언트가 {"type":"pong"} 응답 필수
///   · 이벤트: {"type":"NEW_DUMPING_EVENT", event_id, event_type, detected_at,
///              person:{id,x,y}, object:{id,x,y}, image_url}
///   · 종료코드 1000(정상)/1008(정책 위반=인증 실패)이면 재연결하지 않는다
///
/// 주의: System.Net.WebSockets 는 WebGL 빌드에서 동작하지 않는다 (에디터/데스크톱 전용).
/// </summary>
public class DashboardSocketClient : MonoBehaviour
{
    [Header("연결")]
    public string websocketUrl = "wss://api.ecowarden.systems/ws/sensor-stream";
    public string apiKey = "";                 // 서브프로토콜로 전달된다
    public float reconnectSeconds = 3f;        // 지수 백오프의 기준값
    public float maxReconnectSeconds = 30f;
    public bool verboseLogging = true;

    [Header("표시 대상")]
    public EvidencePhotoPanel photoPanel;

    private ClientWebSocket socket;
    private CancellationTokenSource cts;
    private readonly Queue<string> inbox = new Queue<string>();

    // ── 서버 페이로드 (중첩 구조) ─────────────────────────────────────
    [Serializable]
    private class TrackRef { public int id; public float x; public float y; }

    [Serializable]
    private class DashboardEvent
    {
        public string type;          // "ping" / "NEW_DUMPING_EVENT"
        public int event_id;
        public string event_type;    // "dumping" / "abandoned"
        public string detected_at;
        public TrackRef person;
        public TrackRef @object;     // object 는 C# 예약어라 @ 로 escape (필드명은 "object")
        public string image_url;
    }

    void Start()
    {
        if (string.IsNullOrEmpty(websocketUrl))
        {
            Debug.LogWarning("[대시보드] websocketUrl 이 비어 있어 연결하지 않습니다.");
            return;
        }
        if (string.IsNullOrEmpty(apiKey))
        {
            Debug.LogWarning("[대시보드] apiKey 가 비어 있습니다. 서버가 연결을 거부(1008)할 수 있습니다.");
        }
        cts = new CancellationTokenSource();
        _ = RunLoop(cts.Token);
    }

    private async Task RunLoop(CancellationToken token)
    {
        int retries = 0;

        while (!token.IsCancellationRequested)
        {
            bool reconnect = true;
            try
            {
                socket = new ClientWebSocket();

                // ⭐️ 인증: X-API-Key 헤더가 아니라 서브프로토콜로 넘긴다.
                //    대시보드 JS 의 new WebSocket(url, ["bearer", key]) 와 동일하게 맞춘 것.
                socket.Options.AddSubProtocol("bearer");
                socket.Options.AddSubProtocol(apiKey);

                await socket.ConnectAsync(new Uri(websocketUrl), token);
                Debug.Log($"🔌 [대시보드] 웹소켓 연결됨: {websocketUrl}");
                retries = 0;

                reconnect = await ReceiveLoop(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ArgumentException e)
            {
                // 서브프로토콜에 쓸 수 없는 문자가 API 키에 들어있는 경우
                Debug.LogError($"[대시보드] API 키를 서브프로토콜로 넘길 수 없습니다: {e.Message}");
                break;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[대시보드] 웹소켓 오류: {e.Message}");
            }

            SafeDisposeSocket();
            if (!reconnect || token.IsCancellationRequested) break;

            // 지수 백오프 — 서버가 죽어 있을 때 재연결 폭주를 막는다
            float delay = Mathf.Min(reconnectSeconds * Mathf.Pow(2f, retries), maxReconnectSeconds);
            retries++;
            Debug.Log($"🟡 [대시보드] {delay:F0}초 후 재연결 시도 ({retries}회차)");
            try { await Task.Delay(TimeSpan.FromSeconds(delay), token); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <returns>재연결해야 하면 true, 영구 종료면 false</returns>
    private async Task<bool> ReceiveLoop(CancellationToken token)
    {
        byte[] buffer = new byte[16 * 1024];
        StringBuilder sb = new StringBuilder();

        while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            sb.Clear();

            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    // 1000 정상 종료, 1008 정책 위반(인증 실패) → 재연결해봐야 소용없다
                    bool permanent = result.CloseStatus == WebSocketCloseStatus.NormalClosure
                                  || result.CloseStatus == WebSocketCloseStatus.PolicyViolation;
                    Debug.Log($"[대시보드] 서버가 연결 종료 — code={(int?)result.CloseStatus} " +
                              $"reason={result.CloseStatusDescription} " +
                              $"{(permanent ? "(재연결 중단)" : "(재연결 예정)")}");
                    if (result.CloseStatus == WebSocketCloseStatus.PolicyViolation)
                    {
                        Debug.LogError("[대시보드] 인증 거부로 보입니다. apiKey 를 확인하세요.");
                    }
                    return !permanent;
                }

                sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            }
            while (!result.EndOfMessage);

            string message = sb.ToString();

            // ⭐️ 하트비트는 수신 스레드에서 즉시 응답한다. 메인 스레드까지 넘기면
            //    프레임 지연만큼 응답이 늦어져 서버가 연결을 끊을 수 있다.
            if (IsPing(message))
            {
                await SendPong(token);
                continue;
            }

            lock (inbox) { inbox.Enqueue(message); }
        }
        return true;
    }

    // 완전한 JSON 파싱 없이 ping 만 싸게 가려낸다 (하트비트는 자주 온다)
    private static bool IsPing(string message)
    {
        return message.Contains("\"ping\"") && message.Contains("\"type\"");
    }

    private async Task SendPong(CancellationToken token)
    {
        try
        {
            byte[] pong = Encoding.UTF8.GetBytes("{\"type\":\"pong\"}");
            await socket.SendAsync(new ArraySegment<byte>(pong),
                                   WebSocketMessageType.Text, true, token);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[대시보드] pong 전송 실패: {e.Message}");
        }
    }

    void Update()
    {
        while (true)
        {
            string message;
            lock (inbox)
            {
                if (inbox.Count == 0) break;
                message = inbox.Dequeue();
            }
            HandleMessage(message);
        }
    }

    private void HandleMessage(string json)
    {
        DashboardEvent evt;
        try { evt = JsonUtility.FromJson<DashboardEvent>(json); }
        catch (Exception e)
        {
            Debug.LogWarning($"[대시보드] JSON 파싱 실패: {e.Message}");
            return;
        }
        if (evt == null) return;

        if (evt.type != "NEW_DUMPING_EVENT")
        {
            if (verboseLogging) Debug.Log($"[대시보드] 기타 메시지: {json}");
            return;
        }

        if (string.IsNullOrEmpty(evt.image_url))
        {
            // 카메라가 없거나 캡처 실패 시 서버에도 사진이 없다 — 정상 상황
            Debug.Log($"[대시보드] event_id={evt.event_id} 에 증거 사진이 없습니다.");
            return;
        }

        if (photoPanel == null)
        {
            Debug.LogWarning("[대시보드] photoPanel 이 연결되지 않아 사진을 표시할 수 없습니다.");
            return;
        }

        photoPanel.ShowPhoto(evt.image_url, BuildCaption(evt));
    }

    private string BuildCaption(DashboardEvent evt)
    {
        string kind = (evt.event_type == "abandoned") ? "ABANDONED" : "DUMPING";
        string who = (evt.person != null && evt.person.id > 0) ? $"ID {evt.person.id}" : $"#{evt.event_id}";
        string when = !string.IsNullOrEmpty(evt.detected_at)
            ? evt.detected_at
            : DateTime.Now.ToString("HH:mm:ss");
        return $"{kind} · {who} · {when}";
    }

    private void SafeDisposeSocket()
    {
        try { socket?.Dispose(); } catch { }
        socket = null;
    }

    void OnDestroy()
    {
        cts?.Cancel();
        SafeDisposeSocket();
        cts?.Dispose();
    }
}
