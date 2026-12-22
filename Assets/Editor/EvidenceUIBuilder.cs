using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using TMPro;

/// <summary>
/// 증거 사진 패널 UI를 씬에 만들고 웹소켓 수신부까지 연결한다.
/// 컨트롤 패널과 같은 다크 스프라이트를 재사용해 톤을 맞춘다.
///
/// 구조 (토글해도 버튼이 사라지지 않도록 컨테이너를 분리):
///   Canvas
///   └ EcoWardenEvidence        [EvidencePhotoPanel, DashboardSocketClient]  ← 항상 활성
///     ├ EvidencePanel          ← 껐다 켜지는 대상
///     │  ├ Header / Photo / Caption
///     └ EvidenceToggleButton   ← 항상 보임
/// </summary>
public static class EvidenceUIBuilder
{
    private const string SpriteDir = "Assets/UI/Sprites";
    private const string RootName = "EcoWardenEvidence";
    private const string TargetScenePath =
        "Assets/Versatile Studio Assets/Demo City By Versatile Studio/Scenes/demo_city_night.unity";

    // 컨트롤 패널과 동일한 다크 팔레트
    private static readonly Color Accent = new Color(0.31f, 0.76f, 0.97f);
    private static readonly Color LabelColor = new Color(0.90f, 0.93f, 0.96f);
    private static readonly Color MutedColor = new Color(0.55f, 0.61f, 0.69f);

    [MenuItem("Tools/EcoWarden/증거 사진 UI 생성")]
    public static void Build()
    {
        if (BuildInternal() != null) Debug.Log("✅ 증거 사진 UI 생성 완료");
    }

    /// <summary>
    /// 배치 진입점 — 컨트롤 패널 재적용(다크 팔레트) + 증거 사진 UI 생성 + 저장.
    /// Unity -batchmode -quit -executeMethod EvidenceUIBuilder.BuildAllBatch
    /// </summary>
    public static void BuildAllBatch()
    {
        UnityEngine.SceneManagement.Scene scene =
            EditorSceneManager.OpenScene(TargetScenePath, OpenSceneMode.Single);
        if (!scene.IsValid()) throw new System.Exception($"씬을 열지 못했습니다: {TargetScenePath}");

        // 밝은 팔레트가 적용된 상태라 글씨색이 어둡게 남아 있다 → 다크로 되돌린다
        ControlPanelStyler.Apply();

        if (BuildInternal() == null) throw new System.Exception("증거 사진 UI 생성 실패 — 위 로그 참조");
        if (!EditorSceneManager.SaveScene(scene)) throw new System.Exception("씬 저장 실패");

        Debug.Log("✅ [배치] 컨트롤 패널 + 증거 사진 UI 저장 완료");
    }

    private static GameObject BuildInternal()
    {
        Canvas canvas = Object.FindFirstObjectByType<Canvas>();
        if (canvas == null)
        {
            Debug.LogError("[증거 UI] 씬에서 Canvas 를 찾지 못했습니다.");
            return null;
        }

        Sprite panelSprite = LoadSprite("ew_panel");
        Sprite btnNormal = LoadSprite("ew_btn_normal");
        Sprite btnHover = LoadSprite("ew_btn_hover");
        Sprite btnPressed = LoadSprite("ew_btn_pressed");
        if (panelSprite == null || btnNormal == null) return null;

        // ── 루트 컨테이너 (우측 상단, 세로 스택) ──────────────────────
        GameObject root = Find(canvas.transform, RootName);
        if (root == null)
        {
            root = NewUI(RootName, canvas.transform);
        }
        RectTransform rootRt = root.GetComponent<RectTransform>();
        rootRt.anchorMin = new Vector2(1f, 1f);
        rootRt.anchorMax = new Vector2(1f, 1f);
        rootRt.pivot = new Vector2(1f, 1f);
        rootRt.anchoredPosition = new Vector2(-24f, -24f);
        rootRt.sizeDelta = new Vector2(400f, 0f);

        VerticalLayoutGroup rootLayout = Ensure<VerticalLayoutGroup>(root);
        rootLayout.spacing = 8f;
        rootLayout.childAlignment = TextAnchor.UpperRight;
        rootLayout.childControlWidth = true;
        rootLayout.childControlHeight = true;
        rootLayout.childForceExpandWidth = true;
        rootLayout.childForceExpandHeight = false;
        Ensure<ContentSizeFitter>(root).verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // ── 사진 패널 (토글 대상) ─────────────────────────────────────
        GameObject panel = Find(root.transform, "EvidencePanel") ?? NewUI("EvidencePanel", root.transform);
        panel.transform.SetSiblingIndex(0);

        Image panelBg = Ensure<Image>(panel);
        panelBg.sprite = panelSprite;
        panelBg.type = Image.Type.Sliced;
        panelBg.color = Color.white;
        panelBg.raycastTarget = false;

        VerticalLayoutGroup panelLayout = Ensure<VerticalLayoutGroup>(panel);
        panelLayout.padding = new RectOffset(12, 12, 10, 12);
        panelLayout.spacing = 8f;
        panelLayout.childControlWidth = true;
        panelLayout.childControlHeight = true;
        panelLayout.childForceExpandWidth = true;
        panelLayout.childForceExpandHeight = false;
        Ensure<ContentSizeFitter>(panel).verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // 헤더
        GameObject header = Find(panel.transform, "Header") ?? NewUI("Header", panel.transform);
        header.transform.SetSiblingIndex(0);
        TextMeshProUGUI headerText = Ensure<TextMeshProUGUI>(header);
        headerText.text = "EVIDENCE";
        headerText.fontSize = 15f;
        headerText.characterSpacing = 8f;
        headerText.fontStyle = FontStyles.Bold;
        headerText.color = Accent;
        headerText.alignment = TextAlignmentOptions.MidlineLeft;
        headerText.raycastTarget = false;
        headerText.textWrappingMode = TextWrappingModes.NoWrap;
        LayoutElement headerLe = Ensure<LayoutElement>(header);
        headerLe.minHeight = 20f; headerLe.preferredHeight = 20f;

        // 사진 — 높이는 EvidencePhotoPanel 이 비율에 맞춰 LayoutElement 로 조정
        GameObject photo = Find(panel.transform, "Photo") ?? NewUI("Photo", panel.transform);
        photo.transform.SetSiblingIndex(1);
        RawImage rawImage = Ensure<RawImage>(photo);
        rawImage.color = Color.white;
        rawImage.raycastTarget = false;
        LayoutElement photoLe = Ensure<LayoutElement>(photo);
        photoLe.preferredHeight = 210f;   // 첫 사진이 오기 전 기본 높이

        // 설명
        GameObject caption = Find(panel.transform, "Caption") ?? NewUI("Caption", panel.transform);
        caption.transform.SetSiblingIndex(2);
        TextMeshProUGUI captionText = Ensure<TextMeshProUGUI>(caption);
        captionText.text = "-";
        captionText.fontSize = 16f;
        captionText.color = MutedColor;
        captionText.alignment = TextAlignmentOptions.MidlineLeft;
        captionText.raycastTarget = false;
        captionText.textWrappingMode = TextWrappingModes.NoWrap;
        captionText.overflowMode = TextOverflowModes.Ellipsis;
        LayoutElement capLe = Ensure<LayoutElement>(caption);
        capLe.minHeight = 22f; capLe.preferredHeight = 22f;

        // ── 토글 버튼 (패널 밖 → 꺼도 계속 보임) ──────────────────────
        GameObject buttonObj = Find(root.transform, "EvidenceToggleButton")
                               ?? NewUI("EvidenceToggleButton", root.transform);
        buttonObj.transform.SetSiblingIndex(1);

        Image btnImg = Ensure<Image>(buttonObj);
        btnImg.sprite = btnNormal;
        btnImg.type = Image.Type.Sliced;
        btnImg.color = Color.white;

        Button button = Ensure<Button>(buttonObj);
        button.transition = Selectable.Transition.SpriteSwap;
        SpriteState st = button.spriteState;
        st.highlightedSprite = btnHover;
        st.pressedSprite = btnPressed;
        st.selectedSprite = btnNormal;
        st.disabledSprite = btnNormal;
        button.spriteState = st;
        LayoutElement btnLe = Ensure<LayoutElement>(buttonObj);
        btnLe.minHeight = 44f; btnLe.preferredHeight = 44f;

        GameObject btnLabel = Find(buttonObj.transform, "Label") ?? NewUI("Label", buttonObj.transform);
        TextMeshProUGUI btnText = Ensure<TextMeshProUGUI>(btnLabel);
        btnText.text = "PHOTO ON / OFF";
        btnText.fontSize = 18f;
        btnText.color = LabelColor;
        btnText.alignment = TextAlignmentOptions.Center;
        btnText.raycastTarget = false;
        btnText.textWrappingMode = TextWrappingModes.NoWrap;
        Stretch(btnLabel.GetComponent<RectTransform>());

        // ── 컴포넌트 부착 + 참조 연결 ─────────────────────────────────
        // 주의: EvidencePhotoPanel 은 panelRoot 를 SetActive(false) 하므로
        //       패널 자신이 아니라 항상 켜져 있는 루트에 붙여야 한다.
        EvidencePhotoPanel photoPanel = Ensure<EvidencePhotoPanel>(root);
        photoPanel.panelRoot = panel;
        photoPanel.photoImage = rawImage;
        photoPanel.captionText = captionText;

        DashboardSocketClient socket = Ensure<DashboardSocketClient>(root);
        socket.photoPanel = photoPanel;
        if (string.IsNullOrEmpty(socket.websocketUrl))
        {
            socket.websocketUrl = "wss://api.ecowarden.systems/ws/sensor-stream";
        }

        // API 키는 환경변수로만 받는다 — 스크립트에 적으면 소스에도 키가 남는다.
        //   ECOWARDEN_DASHBOARD_KEY=<키> 로 배치 실행하면 씬에 저장된다.
        string envKey = System.Environment.GetEnvironmentVariable("ECOWARDEN_DASHBOARD_KEY");
        if (!string.IsNullOrEmpty(envKey))
        {
            socket.apiKey = envKey;
            Debug.Log("[증거 UI] 환경변수에서 API 키를 읽어 씬에 설정했습니다.");
        }

        // 버튼 OnClick 중복 등록 방지 후 재등록
        for (int i = button.onClick.GetPersistentEventCount() - 1; i >= 0; i--)
        {
            UnityEventTools.RemovePersistentListener(button.onClick, i);
        }
        UnityEventTools.AddVoidPersistentListener(button.onClick, photoPanel.ToggleVisible);

        panel.SetActive(false);   // 시작은 숨김

        EditorUtility.SetDirty(root);
        EditorSceneManager.MarkSceneDirty(canvas.gameObject.scene);
        return root;
    }

    // ── 유틸 ──────────────────────────────────────────────────────────
    private static Sprite LoadSprite(string name)
    {
        string path = $"{SpriteDir}/{name}.png";
        TextureImporter ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) { Debug.LogError($"[증거 UI] 스프라이트 없음: {path}"); return null; }

        bool changed = false;
        if (ti.textureType != TextureImporterType.Sprite) { ti.textureType = TextureImporterType.Sprite; changed = true; }
        if (ti.spriteBorder != new Vector4(16, 16, 16, 16)) { ti.spriteBorder = new Vector4(16, 16, 16, 16); changed = true; }
        if (ti.mipmapEnabled) { ti.mipmapEnabled = false; changed = true; }
        if (!ti.alphaIsTransparency) { ti.alphaIsTransparency = true; changed = true; }
        if (changed) ti.SaveAndReimport();

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    private static GameObject NewUI(string name, Transform parent)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        Undo.RegisterCreatedObjectUndo(go, "증거 UI 생성");
        go.transform.SetParent(parent, false);
        return go;
    }

    private static T Ensure<T>(GameObject go) where T : Component
    {
        T c = go.GetComponent<T>();
        return c != null ? c : Undo.AddComponent<T>(go);
    }

    private static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    private static GameObject Find(Transform root, string name)
    {
        if (root.name == name) return root.gameObject;
        for (int i = 0; i < root.childCount; i++)
        {
            GameObject f = Find(root.GetChild(i), name);
            if (f != null) return f;
        }
        return null;
    }
}
