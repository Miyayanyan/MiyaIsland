#!/usr/bin/env python3
"""Protocol tests for miya-relay.py (stdlib only, no server to install).

    python3 server/test_miya_relay.py

Starts the real relay on free local ports with a throwaway token, data
directory and (when openssl is around) a throwaway self-signed
certificate, then speaks the version-2 protocol to it exactly as the
island does -- including the version-1 routes, which must keep working.
"""

import hashlib
import json
import os
import shutil
import socket
import ssl
import subprocess
import sys
import tempfile
import time
import unittest
import urllib.error
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
TOKEN = "test-token-0123456789abcdef0123456789"


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


class Relay:
    def __init__(self, data, tls=True):
        self.data = Path(data)
        self.port, self.tls_port = free_port(), free_port()
        self.tls = tls
        self.proc = None

    def start(self):
        env = dict(
            os.environ,
            MIYA_RELAY_TOKEN=TOKEN,
            MIYA_RELAY_DATA=str(self.data),
            MIYA_RELAY_HOST="127.0.0.1",
        )
        self.proc = subprocess.Popen(
            [
                sys.executable,
                str(HERE / "miya-relay.py"),
                "--port",
                str(self.port),
                "--tls-port",
                str(self.tls_port if self.tls else 0),
            ],
            env=env,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        for _ in range(100):
            try:
                self.call("/api/info", auth=False)
                return self
            except Exception:
                time.sleep(0.05)
        raise RuntimeError("relay did not come up")

    def stop(self):
        if self.proc:
            self.proc.terminate()
            self.proc.wait(timeout=5)
            self.proc = None

    def call(self, path, method="GET", body=None, auth=True, https=False, raw=False):
        scheme = "https" if https else "http"
        port = self.tls_port if https else self.port
        data = None
        headers = {}
        if auth:
            headers["Authorization"] = "Bearer " + TOKEN
        if body is not None:
            data = body if isinstance(body, bytes) else json.dumps(body).encode()
            headers["Content-Type"] = "application/json"
        request = urllib.request.Request(
            f"{scheme}://127.0.0.1:{port}{path}",
            data=data,
            headers=headers,
            method=method,
        )
        context = ssl._create_unverified_context() if https else None
        try:
            with urllib.request.urlopen(request, timeout=5, context=context) as res:
                payload = res.read()
                return res.status, payload if raw else json.loads(payload)
        except urllib.error.HTTPError as err:
            payload = err.read()
            return err.code, payload if raw else json.loads(payload)


def make_cert(data):
    """Same shape install.sh generates. Returns the fingerprint, or None."""
    if not shutil.which("openssl"):
        return None
    tls = Path(data) / "tls"
    tls.mkdir(parents=True, exist_ok=True)
    subprocess.run(
        [
            "openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes",
            "-days", "3650", "-keyout", str(tls / "key.pem"),
            "-out", str(tls / "cert.pem"), "-subj", "/CN=miya-relay",
            "-addext", "subjectAltName=DNS:localhost,IP:127.0.0.1",
        ],
        check=True,
        capture_output=True,
    )
    return hashlib.sha256(
        ssl.PEM_cert_to_DER_cert((tls / "cert.pem").read_text())
    ).hexdigest()


class ProtocolTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp(prefix="miya-relay-test-")
        cls.fingerprint = make_cert(cls.tmp)
        cls.relay = Relay(cls.tmp).start()

    @classmethod
    def tearDownClass(cls):
        cls.relay.stop()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def test_info_is_public_and_content_free(self):
        status, info = self.relay.call("/api/info", auth=False)
        self.assertEqual(status, 200)
        self.assertEqual(set(info), {"version", "tls_port", "tls_fingerprint"})
        self.assertEqual(info["version"], 2)
        if self.fingerprint:
            self.assertEqual(info["tls_port"], self.relay.tls_port)
            self.assertEqual(info["tls_fingerprint"], self.fingerprint)
            self.assertRegex(info["tls_fingerprint"], r"^[0-9a-f]{64}$")
        else:
            self.assertIsNone(info["tls_port"])
            self.assertIsNone(info["tls_fingerprint"])

    def test_https_serves_the_same_routes(self):
        if not self.fingerprint:
            self.skipTest("no openssl")
        status, body = self.relay.call("/api/status", https=True)
        self.assertEqual((status, body["ok"], body["version"]), (200, True, "2"))
        # A plain-HTTP probe / silent connection must not kill the listener.
        with socket.create_connection(("127.0.0.1", self.relay.tls_port)) as sock:
            sock.sendall(b"GET / HTTP/1.0\r\n\r\n")
        with socket.create_connection(("127.0.0.1", self.relay.tls_port)):
            pass
        self.assertEqual(self.relay.call("/api/info", auth=False, https=True)[0], 200)

    def test_auth_still_required(self):
        for path, method in [
            ("/api/status", "GET"), ("/api/clipboard", "GET"),
            ("/api/clipboard", "POST"), ("/api/heartbeat", "POST"),
            ("/api/devices", "GET"), ("/api/files", "GET"),
        ]:
            body = {"text": "x", "device": "x"} if method == "POST" else None
            self.assertEqual(
                self.relay.call(path, method, body, auth=False)[0], 401, path
            )

    def test_clipboard_round_trip_dedupe_and_since(self):
        r = self.relay
        text = "你好，剪贴板 🌙"
        digest = hashlib.sha256(text.encode()).hexdigest()
        status, first = r.call(
            "/api/clipboard", "POST",
            {"text": text, "origin": "pc", "hash": digest, "ts": 123.5},
        )
        self.assertEqual(status, 200)
        self.assertFalse(first["unchanged"])

        # Same hash again (the other machine echoing it back): no seq bump.
        _, again = r.call(
            "/api/clipboard", "POST",
            {"text": text, "origin": "laptop", "hash": digest, "ts": 124.0},
        )
        self.assertEqual(again, {"ok": True, "seq": first["seq"], "unchanged": True})

        _, got = r.call(f"/api/clipboard?since={first['seq'] - 1}")
        self.assertEqual(
            got,
            {"seq": first["seq"], "text": text, "origin": "pc",
             "hash": digest, "ts": 123.5},
        )
        _, unchanged = r.call(f"/api/clipboard?since={first['seq']}")
        self.assertEqual(unchanged, {"seq": first["seq"], "unchanged": True})
        self.assertEqual(r.call("/api/clipboard")[1]["text"], text)  # no since
        self.assertEqual(r.call("/api/clipboard?since=abc")[0], 400)

        # No hash (web page / Shortcut): server computes the canonical one.
        _, second = r.call("/api/clipboard", "POST",
                           {"text": "from phone", "origin": "phone-web"})
        self.assertEqual(second["seq"], first["seq"] + 1)
        _, got = r.call("/api/clipboard")
        self.assertEqual(got["hash"], hashlib.sha256(b"from phone").hexdigest())

    def test_clipboard_cap_and_bad_bodies(self):
        r = self.relay
        big = "字" * (256 * 1024 // 3 + 1)  # just over 256 KiB of UTF-8
        self.assertEqual(r.call("/api/clipboard", "POST", {"text": big})[0], 413)
        ok = "字" * (256 * 1024 // 3)
        self.assertEqual(r.call("/api/clipboard", "POST", {"text": ok})[0], 200)
        self.assertEqual(r.call("/api/clipboard", "POST", {"text": 3})[0], 400)
        self.assertEqual(r.call("/api/clipboard", "POST", b"not json")[0], 400)
        self.assertEqual(r.call("/api/clipboard", "DELETE")[0], 405)

    def test_devices(self):
        r = self.relay
        self.assertEqual(
            r.call("/api/heartbeat", "POST", {"device": "maia-pc", "kind": "windows"})[0],
            200,
        )
        r.call("/api/heartbeat", "POST", {"device": "phone-web", "kind": "web"})
        self.assertEqual(r.call("/api/heartbeat", "POST", {"kind": "x"})[0], 400)
        _, body = r.call("/api/devices")
        by_name = {d["device"]: d for d in body["devices"]}
        self.assertTrue(by_name["maia-pc"]["online"])
        self.assertEqual(by_name["maia-pc"]["kind"], "windows")
        self.assertLess(abs(body["now"] - by_name["maia-pc"]["last_seen"]), 5)

    def test_version1_files_still_work(self):
        r = self.relay
        _, up = r.call("/api/upload?name=%E7%85%A7%E7%89%87.txt", "POST", b"hello")
        self.assertEqual((up["name"], up["size"]), ("照片.txt", 5))
        _, files = r.call("/api/files")
        self.assertIn(up["code"], [f["code"] for f in files["files"]])
        status, data = r.call("/d/" + up["code"], auth=False, raw=True)
        self.assertEqual((status, data), (200, b"hello"))
        self.assertEqual(r.call("/api/files/" + up["code"], "DELETE")[1], {"ok": True})

    def test_web_page_has_clipboard(self):
        status, page = self.relay.call("/", auth=False, raw=True)
        self.assertEqual(status, 200)
        for needle in ("剪贴板", "clipSend", "devicesCard", "后台偷偷"):
            self.assertIn(needle, page.decode())


class RestartTest(unittest.TestCase):
    def test_clipboard_and_devices_survive_and_stay_private(self):
        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / "devices.json").write_text(json.dumps(
                {"old-laptop": {"kind": "windows", "last_seen": time.time() - 3600}}
            ))
            relay = Relay(tmp, tls=False).start()
            seeded = relay.call("/api/devices")[1]["devices"]
            self.assertEqual(
                [(d["device"], d["online"]) for d in seeded], [("old-laptop", False)]
            )
            self.assertEqual(relay.call("/api/clipboard")[1],
                             {"seq": 0, "unchanged": True})
            self.assertIsNone(relay.call("/api/info", auth=False)[1]["tls_port"])
            relay.call("/api/clipboard", "POST", {"text": "keep me", "origin": "pc"})
            relay.call("/api/heartbeat", "POST", {"device": "pc", "kind": "windows"})
            relay.stop()
            for name in ("clipboard.json", "devices.json"):
                self.assertEqual((Path(tmp) / name).stat().st_mode & 0o777, 0o600)
            relay = Relay(tmp, tls=False).start()
            try:
                self.assertEqual(relay.call("/api/clipboard")[1]["text"], "keep me")
                self.assertEqual(relay.call("/api/clipboard")[1]["seq"], 1)
                devices = relay.call("/api/devices")[1]["devices"]
                self.assertEqual([d["device"] for d in devices], ["pc", "old-laptop"])
            finally:
                relay.stop()


if __name__ == "__main__":
    unittest.main(verbosity=2)
