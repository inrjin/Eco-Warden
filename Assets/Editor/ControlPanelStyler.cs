using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using TMPro;

/// <summary>
/// 기존 CameraButton / DayNightButton 을 "그 자리에서" 재스타일해 컨트롤 패널로 묶는다.
/// 버튼 GameObject 를 새로 만들지 않으므로 이미 연결된 onClick(SwitchNextCamera /
/// OnToggleClicked)이 그대로 보존된다.
///
/// 메뉴: Tools / EcoWarden / 컨트롤 패널 스타일 적용
/// </summary>
public static class ControlPanelStyler
{
    private const string SpriteDir = "Assets/UI/Sprites";
    private const string PanelName = "ControlPanel";

    // 다크 + 시안 팔레트
    private static readonly Color Accent = new Color(0.31f, 0.76f, 0.97f);
    private static readonly Color LabelColor = new Color(0.90f, 0.93f, 0.96f);
    private static readonly Color MutedColor = new Color(0.55f, 0.61f, 0.69f);

    // 컨트롤 패널이 들어갈 씬 (배치 적용 시 이 씬을 연다)
    private const string TargetScenePath =
        "Assets/Versatile Studio Assets/Demo City By Versatile Studio/Scenes/demo_city_night.unity";

    [MenuItem("Tools/EcoWarden/컨트롤 패널 스타일 적용")]
    public static void Apply()
    {
        ApplyInternal();
    }

    /// <summary>
    /// 배치 모드 진입점 — 씬을 직접 열고 적용한 뒤 저장한다.
    /// Unity -batchmode -quit -executeMethod ControlPanelStyler.ApplyBatch
    /// </summary>
    public static void ApplyBatch()
    {
        UnityEngine.SceneManagement.Scene scene =
            EditorSceneManager.OpenScene(TargetScenePath, OpenSceneMode.Single);
        if (!scene.IsValid())
        {
            throw new System.Exception($"씬을 열지 못했습니다: {TargetScenePath}");
        }
        if (!ApplyInternal())
        {
            throw new System.Exception("컨트롤 패널 적용 실패 — 위 로그 참조");
        }
        if (!EditorSceneManager.SaveScene(scene))
        {
            throw new System.Exception("씬 저장 실패");
        }
        Debug.Log("✅ [배치] 씬 저장까지 완료");
    }

    private static bool ApplyInternal()
    {
        Canvas canvas = Object.FindFirstObjectByType<Canvas>();
        if (canvas == null)
        {
            Fail("씬에서 Canvas 를 찾지 못했습니다. 적용할 씬을 먼저 열어주세요.");
            return false;
        }

        GameObject cameraButton = FindDeep(canvas.transform, "CameraButton");
        GameObject dayNightButton = FindDeep(canvas.transform, "DayNightButton");
        if (cameraButton == null || dayNightButton == null)
        {
            Fail($"CameraButton / DayNightButton 을 찾지 못했습니다. " +
                 $"CameraButton: {(cameraButton != null)}, DayNightButton: {(dayNightButton != null)}");
            return false;
        }

        Undo.SetCurrentGroupName("컨트롤 패널 스타일 적용");
        int undoGroup = Undo.GetCurrentGroup();

        Sprite panelSprite = LoadSlicedSprite("ew_panel");
        Sprite btnNormal = LoadSlicedSprite("ew_btn_normal");
        Sprite btnHover = LoadSlicedSprite("ew_btn_hover");
        Sprite btnPressed = LoadSlicedSprite("ew_btn_pressed");
        Sprite chip = LoadSlicedSprite("ew_chip");

        FixCanvasScaler(canvas);
        GameObject panel = EnsurePanel(canvas, panelSprite);

        // 헤더가 항상 맨 위에 오도록 버튼을 헤더 뒤로 붙인다
        StatusRefs camRefs = StyleButton(cameraButton, panel.transform, "CAMERA",
                                         btnNormal, btnHover, btnPressed, chip, Accent);
        StatusRefs dayRefs = StyleButton(dayNightButton, panel.transform, "DAY / NIGHT",
                                         btnNormal, btnHover, btnPressed, chip, Accent);

        WireStatus(panel, camRefs, dayRefs);

        EditorSceneManager.MarkSceneDirty(canvas.gameObject.scene);
        Undo.CollapseUndoOperations(undoGroup);
        Selection.activeGameObject = panel;
        EditorGUIUtility.PingObject(panel);

        Debug.Log("✅ 컨트롤 패널 적용 완료 — 좌상단 고정, 해상도 1920x1080 기준 스케일. " +
                  "기존 onClick 연결은 그대로 유지됩니다.");
        return true;
    }

    // 배치 모드에서는 대화상자를 띄울 수 없으므로 로그로만 알린다
    private static void Fail(string message)
    {
        Debug.LogError("[컨트롤 패널] " + message);
        if (!Application.isBatchMode)
        {
            EditorUtility.DisplayDialog("컨트롤 패널 적용 실패", message, "확인");
        }
    }

    // ── Canvas: 해상도 대응의 핵심 ────────────────────────────────────
    private static void FixCanvasScaler(Canvas canvas)
    {
        CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
        if (scaler == null) scaler = Undo.AddComponent<CanvasScaler>(canvas.gameObject);
        Undo.RecordObject(scaler, "CanvasScaler");

        // Constant Pixel Size 였던 게 해상도마다 UI 가 달라 보이던 원인
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;   // 가로/세로 변화를 반씩 반영
        EditorUtility.SetDirty(scaler);
    }

    // ── 패널 카드 (없으면 생성) ───────────────────────────────────────
    private static GameObject EnsurePanel(Canvas canvas, Sprite panelSprite)
    {
        GameObject panel = FindDeep(canvas.transform, PanelName);
        if (panel == null)
        {
            panel = new GameObject(PanelName, typeof(RectTransform), typeof(Image));
            Undo.RegisterCreatedObjectUndo(panel, "컨트롤 패널 생성");
            panel.transform.SetParent(canvas.transform, false);
        }

        RectTransform rt = panel.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);      // 좌상단 고정
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(24f, -24f);
        rt.sizeDelta = new Vector2(300f, 0f);    // 높이는 ContentSizeFitter 가 결정

        Image bg = panel.GetComponent<Image>();
        if (bg == null) bg = Undo.AddComponent<Image>(panel);
        bg.sprite = panelSprite;
        bg.type = Image.Type.Sliced;
        bg.color = Color.white;
        bg.raycastTarget = false;

        VerticalLayoutGroup layout = panel.GetComponent<VerticalLayoutGroup>();
        if (layout == null) layout = Undo.AddComponent<VerticalLayoutGroup>(panel);
        layout.padding = new RectOffset(14, 14, 12, 14);
        layout.spacing = 8f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        ContentSizeFitter fitter = panel.GetComponent<ContentSizeFitter>();
        if (fitter == null) fitter = Undo.AddComponent<ContentSizeFitter>(panel);
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        EnsureHeader(panel.transform);
        return panel;
    }

    private static void EnsureHeader(Transform panel)
    {
        GameObject header = FindDeep(panel, "PanelHeader");
        if (header == null)
        {
            header = NewUI("PanelHeader", panel);
            header.transform.SetSiblingIndex(0);
        }
        header.transform.SetSiblingIndex(0);

        TextMeshProUGUI text = Ensure<TextMeshProUGUI>(header);
        text.text = "CONTROL";
        text.fontSize = 15f;
        text.characterSpacing = 8f;
        text.fontStyle = FontStyles.Bold;
        text.color = Accent;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false;

        LayoutElement le = Ensure<LayoutElement>(header);
        le.minHeight = 20f;
        le.preferredHeight = 20f;
    }

    // ── 버튼 재스타일 (GameObject 유지 → onClick 보존) ────────────────
    private struct StatusRefs
    {
        public TextMeshProUGUI status;
        public Image icon;
    }

    private static StatusRefs StyleButton(GameObject button, Transform panel, string label,
                                          Sprite normal, Sprite hover, Sprite pressed,
                                          Sprite chip, Color iconColor)
    {
        Undo.RecordObject(button.transform, "버튼 재배치");
        button.transform.SetParent(panel, false);

        RectTransform rt = button.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(0f, 46f);

        LayoutElement le = Ensure<LayoutElement>(button);
        le.minHeight = 46f;
        le.preferredHeight = 46f;

        // 배경 스프라이트
        Image img = Ensure<Image>(button);
        Undo.RecordObject(img, "버튼 배경");
        img.sprite = normal;
        img.type = Image.Type.Sliced;
        img.color = Color.white;

        // 상태 전환을 색 틴트 대신 스프라이트 스왑으로
        Button btn = button.GetComponent<Button>();
        if (btn != null)
        {
            Undo.RecordObject(btn, "버튼 전환");
            btn.transition = Selectable.Transition.SpriteSwap;
            SpriteState st = btn.spriteState;
            st.highlightedSprite = hover;
            st.pressedSprite = pressed;
            st.selectedSprite = normal;
            st.disabledSprite = normal;
            btn.spriteState = st;
            EditorUtility.SetDirty(btn);
        }

        // 버튼 내부 가로 배치: [아이콘] [라벨.....] [상태]
        HorizontalLayoutGroup row = Ensure<HorizontalLayoutGroup>(button);
        row.padding = new RectOffset(12, 12, 0, 0);
        row.spacing = 10f;
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = true;

        // 아이콘 칩
        GameObject iconObj = FindDeep(button.transform, "Icon") ?? NewUI("Icon", button.transform);
        Image icon = Ensure<Image>(iconObj);
        // 칩은 반드시 순백 스프라이트를 써야 한다 — Image 틴트는 곱셈이라
        // 색이 들어간 스프라이트에 틴트하면 원하는 색이 안 나온다.
        icon.sprite = chip;
        icon.type = Image.Type.Sliced;
        icon.color = iconColor;
        icon.raycastTarget = false;
        LayoutElement iconLe = Ensure<LayoutElement>(iconObj);
        iconLe.minWidth = 14f; iconLe.preferredWidth = 14f;
        iconLe.minHeight = 14f; iconLe.preferredHeight = 14f;
        iconLe.flexibleWidth = 0f; iconLe.flexibleHeight = 0f;
        iconObj.transform.SetSiblingIndex(0);

        // 기존 라벨을 '이름'이 아니라 '컴포넌트'로 찾는다.
        //   원본 라벨 이름이 "Text (TMP)" 라서 이름 매칭이 빗나갔고, 그 결과
        //   라벨이 중복 생성돼 레이아웃 폭을 잡아먹어 글자가 줄바꿈됐다.
        //   찾은 첫 번째만 남기고 나머지 중복은 지운 뒤 이름을 "Label" 로 고정한다.
        TextMeshProUGUI labelText = null;
        foreach (TextMeshProUGUI t in button.GetComponentsInChildren<TextMeshProUGUI>(true))
        {
            if (t.gameObject.name == "Status") continue;   // 상태 표시는 건드리지 않는다
            if (labelText == null) labelText = t;
            else Undo.DestroyObjectImmediate(t.gameObject);
        }
        if (labelText == null)
        {
            labelText = Ensure<TextMeshProUGUI>(NewUI("Label", button.transform));
        }
        GameObject labelObj = labelText.gameObject;
        labelObj.name = "Label";
        Undo.RecordObject(labelText, "라벨");
        labelText.text = label;            // 폰트에 한글 글리프가 없어 영문 유지
        labelText.fontSize = 19f;
        labelText.color = LabelColor;
        labelText.alignment = TextAlignmentOptions.MidlineLeft;
        labelText.raycastTarget = false;
        // 폭이 빠듯할 때 마지막 글자가 다음 줄로 떨어지는 것을 막는다
        labelText.textWrappingMode = TextWrappingModes.NoWrap;
        labelText.overflowMode = TextOverflowModes.Overflow;
        LayoutElement labelLe = Ensure<LayoutElement>(labelObj);
        labelLe.flexibleWidth = 1f;        // 남는 공간을 라벨이 먹어 상태가 우측 정렬됨
        labelObj.transform.SetSiblingIndex(1);

        // 상태 표시
        GameObject statusObj = FindDeep(button.transform, "Status") ?? NewUI("Status", button.transform);
        TextMeshProUGUI statusText = Ensure<TextMeshProUGUI>(statusObj);
        statusText.text = "-";
        statusText.fontSize = 16f;
        statusText.color = MutedColor;
        statusText.alignment = TextAlignmentOptions.MidlineRight;
        statusText.raycastTarget = false;
        statusText.textWrappingMode = TextWrappingModes.NoWrap;
        statusText.overflowMode = TextOverflowModes.Overflow;
        LayoutElement statusLe = Ensure<LayoutElement>(statusObj);
        statusLe.minWidth = 54f; statusLe.preferredWidth = 54f;   // "NIGHT" 가 들어갈 폭
        statusLe.flexibleWidth = 0f;
        statusObj.transform.SetSiblingIndex(2);

        EditorUtility.SetDirty(button);
        return new StatusRefs { status = statusText, icon = icon };
    }

    private static void WireStatus(GameObject panel, StatusRefs cam, StatusRefs day)
    {
        ControlPanelStatus status = panel.GetComponent<ControlPanelStatus>();
        if (status == null) status = Undo.AddComponent<ControlPanelStatus>(panel);
        Undo.RecordObject(status, "상태 표시 연결");

        status.cameraSwitcher = Object.FindFirstObjectByType<CameraSwitcher>();
        status.dayNightToggle = Object.FindFirstObjectByType<DayNightToggle>();
        status.cameraStatusText = cam.status;
        status.dayNightStatusText = day.status;
        status.dayNightIcon = day.icon;

        if (status.cameraSwitcher == null || status.dayNightToggle == null)
        {
            Debug.LogWarning("[컨트롤 패널] CameraSwitcher 또는 DayNightToggle 을 씬에서 찾지 못해 " +
                             "상태 표시가 비어 있을 수 있습니다. 인스펙터에서 직접 연결해주세요.");
        }
        EditorUtility.SetDirty(status);
    }

    // ── 유틸 ──────────────────────────────────────────────────────────
    private static Sprite LoadSlicedSprite(string name)
    {
        string path = $"{SpriteDir}/{name}.png";
        TextureImporter ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null)
        {
            Debug.LogError($"[컨트롤 패널] 스프라이트를 찾지 못했습니다: {path}");
            return null;
        }

        bool changed = false;
        if (ti.textureType != TextureImporterType.Sprite) { ti.textureType = TextureImporterType.Sprite; changed = true; }
        if (ti.spriteImportMode != SpriteImportMode.Single) { ti.spriteImportMode = SpriteImportMode.Single; changed = true; }
        if (ti.spriteBorder != new Vector4(16, 16, 16, 16)) { ti.spriteBorder = new Vector4(16, 16, 16, 16); changed = true; }
        if (ti.mipmapEnabled) { ti.mipmapEnabled = false; changed = true; }
        if (!ti.alphaIsTransparency) { ti.alphaIsTransparency = true; changed = true; }
        if (ti.textureCompression != TextureImporterCompression.Uncompressed) { ti.textureCompression = TextureImporterCompression.Uncompressed; changed = true; }
        if (ti.wrapMode != TextureWrapMode.Clamp) { ti.wrapMode = TextureWrapMode.Clamp; changed = true; }
        if (changed) ti.SaveAndReimport();

        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    private static GameObject NewUI(string name, Transform parent)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        Undo.RegisterCreatedObjectUndo(go, "UI 생성");
        go.transform.SetParent(parent, false);
        return go;
    }

    private static T Ensure<T>(GameObject go) where T : Component
    {
        T c = go.GetComponent<T>();
        return c != null ? c : Undo.AddComponent<T>(go);
    }

    private static GameObject FindDeep(Transform root, string name)
    {
        if (root.name == name) return root.gameObject;
        for (int i = 0; i < root.childCount; i++)
        {
            GameObject found = FindDeep(root.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }
}
