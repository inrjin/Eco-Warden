using UnityEngine;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

/// <summary>
/// 라즈베리파이가 백엔드로 보내던 투기 이벤트 POST 를 Unity 가 직접 받는다.
///
/// 파이의 event_notifier 는 확정 시 이미 `image_base64` 를 JSON 에 실어
/// HTTP POST 로 보낸다. 그 목적지를 이 스크립트로 돌리면 **사진이 통째로**
/// 넘어온다 — 파이에 새 프로세스를 띄울 필요도, C++ 을 고칠 필요도 없다.
///
/// 파이 실행 예 (엔드포인트만 맥 IP 로 교체):
///   ECOWARDEN_API_KEY=demo ./build/rplidar_app /dev/ttyUSB0 \
///     http://192.168.20.102:8099/api/dumping-event \
///     192.168.20.102:5005
///
/// ⚠️ ECOWARDEN_API_KEY 를 아무 값이나 반드시 넣어야 한다.
///    비어 있으면 파이가 "보낼 서버 없음" 으로 보고 HTTP 이벤트를 폐기한다.
///
/// HttpListener 대신 TcpListener 로 최소 HTTP 를 직접 처리한다 —
/// 플랫폼별 URL 예약(권한) 문제를 피하기 위함이다.
/// </summary>
public class PiDirectPhotoReceiver : MonoBehaviour
{
    [Header("수신 설정")]
    public int port = 8099;
    public EvidencePhotoPanel photoPanel;
    public bool verboseLogging = true;
    // 엔드포인트를 맥으로 돌리면 클립 업로드(수십 MB)도 같은 주소로 온다.
    // 사진은 보통 1MB 미만이므로 그 이상은 받아서 버린다 (메모리 보호).
    public int maxBodyMegabytes = 8;

    // 파이가 보내는 dumping-event 페이로드 (event_notifier.cpp DumpingToJson)
    [Serializable]
    private class PiDumpingPayload
    {
        public int person_id;
        public int object_id;
        public float person_x;
        public float person_y;
        public long event_time;      // 나노초
        public int zone;
        public string severity;
        public string confidence;
        public string image_base64;  // 실제 사진 (순수 base64, 접두어 없음)
    }

    private TcpListener listener;
    private Thread acceptThread;
    private volatile bool running;
    private readonly Queue<string> inbox = new Queue<string>();

    void Start()
    {
        try
        {
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            running = true;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true };
            acceptThread.Start();
            Debug.Log($"📮 [직접수신] 파이 이벤트 대기 시작 — http://0.0.0.0:{port}/api/dumping-event");
        }
        catch (Exception e)
        {
            Debug.LogError($"[직접수신] 포트 {port} 를 열지 못했습니다: {e.Message}");
        }
    }

    private void AcceptLoop()
    {
        while (running)
        {
            TcpClient client = null;
            try
            {
                client = listener.AcceptTcpClient();
                HandleClient(client);
            }
            catch (Exception e)
            {
                if (running) Debug.LogWarning($"[직접수신] 연결 처리 오류: {e.Message}");
            }
            finally
            {
                try { client?.Close(); } catch { }
            }
        }
    }

    // 최소 HTTP/1.1 처리 — 헤더에서 Content-Length 를 읽고 그만큼 본문을 받는다.
    private void HandleClient(TcpClient client)
    {
        client.ReceiveTimeout = 10000;
        client.SendTimeout = 10000;

        using (NetworkStream stream = client.GetStream())
        {
            // 1) 헤더 끝(\r\n\r\n) 까지 읽는다
            List<byte> buffer = new List<byte>(8192);
            byte[] chunk = new byte[4096];
            int headerEnd = -1;

            while (headerEnd < 0)
            {
                int n = stream.Read(chunk, 0, chunk.Length);
                if (n <= 0) return;
                for (int i = 0; i < n; i++) buffer.Add(chunk[i]);
                headerEnd = FindHeaderEnd(buffer);
                if (buffer.Count > 64 * 1024 && headerEnd < 0) return;   // 헤더가 비정상적으로 큼
            }

            string header = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
            int contentLength = ParseContentLength(header);

            // 2) 본문을 Content-Length 만큼 마저 읽는다 (사진이라 수백 KB)
            int bodyStart = headerEnd + 4;
            long cap = (long)Mathf.Max(1, maxBodyMegabytes) * 1024L * 1024L;

            if (contentLength > cap)
            {
                // 클립 업로드 같은 대용량은 받아서 버린다 — 메모리에 담지 않는다.
                // 그래도 끝까지 읽어줘야 파이가 전송 실패로 보고 재시도하지 않는다.
                long drained = buffer.Count - bodyStart;
                while (drained < contentLength)
                {
                    int n = stream.Read(chunk, 0, chunk.Length);
                    if (n <= 0) break;
                    drained += n;
                }
                WriteOk(stream);
                Debug.Log($"[직접수신] 본문 {contentLength / 1024 / 1024}MB 는 상한 초과로 무시했습니다 " +
                          $"(클립 업로드로 보임 — ECOWARDEN_CLIP_UPLOAD=0 권장)");
                return;
            }

            List<byte> body = buffer.GetRange(bodyStart, buffer.Count - bodyStart);
            while (body.Count < contentLength)
            {
                int n = stream.Read(chunk, 0, chunk.Length);
                if (n <= 0) break;
                for (int i = 0; i < n; i++) body.Add(chunk[i]);
            }

            // 3) 먼저 200 을 돌려준다 — 파이의 HTTP 타임아웃이 3초라 지체하면 재시도가 돈다
            WriteOk(stream);

            if (contentLength > 0)
            {
                string json = Encoding.UTF8.GetString(body.ToArray(), 0,
                                                      Math.Min(body.Count, contentLength));
                lock (inbox) { inbox.Enqueue(json); }
            }
        }
    }

    private static void WriteOk(NetworkStream stream)
    {
        byte[] resp = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n" +
            "Content-Length: 16\r\nConnection: close\r\n\r\n{\"status\":\"ok\"}\n");
        stream.Write(resp, 0, resp.Length);
        stream.Flush();
    }

    private static int FindHeaderEnd(List<byte> b)
    {
        for (int i = 0; i + 3 < b.Count; i++)
        {
            if (b[i] == 13 && b[i + 1] == 10 && b[i + 2] == 13 && b[i + 3] == 10) return i;
        }
        return -1;
    }

    private static int ParseContentLength(string header)
    {
        foreach (string line in header.Split('\n'))
        {
            string t = line.Trim();
            if (t.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(t.Substring("Content-Length:".Length).Trim(), out int v)) return v;
            }
        }
        return 0;
    }

    void Update()
    {
        while (true)
        {
            string json;
            lock (inbox)
            {
                if (inbox.Count == 0) break;
                json = inbox.Dequeue();
            }
            HandlePayload(json);
        }
    }

    private void HandlePayload(string json)
    {
        PiDumpingPayload p;
        try { p = JsonUtility.FromJson<PiDumpingPayload>(json); }
        catch (Exception e)
        {
            Debug.LogWarning($"[직접수신] JSON 파싱 실패: {e.Message}");
            return;
        }
        if (p == null) return;

        if (string.IsNullOrEmpty(p.image_base64))
        {
            Debug.Log($"📮 [직접수신] 이벤트 수신 (person={p.person_id}) — 사진 없음");
            return;
        }

        byte[] jpg;
        try { jpg = Convert.FromBase64String(p.image_base64); }
        catch (Exception e)
        {
            Debug.LogWarning($"[직접수신] base64 디코딩 실패: {e.Message}");
            return;
        }

        Texture2D tex = new Texture2D(2, 2);
        if (!tex.LoadImage(jpg))
        {
            Debug.LogWarning("[직접수신] 이미지 디코딩 실패");
            Destroy(tex);
            return;
        }

        string when = (p.event_time > 0)
            ? DateTimeOffset.FromUnixTimeMilliseconds(p.event_time / 1000000L)
                            .ToLocalTime().ToString("HH:mm:ss")
            : DateTime.Now.ToString("HH:mm:ss");
        string caption = $"DUMPING · ID {p.person_id} · {when}";
        if (!string.IsNullOrEmpty(p.confidence)) caption += $" · {p.confidence}";

        Debug.Log($"📷 [직접수신] 증거 사진 수신 성공 — {jpg.Length / 1024}KB, " +
                  $"person={p.person_id} object={p.object_id} zone={p.zone}");

        if (photoPanel != null) photoPanel.ShowTexture(tex, caption);
        else { Debug.LogWarning("[직접수신] photoPanel 미연결"); Destroy(tex); }
    }

    void OnDestroy()
    {
        running = false;
        try { listener?.Stop(); } catch { }
        try { acceptThread?.Join(200); } catch { }
    }
}
