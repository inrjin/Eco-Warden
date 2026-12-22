using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

/// <summary>
/// PiDirectPhotoReceiver 를 씬에 붙이고 증거 사진 패널에 연결한다.
///
/// 파이가 백엔드로 보내던 dumping-event POST 를 Unity 가 직접 받는 경로다.
/// 파이는 실행 인자의 엔드포인트만 맥 주소로 바꾸면 되고, 새 프로세스는 필요 없다.
///
/// 메뉴: Tools / EcoWarden / 파이 직접 수신 붙이기
/// </summary>
public static class DirectReceiverPatcher
{
    private const string TargetScenePath =
        "Assets/Versatile Studio Assets/Demo City By Versatile Studio/Scenes/demo_city_night.unity";

    private const int ListenPort = 8099;

    [MenuItem("Tools/EcoWarden/파이 직접 수신 붙이기")]
    public static void Apply()
    {
        if (PatchInternal()) Debug.Log("✅ 직접 수신 연결 완료");
    }

    public static void ApplyBatch()
    {
        UnityEngine.SceneManagement.Scene scene =
            EditorSceneManager.OpenScene(TargetScenePath, OpenSceneMode.Single);
        if (!scene.IsValid()) throw new System.Exception($"씬을 열지 못했습니다: {TargetScenePath}");

        if (!PatchInternal()) throw new System.Exception("연결 실패 — 위 로그 참조");
        if (!EditorSceneManager.SaveScene(scene)) throw new System.Exception("씬 저장 실패");

        Debug.Log("✅ [배치] 직접 수신 저장 완료");
    }

    private static bool PatchInternal()
    {
        EvidencePhotoPanel panel = Object.FindFirstObjectByType<EvidencePhotoPanel>();
        if (panel == null)
        {
            Debug.LogError("[직접수신] EvidencePhotoPanel 을 씬에서 찾지 못했습니다. " +
                           "증거 사진 UI 를 먼저 만들어야 합니다.");
            return false;
        }

        // 패널과 같은 오브젝트에 붙인다 — 항상 활성인 루트라 수신이 끊기지 않는다
        GameObject host = panel.gameObject;

        PiDirectPhotoReceiver recv = host.GetComponent<PiDirectPhotoReceiver>();
        if (recv == null) recv = Undo.AddComponent<PiDirectPhotoReceiver>(host);

        Undo.RecordObject(recv, "직접 수신 설정");
        recv.port = ListenPort;
        recv.photoPanel = panel;
        recv.verboseLogging = true;
        EditorUtility.SetDirty(recv);

        Debug.Log($"  · {host.name} 에 PiDirectPhotoReceiver 부착");
        Debug.Log($"      port        = {ListenPort}");
        Debug.Log($"      photoPanel  = {panel.gameObject.name}");
        Debug.Log($"      파이 엔드포인트: http://<맥IP>:{ListenPort}/api/dumping-event");

        EditorSceneManager.MarkSceneDirty(host.scene);
        return true;
    }
}
