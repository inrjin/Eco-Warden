# Unity 팀 → 임베디드 팀 요청서

**보내는 쪽**: Unity 디지털 트윈 클라이언트 (`Eco-Warden` 유니티 프로젝트)
**받는 쪽**: `Ksyear/EcoWarden_D-SDGs_Version` (라즈베리파이 C++ `rplidar_app`)
**작성일**: 2026-07-31
**기준 커밋**: 임베디드 `44adf99`

아래 파일:줄 번호는 전부 **임베디드 저장소** 기준입니다.

---

## 0. 지금 상황 (왜 이 요청서를 씁니다)

실기 테스트에서 이런 상태입니다:

| 증상 | 관측 |
|---|---|
| Unity에 쓰레기 오브젝트는 뜬다 | `objects[]` 는 정상 수신 중 |
| 투기 애니메이션이 한 번도 안 나온다 | Unity가 `dumping` 이벤트를 못 받고 있음 |
| 파이는 사진을 찍는다 | `captures/` 에 JPEG 저장됨 |
| 서버에 투기 이벤트가 없다 | `GET /api/events` 에 실데이터 0건 |

**백엔드(FastAPI) 담당자가 부재중이라 서버가 사실상 죽어 있습니다.** 그래서 Unity는 백엔드를 우회해
파이에서 사진을 직접 받는 경로를 임시로 만들었습니다 (§2 참조).

---

## 1. Unity가 실제로 소비하는 것 (현재 계약)

UDP JSON `FRAME` 패킷만 씁니다. 바이너리 프로토콜은 안 씁니다.

```
rplidar_app ──UDP JSON──→ Unity PC:5005
```

- `objects[]` — 프리팹 스폰/이동. `id`, `x`, `y`(mm), `type`, `width` 사용
- `tracks[]` — `state`(moving/stationary/departed)를 애니메이션 게이트로 사용
- `events[].type == "dumping"` — 투기 애니메이션 + 증거 사진 표시 트리거
- `events[].type == "departure"` — 타임아웃 가속 (멱등 처리하므로 5회 반복 수신 문제없음)
- `events[].type == "intrusion"` — **아직 미사용** (기본 OFF라 무해)

**Unity 쪽에서 이미 대응 완료한 것 — 임베디드에서 고치지 않으셔도 됩니다:**

- `ECOWARDEN_DUMP_VALIDATE` 로 인한 3초 지연 → ID 계보 추적 + 좌표 근접 탐색으로 흡수
- `departure` 5회 반복 전송 → 멱등 처리
- `person_track_id` 의 그룹 ID 치환 → `objects[].id` 와 일관됨을 확인함 (`dump_detector.h:764`)
- `type == "abandoned"` 가 '멈춰 선 사람'이라는 점 → 쓰레기로 스폰하지 않도록 처리
- `suspect` 가 `objects[]` 에서 제외되는 점 (`json_packet.cpp:68`) → `tracks[]` 로 받아 처리

---

## 2. 요청 사항

### [P1] 투기 확정이 왜 안 되는지 확인 — 가장 급함

Unity가 `dumping` 이벤트를 **한 건도** 못 받고 있습니다. 서버에도 실이벤트가 없으니
UDP·HTTP 양쪽 모두 안 나가고 있는 것으로 보입니다. 즉 확정 FSM 단계에서 막혀 있습니다.

확인 부탁드립니다:

1. 실행 콘솔에 아래가 찍히는지
   - `[DUMP-VERIFY] object N 재검증 시작 — 30프레임 잔존 확인 후 전송`
   - `[DUMP-CANCEL] ...`
2. `[DUMP-CANCEL]` 이 찍힌다면 **v55 재검증이 확정을 취소**하는 것입니다.
   `ECOWARDEN_DUMP_VALIDATE_MIN_PRESENT` / `_MAX_MOVE_MM` 완화가 필요할 수 있습니다.
3. `[DUMP-VERIFY]` 조차 안 찍힌다면 그 앞단(Phase 4 suspect 승격 / Phase 7 확정)에서 막힌 것입니다.

**즉시 시도해볼 것** — 재검증을 끄고 실행하면 확정 즉시 전송으로 바뀝니다:

```bash
ECOWARDEN_DUMP_VALIDATE=0 ./build/rplidar_app /dev/ttyUSB0 \
  https://api.ecowarden.systems/api/dumping-event 192.168.20.102:5005
```

(`192.168.20.102` 가 현재 Unity PC IP입니다. DHCP라 바뀔 수 있습니다.)

---

### [P2] `dumping` 이벤트도 UDP 재전송해 주세요

**현재 `dumping` 만 1회 전송입니다.** `departure` 와 `intrusion` 은 UDP 손실 대비 5프레임 반복
전송하는데(`json_packet.cpp:290-318`, `kDepartureResendFrames`/`kIntrusionResendFrames = 5`),
정작 가장 중요한 `dumping` 은 재전송이 없습니다.

이 패킷 하나가 유실되면 **투기 애니메이션과 증거 사진이 통째로 사라집니다.** Unity 쪽에서는
막을 방법이 없습니다.

요청: `pending_departures_` 와 동일한 방식으로 `pending_dumps_` 추가 (`kDumpingResendFrames = 5`).

Unity는 이미 같은 ID에 무적 시간이 걸려 있으면 중복 이벤트를 무시하므로,
**멱등 처리는 저희 쪽에서 합니다. 그냥 5회 보내주시면 됩니다.**

---

### [P3] `dumping` 이벤트에 증거 사진 파일 경로를 실어 주세요

지금 Unity는 파이의 `captures/` 를 서빙하는 임시 HTTP 서버(`pi_photo_server.py`, 저희가 작성)에서
**"가장 최근 사진"** 을 가져옵니다. 사람이 여럿이거나 person_zone 촬영이 계속 돌면 엉뚱한 사진이
잡힐 수 있습니다.

`json_packet.cpp` 의 dumping 이벤트 직렬화부(L201-212)에 **한 줄만** 추가해 주시면 정확히 매칭됩니다:

```cpp
j_evt["image_file"] = "dumps/evt_123/confirm.jpg";   // captures/ 기준 상대 경로
```

`main.cpp:465-494` 에서 이미 `img_path` 를 들고 있으니 그 값을 `DumpingEvent` 에 실어 보내주시면 됩니다.
재검증을 쓰는 경우 `ValidatedDump` 에도 같이 실려야 합니다 (`dump_validation.h` 의
`image_base64` 옆에 `image_file` 하나 추가).

필드가 없으면 Unity는 지금처럼 "최신 사진" 으로 폴백하므로, **추가해도 기존 동작은 안 깨집니다.**

---

### [P4] 백엔드 부재 대응 (코드 수정 아님, 실행 옵션)

서버에 아래 엔드포인트가 **존재하지 않습니다** (OpenAPI 확인 완료). 있는 건
`POST /api/dumping-event`, `GET /api/events`, `GET /`, `GET /dashboard` 뿐입니다.

| 임베디드가 호출 | 서버 상태 | 영향 |
|---|---|---|
| `intrusion-event` | 404 | 기본 OFF라 무해 |
| `evidence-clip` | 404 | **기본 ON — 투기마다 수십 MB 업로드 3회 재시도 후 실패** |

권장 실행 옵션:

```bash
ECOWARDEN_CLIP_UPLOAD=0    # 클립 업로드 끄기 (파일은 기기에 계속 저장됨)
ECOWARDEN_QUEUE_FILE=/var/lib/ecowarden/queue.jsonl   # /tmp 는 재부팅 시 증발
```

참고로 `event_notifier.h:74` 의 `timeout_ms = 3000` 인데 `image_base64` 가 실린 페이로드는
1080p JPEG q80 기준 **270~540KB** 입니다. 업로드 대역폭이 낮으면 사진 있는 이벤트만
선택적으로 타임아웃날 수 있습니다. 클립처럼 분리하시는 걸 권합니다.

---

### [P5] (선택) 칼만 속도 `vx`/`vy` 를 `tracks[]` 에 실어 주세요

KF가 `[x, y, vx, vy]` 를 들고 있는데 `json_packet.cpp` 는 `x`, `y` 만 보냅니다.
Unity는 지금 화면상 이동 거리로 보행 속도를 추정하고 있어 부정확합니다.
`vx`/`vy` 가 오면 걷기/뛰기 블렌딩이 정확해집니다. 급하지 않습니다.

---

## 3. 저희가 검증해 둔 사실 (중복 조사 방지용)

- **웹소켓 서버는 살아 있습니다.** `wss://api.ecowarden.systems/ws/sensor-stream` 에
  서브프로토콜 `["bearer", "<키>"]` 로 붙으면 `101 Switching Protocols` 옵니다.
  다만 45초간 `ping` 만 오고 이벤트는 0건이었습니다 → 브로드캐스트할 이벤트 자체가 없음.
- **서버는 하트비트를 2종 보냅니다**: JSON `{"type":"ping"}` 과 웹소켓 프로토콜 ping(opcode 0x9).
- **`GET /api/events` 에 남은 유일한 레코드는 테스트 데이터**입니다
  (`person_id: 990001`, 좌표가 딱 떨어지는 값, `review_result: false_positive`).
- **UDP 5005 수신은 정상**입니다. Unity 콘솔에 `📡 [수신부] 가동 완료` 후 객체가 스폰됩니다.

---

## 4. 연락용 정보

| 항목 | 값 |
|---|---|
| Unity PC IP (UDP 수신) | `192.168.20.102:5005` (DHCP, 변동 가능) |
| 파이 사진 서버 (저희가 추가) | `http://<파이IP>:8088/latest.jpg` — `pi_photo_server.py` |
| Unity 수신부 소스 | `Assets/JsonLidarReceiver.cs` |

우선순위는 **P1 > P2 > P3** 입니다. P1이 풀려야 나머지가 의미가 있습니다.
