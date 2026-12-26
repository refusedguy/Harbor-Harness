#!/usr/bin/env python3
"""Offline OpenAI-compatible mock provider for the UI artifact captures.

Stdlib only. Binds loopback only and answers the two endpoints the CLI needs
during capture: GET /models (static list) and POST /chat/completions (a fixed
deterministic text stream). Every request path is appended to --log so the
capture report can show that the app talked to this process and not a live
provider.

Run standalone:
    python3 tools/ui-artifacts/mock_provider.py --port 0 --port-file /tmp/mock.port --log /tmp/mock.log
"""
from __future__ import annotations

import argparse
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

REPLY_TEXT = "Harbor UI artifact ready."
MODEL_ID = "test-model"


class _State:
    lock = threading.Lock()
    requests: list[dict[str, object]] = []
    log_path: Path | None = None


def _record(path: str, method: str, extra: dict[str, object] | None = None) -> None:
    entry = {"ts": round(time.time(), 3), "method": method, "path": path}
    if extra:
        entry.update(extra)
    with _State.lock:
        _State.requests.append(entry)
        if _State.log_path is not None:
            try:
                with _State.log_path.open("a", encoding="utf-8") as fh:
                    fh.write(json.dumps(entry) + "\n")
            except OSError:
                pass


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt: str, *args: object) -> None:
        return

    def _json(self, payload: dict[str, object], status: int = 200) -> None:
        body = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self) -> None:  # noqa: N802
        path = self.path.split("?", 1)[0]
        _record(path, "GET")
        if path in ("/models", "/v1/models"):
            self._json({
                "object": "list",
                "data": [
                    {
                        "id": MODEL_ID,
                        "name": "Mock Test Model",
                        "context_length": 128000,
                        "top_provider": {"max_completion_tokens": 4096},
                        "pricing": {"prompt": "0", "completion": "0"},
                    }
                ],
            })
            return
        if path in ("/health", "/v1/health"):
            self._json({"status": "ok"})
            return
        self._json({"error": "not found"}, status=404)

    def do_POST(self) -> None:  # noqa: N802
        path = self.path.split("?", 1)[0]
        length = int(self.headers.get("Content-Length") or "0")
        raw = self.rfile.read(length) if length > 0 else b""
        model = MODEL_ID
        stream = True
        try:
            body = json.loads(raw.decode("utf-8")) if raw else {}
            if isinstance(body, dict):
                model = str(body.get("model") or MODEL_ID)
                stream = bool(body.get("stream", True))
        except Exception:
            body = {}
        _record(path, "POST", {"model": model, "stream": stream, "bytes": len(raw)})

        if path not in ("/chat/completions", "/v1/chat/completions"):
            self._json({"error": "not found"}, status=404)
            return

        if not stream:
            self._json({
                "id": "chatcmpl-ui-artifacts",
                "object": "chat.completion",
                "created": 0,
                "model": model,
                "choices": [
                    {
                        "index": 0,
                        "message": {"role": "assistant", "content": REPLY_TEXT},
                        "finish_reason": "stop",
                    }
                ],
                "usage": {"prompt_tokens": 4, "completion_tokens": 5, "total_tokens": 9},
            })
            return

        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-cache")
        self.send_header("Connection", "close")
        self.end_headers()
        try:
            for piece in (REPLY_TEXT[:12], REPLY_TEXT[12:]):
                chunk = {
                    "id": "chatcmpl-ui-artifacts",
                    "object": "chat.completion.chunk",
                    "created": 0,
                    "model": model,
                    "choices": [
                        {
                            "index": 0,
                            "delta": {"content": piece},
                            "finish_reason": None,
                        }
                    ],
                }
                self.wfile.write(("data: " + json.dumps(chunk) + "\n\n").encode("utf-8"))
                self.wfile.flush()
            finish = {
                "id": "chatcmpl-ui-artifacts",
                "object": "chat.completion.chunk",
                "created": 0,
                "model": model,
                "choices": [{"index": 0, "delta": {}, "finish_reason": "stop"}],
            }
            self.wfile.write(("data: " + json.dumps(finish) + "\n\n").encode("utf-8"))
            self.wfile.write(b"data: [DONE]\n\n")
            self.wfile.flush()
        except (BrokenPipeError, ConnectionResetError):
            pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Offline mock LLM provider for UI artifact captures")
    parser.add_argument("--port", type=int, default=0, help="TCP port; 0 picks a free loopback port")
    parser.add_argument("--port-file", required=True, help="File to write the bound port number to")
    parser.add_argument("--log", required=True, help="JSONL request log path")
    args = parser.parse_args()

    log_path = Path(args.log)
    log_path.parent.mkdir(parents=True, exist_ok=True)
    _State.log_path = log_path
    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    port = server.server_address[1]
    port_file = Path(args.port_file)
    port_file.parent.mkdir(parents=True, exist_ok=True)
    tmp = port_file.with_suffix(port_file.suffix + ".tmp")
    tmp.write_text(f"{port}\n", encoding="utf-8")
    tmp.replace(port_file)
    with log_path.open("a", encoding="utf-8") as fh:
        fh.write(json.dumps({"event": "listen", "host": "127.0.0.1", "port": port}) + "\n")
        fh.flush()
        try:
            server.serve_forever(poll_interval=0.2)
        except KeyboardInterrupt:
            pass
        finally:
            server.server_close()
            fh.write(json.dumps({"event": "stop", "requests": len(_State.requests)}) + "\n")
            fh.flush()
    return 0


if __name__ == "__main__":
    sys.exit(main())
