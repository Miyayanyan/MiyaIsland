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


class DirectionTest(unittest.TestCase):
    """Stage 1 of the unified transfer design: who a file is *for*.

    to=pc is phone -> PC (the island auto-receives it), to=phone is
    PC -> phone, and anything else is legacy/unknown -- null on the
    wire, never auto-pulled or auto-deleted by a client. Receipts are
    the only thing that may turn "staged" into "delivered".
    """

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp(prefix="miya-relay-direction-")
        cls.relay = Relay(cls.tmp, tls=False).start()

    @classmethod
    def tearDownClass(cls):
        cls.relay.stop()
        shutil.rmtree(cls.tmp, ignore_errors=True)

    def upload(self, name, to=None, body=b"x"):
        path = f"/api/upload?name={name}" + (f"&to={to}" if to is not None else "")
        status, up = self.relay.call(path, "POST", body)
        self.assertEqual(status, 200, up)
        return up

    def listing(self):
        status, body = self.relay.call("/api/files")
        self.assertEqual(status, 200)
        self.assertEqual(set(body), {"files", "delivered"})
        return body

    def test_direction_round_trip(self):
        pc = self.upload("from-phone.txt", "pc", b"phone bytes")
        phone = self.upload("from-pc.txt", "phone", b"pc bytes")
        self.assertEqual((pc["direction"], phone["direction"]), ("pc", "phone"))
        by_code = {f["code"]: f for f in self.listing()["files"]}
        self.assertEqual(by_code[pc["code"]]["direction"], "pc")
        self.assertEqual(by_code[phone["code"]]["direction"], "phone")
        self.assertEqual(
            set(by_code[pc["code"]]),
            {"code", "name", "size", "expires_unix", "direction"},
        )
        # The extraction code still works exactly as before.
        self.assertEqual(
            self.relay.call("/d/" + pc["code"], auth=False, raw=True),
            (200, b"phone bytes"),
        )

    def test_missing_or_invalid_direction_is_legacy_null(self):
        ups = [
            self.upload("old-client.txt"),            # no to at all
            self.upload("nonsense.txt", "banana"),
            self.upload("shouting.txt", "PC"),        # exact values only
            self.upload("empty.txt", ""),
        ]
        for up in ups:
            self.assertIsNone(up["direction"], up)
            # Not merely null on the wire: no key is stored, so nothing
            # downstream can mistake it for a direction someone chose.
            meta = json.loads(
                (Path(self.tmp) / "files" / (up["code"] + ".json")).read_text()
            )
            self.assertNotIn("direction", meta)
        by_code = {f["code"]: f for f in self.listing()["files"]}
        for up in ups:
            self.assertIsNone(by_code[up["code"]]["direction"])
            self.assertEqual(self.relay.call("/d/" + up["code"], auth=False, raw=True)[0], 200)

    def test_delivered_delete_leaves_one_receipt(self):
        up = self.upload("arrived.txt", "pc", b"12345")
        before = int(time.time())
        self.assertEqual(
            self.relay.call(f"/api/files/{up['code']}?delivered=1", "DELETE")[1],
            {"ok": True},
        )
        body = self.listing()
        self.assertNotIn(up["code"], [f["code"] for f in body["files"]])
        receipts = [r for r in body["delivered"] if r["code"] == up["code"]]
        self.assertEqual(len(receipts), 1)
        receipt = receipts[0]
        self.assertEqual(
            set(receipt), {"code", "name", "size", "direction", "delivered_unix"}
        )
        self.assertEqual(
            (receipt["name"], receipt["size"], receipt["direction"]),
            ("arrived.txt", 5, "pc"),
        )
        self.assertLessEqual(before, receipt["delivered_unix"])
        self.assertLessEqual(receipt["delivered_unix"], int(time.time()))
        # Gone means gone: a retried delivered-delete 404s and adds nothing.
        self.assertEqual(
            self.relay.call(f"/api/files/{up['code']}?delivered=1", "DELETE")[0], 404
        )
        self.assertEqual(
            self.relay.call("/api/files/AAAAAAAA?delivered=1", "DELETE")[0], 404
        )
        codes = [r["code"] for r in self.listing()["delivered"]]
        self.assertEqual(codes.count(up["code"]), 1)
        self.assertNotIn("AAAAAAAA", codes)

    def test_plain_delete_leaves_no_receipt(self):
        for name, suffix in [("tidied.txt", ""), ("not-one.txt", "?delivered=0"),
                             ("not-true.txt", "?delivered=true")]:
            up = self.upload(name, "pc")
            self.assertEqual(
                self.relay.call(f"/api/files/{up['code']}{suffix}", "DELETE")[0], 200
            )
            body = self.listing()
            self.assertNotIn(up["code"], [f["code"] for f in body["files"]])
            self.assertNotIn(up["code"], [r["code"] for r in body["delivered"]], name)

    def test_receipts_newest_first_and_capped_at_50(self):
        codes = []
        for i in range(55):  # same second, most of them: order must still hold
            up = self.upload(f"batch-{i:02d}.txt", "pc")
            codes.append(up["code"])
            self.assertEqual(
                self.relay.call(f"/api/files/{up['code']}?delivered=1", "DELETE")[0],
                200,
            )
        delivered = self.listing()["delivered"]
        self.assertEqual(len(delivered), 50)
        self.assertEqual([r["code"] for r in delivered], codes[-50:][::-1])

    def test_receipt_expiry_restart_and_privacy(self):
        now = int(time.time())
        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / "delivered.json").write_text(json.dumps([
                {"code": "BBBBBBBB", "name": "fresh.txt", "size": 1,
                 "direction": "pc", "delivered_unix": now - 3600},
                {"code": "CCCCCCCC", "name": "stale.txt", "size": 1,
                 "direction": "pc", "delivered_unix": now - 24 * 3600 - 60},
                {"code": "not a code", "name": "junk", "size": 1,
                 "direction": "pc", "delivered_unix": now},
                "junk",
            ]))
            relay = Relay(tmp, tls=False).start()
            try:
                delivered = relay.call("/api/files")[1]["delivered"]
                self.assertEqual([r["code"] for r in delivered], ["BBBBBBBB"])
                _, up = relay.call("/api/upload?name=kept.txt&to=phone", "POST", b"k")
                relay.call(f"/api/files/{up['code']}?delivered=1", "DELETE")
            finally:
                relay.stop()
            self.assertEqual(
                (Path(tmp) / "delivered.json").stat().st_mode & 0o777, 0o600
            )
            relay = Relay(tmp, tls=False).start()
            try:
                delivered = relay.call("/api/files")[1]["delivered"]
                self.assertEqual(
                    [(r["name"], r["direction"]) for r in delivered],
                    [("kept.txt", "phone"), ("fresh.txt", "pc")],
                )
            finally:
                relay.stop()

    def test_phone_page_sends_to_pc_and_never_claims_delivery(self):
        status, page = self.relay.call("/", auth=False, raw=True)
        self.assertEqual(status, 200)
        page = page.decode()
        for needle in ("/api/upload?to=pc&name=", "已暂存 · 等电脑接收",
                       "电脑上线后自动接收", "已暂存，等待电脑接收",
                       "✓ 已送达电脑", "电脑发来的", "分享给别人：取件码"):
            self.assertIn(needle, page)
        # Staged is not delivered, and the code is no longer the headline.
        self.assertNotIn("发送成功", page)
        self.assertNotIn("传完会给你一个 8 位取件码", page)
        self.assertIn("/d/", page)  # sharing by code still offered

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
