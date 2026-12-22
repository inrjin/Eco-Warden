using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/// <summary>
/// JsonLidarReceiver 의 월드 스케일을 바꾼다.
///
/// scaleMultiplier 는 '실제 1미터가 몇 유닛인가' 이므로, 이 값을 바꾸면 월드 유닛으로
/// 정의된 반경들(인수인계/이벤트 탐색/확정 인계)의 실제 거리 의미도 같이 바뀐다.
/// 그래서 반경들을 같은 비율로 환산해 실제 거리 기준을 유지한다.
///
/// 메뉴: Tools / EcoWarden / 센서 스케일을 1.0 으로 (실척)
/// </summary>
public static class ReceiverScalePatcher
{
    private const string TargetScenePath =
        "Assets/Versatile Studio Assets/Demo City By Versatile Studio/Scenes/demo_city_night.unity";

    private const float NewScale = 1.0f;

    [MenuItem("Tools/EcoWarden/센서 스케일을 1.0 으로 (실척)")]
    public static void Apply()
    {
        if (PatchInternal() > 0) Debug.Log("✅ 스케일 변경 완료");
    }

    /// <summary>배치 진입점.</summary>
    public static void ApplyBatch()
    {
        UnityEngine.SceneManagement.Scene scene =
            EditorSceneManager.OpenScene(TargetScenePath, OpenSceneMode.Single);
        if (!scene.IsValid()) throw new System.Exception($"씬을 열지 못했습니다: {TargetScenePath}");

        if (PatchInternal() == 0) throw new System.Exception("JsonLidarReceiver 를 찾지 못했습니다");
        if (!EditorSceneManager.SaveScene(scene)) throw new System.Exception("씬 저장 실패");

        Debug.Log("✅ [배치] 스케일 변경 후 저장 완료");
    }

    private static int PatchInternal()
    {
        int count = 0;
        foreach (JsonLidarReceiver r in Object.FindObjectsByType<JsonLidarReceiver>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            float old = r.scaleMultiplier;
            if (Mathf.Approximately(old, NewScale))
            {
                Debug.Log($"  · {r.name}: 이미 {NewScale} 입니다 — 변경 없음");
                count++;
                continue;
            }

            // 실제 거리 의미를 유지하려면 유닛 반경을 같은 비율로 환산해야 한다
            float ratio = NewScale / old;

            Undo.RecordObject(r, "센서 스케일 변경");
            Debug.Log($"  · {r.name} 변경 (비율 {ratio:F2}배)");
            Debug.Log($"      scaleMultiplier    {old:F2} → {NewScale:F2}");

            r.scaleMultiplier = NewScale;
            r.recycleRadius = Round(r.recycleRadius * ratio);
            r.eventSearchRadius = Round(r.eventSearchRadius * ratio);
            r.trashConfirmRadius = Round(r.trashConfirmRadius * ratio);

            Debug.Log($"      recycleRadius      → {r.recycleRadius:F2} 유닛 " +
                      $"(실제 {r.recycleRadius / NewScale:F2}m, 이전과 동일)");
            Debug.Log($"      eventSearchRadius  → {r.eventSearchRadius:F2} 유닛 " +
                      $"(실제 {r.eventSearchRadius / NewScale:F2}m)");
            Debug.Log($"      trashConfirmRadius → {r.trashConfirmRadius:F2} 유닛 " +
                      $"(실제 {r.trashConfirmRadius / NewScale:F2}m)");

            EditorUtility.SetDirty(r);
            count++;
        }

        if (count == 0) Debug.LogError("[스케일] 씬에서 JsonLidarReceiver 를 찾지 못했습니다.");
        return count;
    }

    private static float Round(float v) => Mathf.Round(v * 100f) / 100f;
}
