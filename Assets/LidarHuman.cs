using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using TMPro; 

public class LidarHuman : MonoBehaviour
{
    [Header("Color & UI")]
    public List<Material> dummyMaterials;
    public TMP_Text humanIdText; 

    public Vector3 targetPosition;

    // ⭐️ 센서가 판정한 정지 여부. 임베디드 기준이 '프레임당 30mm 미만'이라
    //   걷는 중에도 딛는 발 때문에 수시로 true 가 된다. 그래서 하드 게이트로 쓰지 않고,
    //   실측 속도가 이미 느릴 때만 확실히 멈추게 하는 보조 신호로만 쓴다.
    [HideInInspector] public bool sensorStationary = false;

    // 수신부가 주입하는 월드 스케일 (1미터가 몇 유닛인가). scaleMultiplier 와 같은 값.
    [HideInInspector] public float worldUnitsPerMeter = 1f;

    // 센서(칼만 필터)가 알려준 실제 속도 m/s. -1 이면 값이 없어 화면 이동량으로 대체한다.
    [HideInInspector] public float sensorSpeedMps = -1f;

    [Header("보행 속도 매칭 (실제 m/s 기준)")]
    // 블렌드 트리가 Speed 0=WAIT00, 0.5=WALK00_F, 1=RUN00_F 로 되어 있으므로
    // 그 두 지점에 해당하는 '실제 사람 속도'를 적어두면 나머지는 자동 보간된다.
    public float walkSpeedMps = 1.3f;
    public float runSpeedMps = 3.5f;
    public float minMoveMps = 0.15f;      // 이보다 느리면 idle 로 본다
    public float speedSmoothing = 8f;     // 실측 속도 EMA 계수 (클수록 민감)

    // ⭐️ 보행 동작 반응 배율. 실측 속도에 곱해서 블렌딩과 재생속도를 함께 키운다.
    //   현장에서 센서가 보고하는 속도가 실제 보행보다 낮게 나와(그룹 중심 이동량이
    //   실제 다리 움직임보다 작다) 발이 거의 안 움직이는 문제가 있어 기본 3배로 둔다.
    //   1 = 실측 그대로. 발이 헛돌면 낮추고, 여전히 뻣뻣하면 올린다.
    public float animationSensitivity = 3f;

    // 루트 모션이 꺼져 있어 발 미끄러짐은 재생 속도로 맞춰야 한다.
    public bool matchAnimationRate = true;
    public float animRateMin = 0.6f;
    public float animRateMax = 2.5f;

    private float measuredMps = 0f;

    private Animator anim;
    private TrailRenderer trail; // ⭐️ 추가: 궤적 그리는 녀석
    
    private float currentAnimSpeed = 0f;
    private bool isThrowing = false; 
    private string myId = "Unknown"; 

    public void SetupId(int id)
    {
        myId = id.ToString();
        
        if (humanIdText != null)
        {
            humanIdText.text = $"ID: {myId}";
            humanIdText.color = Color.green; 
        }
    }

    void Start()
    {
        targetPosition = transform.position;
        anim = GetComponent<Animator>();
        
        // ⭐️ 시작할 때 Trail Renderer를 찾아서 연결해 둠
        trail = GetComponent<TrailRenderer>();
        if (trail != null)
        {
            trail.emitting = false; // 처음엔 무조건 선 그리기 끄기!
            trail.time = 10f; // 10초 동안 선이 바닥에 남아있게 설정
        }

        if (dummyMaterials != null && dummyMaterials.Count > 0)
        {
            SkinnedMeshRenderer renderer = GetComponentInChildren<SkinnedMeshRenderer>();
            if (renderer != null)
            {
                int randomIndex = Random.Range(0, dummyMaterials.Count);
                renderer.material = dummyMaterials[randomIndex];
            }
        }
    }

    void Update()
    {
        if (isThrowing) return;

        // ⭐️ 실제로 화면에서 얼마나 움직였는지를 재서 속도를 구한다.
        //   Lerp 지연 거리(옛 방식)나 센서 상태 플래그보다 훨씬 안정적이다.
        Vector3 prevPos = transform.position;
        transform.position = Vector3.Lerp(transform.position, targetPosition, Time.deltaTime * 5f);

        float rawMps;
        if (sensorSpeedMps >= 0f)
        {
            // 센서의 칼만 속도가 있으면 그걸 신뢰한다 (Lerp 지연/프레임률에 영향받지 않음)
            rawMps = sensorSpeedMps;
        }
        else
        {
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);
            float unitsPerSec = Vector3.Distance(transform.position, prevPos) / dt;
            rawMps = unitsPerSec / Mathf.Max(worldUnitsPerMeter, 0.0001f);
        }
        rawMps = Mathf.Min(rawMps, 12f);   // 스폰/순간이동 시 튀는 값 차단
        measuredMps = Mathf.Lerp(measuredMps, rawMps, Time.deltaTime * speedSmoothing);

        Vector3 direction = targetPosition - transform.position;
        direction.y = 0;
        
        if (direction.magnitude > 0.05f)
        {
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(direction), Time.deltaTime * 10f);
        }

        if (anim != null)
        {
            // ⭐️ [수정됨] 실측 m/s → 블렌드 트리 파라미터.
            //   0 = WAIT00(대기), 0.5 = WALK00_F(걷기), 1.0 = RUN00_F(뛰기)
            // 반응 배율을 곱한 '체감 속도' 로 블렌딩과 재생속도를 함께 구동한다
            float effMps = measuredMps * Mathf.Max(0.01f, animationSensitivity);

            float targetSpeed;
            bool basicallyStopped = effMps < minMoveMps
                || (sensorStationary && effMps < walkSpeedMps * 0.4f);

            if (basicallyStopped)
            {
                targetSpeed = 0f;
            }
            else if (effMps <= walkSpeedMps)
            {
                targetSpeed = Mathf.Lerp(0f, 0.5f, effMps / walkSpeedMps);
            }
            else
            {
                targetSpeed = Mathf.Lerp(0.5f, 1f,
                    Mathf.InverseLerp(walkSpeedMps, runSpeedMps, effMps));
            }

            currentAnimSpeed = Mathf.Lerp(currentAnimSpeed, targetSpeed, Time.deltaTime * 5f);
            anim.SetFloat("Speed", currentAnimSpeed);

            // ⭐️ 발 미끄러짐 보정 — 루트 모션이 꺼져 있으므로 재생 속도로 보폭을 맞춘다.
            //   블렌드된 클립이 상정하는 속도 대비 실제 속도의 비율만큼 재생을 빠르게/느리게.
            if (matchAnimationRate)
            {
                if (currentAnimSpeed > 0.02f)
                {
                    float authoredMps = (currentAnimSpeed <= 0.5f)
                        ? walkSpeedMps
                        : Mathf.Lerp(walkSpeedMps, runSpeedMps, (currentAnimSpeed - 0.5f) * 2f);
                    anim.speed = Mathf.Clamp(effMps / Mathf.Max(authoredMps, 0.01f),
                                             animRateMin, animRateMax);
                }
                else
                {
                    anim.speed = 1f;   // 대기 동작은 원래 속도로
                }
            }
        }

        // 텍스트가 항상 카메라(관제탑)를 바라보게 만들기! (해바라기 모드)
        if (humanIdText != null && Camera.main != null)
        {
            humanIdText.transform.parent.rotation = Camera.main.transform.rotation;
        }
    }

    public void DoThrowTrash()
    {
        StartCoroutine(ThrowRoutine());
    }

    private IEnumerator ThrowRoutine()
    {
        isThrowing = true; 

        if (humanIdText != null)
        {
            humanIdText.text = $"🚨 WARNING!\nID: {myId}";
            humanIdText.color = Color.red;
        }

        // ⭐️ 핵심: 범행 순간부터 도망가는 경로 추적 시작!!
        if (trail != null)
        {
            trail.emitting = true; 
            trail.startColor = Color.red; // 빨간색 궤적으로 변경
            trail.endColor = new Color(1f, 0f, 0f, 0f); // 꼬리표는 투명하게 사라지도록
        }

        if (anim != null)
        {
            anim.speed = 1f;          // 보행용 재생 속도 보정이 투기 동작에 새지 않게 되돌린다
            anim.SetFloat("Speed", 0f);
            currentAnimSpeed = 0f;
            measuredMps = 0f;
            anim.SetTrigger("ThrowTrash");
        }

        yield return new WaitForSeconds(0.5f);

        if (anim != null)
        {
            // 0.5초 뒤에도 Throwing 상태가 아니면 트리거가 안 먹은 것 → 즉시 알 수 있게 남긴다
            bool entered = anim.GetCurrentAnimatorStateInfo(0).IsName("Throwing");
            if (!entered)
            {
                Debug.LogWarning($"⚠️ [애니메이션] ID {myId}: 0.5초 뒤에도 Throwing 상태가 아닙니다. " +
                                 $"현재 상태 해시={anim.GetCurrentAnimatorStateInfo(0).shortNameHash} " +
                                 $"— ThrowTrash 트리거가 전이를 못 걸었을 수 있습니다.");
            }

            while (anim.GetCurrentAnimatorStateInfo(0).IsName("Throwing") &&
                   anim.GetCurrentAnimatorStateInfo(0).normalizedTime < 0.95f)
            {
                yield return null;
            }
        }

        Debug.Log($"🏁 [애니메이션 완료] ID {myId}");
        isThrowing = false;
    }

    // ⭐️ 애니메이션 도중 객체가 사라지면(타임아웃 파괴 등) 코루틴도 같이 죽어 동작이 생략된다.
    //    "ID가 바뀌면서 사람이 초기화돼 애니메이션이 생략된다"는 가설을 직접 확인하는 지점.
    void OnDestroy()
    {
        if (isThrowing)
        {
            Debug.LogWarning($"⚠️ [애니메이션 중단] ID {myId} 이(가) 투기 동작 도중 파괴됐습니다 — " +
                             $"타임아웃 파괴 또는 씬 전환 때문입니다.");
        }
    }
}