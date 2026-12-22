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
