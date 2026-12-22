using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/// <summary>
/// JsonLidarReceiver 의 운영 설정을 씬에 적용한다 (타임아웃, 증거 사진 연결).
///
/// 파이 사진 서버 주소는 환경변수로 받는다 — 소스에 IP 를 박아두면
/// 네트워크가 바뀔 때마다 코드를 고쳐야 하기 때문이다.
///
///   ECOWARDEN_PI_PHOTO_URL=http://192.168.20.89:8088/latest.jpg \
///     Unity -batchmode -quit -executeMethod ReceiverSettingsPatcher.ApplyBatch
/// </summary>
public static class ReceiverSettingsPatcher
{
    private const string TargetScenePath =
        "Assets/Versatile Studio Assets/Demo City By Versatile Studio/Scenes/demo_city_night.unity";

    // 임베디드 재검증(기본 30프레임 ≈ 3초) 동안 객체가 살아남아야
    // 늦게 도착하는 dumping 이벤트가 붙을 대상이 있다.
    private const float NewTimeoutSeconds = 3.0f;

    [MenuItem("Tools/EcoWarden/수신부 설정 적용")]
    public static void Apply()
    {
        if (PatchInternal() > 0) Debug.Log("✅ 수신부 설정 적용 완료");
    }

    public static void ApplyBatch()
    {
        UnityEngine.SceneManagement.Scene scene =
            EditorSceneManager.OpenScene(TargetScenePath, OpenSceneMode.Single);
        if (!scene.IsValid()) throw new System.Exception($"씬을 열지 못했습니다: {TargetScenePath}");

        if (PatchInternal() == 0) throw new System.Exception("JsonLidarReceiver 를 찾지 못했습니다");
        if (!EditorSceneManager.SaveScene(scene)) throw new System.Exception("씬 저장 실패");

        Debug.Log("✅ [배치] 수신부 설정 저장 완료");
    }

    private static int PatchInternal()
    {
        EvidencePhotoPanel panel = Object.FindFirstObjectByType<EvidencePhotoPanel>();
        if (panel == null)
        {
            Debug.LogWarning("[수신부] EvidencePhotoPanel 을 씬에서 찾지 못했습니다 — " +
                             "증거 사진 패널 연결은 건너뜁니다.");
        }

        string photoUrl = System.Environment.GetEnvironmentVariable("ECOWARDEN_PI_PHOTO_URL");

        int count = 0;
        foreach (JsonLidarReceiver r in Object.FindObjectsByType<JsonLidarReceiver>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            Undo.RecordObject(r, "수신부 설정");
            Debug.Log($"  · {r.name}");

            Debug.Log($"      timeoutSeconds  {r.timeoutSeconds:F1} → {NewTimeoutSeconds:F1}");
            r.timeoutSeconds = NewTimeoutSeconds;

            if (panel != null)
            {
                r.evidencePanel = panel;
                Debug.Log($"      evidencePanel   → {panel.gameObject.name}");
            }

            if (!string.IsNullOrEmpty(photoUrl))
            {
                r.piPhotoUrl = photoUrl;
                Debug.Log($"      piPhotoUrl      → {photoUrl}");
            }
            else
            {
                Debug.LogWarning("      piPhotoUrl 은 ECOWARDEN_PI_PHOTO_URL 환경변수가 없어 건너뜀");
            }

            EditorUtility.SetDirty(r);
            count++;
        }

        if (count == 0) Debug.LogError("[수신부] 씬에서 JsonLidarReceiver 를 찾지 못했습니다.");
        return count;
    }
}
