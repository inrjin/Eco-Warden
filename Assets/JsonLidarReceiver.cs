using UnityEngine;
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

[Serializable]
public class LidarObject { public int id; public float x; public float y; public string type; public float width; public bool is_abandoned; }
[Serializable]
public class LidarEvent { public string type; public int person_track_id; public float person_x; public float person_y; public int object_track_id; public float object_x; public float object_y; public ulong timestamp; public string image_file; }
// ⭐️ [신규] 임베디드가 매 프레임 보내주지만 지금까지 버려지던 트랙 정보.
//   objects[] 의 상위집합이라 objects 에 없는 suspect 트랙까지 들어온다.
//   id 는 objects[] 와 동일하게 그룹 ID 로 치환되어 오므로 그대로 매칭된다.
[Serializable]
public class LidarTrack { public int id; public float x; public float y; public string state; public bool is_dumped_item; public bool is_dump_suspect; public bool is_object_candidate; public int person_group_id; public float group_width; public float vx; public float vy; public float speed; }
[Serializable]
public class LidarPayload { public string type; public ulong timestamp; public List<LidarObject> objects; public List<LidarTrack> tracks; public List<LidarEvent> events; }

public class JsonLidarReceiver : MonoBehaviour
{
    [Header("통신 설정")]
    public int port = 5005;

    [Header("시각화 에셋")]
    public GameObject humanPrefab;
    public GameObject trashPrefab;
    public Transform sensorOrigin;

    [Header("스케일 및 타임아웃")]
    [Range(0.1f, 10f)]
    public float scaleMultiplier = 2.0f;
    public float timeoutSeconds = 2.0f; 
    
    [Header("ID 재연결 및 애니메이션 방어")]
    public float recycleRadius = 1.5f;
    // ⭐️ 쓰레기 버리는 애니메이션이 끝날 때까지 걸리는 시간 (에셋에 맞게 조절하세요!)
    public float throwAnimDuration = 2.5f;

    [Header("단일 사람 모드")]
    // 센서가 한 사람에게 ID를 계속 새로 발급해 사람이 여러 명으로 보이는 문제 대응.
    // 켜면 휴먼 에셋을 딱 하나만 유지하고, 어떤 ID가 오든 그 좌표로 계속 갱신한다.
    // 두 명 이상을 동시에 보여줘야 하면 끄면 된다 (기존 다중 스폰 동작으로 복귀).
    public bool singleHumanMode = true;

    [Header("지연 이벤트 보정")]
    // 임베디드가 투기를 확정하고도 잔존 검증(기본 30프레임 ≈ 3초) 뒤에 dumping 을 보내므로,
    // 그 사이에 갈아치워진 ID를 되짚을 수 있도록 계보 기록을 넉넉히 남겨둡니다.
    public float aliasLifetimeSeconds = 15f;
    // 계보마저 끊겼을 때 이벤트 좌표 근처에서 투기자를 찾는 반경 (월드 유닛)
    public float eventSearchRadius = 5f;

    [Header("투기 의심(suspect) 표시")]
    // suspect 는 objects[] 에 오지 않아 지금까지 화면에 없던 구간이다.
    // 취소될 수 있는 '가설'이므로 깜빡임을 막는 디바운스를 건다.
    public GameObject suspectMarkerPrefab;
    public int suspectShowFrames = 3;          // 이만큼 연속 관측돼야 표시 (반짝임 차단)
    public float suspectFadeSeconds = 0.5f;    // 사라질 때 즉시 끄지 않고 줄어들며 사라짐
    public float suspectMarkerHeight = 0.5f;   // 마커를 띄울 높이 (월드 유닛)

    [Header("증거 사진 (백엔드 없이 파이에서 직접)")]
    // 라즈베리파이에서 pi_photo_server.py 를 띄운 뒤 '파이의 IP' 를 넣는다.
    //   예: http://192.168.20.55:8088/latest.jpg   (파이에서 hostname -I 로 확인)
    // 백엔드(api.ecowarden.systems)와 무관한 경로다 — 같은 공유기 안에서만 통신한다.
    // 비워두면 이 경로는 동작하지 않는다(웹소켓 경로는 별개로 유지).
    public EvidencePhotoPanel evidencePanel;
    public string piPhotoUrl = "";
    // 확정 직후 파일이 아직 안 써졌을 수 있어 잠깐 뒤에 한 번 더 시도한다
    public float photoRetryDelay = 1.5f;
    public int photoRetryCount = 3;

    [Header("오탐 쓰레기 걸러내기")]
    // 임베디드는 재검증에서 오탐으로 취소해도 is_dumped_item 플래그를 되돌리지 않아
    // objects[] 에 type:"dumped" 를 최대 20초간 계속 보낸다. 그래서 '취소된 것'과
    // '진짜'가 구분되지 않는다. dumping 이벤트를 받은 것만 진짜로 취급해 걸러낸다.
    //
    // ⚠️ dumping 이벤트가 안 오는 상황에서는 쓰레기가 전부 사라진다.
    //    시연 중 급하면 이 값을 false 로 내리면 즉시 예전 동작으로 돌아간다.
    public bool requireDumpingConfirmation = true;
    // 스폰되는 객체의 타입을 콘솔에 남긴다. "dumped" 로 오면 임베디드가 확정까지는 갔다는 뜻이고,
    // "object_candidate" 로만 오면 확정 자체를 못 한 것이다 — 원인 구간이 갈린다.
    public bool logSpawnTypes = true;
    // 보류 중인 쓰레기를 얼마나 기다려줄지. 센서가 이 시간 동안 보고를 멈추면 후보에서 버린다.
    // (화면에 뜬 적이 없으므로 버려도 보이는 변화는 없다)
    public float trashConfirmGraceSeconds = 6f;   // 임베디드 재검증 3초 + 여유

    public float trashConfirmRadius = 1.5f;       // ID가 갈렸을 때 위치로 확정을 인계할 반경

    [Header("사람/사물 판별")]
    // "abandoned" 는 '움직이다가 2초 이상 멈춤'이라 사실상 멈춰 선 사람이다.
    // 사람이라기엔 명백히 작은 것만 걸러내는 하한선이며, 올리면 다리 하나만 잡힌
    // 사람(≈200~260mm)이 쓰레기로 스폰되므로 함부로 높이지 말 것.
    public float personMinWidthMm = 150f;

    private UdpClient udpClient;
    private Thread receiveThread;
    private bool isRunning;
    private Queue<string> messageQueue = new Queue<string>();
    
    private Dictionary<int, GameObject> spawnedObjects = new Dictionary<int, GameObject>();
    private Dictionary<int, float> lastUpdateTimes = new Dictionary<int, float>();
    
    // ⭐️ [신규] 특정 ID의 애니메이션 종료 시간(무적 시간)을 기록하는 장부
    private Dictionary<int, float> throwAnimEndTime = new Dictionary<int, float>();

    // ⭐️ [신규] ID 계보 장부: 인수인계된 (옛 ID → 새 ID) 기록과 그 시각
    private Dictionary<int, int> idAliases = new Dictionary<int, int>();
    private Dictionary<int, float> aliasTimes = new Dictionary<int, float>();
    // ⭐️ [신규] 좌표 기반 탐색 시 쓰레기를 투기자로 오인하지 않도록 사람 여부를 기록
    private Dictionary<int, bool> isHumanObject = new Dictionary<int, bool>();

    // ⭐️ [신규] 이번 프레임의 tracks[] 조회용 (id → track)
    private Dictionary<int, LidarTrack> currentTracks = new Dictionary<int, LidarTrack>();

    // ⭐️ [신규] 오탐 걸러내기: 확정된 쓰레기 ID와 확정된 위치(ID 교체 대비)
    private HashSet<int> confirmedTrash = new HashSet<int>();
    private List<ConfirmedSpot> confirmedSpots = new List<ConfirmedSpot>();
    private struct ConfirmedSpot { public Vector3 pos; public float time; }

    // ⭐️ [신규] 단일 사람 모드용 — 이번 프레임에 들어온 사람 후보들과 유일한 휴먼 객체
    private struct PersonSample { public int id; public Vector3 pos; public bool stationary; public float speedMps; }
    private List<PersonSample> personCandidates = new List<PersonSample>();
    private GameObject singleHuman;
    private LidarHuman singleHumanScript;
    private float singleHumanLastSeen = -999f;
    private int singleHumanCurrentId = -1;

    // ⭐️ [신규] 이미 처리한 dumping 이벤트 (5회 반복 전송을 한 번만 처리하기 위함)
    private Dictionary<string, float> handledDumps = new Dictionary<string, float>();

    // ⭐️ [신규] 아직 확정 안 돼서 '스폰을 미뤄둔' 쓰레기. 위치만 들고 있다가
    //   dumping 이벤트로 승인되면 그때 실제로 생성한다.
    private Dictionary<int, PendingTrash> pendingTrash = new Dictionary<int, PendingTrash>();
    private struct PendingTrash { public Vector3 pos; public float lastSeen; }

    // ⭐️ [신규] suspect 디바운스: 연속 관측 횟수와 표시 중인 마커
    private Dictionary<int, int> suspectSeenFrames = new Dictionary<int, int>();
    private Dictionary<int, GameObject> suspectMarkers = new Dictionary<int, GameObject>();
    // 센서가 끊기면 마커 갱신도 멈추므로, 마지막 FRAME 수신 시각을 따로 들고 있는다.
    private float lastFrameTime = -999f;

    void Start()
    {
        isRunning = true;
        receiveThread = new Thread(ReceiveData);
        receiveThread.IsBackground = true;
        receiveThread.Start();
        Debug.Log($"📡 [수신부] 가동 완료. 포트: {port}");
    }

    private void ReceiveData()
    {
        try {
            udpClient = new UdpClient(port);
            IPEndPoint anyIP = new IPEndPoint(IPAddress.Any, 0);

            while (isRunning)
            {
                byte[] data = udpClient.Receive(ref anyIP);
                string json = Encoding.UTF8.GetString(data);
                lock (messageQueue) { messageQueue.Enqueue(json); }
            }
        } 
        catch (Exception e) 
        { 
            if (isRunning) Debug.LogError($"[UDP 수신 에러]: {e.Message}");
        }
    }

    void Update()
    {
        while (messageQueue.Count > 0)
        {
            string json;
            lock (messageQueue) { json = messageQueue.Dequeue(); }
            ProcessJson(json);
        }

        CheckForTimeouts();
    }

    private void ProcessJson(string json)
    {
        try 
        {
            LidarPayload payload = JsonUtility.FromJson<LidarPayload>(json);

            if (payload.type == "FRAME")
            {
                personCandidates.Clear();

                // ⭐️ [신규] 이번 프레임 tracks[] 를 id 로 찾을 수 있게 정리
                currentTracks.Clear();
                if (payload.tracks != null)
                {
                    foreach (var tr in payload.tracks) currentTracks[tr.id] = tr;
                }

                // ⭐️ [신규] 현재 프레임에 살아있는 ID들만 모아둔 세트 (즉시 가로채기 판단용)
                HashSet<int> currentFrameIds = new HashSet<int>();
                if (payload.objects != null)
                {
                    foreach (var obj in payload.objects) currentFrameIds.Add(obj.id);
                }

                if (payload.objects != null)
                {
                    foreach (var obj in payload.objects)
                    {
                        Vector3 targetPos = SensorToWorld(obj.x, obj.y);
                        currentTracks.TryGetValue(obj.id, out LidarTrack track);

                        // 보류 중인 쓰레기는 위치만 갱신해 둔다 (확정되면 이 자리에 생성)
                        if (pendingTrash.ContainsKey(obj.id))
                        {
                            pendingTrash[obj.id] = new PendingTrash { pos = targetPos, lastSeen = Time.time };
                            continue;
                        }

                        // ⭐️ [신규] 단일 사람 모드: 사람은 ID 와 무관하게 딱 하나만 유지한다.
                        //   센서가 ID를 계속 새로 발급해도 후보로만 모아두고, 프레임 끝에서
                        //   가장 가까운 값 하나로 그 하나를 갱신한다 (ID 난립을 무시).
                        if (singleHumanMode && IsPersonLike(obj, track))
                        {
                            personCandidates.Add(new PersonSample
                            {
                                id = obj.id,
                                pos = targetPos,
                                stationary = track != null &&
                                             (track.state == "stationary" || track.state == "departed"),
                                speedMps = (track != null && track.speed > 0f) ? track.speed / 1000f : -1f
                            });
                            continue;
                        }

                        if (spawnedObjects.ContainsKey(obj.id))
                        {
                            LidarHuman human = spawnedObjects[obj.id].GetComponent<LidarHuman>();
                            if (human != null)
                            {
                                human.targetPosition = targetPos;
                                // ⭐️ 센서 정지 판정은 보조 신호로만 쓴다 (걷는 중에도 자주 true 가 된다)
                                human.sensorStationary =
                                    track != null && (track.state == "stationary" || track.state == "departed");

                                // ⭐️ [신규] v56 부터 칼만 속도가 mm/s 로 온다. 화면 이동량을 재는 것보다
                                //   정확하므로 있으면 이걸 쓰고, 없으면 -1 로 두어 실측 폴백을 쓰게 한다.
                                human.sensorSpeedMps =
                                    (track != null && track.speed > 0f) ? track.speed / 1000f : -1f;
                            }
                        }
                        else
                        {
                            // ⭐️ [신규] 새 ID가 뜨면, 죽었거나 애니메이션 중인데 증발한 객체를 찾습니다.
                            int recycledId = FindOrphanObjectNearby(targetPos, currentFrameIds);
                            bool personLike = IsPersonLike(obj, track);

                            // ⭐️ [수정됨] 미확정 쓰레기는 아예 스폰하지 않고 위치만 들고 있는다.
                            //   dumping 이벤트로 승인될 때 그 자리에 생성한다 (깜빡임 없음).
                            if (!personLike && requireDumpingConfirmation
                                && !confirmedTrash.Contains(obj.id) && !IsNearConfirmedSpot(targetPos))
                            {
                                pendingTrash[obj.id] = new PendingTrash { pos = targetPos, lastSeen = Time.time };
                                continue;
                            }

                            // ⭐️ [수정됨] 정지한 사람은 타입이 "abandoned" 가 되므로 "normal" 만 보면
                            //   인수인계가 막혀 사람이 쓰레기로 다시 스폰된다. 사람 여부로 판단한다.
                            if (recycledId != -1 && personLike)
                            {
                                GameObject recycledObj = spawnedObjects[recycledId];
                                spawnedObjects.Remove(recycledId);
                                lastUpdateTimes.Remove(recycledId);
                                
                                // 무적 시간(애니메이션)도 새 ID에게 그대로 물려줍니다!
                                if (throwAnimEndTime.ContainsKey(recycledId))
                                {
                                    throwAnimEndTime[obj.id] = throwAnimEndTime[recycledId];
                                    throwAnimEndTime.Remove(recycledId);
                                }
                                
                                spawnedObjects.Add(obj.id, recycledObj);
                                isHumanObject.Remove(recycledId);
                                isHumanObject[obj.id] = true; // 인수인계는 normal(사람)일 때만 일어남
                                LidarHuman script = recycledObj.GetComponent<LidarHuman>();
                                if (script != null)
                                {
                                    script.SetupId(obj.id);
                                    script.worldUnitsPerMeter = scaleMultiplier;
                                }

                                // ⭐️ 늦게 도착할 dumping 이벤트가 옛 ID를 들고 와도 찾아올 수 있게 계보를 남깁니다.
                                RegisterAlias(recycledId, obj.id);
                                Debug.Log($"🔄 [애니메이션 이어받기] {recycledId}번 → {obj.id}번으로 인수인계 성공!");
                            }
                            else
                            {
                                GameObject prefabToSpawn = personLike ? humanPrefab : trashPrefab;
                                Vector3 spawnPos = personLike ? targetPos : new Vector3(targetPos.x, targetPos.y + 0.2f, targetPos.z);

                                GameObject newObj = Instantiate(prefabToSpawn, spawnPos, Quaternion.identity);
                                spawnedObjects.Add(obj.id, newObj);
                                isHumanObject[obj.id] = personLike;

                                if (logSpawnTypes)
                                {
                                    Debug.Log($"➕ [스폰] id={obj.id} type=\"{obj.type}\" width={obj.width:F0}mm " +
                                              $"→ {(personLike ? "사람" : "쓰레기")}");
                                }

                                if (!personLike && IsNearConfirmedSpot(spawnPos))
                                {
                                    // 확정된 자리에서 ID만 갈려 다시 생긴 경우 — 확정을 물려받는다
                                    confirmedTrash.Add(obj.id);
                                    Debug.Log($"♻️ [쓰레기 확정 인계] {obj.id}번이 확정된 위치에서 재생성됨");
                                }

                                LidarHuman script = newObj.GetComponent<LidarHuman>();
                                if (script != null)
                                {
                                    script.SetupId(obj.id);
                                    // 실측 속도를 m/s 로 환산하려면 월드 스케일을 알아야 한다
                                    script.worldUnitsPerMeter = scaleMultiplier;
                                }
                            }
                        }
                        lastUpdateTimes[obj.id] = Time.time;
                    }
                }

                if (payload.events != null)
                {
                    foreach (var evt in payload.events)
                    {
                        if (evt.type == "dumping")
                        {
                            // ⭐️ [신규] 임베디드 v56 부터 dumping 을 5프레임 반복 전송한다(UDP 손실 대비).
                            //    같은 확정을 5번 처리하면 애니메이션이 재시작되고 사진도 5번 받으므로
                            //    (사람ID:물체ID:확정시각) 으로 한 번만 처리한다.
                            string dumpKey = $"{evt.person_track_id}:{evt.object_track_id}:{evt.timestamp}";
                            if (handledDumps.ContainsKey(dumpKey))
                            {
                                handledDumps[dumpKey] = Time.time;   // 만료 시각 갱신
                                continue;
                            }
                            handledDumps[dumpKey] = Time.time;

                            // ⭐️ 이벤트가 '도착했는지'와 '사람을 찾았는지'를 구분해서 남긴다.
                            //    이게 없으면 조용히 성공한 경우와 이벤트가 안 온 경우를 구별할 수 없다.
                            Debug.Log($"📥 [투기 이벤트 수신] person_track_id={evt.person_track_id} " +
                                      $"좌표=({evt.person_x:F0}, {evt.person_y:F0})mm  추적중 객체={spawnedObjects.Count}개" +
                                      (string.IsNullOrEmpty(evt.image_file) ? "" : $"  사진={evt.image_file}"));

                            // ⭐️ 단일 사람 모드에서는 투기자가 항상 그 하나다 — ID를 찾을 필요가 없다.
                            //   ID가 계속 갈리는 환경에서 '못 찾음' 이 아예 발생하지 않는다.
                            if (singleHumanMode)
                            {
                                if (singleHumanScript != null && singleHuman != null && singleHuman.activeSelf)
                                {
                                    singleHumanScript.DoThrowTrash();
                                    Debug.Log("🎬 [투기 애니메이션 시작] 단일 사람 객체");
                                }
                                else
                                {
                                    Debug.LogWarning("⚠️ [투기] 화면에 사람이 없어 애니메이션을 건너뜁니다.");
                                }
                            }
                            else
                            {
                                // 다중 모드: 늦게 온 이벤트의 옛 ID를 현재 살아있는 ID로 번역해 찾는다
                                int liveId = ResolveLiveId(evt.person_track_id, SensorToWorld(evt.person_x, evt.person_y));

                                if (liveId != -1)
                                {
                                    LidarHuman human = spawnedObjects[liveId].GetComponent<LidarHuman>();
                                    if (human != null)
                                    {
                                        human.DoThrowTrash();
                                        Debug.Log($"🎬 [투기 애니메이션 시작] id={liveId} · 무적 {throwAnimDuration}초 부여");
                                    }
                                    else
                                    {
                                        Debug.LogWarning($"⚠️ [투기] id={liveId} 객체에 LidarHuman 컴포넌트가 없습니다 " +
                                                         $"(쓰레기 프리팹을 투기자로 잡았을 수 있음)");
                                    }

                                    throwAnimEndTime[liveId] = Time.time + throwAnimDuration;
                                }
                                else
                                {
                                    Debug.LogWarning($"⚠️ [투기 이벤트 유실] {evt.person_track_id}번 투기자를 찾지 못해 애니메이션을 건너뜁니다. " +
                                                     $"(계보 단절 + 좌표 {eventSearchRadius} 유닛 내 사람 없음)");
                                }
                            }

                            // ⭐️ [신규] 이 이벤트가 곧 '재검증 통과' 신호다. 여기서 승인된
                            //    쓰레기만 화면에 남기고 나머지는 오탐으로 보고 정리한다.
                            ConfirmTrash(evt);

                            // ⭐️ [신규] 사람을 찾았든 못 찾았든 증거 사진은 띄운다 —
                            //    애니메이션 실패가 사진까지 막을 이유는 없다.
                            RequestPiPhoto(evt);
                        }
                        else if (evt.type == "departure")
                        {
                            if (lastUpdateTimes.ContainsKey(evt.object_track_id))
                            {
                                lastUpdateTimes[evt.object_track_id] = Time.time - (timeoutSeconds * 0.8f);
                            }
                        }
                    }
                }

                // ⭐️ [신규] 모아둔 사람 후보로 유일한 휴먼 객체를 갱신한다
                if (singleHumanMode) UpdateSingleHuman();

                // ⭐️ [신규] 투기 확정 전 '의심' 구간을 화면에 노출 (objects[] 에는 오지 않는 정보)
                lastFrameTime = Time.time;
                UpdateSuspectMarkers();
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[통신] JSON 파싱 에러: {e.Message}");
        }
    }

    // ⭐️ [신규] 사람 후보 여러 개 중 하나만 골라 유일한 휴먼 객체를 갱신한다.
    //    ID 가 매 프레임 바뀌어도 객체는 그대로 유지되므로 사람이 늘어나지 않는다.
    private void UpdateSingleHuman()
    {
        if (personCandidates.Count == 0)
        {
            // 아무도 안 보이면 타임아웃 뒤 숨긴다 (파괴하지 않아 애니메이션 상태가 유지된다)
            if (singleHuman != null && singleHuman.activeSelf
                && Time.time - singleHumanLastSeen > timeoutSeconds)
            {
                singleHuman.SetActive(false);
                singleHumanCurrentId = -1;
                Debug.Log("👤 [단일 사람] 감지 없음 — 숨김");
            }
            return;
        }

        // 필요하면 만든다
        if (singleHuman == null)
        {
            singleHuman = Instantiate(humanPrefab, personCandidates[0].pos, Quaternion.identity);
            singleHumanScript = singleHuman.GetComponent<LidarHuman>();
            if (singleHumanScript != null) singleHumanScript.worldUnitsPerMeter = scaleMultiplier;
            Debug.Log("👤 [단일 사람] 생성");
        }

        bool wasHidden = !singleHuman.activeSelf;
        if (wasHidden) singleHuman.SetActive(true);

        // 연속성이 끊기지 않게, 현재 위치에서 가장 가까운 후보를 고른다
        Vector3 cur = singleHuman.transform.position;
        PersonSample best = personCandidates[0];
        float bestDist = float.MaxValue;
        foreach (PersonSample s in personCandidates)
        {
            float d = Vector3.Distance(s.pos, cur);
            if (d < bestDist) { bestDist = d; best = s; }
        }

        // 오래 숨어 있다 다시 나타났으면 미끄러지듯 이동하지 않게 순간이동시킨다
        if (wasHidden) singleHuman.transform.position = best.pos;

        if (singleHumanScript != null)
        {
            singleHumanScript.targetPosition = best.pos;
            singleHumanScript.sensorStationary = best.stationary;
            singleHumanScript.sensorSpeedMps = best.speedMps;
            if (best.id != singleHumanCurrentId)
            {
                singleHumanScript.SetupId(best.id);   // 라벨은 현재 구동 중인 ID 로 갱신
                singleHumanCurrentId = best.id;
            }
        }
        singleHumanLastSeen = Time.time;
    }

    // ⭐️ [신규] dumping 이벤트로 지목된 쓰레기를 '확정'으로 표시한다.
    //    ID 로 못 찾으면 좌표 근처의 쓰레기를 잡고, 위치도 따로 남겨
    //    나중에 ID가 갈려 다시 스폰돼도 확정을 물려받게 한다.
    private void ConfirmTrash(LidarEvent evt)
    {
        Vector3 spot = SensorToWorld(evt.object_x, evt.object_y);
        confirmedSpots.Add(new ConfirmedSpot { pos = spot, time = Time.time });

        // 1) 미확정으로 보류해 둔 것 중에서 찾는다 (정상 경로)
        int pendingId = -1;
        if (pendingTrash.ContainsKey(evt.object_track_id))
        {
            pendingId = evt.object_track_id;
        }
        else
        {
            float minDist = trashConfirmRadius;
            foreach (var kvp in pendingTrash)
            {
                float d = Vector3.Distance(kvp.Value.pos, spot);
                if (d < minDist) { minDist = d; pendingId = kvp.Key; }
            }
        }

        if (pendingId != -1)
        {
            Vector3 pos = pendingTrash[pendingId].pos;
            pendingTrash.Remove(pendingId);
            confirmedTrash.Add(pendingId);
            SpawnTrash(pendingId, pos);
            Debug.Log($"✅ [쓰레기 확정] id={pendingId} 를 확정 시점에 스폰 (이벤트 id={evt.object_track_id})");
            return;
        }

        // 2) 이미 스폰돼 있으면(확인 모드가 꺼져 있었거나 위치 인계된 경우) 표시만 한다
        if (spawnedObjects.ContainsKey(evt.object_track_id))
        {
            confirmedTrash.Add(evt.object_track_id);
            Debug.Log($"✅ [쓰레기 확정] 이미 있는 {evt.object_track_id}번을 확정 처리");
            return;
        }

        // 3) 아직 아무것도 없으면 이벤트 좌표에 바로 만든다 (트랙이 이미 사라진 경우)
        SpawnTrash(evt.object_track_id, spot);
        confirmedTrash.Add(evt.object_track_id);
        Debug.Log($"✅ [쓰레기 확정] 대상이 없어 이벤트 좌표에 직접 생성 (id={evt.object_track_id})");
    }

    // 쓰레기 프리팹 생성 — 확정된 시점에만 불린다
    private void SpawnTrash(int id, Vector3 pos)
    {
        if (spawnedObjects.ContainsKey(id)) return;

        Vector3 spawnPos = new Vector3(pos.x, pos.y + 0.2f, pos.z);
        GameObject newObj = Instantiate(trashPrefab, spawnPos, Quaternion.identity);
        spawnedObjects.Add(id, newObj);
        isHumanObject[id] = false;
        lastUpdateTimes[id] = Time.time;

        LidarHuman script = newObj.GetComponent<LidarHuman>();
        if (script != null)
        {
            script.SetupId(id);
            script.worldUnitsPerMeter = scaleMultiplier;
        }
    }

    private bool IsNearConfirmedSpot(Vector3 pos)
    {
        foreach (var s in confirmedSpots)
        {
            if (Vector3.Distance(s.pos, pos) < trashConfirmRadius) return true;
        }
        return false;
    }

    // ⭐️ [신규] 백엔드를 거치지 않고 라즈베리파이에서 증거 사진을 바로 받아 띄운다.
    //    파이에서 pi_photo_server.py 가 떠 있어야 한다.
    private void RequestPiPhoto(LidarEvent evt)
    {
        if (evidencePanel == null)
        {
            Debug.LogWarning("[증거사진] evidencePanel 이 연결되지 않아 사진을 띄울 수 없습니다.");
            return;
        }
        if (string.IsNullOrEmpty(piPhotoUrl))
        {
            Debug.LogWarning("[증거사진] piPhotoUrl 이 비어 있습니다. 라즈베리파이에서 pi_photo_server.py 를 띄우고 " +
                             "'http://<파이IP>:8088/latest.jpg' 를 인스펙터에 넣어주세요.");
            return;
        }
        StartCoroutine(FetchPiPhoto(evt));
    }

    // piPhotoUrl 에서 마지막 경로 조각을 떼어 서버 기준 주소를 만든다.
    //   http://192.168.20.89:8088/latest.jpg → http://192.168.20.89:8088/
    private string PiBaseUrl()
    {
        int i = piPhotoUrl.LastIndexOf('/');
        return (i > 0) ? piPhotoUrl.Substring(0, i + 1) : piPhotoUrl;
    }

    private IEnumerator FetchPiPhoto(LidarEvent evt)
    {
        string caption = $"DUMPING · ID {evt.person_track_id} · {DateTime.Now:HH:mm:ss}";

        // ⭐️ [신규] 임베디드 v56 이 image_file(captures/ 기준 상대경로)을 실어준다.
        //    있으면 그 사진을 정확히 집고, 없으면 기존처럼 '최신 사진' 으로 폴백한다.
        bool exact = !string.IsNullOrEmpty(evt.image_file);
        string baseUrl = exact ? PiBaseUrl() + "file/" + evt.image_file : piPhotoUrl;

        for (int attempt = 1; attempt <= Mathf.Max(1, photoRetryCount); attempt++)
        {
            // 캐시 회피 — 같은 URL 이라 붙이지 않으면 옛 사진이 나올 수 있다
            string url = baseUrl + (baseUrl.Contains("?") ? "&" : "?")
                       + "t=" + DateTime.Now.Ticks;

            bool done = false;
            bool ok = false;
            evidencePanel.ShowPhoto(url, caption, (success) => { ok = success; done = true; });

            while (!done) yield return null;
            if (ok)
            {
                Debug.Log($"📷 [증거사진] 파이에서 수신 성공 (시도 {attempt}회차, " +
                          $"{(exact ? "정확 매칭" : "최신 사진 폴백")})");
                yield break;
            }

            if (attempt < photoRetryCount)
            {
                Debug.Log($"[증거사진] 아직 없음 — {photoRetryDelay}초 후 재시도 ({attempt}/{photoRetryCount})");
                yield return new WaitForSeconds(photoRetryDelay);
            }
        }
        Debug.LogWarning($"⚠️ [증거사진] 파이에서 사진을 받지 못했습니다: {piPhotoUrl}");
    }

    // ⭐️ [신규] "abandoned" 는 2초 이상 정지했다는 뜻일 뿐, 사람인지 물건인지는 말해주지 않는다.
    private bool IsPersonLike(LidarObject obj, LidarTrack track)
    {
        if (obj.type == "normal") return true;
        if (obj.type == "dumped" || obj.type == "object_candidate") return false;

        if (obj.type == "abandoned")
        {
            // 실제 투기물은 "dumped" 나 object_candidate 로 오고, 정지한 물체는 임베디드가
            // 이미 objects[] 에서 걸러낸다. 여기 남는 건 대개 '멈춰 선 사람'이다.
            if (track != null)
            {
                if (track.is_dumped_item || track.is_object_candidate) return false;
                if (track.person_group_id != 0) return true;   // 그룹으로 묶였으면 사람 확정
            }
            return obj.width >= personMinWidthMm;              // 명백히 작은 것만 배제
        }
        return false;
    }

    // ⭐️ [신규] 투기 의심 마커. suspect 는 취소될 수 있는 '가설'이라 디바운스를 건다.
    private void UpdateSuspectMarkers()
    {
        if (suspectMarkerPrefab == null) return;

        HashSet<int> suspectsNow = new HashSet<int>();
        foreach (var kvp in currentTracks)
        {
            LidarTrack tr = kvp.Value;
            // 확정된 투기물은 objects[] 에 "dumped" 로 나오므로 마커 대신 프리팹이 담당한다.
            if (tr.is_dump_suspect && !tr.is_dumped_item) suspectsNow.Add(tr.id);
        }

        // 1) 이번 프레임에 관측된 suspect: 카운트를 올리고, 문턱을 넘으면 마커를 띄운다
        foreach (int id in suspectsNow)
        {
            suspectSeenFrames.TryGetValue(id, out int seen);
            suspectSeenFrames[id] = seen + 1;
            if (suspectSeenFrames[id] < suspectShowFrames) continue;

            LidarTrack tr = currentTracks[id];
            Vector3 pos = SensorToWorld(tr.x, tr.y);
            pos.y += suspectMarkerHeight;

            if (suspectMarkers.TryGetValue(id, out GameObject marker) && marker != null)
            {
                marker.transform.position = pos;
            }
            else
            {
                suspectMarkers[id] = Instantiate(suspectMarkerPrefab, pos, Quaternion.identity);
                Debug.Log($"⚠️ [투기 의심] {id}번 트랙에 의심 마커 표시 ({suspectShowFrames}프레임 연속 관측)");
            }
        }

        // 2) suspect 에서 빠진 것: 마커를 페이드아웃시키고 카운트를 리셋한다
        var goneIds = suspectSeenFrames.Keys.Where(id => !suspectsNow.Contains(id)).ToList();
        foreach (int id in goneIds)
        {
            suspectSeenFrames.Remove(id);
            if (suspectMarkers.TryGetValue(id, out GameObject marker))
            {
                suspectMarkers.Remove(id);
                if (marker != null) StartCoroutine(FadeOutAndDestroy(marker, suspectFadeSeconds));
            }
        }
    }

    // 알파 페이드는 머티리얼/셰이더에 의존해서 깨지기 쉬우므로 스케일로 줄여 없앤다.
    private IEnumerator FadeOutAndDestroy(GameObject marker, float duration)
    {
        if (marker == null) yield break;

        Vector3 startScale = marker.transform.localScale;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            if (marker == null) yield break;
            elapsed += Time.deltaTime;
            marker.transform.localScale = Vector3.Lerp(startScale, Vector3.zero, elapsed / duration);
            yield return null;
        }
        if (marker != null) Destroy(marker);
    }

    // 센서 좌표(mm) → 유니티 월드 좌표. 객체 배치와 이벤트 좌표가 항상 같은 변환을 타도록 한 곳에 둡니다.
    private Vector3 SensorToWorld(float x_mm, float y_mm)
    {
        Vector3 local = new Vector3((x_mm / 1000f) * scaleMultiplier, 0.3f, (y_mm / 1000f) * scaleMultiplier);
        return sensorOrigin.TransformPoint(local);
    }

    private void RegisterAlias(int oldId, int newId)
    {
        idAliases[oldId] = newId;
        aliasTimes[oldId] = Time.time;
    }

    // ⭐️ [신규] 늦게 도착한 이벤트의 옛 ID를 지금 살아있는 ID로 번역합니다.
    private int ResolveLiveId(int reportedId, Vector3 hintPos)
    {
        // 1) 그 ID가 아직 그대로 살아있으면 그대로 사용
        if (spawnedObjects.ContainsKey(reportedId))
        {
            Debug.Log($"✔️ [즉시 매칭] {reportedId}번이 그대로 살아있어 바로 연결");
            return reportedId;
        }

        // 2) 인수인계 계보를 따라간다 (5번 → 12번 → 19번 ...)
        int cursor = reportedId;
        for (int hop = 0; hop < 8; hop++)
        {
            if (!idAliases.TryGetValue(cursor, out int next)) break;
            cursor = next;
            if (spawnedObjects.ContainsKey(cursor))
            {
                Debug.Log($"🧬 [계보 추적] 이벤트의 {reportedId}번 → 현재 {cursor}번으로 연결 성공!");
                return cursor;
            }
        }

        // 3) 계보까지 끊겼으면 이벤트 좌표 근처의 '사람'을 찾는다 (최후의 보루)
        int bestId = -1;
        float minDist = eventSearchRadius;
        foreach (var kvp in spawnedObjects)
        {
            if (!isHumanObject.TryGetValue(kvp.Key, out bool isHuman) || !isHuman) continue;

            float dist = Vector3.Distance(kvp.Value.transform.position, hintPos);
            if (dist < minDist)
            {
                minDist = dist;
                bestId = kvp.Key;
            }
        }

        if (bestId != -1)
        {
            Debug.Log($"📍 [좌표 추적] {reportedId}번 계보가 끊겨 {minDist:F1} 유닛 거리의 {bestId}번을 투기자로 대체합니다.");
        }
        return bestId;
    }

    // ⭐️ [수정됨] 애니메이션 중인 객체를 즉시 가로채는 로직 추가
    private int FindOrphanObjectNearby(Vector3 newPos, HashSet<int> currentFrameIds)
    {
        int bestOrphanId = -1;
        float minDist = recycleRadius;

        foreach (var kvp in spawnedObjects)
        {
            bool isOrphan = (Time.time - lastUpdateTimes[kvp.Key] > 0.5f);
            
            // 이 녀석이 지금 쓰레기 던지는 애니메이션 중인가?
            bool isThrowing = throwAnimEndTime.ContainsKey(kvp.Key) && Time.time < throwAnimEndTime[kvp.Key];
            // 애니메이션 중인데 이번 프레임 데이터에서 센서가 이 ID를 날려버렸는가?
            bool isMissingThisFrame = !currentFrameIds.Contains(kvp.Key);

            // 가로채기 조건: 0.5초 이상 끊겼거나 OR (지금 애니메이션 중인데 센서에서 ID가 증발한 경우 즉시!)
            if (isOrphan || (isThrowing && isMissingThisFrame))
            {
                float dist = Vector3.Distance(kvp.Value.transform.position, newPos);
                if (dist < minDist)
                {
                    minDist = dist;
                    bestOrphanId = kvp.Key;
                }
            }
        }
        return bestOrphanId;
    }

    private void CheckForTimeouts()
    {
        var ghostIds = lastUpdateTimes.Where(kvp => Time.time - kvp.Value > timeoutSeconds).Select(kvp => kvp.Key).ToList();

        foreach (int id in ghostIds)
        {
            // ⭐️ [신규] 애니메이션 무적 시간이 아직 남아있다면 삭제(Destroy)를 건너뜁니다!
            if (throwAnimEndTime.ContainsKey(id) && Time.time < throwAnimEndTime[id])
            {
                Debug.Log($"🛡️ [무적 보호] {id}번이 타임아웃됐지만 애니메이션 중이라 파괴를 건너뜁니다 " +
                          $"(남은 {throwAnimEndTime[id] - Time.time:F1}초)");
                continue;
            }

            if (spawnedObjects.ContainsKey(id))
            {
                Destroy(spawnedObjects[id]);
                spawnedObjects.Remove(id);
            }
            lastUpdateTimes.Remove(id);
            throwAnimEndTime.Remove(id);
            isHumanObject.Remove(id);
            confirmedTrash.Remove(id);
        }

        // ⭐️ [신규] 보류 중인(아직 스폰 안 한) 쓰레기 정리.
        //   센서가 더 이상 보고하지 않으면 확정될 일이 없으므로 그냥 버린다.
        //   화면에 뜬 적이 없으니 사용자에게는 아무 변화도 보이지 않는다.
        var stalePending = pendingTrash
            .Where(kvp => Time.time - kvp.Value.lastSeen > trashConfirmGraceSeconds)
            .Select(kvp => kvp.Key).ToList();
        foreach (int id in stalePending) pendingTrash.Remove(id);

        // 처리한 dumping 기록 정리 (5회 반복 전송이 다 지나갔을 시간)
        var oldDumps = handledDumps.Where(kvp => Time.time - kvp.Value > 15f)
                                   .Select(kvp => kvp.Key).ToList();
        foreach (string k in oldDumps) handledDumps.Remove(k);

        // 오래된 확정 위치 기록 정리 (ID 교체 인계용이라 오래 들고 있을 필요 없음)
        confirmedSpots.RemoveAll(s => Time.time - s.time > trashConfirmGraceSeconds * 3f);

        // ⭐️ [신규] 오래된 계보 기록 정리 (지연 이벤트가 다 지나갔을 시간)
        var staleAliases = aliasTimes.Where(kvp => Time.time - kvp.Value > aliasLifetimeSeconds).Select(kvp => kvp.Key).ToList();
        foreach (int id in staleAliases)
        {
            idAliases.Remove(id);
            aliasTimes.Remove(id);
        }

        // ⭐️ [신규] 센서가 끊긴 채로 남아버린 의심 마커 정리 (FRAME 이 안 오면 위 갱신이 멈춘다)
        if (suspectMarkers.Count > 0 && Time.time - lastFrameTime > timeoutSeconds)
        {
            foreach (var kvp in suspectMarkers)
            {
                if (kvp.Value != null) StartCoroutine(FadeOutAndDestroy(kvp.Value, suspectFadeSeconds));
            }
            suspectMarkers.Clear();
            suspectSeenFrames.Clear();
        }
    }

    void OnApplicationQuit()
    {
        isRunning = false;
        if (udpClient != null) udpClient.Close();
        if (receiveThread != null) receiveThread.Join(100); 
    }
}