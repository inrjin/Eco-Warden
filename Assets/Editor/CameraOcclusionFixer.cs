using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/// <summary>
/// 씬의 모든 카메라에서 Occlusion Culling 을 끈다.
///
/// 이 씬의 오클루전 데이터는 에셋 원본 시절에 베이크된 것이라(16.6MB, 2026-03-31)
/// 그 뒤 카메라를 옮기고 맵을 고친 현재 상태와 맞지 않는다. 베이크 당시의 가시성
/// 셀 밖으로 나간 카메라는 건물 프리팹 전체를 "안 보임"으로 잘못 판정해 컬링한다.
/// 정상 동작하던 Main camera 는 원래 이 옵션이 꺼져 있었다.
///
/// 메뉴: Tools / EcoWarden / 카메라 오클루전 컬링 끄기
/// </summary>
public static class CameraOcclusionFixer
{
    private const string TargetScenePath =
        "Assets/Versatile Studio Assets/Demo City By Versatile Studio/Scenes/demo_city_night.unity";

    [MenuItem("Tools/EcoWarden/카메라 오클루전 컬링 끄기")]
    public static void Fix()
    {
        int changed = FixInternal();
        Debug.Log($"✅ 카메라 {changed}개의 Occlusion Culling 을 껐습니다.");
    }

    /// <summary>배치 진입점 — 씬을 열고 고친 뒤 저장한다.</summary>
    public static void FixBatch()
    {
        UnityEngine.SceneManagement.Scene scene =
            EditorSceneManager.OpenScene(TargetScenePath, OpenSceneMode.Single);
        if (!scene.IsValid()) throw new System.Exception($"씬을 열지 못했습니다: {TargetScenePath}");

        int changed = FixInternal();
        if (changed > 0 && !EditorSceneManager.SaveScene(scene))
        {
            throw new System.Exception("씬 저장 실패");
        }
        Debug.Log($"✅ [배치] 카메라 {changed}개 수정 후 저장 완료");
    }

    private static int FixInternal()
    {
        int changed = 0;
        foreach (Camera cam in Object.FindObjectsByType<Camera>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!cam.useOcclusionCulling) continue;

            Undo.RecordObject(cam, "오클루전 컬링 끄기");
            cam.useOcclusionCulling = false;
            EditorUtility.SetDirty(cam);
            changed++;
            Debug.Log($"  · {cam.name}: Occlusion Culling 해제");
        }
        return changed;
    }
}
