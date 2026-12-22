using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Networking;
using TMPro;

/// <summary>
/// 투기 발생 시 백엔드에 저장된 증거 사진을 화면 오른쪽 위에 잠깐 띄운다.
/// 버튼으로 껐다 켤 수 있고, 마지막 사진은 계속 들고 있어서 다시 켜면 그대로 보인다.
/// </summary>
public class EvidencePhotoPanel : MonoBehaviour
{
    [Header("UI 참조 (인스펙터에서 연결)")]
    public GameObject panelRoot;      // 오른쪽 위 패널 전체 (껐다 켜는 대상)
    public RawImage photoImage;       // 사진이 그려질 RawImage
    public TMP_Text captionText;      // "ID: 5 · 14:32:07" 같은 설명 (선택)

    [Header("동작")]
    public bool autoShowOnEvent = true;   // 이벤트 오면 자동으로 띄울지
    public float autoHideSeconds = 8f;    // 자동으로 띄운 뒤 숨기기까지 (0이면 안 숨김)

    [Header("네트워크")]
    // 이벤트가 "/uploads/xxx.jpg" 같은 상대 경로를 주면 앞에 붙일 서버 주소
    public string baseUrl = "https://api.ecowarden.systems";
    // 이미지 조회에 인증이 필요하면 채운다. 비어 있으면 헤더를 붙이지 않는다.
    public string apiKey = "";
    public int downloadTimeoutSeconds = 10;

    private Texture2D currentTexture;     // 직접 파괴해야 새는 걸 막을 수 있다
    private Coroutine hideRoutine;
    private Coroutine loadRoutine;
    private bool manuallyOpened;          // 사용자가 직접 연 경우엔 자동 숨김을 걸지 않는다

    void Awake()
    {
        if (panelRoot != null) panelRoot.SetActive(false);
    }

    /// <summary>증거 사진 URL을 받아 내려받고 표시한다. 웹소켓/파이 수신부가 호출.</summary>
    /// <param name="onDone">성공 여부 콜백 (재시도 판단용, 선택)</param>
    public void ShowPhoto(string url, string caption, Action<bool> onDone = null)
    {
        if (string.IsNullOrEmpty(url))
        {
            Debug.LogWarning("[증거사진] URL이 비어 있어 표시를 건너뜁니다.");
            onDone?.Invoke(false);
            return;
        }

        if (loadRoutine != null) StopCoroutine(loadRoutine);
        loadRoutine = StartCoroutine(LoadAndShow(ResolveUrl(url), caption, onDone));
    }

    /// <summary>
    /// 이미 디코딩된 텍스처를 바로 표시한다 (파이가 base64 로 직접 보내준 경우).
    /// 넘긴 텍스처의 소유권은 이 패널이 가져가며, 다음 사진이 오면 파괴한다.
    /// </summary>
    public void ShowTexture(Texture2D tex, string caption)
    {
        if (tex == null) return;

        // 내려받기 진행 중이면 취소 — 나중 것이 이긴다
        if (loadRoutine != null) { StopCoroutine(loadRoutine); loadRoutine = null; }

        if (currentTexture != null && currentTexture != tex) Destroy(currentTexture);
        currentTexture = tex;

        if (photoImage != null)
        {
            photoImage.texture = tex;
            FitAspect(tex);
        }
        if (captionText != null) captionText.text = caption;

        if (autoShowOnEvent && panelRoot != null)
        {
            panelRoot.SetActive(true);
            if (hideRoutine != null) StopCoroutine(hideRoutine);
            if (autoHideSeconds > 0f && !manuallyOpened)
            {
                hideRoutine = StartCoroutine(HideAfter(autoHideSeconds));
            }
        }
    }

    /// <summary>버튼 OnClick에 연결. 패널을 껐다 켠다.</summary>
    public void ToggleVisible()
    {
        if (panelRoot == null) return;

        bool nowVisible = !panelRoot.activeSelf;
        panelRoot.SetActive(nowVisible);

        // 직접 연 경우엔 사용자가 다시 끌 때까지 유지한다
        manuallyOpened = nowVisible;
        if (nowVisible && hideRoutine != null)
        {
            StopCoroutine(hideRoutine);
            hideRoutine = null;
        }
    }

    // 상대 경로("/uploads/xxx.jpg")면 baseUrl을 앞에 붙인다.
    private string ResolveUrl(string url)
    {
        if (url.StartsWith("http://") || url.StartsWith("https://")) return url;
        if (string.IsNullOrEmpty(baseUrl)) return url;
        return baseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
    }

    private IEnumerator LoadAndShow(string url, string caption, Action<bool> onDone)
    {
        using (UnityWebRequest req = UnityWebRequestTexture.GetTexture(url))
        {
            req.timeout = downloadTimeoutSeconds;
            if (!string.IsNullOrEmpty(apiKey)) req.SetRequestHeader("X-API-Key", apiKey);

            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"[증거사진] 내려받기 실패: {req.error}\n  URL: {url}");
                loadRoutine = null;
                onDone?.Invoke(false);
                yield break;
            }

            Texture2D tex = DownloadHandlerTexture.GetContent(req);
            if (tex == null)
            {
                Debug.LogWarning($"[증거사진] 이미지 디코딩 실패: {url}");
                loadRoutine = null;
                onDone?.Invoke(false);
                yield break;
            }

            // 파이 서버가 어떤 파일을 줬는지 알려준다 (pi_photo_server.py 의 커스텀 헤더)
            string photoName = req.GetResponseHeader("X-Photo-Name");
            if (!string.IsNullOrEmpty(photoName)) caption = $"{caption}  [{photoName}]";

            // 이전 사진은 직접 파괴 — 안 하면 투기가 쌓일수록 메모리가 샌다
            if (currentTexture != null) Destroy(currentTexture);
            currentTexture = tex;

            if (photoImage != null)
            {
                photoImage.texture = tex;
                FitAspect(tex);
            }
            if (captionText != null) captionText.text = caption;

            Debug.Log($"📷 [증거사진] 표시: {url}");

            if (autoShowOnEvent && panelRoot != null)
            {
                panelRoot.SetActive(true);
                if (hideRoutine != null) StopCoroutine(hideRoutine);
                if (autoHideSeconds > 0f && !manuallyOpened)
                {
                    hideRoutine = StartCoroutine(HideAfter(autoHideSeconds));
                }
            }

            loadRoutine = null;
            onDone?.Invoke(true);
        }
    }

    // 사진 비율이 찌그러지지 않게 높이를 맞춘다 (너비는 레이아웃이 정한 값 유지).
    private void FitAspect(Texture2D tex)
    {
        if (tex.width <= 0) return;

        RectTransform rt = photoImage.rectTransform;
        float width = (rt.rect.width > 1f) ? rt.rect.width : rt.sizeDelta.x;
        float height = width * ((float)tex.height / tex.width);

        // 레이아웃 그룹 안에 있으면 sizeDelta 는 덮어써지므로 LayoutElement 로 알려야 한다
        LayoutElement le = photoImage.GetComponent<LayoutElement>();
        if (le != null) le.preferredHeight = height;
        else rt.sizeDelta = new Vector2(rt.sizeDelta.x, height);
    }

    private IEnumerator HideAfter(float seconds)
    {
        yield return new WaitForSeconds(seconds);
        if (panelRoot != null && !manuallyOpened) panelRoot.SetActive(false);
        hideRoutine = null;
    }

    void OnDestroy()
    {
        if (currentTexture != null) Destroy(currentTexture);
    }
}
