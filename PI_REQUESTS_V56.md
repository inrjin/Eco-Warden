# 라즈베리파이 요청 사항 (v56 확인 후)

**보내는 쪽**: Unity 디지털 트윈 클라이언트
**대상**: `Ksyear/EcoWarden_D-SDGs_Version` @ `2b29fb9`
**기준 장비**: 라즈베리파이 `192.168.20.89` / Unity PC `192.168.20.102`

---

## 0. v56 반영 확인 — 요청드린 3건 모두 들어왔습니다

`44adf99 → 2b29fb9` 를 확인했습니다.

| 항목 | 상태 | 확인한 내용 |
|---|---|---|
| `dumping` 5프레임 반복 전송 | ✅ | `kDumpingResendFrames = 5`, `pending_dumps_` |
| `image_file` 필드 | ✅ | `captures/` 접두어 제거된 상대경로, 비었으면 필드 자체를 생략 |
| `vx`/`vy`/`speed` | ✅ | mm/s 변환해 `tracks[]` 에 추가 |

**Unity 쪽도 여기에 맞춰 수정 완료했습니다** — 반복 수신 멱등 처리, `image_file` 기반 정확 매칭,
칼만 속도로 보행 애니메이션 구동. 추가로 해주실 것 없습니다.

> 한 가지만 정정: `json_packet.h` 주석에 *"Unity 는 같은 ID 에 무적 시간을 두어 중복을 흡수한다"*
> 라고 적어주셨는데, 당시 Unity 코드는 실제로 중복을 흡수하지 못하고 5번 다 처리하고 있었습니다
> (애니메이션 5회 재시작 + 사진 5회 요청). **지금은 저희 쪽에서 멱등 처리를 넣어 해결했으니
> 임베디드는 그대로 두시면 됩니다.** 주석만 사실과 맞게 다듬으시면 좋겠습니다.

---

## 1. [최우선] 투기 확정이 한 건도 안 나오고 있습니다

v56 이후로도 **Unity 와 백엔드 양쪽 모두에 `dumping` 이벤트가 0건**입니다.

| 확인 위치 | 결과 |
|---|---|
| Unity UDP 수신 | `dumping` 이벤트 로그 없음 |
| 백엔드 `GET /api/events` | 1건뿐, 그마저 테스트 데이터(`person_id: 990001`) |
| 백엔드 웹소켓 | 45초간 `ping` 만, 브로드캐스트 이벤트 없음 |

반면 **쓰레기 오브젝트는 Unity 에 정상적으로 뜹니다.** 즉 `objects[]` 송신은 살아 있고
확정 FSM 단계에서만 막혀 있다는 뜻입니다. v56 변경은 증거/프라이버시 쪽이라
이 문제와는 무관해 보입니다.

### 아래 설정으로 한 번 돌리고 콘솔 로그를 회신해 주세요

```bash
ECOWARDEN_DUMP_VALIDATE=0 \
ECOWARDEN_CLIP_UPLOAD=0 \
ECOWARDEN_LOG_LEVEL=frame \
./build/rplidar_app /dev/ttyUSB0 \
  https://api.ecowarden.systems/api/dumping-event \
  192.168.20.102:5005
```

**확인해주셨으면 하는 것**

1. 투기 시도 시 아래 중 어디까지 나오는지
   - `[DUMP-VERIFY] object N 재검증 시작 ...`
   - `[DUMP-CANCEL] ...` (나온다면 사유 문구 전체)
   - `- Photo: ...`
2. 아무것도 안 나온다면 suspect 승격(Phase 4) / 확정(Phase 7)까지 도달하는지

**해석 기준**

| 관측 | 원인 구간 |
|---|---|
| `[DUMP-CANCEL]` 이 나옴 | 재검증이 취소 중 → `_MIN_PRESENT` / `_MAX_MOVE_MM` 완화 필요 |
| `[DUMP-VERIFY]` 조차 없음 | 확정 FSM 앞단에서 막힘 → 추적/분리 파라미터 문제 |
| 확정은 되는데 Unity 에 없음 | UDP 전송/네트워크 문제 |

---

## 2. [신규 요청] 재검증 취소 시 `is_dumped_item` 을 되돌려 주세요

앞선 요청서에는 없던 항목입니다. 저장소 전체를 검색해도
**`is_dumped_item = false` 로 되돌리는 코드가 한 군데도 없습니다.**

그래서 이런 일이 벌어집니다:

```
투기 확정 → is_dumped_item = true → objects[] 에 type:"dumped" 송신
   ↓ 재검증
[DUMP-CANCEL] 오탐 판정 → 서버/Unity 전송만 취소
   ↓
is_dumped_item 은 true 그대로 → 오탐이 Unity 화면에 계속 남음
```

두 설정이 이를 증폭시킵니다:

| 위치 | 내용 | 효과 |
|---|---|---|
| `json_packet.cpp` (tracked_only 필터) | `is_dumped_item` 은 `confirmed` / `lost_count>0` 게이트를 모두 면제 | 센서가 놓쳐도 계속 송신 |
| `cluster_tracker.h` | `dumped_item_lost_age_limit = 200` 프레임 | 10Hz 기준 **20초** 유지 |

**요청**: `dump_validation.h` 의 취소 분기에서 해당 트랙의 `is_dumped_item` 을 `false` 로 되돌리고,
가능하면 `is_dump_suspect` / `source_id` 도 함께 초기화해 일반 트랙 수명으로 복귀시켜 주세요.
`cluster_tracker.cpp` 에 suspect 플래그를 해제하는 선례가 이미 있습니다.

> 급하지 않다면 미뤄도 됩니다 — Unity 쪽에서 "`dumping` 이벤트로 승인된 쓰레기만 표시" 하도록
> 막아두었습니다. 다만 그 필터는 **P1 이 해결돼야** 의미가 있습니다.

---

## 3. [운영 확인] 얼굴 마스킹이 증거 사진을 가릴 수 있습니다

v56 에서 `FaceMasker` 가 **기본 켜짐 + fail-closed** 로 들어왔습니다
(`enable = true`, `require_detector = true`, `fallback_mask_upper = true`).

Haar cascade 자동 탐색 경로는 들어 있지만, 파이에서 못 찾으면
**사진 상단 45% 가 통째로 가려집니다** — 사람 얼굴·상반신이 있는 영역입니다.

기동 로그에서 검출기 백엔드가 무엇으로 잡히는지(`dnn` / `haar` / `fallback`) 확인 부탁드립니다.
`fallback` 이면 다음 중 하나를 해주세요:

```bash
# (a) OpenCV Haar cascade 설치 확인
ls /usr/share/opencv4/haarcascades/haarcascade_frontalface_default.xml

# (b) 경로를 직접 지정
export ECOWARDEN_FACE_MASK_CASCADE=/path/to/haarcascade_frontalface_default.xml

# (c) 시연 중 임시로 끄기 (사생활 보호 기능이므로 시연 한정)
export ECOWARDEN_FACE_MASK=0
```

---

## 4. [필수] 사진 서버를 파이에 띄워 주세요

백엔드(FastAPI) 담당자 부재로 서버가 사실상 죽어 있어서, Unity 가 **파이에서 사진을 직접**
받아가도록 우회 경로를 만들었습니다. **임베디드 C++ 은 건드리지 않습니다** —
`rplidar_app` 이 이미 `captures/` 에 저장하는 JPEG 를 읽어서 서빙하기만 합니다.

부록 A 의 `pi_photo_server.py` 를 파이에 저장하고, **`rplidar_app` 과 같은 작업 디렉터리에서**
실행해 주세요 (`captures/` 를 상대경로로 찾습니다).

```bash
python3 pi_photo_server.py            # 기본 포트 8088
# 경로를 직접 주려면
python3 pi_photo_server.py --root /home/pi/ecowarden/captures
```

표준 라이브러리만 쓰므로 `pip install` 은 필요 없습니다. 확인:

```bash
curl http://localhost:8088/health
# {"ok": true, "image_count": 12, "newest": "confirm.jpg", ...}
```

| 엔드포인트 | 용도 |
|---|---|
| `/file/<image_file 경로>` | v56 의 `image_file` 로 지목된 **정확한 사진** (Unity 기본 경로) |
| `/latest.jpg` | 가장 최근 사진 (`image_file` 이 없을 때 폴백) |
| `/health`, `/list` | 상태 확인 |

현재 `192.168.20.89:8088` 은 **Connection refused** 상태입니다 (SSH 22 는 열려 있음).
시연 중 계속 떠 있어야 하므로 `systemd` 나 `tmux`/`nohup` 으로 띄워두시길 권합니다.

---

## 5. 참고 — Unity 쪽 현재 설정

| 항목 | 값 |
|---|---|
| UDP 수신 | `192.168.20.102:5005` |
| 사진 조회 | `http://192.168.20.89:8088/` (`/file/...` 우선, 없으면 `/latest.jpg`) |
| 월드 스케일 | 1 미터 = 1 유닛 |
| 객체 타임아웃 | 3초 |

Unity 는 UDP JSON `FRAME` 패킷만 소비합니다 (`objects[]`, `tracks[]`, `events[]`).
바이너리 프로토콜은 쓰지 않습니다. `intrusion` 이벤트는 아직 미사용입니다.

---

## 부록 A. `pi_photo_server.py`

파이에 아래 내용 그대로 저장해 주세요.

```python
#!/usr/bin/env python3
"""
라즈베리파이의 증거 사진을 Unity 로 바로 넘겨주는 최소 HTTP 서버.

백엔드(FastAPI)가 없어도 Unity 가 사진을 받을 수 있게 하는 우회 경로다.
임베디드 C++ 코드는 건드리지 않는다 — rplidar_app 이 이미 captures/ 아래에
JPEG 를 저장하고 있으므로, 그중 '가장 최근 파일'을 그대로 서빙하기만 한다.

라즈베리파이에서 rplidar_app 과 같은 작업 디렉터리에 두고 실행:

    python3 pi_photo_server.py                 # 기본 포트 8088, ./captures 감시
    python3 pi_photo_server.py --port 9000 --root /home/pi/ecowarden/captures

엔드포인트:
    GET /latest.jpg   가장 최근 JPEG (없으면 404)
    GET /health       상태 확인용 JSON (파일 개수, 최신 파일명/시각)
    GET /list         최근 20개 파일 목록 JSON
"""
import argparse
import json
import os
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

IMAGE_EXTS = (".jpg", ".jpeg", ".png")


def find_images(root):
    """captures/ 아래 모든 이미지를 (수정시각, 경로) 로 모아 최신순 정렬."""
    found = []
    for dirpath, _dirnames, filenames in os.walk(root):
        for name in filenames:
            if name.lower().endswith(IMAGE_EXTS):
                path = os.path.join(dirpath, name)
                try:
                    found.append((os.path.getmtime(path), path))
                except OSError:
                    pass  # 스캔 도중 지워진 파일은 무시
    found.sort(reverse=True)
    return found


class Handler(BaseHTTPRequestHandler):
    root = "captures"

    def _send(self, code, body, ctype="application/json", extra=None):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        # Unity 가 같은 URL 을 반복 호출하므로 캐시를 막는다
        self.send_header("Cache-Control", "no-store, no-cache, must-revalidate")
        self.send_header("Access-Control-Allow-Origin", "*")
        for k, v in (extra or {}).items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body)

    def _serve_file(self, abspath):
        try:
            with open(abspath, "rb") as f:
                data = f.read()
        except OSError as e:
            self._send(404, json.dumps({"error": str(e)}).encode())
            return
        ctype = "image/png" if abspath.lower().endswith(".png") else "image/jpeg"
        self._send(200, data, ctype, extra={
            "X-Photo-Name": os.path.basename(abspath),
            "X-Photo-Age-Sec": f"{time.time() - os.path.getmtime(abspath):.1f}",
        })
        print(f"[serve] {abspath}  ({len(data)} bytes)")

    def do_GET(self):
        path = self.path.split("?", 1)[0]

        # /file/<captures 기준 상대경로> — 임베디드 v56 의 image_file 로 정확히 지목된 사진.
        #   상위 디렉터리 탈출(../)을 막기 위해 실제 경로가 root 안에 있는지 확인한다.
        if path.startswith("/file/"):
            from urllib.parse import unquote
            rel = unquote(path[len("/file/"):])
            root_abs = os.path.abspath(self.root)
            target = os.path.abspath(os.path.join(root_abs, rel))
            if os.path.commonpath([root_abs, target]) != root_abs:
                self._send(403, json.dumps({"error": "forbidden path"}).encode())
                return
            if not os.path.isfile(target):
                self._send(404, json.dumps({"error": "not found", "path": rel}).encode())
                return
            self._serve_file(target)
            return

        if path in ("/latest.jpg", "/latest"):
            images = find_images(self.root)
            if not images:
                self._send(404, json.dumps({"error": "no images"}).encode())
                return
            mtime, newest = images[0]
            try:
                with open(newest, "rb") as f:
                    data = f.read()
            except OSError as e:
                self._send(500, json.dumps({"error": str(e)}).encode())
                return
            ctype = "image/png" if newest.lower().endswith(".png") else "image/jpeg"
            # 어떤 파일을 줬는지 Unity 쪽 로그에서 알 수 있게 헤더로 알린다
            self._send(200, data, ctype, extra={
                "X-Photo-Name": os.path.basename(newest),
                "X-Photo-Age-Sec": f"{time.time() - mtime:.1f}",
            })
            print(f"[serve] {newest}  ({len(data)} bytes, {time.time()-mtime:.1f}초 전)")
            return

        if path == "/health":
            images = find_images(self.root)
            body = {
                "ok": True,
                "root": os.path.abspath(self.root),
                "image_count": len(images),
            }
            if images:
                body["newest"] = os.path.basename(images[0][1])
                body["newest_age_sec"] = round(time.time() - images[0][0], 1)
            self._send(200, json.dumps(body, ensure_ascii=False).encode())
            return

        if path == "/list":
            images = find_images(self.root)[:20]
            body = [{"name": os.path.basename(p),
                     "path": p,
                     "age_sec": round(time.time() - m, 1)} for m, p in images]
            self._send(200, json.dumps(body, ensure_ascii=False).encode())
            return

        self._send(404, json.dumps({"error": "not found"}).encode())

    def log_message(self, *args):
        pass  # 기본 액세스 로그는 끄고 위의 [serve] 만 남긴다


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=8088)
    ap.add_argument("--root", default="captures")
    args = ap.parse_args()

    if not os.path.isdir(args.root):
        print(f"경고: '{args.root}' 디렉터리가 없습니다. "
              f"rplidar_app 과 같은 위치에서 실행했는지 확인하세요.")

    Handler.root = args.root
    server = ThreadingHTTPServer(("0.0.0.0", args.port), Handler)
    print(f"증거 사진 서버 시작 — http://0.0.0.0:{args.port}")
    print(f"  감시 디렉터리 : {os.path.abspath(args.root)}")
    print(f"  최신 사진     : http://<파이IP>:{args.port}/latest.jpg")
    print(f"  상태 확인     : http://<파이IP>:{args.port}/health")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n종료")


if __name__ == "__main__":
    main()
```
