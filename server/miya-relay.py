#!/usr/bin/env python3
"""MiyaIsland VPS relay: status, file transfer, clipboard, devices.

Single file, Python 3 standard library only. No dependencies, no database.

Protocol (version 2) -- the MiyaIsland client is built against exactly this:

    GET    /api/info              (no auth) {version, tls_port, tls_fingerprint}
    GET    /api/status            (auth) server status JSON
    POST   /api/upload?name=<fn>&to=pc|phone
                                  (auth) raw body -> {code, name, size,
                                  expires_unix, direction}. to=pc is
                                  phone -> PC (the PC auto-receives it),
                                  to=phone is PC -> phone. A missing or
                                  invalid "to" is a legacy/unknown
                                  direction (null) that clients must never
                                  auto-pull or auto-delete.
    GET    /api/files             (auth) {files: [...], delivered: [...]}
                                  files newest first, each with direction
                                  "pc"|"phone"|null; delivered is recent
                                  receipts, newest first (24h, max 50)
    DELETE /api/files/<code>      (auth) {ok: true} -- manual delete, no receipt
    DELETE /api/files/<code>?delivered=1
                                  (auth) delete and, if the file existed,
                                  record a delivered receipt
    GET    /d/<code>              (no auth; the code itself is the secret) download
    POST   /api/clipboard         (auth) {text, origin, hash, ts} -> {ok, seq, unchanged}
    GET    /api/clipboard?since=N (auth) latest clipboard, or {seq, unchanged: true}
    POST   /api/heartbeat         (auth) {device, kind} -> {ok, last_seen}
    GET    /api/devices           (auth) {devices: [{device, kind, last_seen, online}]}
    GET    /                      phone-friendly web page

Auth is ``Authorization: Bearer <token>`` compared in constant time.
Errors are JSON ``{"error": "..."}`` with a proper HTTP status.

The same routes are served over plain HTTP (8765, kept for compatibility
and for phones/Shortcuts that reject self-signed certificates) and, when
a certificate is present, HTTPS (8766). install.sh generates a long-lived
self-signed certificate once and keeps it on reinstall; the desktop
client discovers it through /api/info and pins its SHA-256 fingerprint,
so nobody has to trust a CA or own a domain. /api/info itself carries
nothing sensitive -- only the version, the TLS port and the public
certificate's fingerprint.

Configuration (environment):
    MIYA_RELAY_TOKEN        the token itself (takes precedence)
    MIYA_RELAY_TOKEN_FILE   file to read the token from
                            (default: <data>/token, then <data>/../token)
    MIYA_RELAY_DATA         data directory (default: ~/.miya-relay)
    MIYA_RELAY_HOST         bind address (default: 0.0.0.0)
    MIYA_RELAY_PORT         HTTP port (default: 8765)
    MIYA_RELAY_TLS_PORT     HTTPS port (default: 8766; 0 disables TLS)
    MIYA_RELAY_TLS_CERT     certificate PEM (default: <data>/tls/cert.pem,
                            then <data>/../tls/cert.pem)
    MIYA_RELAY_TLS_KEY      private key PEM (same places, key.pem)
    MIYA_RELAY_TTL_SECONDS  file lifetime (default: 86400 = 24h)

WARNING: the HTTP port is unencrypted -- token, files and clipboard
travel in the clear there, so anyone on the network path could read
them. Prefer HTTPS; HTTP remains only as a fallback. This is meant for
one person's own VPS with a long random token, not as a public host.
See docs/vps-relay.md.
"""

import argparse
import hashlib
import hmac
import json
import os
import re
import secrets
import shutil
import socket
import ssl
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, quote, urlsplit

VERSION = "2"
MAX_UPLOAD_BYTES = 200 * 1024 * 1024  # 200 MiB
MAX_CLIPBOARD_BYTES = 256 * 1024  # of UTF-8 text, not of JSON escaping
# JSON may escape every non-ASCII char as \\uXXXX, so the body can be
# several times the text it carries; the text itself is capped after parsing.
MAX_JSON_BYTES = 2 * 1024 * 1024
DEVICE_ONLINE_SECONDS = 90
MAX_DEVICES = 32
# The only directions ever stored. Anything else on upload (missing,
# misspelt, an old client) stays unknown/legacy: no meta key, null on
# the wire, and clients must never auto-pull or auto-delete such a file.
DIRECTIONS = ("pc", "phone")
DELIVERED_TTL_SECONDS = 24 * 60 * 60  # receipts outlive the blob by this long
MAX_DELIVERED = 50
CHUNK = 256 * 1024
# No 0/O, 1/I/l: codes get read aloud and typed on a phone.
CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"
CODE_RE = re.compile(r"^[A-HJ-NP-Z2-9]{8}$")
MAX_CONCURRENT = 24
# Brute-force brake for /d/<code>: this many misses per IP per window -> 429.
DOWNLOAD_MISS_LIMIT = 30
DOWNLOAD_MISS_WINDOW = 600

# Set in main().
DATA_DIR = Path.home() / ".miya-relay"
FILES_DIR = DATA_DIR / "files"
TOKEN = ""
TTL_SECONDS = 24 * 60 * 60
TLS_PORT = None  # actual bound HTTPS port, None when TLS is not serving
TLS_FINGERPRINT = None  # sha256 of the cert DER, hex lowercase, no colons

_request_slots = threading.BoundedSemaphore(MAX_CONCURRENT)
_cpu_lock = threading.Lock()
_cpu_previous = None  # (total_jiffies, idle_jiffies)
_cpu_last_percent = 0.0
_cleanup_lock = threading.Lock()
_cleanup_last = 0.0
_miss_lock = threading.Lock()
_misses = {}  # ip -> [unix timestamps of failed /d/ lookups]


# --------------------------------------------------------------------------
# Server status
# --------------------------------------------------------------------------

def _cpu_sample():
    """(total, idle) jiffies from /proc/stat, or None off Linux."""
    try:
        with open("/proc/stat", "r", encoding="ascii") as fh:
            fields = fh.readline().split()
        if not fields or fields[0] != "cpu":
            return None
        values = [int(v) for v in fields[1:]]
    except (OSError, ValueError):
        return None
    # user nice system idle iowait irq softirq steal ...
    idle = values[3] + (values[4] if len(values) > 4 else 0)
    return sum(values), idle


def cpu_percent():
    """CPU busy % since the previous sample (a short delta on first call)."""
    global _cpu_previous, _cpu_last_percent
    with _cpu_lock:
        sample = _cpu_sample()
        if sample is None:
            return 0.0
        if _cpu_previous is None:
            # First call: take a brief real delta instead of reporting the
            # since-boot average, which looks stuck at a few percent.
            time.sleep(0.12)
            second = _cpu_sample()
            if second is None:
                return 0.0
            _cpu_previous, sample = sample, second
        total_delta = sample[0] - _cpu_previous[0]
        idle_delta = sample[1] - _cpu_previous[1]
        _cpu_previous = sample
        if total_delta <= 0:
            return _cpu_last_percent
        percent = 100.0 * (1.0 - idle_delta / total_delta)
        _cpu_last_percent = round(min(100.0, max(0.0, percent)), 1)
        return _cpu_last_percent


def _memory():
    total = available = 0
    try:
        with open("/proc/meminfo", "r", encoding="ascii") as fh:
            for line in fh:
                key, _, rest = line.partition(":")
                if key in ("MemTotal", "MemAvailable"):
                    kb = int(rest.split()[0])
                    if key == "MemTotal":
                        total = kb * 1024
                    else:
                        available = kb * 1024
    except (OSError, ValueError, IndexError):
        return 0, 0
    return total, max(0, total - available)


def _uptime_seconds():
    try:
        with open("/proc/uptime", "r", encoding="ascii") as fh:
            return int(float(fh.read().split()[0]))
    except (OSError, ValueError, IndexError):
        return 0


def status_payload():
    mem_total, mem_used = _memory()
    try:
        disk = shutil.disk_usage(DATA_DIR)
        disk_total, disk_used = disk.total, disk.used
    except OSError:
        disk_total = disk_used = 0
    try:
        load1 = round(os.getloadavg()[0], 2)
    except (OSError, AttributeError):
        load1 = 0.0
    return {
        "ok": True,
        "hostname": socket.gethostname(),
        "uptime_s": _uptime_seconds(),
        "cpu_percent": cpu_percent(),
        "mem_total_bytes": mem_total,
        "mem_used_bytes": mem_used,
        "disk_total_bytes": disk_total,
        "disk_used_bytes": disk_used,
        "load1": load1,
        "version": VERSION,
    }


# --------------------------------------------------------------------------
# File store:  data/files/<CODE>  +  data/files/<CODE>.json
# The code is the only thing that ever becomes a path, and it is regex
# validated first, so a filename can never traverse anywhere.
# --------------------------------------------------------------------------

def sanitize_filename(raw):
    name = (raw or "").replace("\\", "/").rsplit("/", 1)[-1]
    name = "".join(ch for ch in name if ord(ch) >= 32 and ord(ch) != 127)
    name = re.sub(r'[<>:"|?*]', "_", name).strip().strip(". ")
    if not name:
        return "file"
    stem, dot, ext = name.rpartition(".")
    if dot and stem and len(name) > 180:
        name = stem[: 180 - len(ext) - 1] + "." + ext
    else:
        name = name[:180]
    if name.split(".")[0].upper() in (
        {"CON", "PRN", "AUX", "NUL"}
        | {f"COM{i}" for i in range(1, 10)}
        | {f"LPT{i}" for i in range(1, 10)}
    ):
        name = "_" + name
    return name or "file"


def _meta_path(code):
    return FILES_DIR / (code + ".json")


def _remove(code):
    for path in (FILES_DIR / code, _meta_path(code)):
        try:
            path.unlink()
        except OSError:
            pass


def _read_meta(code):
    """Meta dict for a live file, else None (expired files are deleted)."""
    try:
        with open(_meta_path(code), "r", encoding="utf-8") as fh:
            meta = json.load(fh)
    except (OSError, ValueError):
        return None
    if not isinstance(meta, dict) or meta.get("code") != code:
        return None
    try:
        meta["name"] = str(meta["name"])
        meta["size"] = int(meta["size"])
        meta["created_unix"] = int(meta.get("created_unix", 0))
        # Internal only: keeps "newest first" right for same-second uploads.
        meta["created_ns"] = int(meta.get("created_ns", meta["created_unix"] * 10**9))
        meta["expires_unix"] = int(meta["expires_unix"])
    except (KeyError, TypeError, ValueError):
        return None
    if meta.get("direction") not in DIRECTIONS:
        meta.pop("direction", None)  # legacy, or hand-edited nonsense: unknown
    if meta["expires_unix"] <= int(time.time()):
        _remove(code)
        return None
    if not (FILES_DIR / code).is_file():
        return None
    return meta


def cleanup_expired(force=False):
    """Cheap sweep, at most once a minute unless forced."""
    global _cleanup_last
    now = time.time()
    with _cleanup_lock:
        if not force and now - _cleanup_last < 60:
            return
        _cleanup_last = now
    try:
        entries = list(FILES_DIR.iterdir())
    except OSError:
        return
    for entry in entries:
        name = entry.name
        if name.endswith(".json") and CODE_RE.match(name[:-5]):
            _read_meta(name[:-5])  # deletes itself if expired
        elif name.startswith(".tmp-"):
            try:  # abandoned upload from a dropped connection / restart
                if now - entry.stat().st_mtime > 3600:
                    entry.unlink()
            except OSError:
                pass


def list_files():
    files = []
    try:
        entries = list(FILES_DIR.iterdir())
    except OSError:
        entries = []
    for entry in entries:
        if entry.name.endswith(".json") and CODE_RE.match(entry.name[:-5]):
            meta = _read_meta(entry.name[:-5])
            if meta:
                files.append(meta)
    files.sort(key=lambda m: m["created_ns"], reverse=True)
    return [
        {
            "code": m["code"],
            "name": m["name"],
            "size": int(m["size"]),
            "expires_unix": int(m["expires_unix"]),
            "direction": m.get("direction"),  # "pc" | "phone" | None (legacy)
        }
        for m in files
    ]


# Delivered receipts: what is left after the receiving client has the
# file safely and deletes it with ?delivered=1. Without them the sender
# could only ever see a file vanish -- indistinguishable from expiry or
# a manual delete -- so "staged, waiting" could never become "delivered".
# Name/size/direction/time only, never the content; 24h, newest first,
# at most 50, 0600 JSON in the data directory so a restart keeps them.
_delivered_lock = threading.Lock()
_delivered = []  # [{"code", "name", "size", "direction", "delivered_unix"}]
# Serialises DELETE so two racing deletes of one code cannot both see the
# file and leave two receipts (the loser gets a plain 404).
_delete_lock = threading.Lock()


def _clean_receipt(raw):
    if not isinstance(raw, dict):
        return None
    code = raw.get("code")
    if not isinstance(code, str) or not CODE_RE.match(code):
        return None
    try:
        return {
            "code": code,
            "name": str(raw["name"]),
            "size": int(raw["size"]),
            "direction": raw.get("direction") if raw.get("direction") in DIRECTIONS else None,
            "delivered_unix": int(raw["delivered_unix"]),
        }
    except (KeyError, TypeError, ValueError):
        return None


def _prune_delivered(receipts):
    cutoff = int(time.time()) - DELIVERED_TTL_SECONDS
    return [r for r in receipts if r["delivered_unix"] > cutoff][:MAX_DELIVERED]


def _save_delivered():
    """Caller holds _delivered_lock. Best-effort: the in-memory receipt
    still answers the sender even if the disk write fails."""
    try:
        _write_private_json(DATA_DIR / "delivered.json", _delivered)
    except OSError:
        pass


def delivered_payload():
    global _delivered
    with _delivered_lock:
        pruned = _prune_delivered(_delivered)
        if pruned != _delivered:
            _delivered = pruned
            _save_delivered()
        return [dict(receipt) for receipt in _delivered]


def record_delivered(meta):
    global _delivered
    receipt = {
        "code": meta["code"],
        "name": meta["name"],
        "size": int(meta["size"]),
        "direction": meta.get("direction"),
        "delivered_unix": int(time.time()),
    }
    with _delivered_lock:
        # Newest first by insertion, not by the second-resolution clock:
        # several files delivered in one second keep their real order.
        _delivered = _prune_delivered(
            [receipt] + [r for r in _delivered if r["code"] != receipt["code"]]
        )
        _save_delivered()
    return receipt


def _new_code():
    for _ in range(100):
        code = "".join(secrets.choice(CODE_ALPHABET) for _ in range(8))
        if not (FILES_DIR / code).exists() and not _meta_path(code).exists():
            return code
    raise RuntimeError("could not allocate a code")


def _download_miss_blocked(ip):
    now = time.time()
    with _miss_lock:
        recent = [t for t in _misses.get(ip, []) if now - t < DOWNLOAD_MISS_WINDOW]
        _misses[ip] = recent
        return len(recent) >= DOWNLOAD_MISS_LIMIT


def _record_download_miss(ip):
    with _miss_lock:
        _misses.setdefault(ip, []).append(time.time())
        if len(_misses) > 4096:  # don't grow without bound
            _misses.clear()


# --------------------------------------------------------------------------
# Clipboard + devices
#
# The clipboard is exactly one item -- the latest -- with a sequence
# number that only moves when the content hash changes. Clients poll
# with ?since=<seq they already have> and usually get "unchanged" back,
# and a client echoing back what it just applied is deduped by hash, so
# two machines cannot bounce the same text between them forever.
# Both stores live in the data directory as 0600 JSON (the clipboard is
# private by nature), written atomically, and survive a restart.
# --------------------------------------------------------------------------

_clipboard_lock = threading.Lock()
_clipboard = None  # {"seq", "text", "origin", "hash", "ts"} or None
_devices_lock = threading.Lock()
_devices = {}  # device name -> {"device", "kind", "last_seen"}


def _write_private_json(path, payload):
    """Atomic write, 0600 from the moment the file exists."""
    tmp = path.with_name(".tmp-%s-%s" % (path.name, secrets.token_hex(6)))
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            json.dump(payload, fh, ensure_ascii=False)
        os.replace(tmp, path)
    except BaseException:
        try:
            tmp.unlink()
        except OSError:
            pass
        raise


def _load_state():
    """Read clipboard/devices/receipts back; anything unreadable is dropped."""
    global _clipboard, _devices, _delivered
    try:
        raw = json.loads((DATA_DIR / "clipboard.json").read_text(encoding="utf-8"))
        _clipboard = {
            "seq": int(raw["seq"]),
            "text": str(raw["text"]),
            "origin": str(raw.get("origin", "")),
            "hash": str(raw.get("hash", "")),
            "ts": float(raw.get("ts", 0)),
        }
        if _clipboard["seq"] < 1:
            _clipboard = None
    except (OSError, ValueError, KeyError, TypeError):
        _clipboard = None
    try:
        raw = json.loads((DATA_DIR / "devices.json").read_text(encoding="utf-8"))
        _devices = {
            str(name): {
                "device": str(name),
                "kind": str(entry.get("kind", "")),
                "last_seen": float(entry.get("last_seen", 0)),
            }
            for name, entry in raw.items()
            if isinstance(entry, dict)
        }
    except (OSError, ValueError, AttributeError, TypeError):
        _devices = {}
    try:
        raw = json.loads((DATA_DIR / "delivered.json").read_text(encoding="utf-8"))
        cleaned = [_clean_receipt(entry) for entry in raw] if isinstance(raw, list) else []
        _delivered = _prune_delivered([r for r in cleaned if r is not None])
    except (OSError, ValueError):
        _delivered = []


def clipboard_get(since):
    """since is an int the client already has, or None for 'just give me it'."""
    with _clipboard_lock:
        current = dict(_clipboard) if _clipboard else None
    if current is None:
        return {"seq": 0, "unchanged": True}
    if since is not None and since >= current["seq"]:
        return {"seq": current["seq"], "unchanged": True}
    return current


def clipboard_put(text, origin, content_hash, ts):
    """Store unless the hash matches the latest. Returns (seq, unchanged)."""
    global _clipboard
    content_hash = content_hash.strip().lower()
    if not content_hash:
        # Web page / iPhone Shortcut: no hash handy, so use the canonical
        # one the desktop client computes too (sha256 of the UTF-8 text).
        content_hash = hashlib.sha256(text.encode("utf-8")).hexdigest()
    with _clipboard_lock:
        if _clipboard and hmac.compare_digest(_clipboard["hash"], content_hash):
            return _clipboard["seq"], True
        seq = (_clipboard["seq"] if _clipboard else 0) + 1
        _clipboard = {
            "seq": seq,
            "text": text,
            "origin": origin,
            "hash": content_hash,
            "ts": ts,
        }
        _write_private_json(DATA_DIR / "clipboard.json", _clipboard)
        return seq, False


def heartbeat(device, kind):
    now = time.time()
    with _devices_lock:
        _devices[device] = {"device": device, "kind": kind, "last_seen": now}
        if len(_devices) > MAX_DEVICES:  # one person, not a fleet
            oldest = sorted(_devices.values(), key=lambda d: d["last_seen"])
            for entry in oldest[: len(_devices) - MAX_DEVICES]:
                _devices.pop(entry["device"], None)
        try:
            _write_private_json(DATA_DIR / "devices.json", _devices)
        except OSError:
            pass  # presence is best-effort; never fail a heartbeat over it
    return now


def devices_payload():
    now = time.time()
    with _devices_lock:
        entries = [dict(entry) for entry in _devices.values()]
    entries.sort(key=lambda d: d["last_seen"], reverse=True)
    return {
        "devices": [
            {
                "device": entry["device"],
                "kind": entry["kind"],
                "last_seen": entry["last_seen"],
                "online": now - entry["last_seen"] < DEVICE_ONLINE_SECONDS,
            }
            for entry in entries
        ],
        "now": now,
    }


# --------------------------------------------------------------------------
# HTTP
# --------------------------------------------------------------------------

class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "MiyaRelay/" + VERSION
    sys_version = ""

    # Quiet: one line per request, no query string, never the token,
    # and status polls (the island asks often) are not logged at all.
    def log_request(self, code="-", size="-"):
        path = urlsplit(getattr(self, "path", "")).path
        # Polls and heartbeats arrive every few seconds; logging them
        # would bury everything else (and the clipboard text is never
        # logged anywhere, on any route).
        if str(code) == "200" and (
            path in ("/api/status", "/api/info", "/api/devices", "/api/heartbeat")
            or (path in ("/api/clipboard", "/api/files") and self.command == "GET")
        ):
            return
        sys.stderr.write(
            "%s %s %s %s\n"
            % (time.strftime("%Y-%m-%d %H:%M:%S"), self.command, path, code)
        )
        sys.stderr.flush()

    def log_error(self, fmt, *args):
        sys.stderr.write("error: %s\n" % (fmt % args))
        sys.stderr.flush()

    # -- plumbing ----------------------------------------------------------

    def _send(self, status, body, content_type, extra=()):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        for key, value in extra:
            self.send_header(key, value)
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)
        self.close_connection = True

    def _json(self, status, payload):
        self._send(
            status,
            json.dumps(payload, ensure_ascii=False).encode("utf-8"),
            "application/json; charset=utf-8",
        )

    def _error(self, status, message):
        self._json(status, {"error": message})

    def _authorized(self):
        header = self.headers.get("Authorization", "")
        scheme, _, presented = header.partition(" ")
        if scheme.lower() != "bearer" or not presented.strip():
            return False
        return hmac.compare_digest(presented.strip(), TOKEN)

    def _require_auth(self):
        if self._authorized():
            return True
        self._error(401, "令牌不对，或者还没填令牌")
        return False

    # -- routes ------------------------------------------------------------

    def do_GET(self):
        self._dispatch()

    def do_POST(self):
        self._dispatch()

    def do_DELETE(self):
        self._dispatch()

    def do_HEAD(self):
        self._dispatch()

    def do_PUT(self):
        self._dispatch()

    def do_PATCH(self):
        self._dispatch()

    def do_OPTIONS(self):
        self._dispatch()

    def _dispatch(self):
        if not _request_slots.acquire(blocking=False):
            self._error(503, "服务器正忙，等一下再试")
            return
        try:
            self.connection.settimeout(120)
            cleanup_expired()
            parsed = urlsplit(self.path)
            path = parsed.path
            method = "GET" if self.command == "HEAD" else self.command

            if path == "/" and method == "GET":
                self._send(
                    200,
                    PAGE_HTML.encode("utf-8"),
                    "text/html; charset=utf-8",
                    extra=(
                        (
                            "Content-Security-Policy",
                            "default-src 'self'; script-src 'unsafe-inline'; "
                            "style-src 'unsafe-inline'; img-src data:; "
                            "connect-src 'self'; base-uri 'none'; form-action 'self'",
                        ),
                    ),
                )
            elif path == "/api/info" and method == "GET":
                # Deliberately unauthenticated and content-free: this is
                # how the client learns where HTTPS lives and which
                # certificate to pin before it sends the token anywhere.
                self._json(
                    200,
                    {
                        "version": int(VERSION),
                        "tls_port": TLS_PORT,
                        "tls_fingerprint": TLS_FINGERPRINT,
                    },
                )
            elif path == "/api/status" and method == "GET":
                if self._require_auth():
                    self._json(200, status_payload())
            elif path == "/api/clipboard" and method == "GET":
                if self._require_auth():
                    raw = parse_qs(parsed.query).get("since", [None])[0]
                    try:
                        since = int(raw) if raw is not None else None
                    except ValueError:
                        self._error(400, "since 应该是个整数")
                        return
                    self._json(200, clipboard_get(since))
            elif path == "/api/clipboard" and method == "POST":
                if self._require_auth():
                    self._clipboard_post()
            elif path == "/api/heartbeat" and method == "POST":
                if self._require_auth():
                    self._heartbeat_post()
            elif path == "/api/devices" and method == "GET":
                if self._require_auth():
                    self._json(200, devices_payload())
            elif path == "/api/upload" and method == "POST":
                if self._require_auth():
                    self._upload(parsed.query)
            elif path == "/api/files" and method == "GET":
                if self._require_auth():
                    self._json(
                        200, {"files": list_files(), "delivered": delivered_payload()}
                    )
            elif path.startswith("/api/files/") and method == "DELETE":
                if self._require_auth():
                    self._delete(path[len("/api/files/"):], parsed.query)
            elif path.startswith("/d/") and method == "GET":
                self._download(path[len("/d/"):])
            elif path in (
                "/",
                "/api/info",
                "/api/status",
                "/api/upload",
                "/api/files",
                "/api/clipboard",
                "/api/heartbeat",
                "/api/devices",
            ) or path.startswith(("/api/files/", "/d/")):
                self._error(405, "这个地址不支持这种请求")
            else:
                self._error(404, "没有这个地址")
        except (BrokenPipeError, ConnectionResetError, TimeoutError):
            self.close_connection = True
        except Exception as exc:  # keep the relay up; never echo internals
            sys.stderr.write("unhandled: %r\n" % (exc,))
            sys.stderr.flush()
            try:
                self._error(500, "服务器出了点问题")
            except Exception:
                self.close_connection = True
        finally:
            _request_slots.release()

    def _read_json(self):
        """Parsed JSON object body, or None after answering with an error."""
        raw_length = self.headers.get("Content-Length")
        if raw_length is None:
            self._error(411, "需要 Content-Length")
            return None
        try:
            length = int(raw_length)
        except ValueError:
            self._error(400, "Content-Length 不对")
            return None
        if length < 0:
            self._error(400, "Content-Length 不对")
            return None
        if length > MAX_JSON_BYTES:
            self._error(413, "内容太大了")
            return None
        try:
            payload = json.loads(self.rfile.read(length).decode("utf-8"))
        except (UnicodeDecodeError, ValueError):
            self._error(400, "不是有效的 JSON")
            return None
        if not isinstance(payload, dict):
            self._error(400, "JSON 应该是一个对象")
            return None
        return payload

    def _clipboard_post(self):
        payload = self._read_json()
        if payload is None:
            return
        text = payload.get("text")
        if not isinstance(text, str):
            self._error(400, "text 应该是字符串")
            return
        if len(text.encode("utf-8")) > MAX_CLIPBOARD_BYTES:
            self._error(413, "剪贴板内容太长了，上限 256 KB")
            return
        origin = payload.get("origin", "")
        content_hash = payload.get("hash", "")
        ts = payload.get("ts")
        seq, unchanged = clipboard_put(
            text,
            str(origin)[:128] if isinstance(origin, (str, int, float)) else "",
            content_hash[:128] if isinstance(content_hash, str) else "",
            float(ts) if isinstance(ts, (int, float)) and not isinstance(ts, bool)
            else time.time(),
        )
        self._json(200, {"ok": True, "seq": seq, "unchanged": unchanged})

    def _heartbeat_post(self):
        payload = self._read_json()
        if payload is None:
            return
        device = payload.get("device")
        if not isinstance(device, str) or not device.strip():
            self._error(400, "device 应该是个非空字符串")
            return
        kind = payload.get("kind", "")
        last_seen = heartbeat(
            device.strip()[:128], kind[:64] if isinstance(kind, str) else ""
        )
        self._json(200, {"ok": True, "last_seen": last_seen})

    def _upload(self, query):
        raw_length = self.headers.get("Content-Length")
        if raw_length is None:
            self._error(411, "上传需要 Content-Length")
            return
        try:
            length = int(raw_length)
        except ValueError:
            self._error(400, "Content-Length 不对")
            return
        if length < 0:
            self._error(400, "Content-Length 不对")
            return
        if length > MAX_UPLOAD_BYTES:
            self._error(413, "文件太大了，上限是 200 MB")
            return

        params = parse_qs(query)
        name = sanitize_filename(params.get("name", [""])[0])
        # Exact "pc"/"phone" only. Missing or anything else is legacy/
        # unknown -- never guess a direction, because a guessed "pc" is
        # what would make the PC auto-pull (and delete) its own outgoing
        # file, and a guessed "phone" would strand a phone upload.
        to = params.get("to", [None])[0]
        direction = to if to in DIRECTIONS else None
        code = _new_code()
        tmp = FILES_DIR / (".tmp-%s-%s" % (code, secrets.token_hex(6)))
        remaining = length
        try:
            with open(tmp, "wb") as out:
                while remaining > 0:
                    chunk = self.rfile.read(min(CHUNK, remaining))
                    if not chunk:
                        raise ConnectionResetError("upload ended early")
                    out.write(chunk)
                    remaining -= len(chunk)
            os.replace(tmp, FILES_DIR / code)
        except OSError as exc:
            try:
                tmp.unlink()
            except OSError:
                pass
            if isinstance(exc, (ConnectionResetError, BrokenPipeError, TimeoutError)):
                raise
            self._error(507, "服务器存不下这个文件（硬盘可能满了）")
            return

        now = int(time.time())
        meta = {
            "code": code,
            "name": name,
            "size": length,
            "created_unix": now,
            "created_ns": time.time_ns(),
            "expires_unix": now + TTL_SECONDS,
        }
        if direction is not None:
            meta["direction"] = direction  # absent entirely for legacy
        meta_tmp = FILES_DIR / (".tmp-meta-%s" % secrets.token_hex(6))
        with open(meta_tmp, "w", encoding="utf-8") as fh:
            json.dump(meta, fh, ensure_ascii=False)
        os.replace(meta_tmp, _meta_path(code))
        self._json(
            200,
            {
                "code": code,
                "name": name,
                "size": length,
                "expires_unix": meta["expires_unix"],
                "direction": direction,
            },
        )

    def _delete(self, raw_code, query=""):
        code = raw_code.upper()
        # Only the exact delivered=1 the receiving client sends after a
        # verified save leaves a receipt. A plain DELETE is someone
        # tidying up by hand, and must not claim the file arrived.
        delivered = parse_qs(query).get("delivered", [None])[0] == "1"
        with _delete_lock:
            meta = _read_meta(code) if CODE_RE.match(code) else None
            if meta is None:
                self._error(404, "没有这个文件（可能已经过期）")
                return
            _remove(code)
            if delivered:
                record_delivered(meta)
        self._json(200, {"ok": True})

    def _download(self, raw_code):
        ip = self.client_address[0]
        if _download_miss_blocked(ip):
            self._error(429, "试错太多次了，等一会儿再来")
            return
        code = raw_code.upper()
        meta = _read_meta(code) if CODE_RE.match(code) else None
        if meta is None:
            _record_download_miss(ip)
            self._error(404, "取件码不对，或者文件已经过期")
            return

        name = meta["name"]
        ascii_name = name.encode("ascii", "ignore").decode("ascii").strip()
        ascii_name = re.sub(r'["\\]', "_", ascii_name)
        if not re.search(r"[A-Za-z0-9]", ascii_name.rsplit(".", 1)[0]):
            # e.g. a purely Chinese name: keep the extension, drop the rest.
            suffix = ascii_name.rsplit(".", 1)[1] if "." in ascii_name else ""
            ascii_name = "file" + ("." + suffix if re.fullmatch(r"[A-Za-z0-9]{1,12}", suffix) else "")
        path = FILES_DIR / code
        size = path.stat().st_size
        self.send_response(200)
        self.send_header("Content-Type", "application/octet-stream")
        self.send_header("Content-Length", str(size))
        self.send_header(
            "Content-Disposition",
            "attachment; filename=\"%s\"; filename*=UTF-8''%s"
            % (ascii_name, quote(name, safe="")),
        )
        self.send_header("Connection", "close")
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        self.end_headers()
        self.close_connection = True
        if self.command == "HEAD":
            return
        with open(path, "rb") as fh:
            shutil.copyfileobj(fh, self.wfile, CHUNK)


# --------------------------------------------------------------------------
# Web page: one file, no external resources, made for a phone first.
# The token lives in localStorage on that device and is only ever sent
# as an Authorization header, never in a URL.
# --------------------------------------------------------------------------

PAGE_HTML = r"""<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="color-scheme" content="dark">
<title>Miya 小岛 · VPS</title>
<style>
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  :root {
    --text: #f2eefc; --muted: #a79fc4; --line: rgba(255,255,255,.13);
    --card: rgba(255,255,255,.07); --accent: #a78bfa; --accent2: #7dd3fc;
    --danger: #fda4af; --radius: 20px;
  }
  body {
    margin: 0; min-height: 100vh; color: var(--text);
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang SC",
      "Microsoft YaHei", sans-serif;
    background:
      radial-gradient(560px 380px at 12% -6%, rgba(124,58,237,.50), transparent 65%),
      radial-gradient(520px 360px at 105% 12%, rgba(14,116,233,.34), transparent 65%),
      radial-gradient(640px 460px at 50% 115%, rgba(190,24,120,.22), transparent 65%),
      #100c1e;
    background-attachment: fixed;
    padding: max(20px, env(safe-area-inset-top)) 16px calc(36px + env(safe-area-inset-bottom));
  }
  main { max-width: 560px; margin: 0 auto; display: grid; gap: 14px; }
  header { text-align: center; padding: 10px 0 4px; }
  .island {
    width: 118px; height: 34px; margin: 0 auto 14px; border-radius: 999px;
    background: linear-gradient(180deg, rgba(255,255,255,.16), rgba(255,255,255,.05));
    border: 1px solid var(--line); backdrop-filter: blur(14px);
    -webkit-backdrop-filter: blur(14px);
    display: flex; align-items: center; justify-content: center; gap: 7px;
    box-shadow: 0 10px 30px rgba(0,0,0,.35), inset 0 1px 0 rgba(255,255,255,.25);
  }
  .island i { width: 8px; height: 8px; border-radius: 50%; background: var(--accent); }
  .island i:nth-child(2) { background: var(--accent2); }
  .island i:nth-child(3) { background: #f9a8d4; }
  h1 { font-size: 24px; margin: 0; letter-spacing: .04em; font-weight: 650; }
  header p { color: var(--muted); font-size: 13px; margin: 6px 0 0; }
  section {
    background: var(--card); border: 1px solid var(--line); border-radius: var(--radius);
    padding: 18px; backdrop-filter: blur(18px) saturate(1.3);
    -webkit-backdrop-filter: blur(18px) saturate(1.3);
    box-shadow: 0 14px 36px rgba(0,0,0,.30), inset 0 1px 0 rgba(255,255,255,.14);
  }
  h2 { font-size: 15px; margin: 0 0 12px; font-weight: 650; display: flex;
       align-items: center; justify-content: space-between; }
  h2 .sub { color: var(--muted); font-size: 12px; font-weight: 400; }
  .hidden { display: none !important; }
  .muted { color: var(--muted); font-size: 13px; line-height: 1.6; }
  input[type=text], input[type=password] {
    width: 100%; padding: 13px 14px; border-radius: 14px; font-size: 16px;
    color: var(--text); background: rgba(0,0,0,.28); border: 1px solid var(--line);
    outline: none;
  }
  textarea {
    width: 100%; min-height: 84px; resize: vertical; padding: 13px 14px;
    border-radius: 14px; font-size: 16px; line-height: 1.55; font-family: inherit;
    color: var(--text); background: rgba(0,0,0,.28); border: 1px solid var(--line);
    outline: none;
  }
  .clip-text {
    background: rgba(0,0,0,.25); border: 1px solid rgba(255,255,255,.08);
    border-radius: 16px; padding: 14px; font-size: 15px; line-height: 1.65;
    white-space: pre-wrap; word-break: break-word; max-height: 220px; overflow: auto;
  }
  .device { display: flex; align-items: center; gap: 10px; padding: 7px 0; font-size: 14px; }
  .device .dot { width: 9px; height: 9px; border-radius: 50%; background: #5b5470; flex: none; }
  .device.on .dot { background: #34d399; box-shadow: 0 0 8px rgba(52,211,153,.8); }
  .device .when { color: var(--muted); font-size: 12px; margin-left: auto; text-align: right; }
  .actions { display: flex; gap: 8px; flex-wrap: wrap; margin-top: 12px; }
  input:focus, textarea:focus { border-color: var(--accent); }
  input::placeholder { color: #7d759c; }
  .row { display: flex; gap: 10px; }
  .row input { flex: 1; min-width: 0; }
  button, .btn {
    appearance: none; border: 1px solid var(--line); cursor: pointer;
    color: var(--text); background: rgba(255,255,255,.10); border-radius: 14px;
    padding: 12px 18px; font-size: 15px; font-family: inherit; white-space: nowrap;
    display: inline-flex; align-items: center; justify-content: center; gap: 6px;
  }
  button:active, .btn:active { transform: scale(.98); }
  button:disabled { opacity: .5; }
  .primary {
    background: linear-gradient(135deg, #8b5cf6, #6366f1 55%, #0ea5e9);
    border-color: rgba(255,255,255,.25); font-weight: 600;
    box-shadow: 0 8px 22px rgba(124,58,237,.40);
  }
  .small { padding: 8px 12px; font-size: 13px; border-radius: 11px; }
  .ghost { background: transparent; color: var(--muted); border-color: transparent; }
  .danger { color: var(--danger); }
  .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; }
  .metric { background: rgba(0,0,0,.22); border: 1px solid rgba(255,255,255,.08);
            border-radius: 16px; padding: 12px; min-width: 0; }
  .metric .label { color: var(--muted); font-size: 12px; }
  .metric .value { font-size: 20px; font-weight: 650; margin: 3px 0 8px;
                   font-variant-numeric: tabular-nums; }
  .metric .detail { color: var(--muted); font-size: 11px; margin-top: 7px;
                    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .bar { height: 6px; border-radius: 999px; background: rgba(255,255,255,.12); overflow: hidden; }
  .bar i { display: block; height: 100%; width: 0; border-radius: 999px;
           background: linear-gradient(90deg, var(--accent), var(--accent2));
           transition: width .6s ease; }
  .meta { color: var(--muted); font-size: 12px; margin-top: 12px; line-height: 1.7;
          word-break: break-all; }
  .drop {
    border: 1.5px dashed rgba(167,139,250,.55); border-radius: 16px;
    padding: 22px 16px; text-align: center; background: rgba(124,58,237,.08);
  }
  .drop.over { background: rgba(124,58,237,.22); border-color: var(--accent); }
  .drop p { margin: 0 0 12px; color: var(--muted); font-size: 13px; line-height: 1.6; }
  .progress { margin-top: 14px; }
  .progress .bar { height: 8px; }
  .code-card { margin-top: 14px; background: rgba(0,0,0,.25);
               border: 1px solid rgba(167,139,250,.4); border-radius: 16px; padding: 16px; }
  .code-card .name { color: var(--muted); font-size: 13px; word-break: break-all; }
  /* Where a file actually is, in words: staged is not delivered. */
  .state { font-size: 14px; font-weight: 600; line-height: 1.55; }
  .state.waiting { color: #fcd34d; }
  .state.done { color: #6ee7b7; }
  .state.from-pc { color: var(--accent2); }
  /* The extraction code is only for handing a file to somebody else,
     so it sits down here in small type, not as the headline. */
  .share { color: #7d759c; font-size: 12px; line-height: 1.7; margin-top: 10px;
           display: flex; align-items: center; gap: 4px; flex-wrap: wrap; }
  .share b { letter-spacing: .12em; font-weight: 600;
             font-family: ui-monospace, Menlo, Consolas, monospace; }
  .share button { padding: 4px 8px; font-size: 12px; border-radius: 9px; }
  li.receipt { opacity: .78; }
  ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 10px; }
  li { background: rgba(0,0,0,.22); border: 1px solid rgba(255,255,255,.08);
       border-radius: 16px; padding: 13px 14px; }
  li .name { font-size: 14px; font-weight: 600; word-break: break-all; line-height: 1.45; }
  li .info { color: var(--muted); font-size: 12px; margin: 4px 0 10px; line-height: 1.6; }
  li .info b { color: var(--accent); letter-spacing: .12em;
               font-family: ui-monospace, Menlo, Consolas, monospace; }
  li .actions { display: flex; gap: 8px; flex-wrap: wrap; }
  #codeInput { text-transform: uppercase; letter-spacing: .22em; text-align: center;
               font-family: ui-monospace, Menlo, Consolas, monospace; font-weight: 650; }
  #toast {
    position: fixed; left: 50%; bottom: calc(24px + env(safe-area-inset-bottom));
    transform: translate(-50%, 16px); opacity: 0; pointer-events: none;
    background: rgba(28,22,48,.92); border: 1px solid var(--line); color: var(--text);
    padding: 11px 18px; border-radius: 999px; font-size: 14px; max-width: 88vw;
    text-align: center; transition: .25s ease; z-index: 9;
    box-shadow: 0 12px 32px rgba(0,0,0,.45);
  }
  #toast.show { opacity: 1; transform: translate(-50%, 0); }
  footer { text-align: center; color: #7d759c; font-size: 12px; line-height: 1.7; padding: 4px 8px; }
  @media (max-width: 380px) { .metric .value { font-size: 17px; } section { padding: 15px; } }
</style>
</head>
<body>
<main>
  <header>
    <div class="island"><i></i><i></i><i></i></div>
    <h1>Miya 小岛 · VPS</h1>
    <p>看看小服务器，或者传个文件</p>
  </header>

  <section id="tokenCard">
    <h2>先认个门</h2>
    <p class="muted" style="margin-top:0">把安装时打印出来的令牌粘进来，只存在这台设备上，下次不用再填。</p>
    <div class="row">
      <input id="tokenInput" type="password" placeholder="令牌" autocomplete="off"
             autocapitalize="off" spellcheck="false">
      <button class="primary" id="tokenSave">保存</button>
    </div>
  </section>

  <section id="statusCard" class="hidden">
    <h2>服务器状态 <button class="small ghost" id="refresh">刷新</button></h2>
    <div class="grid">
      <div class="metric"><div class="label">CPU</div><div class="value" id="cpuValue">–</div>
        <div class="bar"><i id="cpuBar"></i></div><div class="detail" id="cpuDetail"></div></div>
      <div class="metric"><div class="label">内存</div><div class="value" id="memValue">–</div>
        <div class="bar"><i id="memBar"></i></div><div class="detail" id="memDetail"></div></div>
      <div class="metric"><div class="label">硬盘</div><div class="value" id="diskValue">–</div>
        <div class="bar"><i id="diskBar"></i></div><div class="detail" id="diskDetail"></div></div>
    </div>
    <div class="meta" id="statusMeta"></div>
  </section>

  <section id="clipCard" class="hidden">
    <h2>剪贴板 <button class="small ghost" id="clipRefresh">刷新</button></h2>
    <div class="clip-text" id="clipText">还没有内容。</div>
    <div class="meta" id="clipMeta"></div>
    <div class="actions">
      <button class="small primary" id="clipCopy">复制到手机</button>
    </div>
    <p class="muted">想发给电脑：把文字粘到下面，点发送，电脑那边会自动收到。</p>
    <textarea id="clipInput" placeholder="长按这里粘贴，或者直接打字…"></textarea>
    <div class="actions">
      <button class="small" id="clipPaste">粘贴手机剪贴板</button>
      <button class="small primary" id="clipSend">发送到电脑</button>
    </div>
    <p class="muted" style="margin-bottom:0">iOS 不让网页在后台偷偷读写剪贴板，所以手机这边要你点一下才行；
    电脑之间是全自动的。想少点几下，可以看文档里的快捷指令做法。</p>
  </section>

  <section id="devicesCard" class="hidden">
    <h2>设备</h2>
    <div id="devices"></div>
    <p class="muted hidden" id="devicesEmpty" style="margin:0">还没有设备报到过。</p>
  </section>

  <section id="uploadCard" class="hidden">
    <h2>发给电脑 <span class="sub">最大 200 MB · 24 小时后自动删</span></h2>
    <div class="drop" id="drop">
      <p>选文件，或者把文件拖到这里<br>电脑开着会自动接收；没开就先暂存，电脑上线后自动接收</p>
      <label class="btn primary" for="fileInput">选择文件</label>
      <input id="fileInput" type="file" multiple class="hidden">
    </div>
    <div class="progress hidden" id="progress">
      <div class="bar"><i id="progressBar"></i></div>
      <div class="meta" id="progressText"></div>
    </div>
    <div id="uploadResults"></div>
  </section>

  <section id="filesCard" class="hidden">
    <h2>文件 <span class="sub" id="filesCount"></span></h2>
    <ul id="files"></ul>
    <p class="muted hidden" id="filesEmpty" style="margin:0">空空的，还没有传过文件。</p>
  </section>

  <section>
    <h2>凭取件码下载 <span class="sub">别人分享给你的，或者你分享出去的</span></h2>
    <div class="row">
      <input id="codeInput" type="text" placeholder="8 位取件码" maxlength="8"
             autocomplete="off" autocapitalize="characters" spellcheck="false">
      <button class="primary" id="codeGo">下载</button>
    </div>
    <p class="muted" style="margin-bottom:0">有码就能下，不用令牌——所以取件码别随便发给别人。</p>
  </section>

  <footer>
    电脑小岛会自己走 HTTPS。这个网页如果是 http:// 打开的，令牌、文件和剪贴板在路上没有加密，只适合自己用。<br>
    <button class="small ghost hidden" id="forget">忘掉这台设备上的令牌</button>
  </footer>
</main>
<div id="toast"></div>

<script>
"use strict";
const $ = id => document.getElementById(id);
const TOKEN_KEY = "miyaRelayToken";
const MAX_BYTES = 200 * 1024 * 1024;
let token = localStorage.getItem(TOKEN_KEY) || "";
let toastTimer = null;
let pcOnline = null;  // null until /api/devices has answered once
let lastFilesSignature = "";

function toast(text) {
  const el = $("toast");
  el.textContent = text;
  el.classList.add("show");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.remove("show"), 2600);
}
function fmtBytes(n) {
  if (!n) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"];
  let i = 0;
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
  return (i === 0 ? n : n.toFixed(n >= 100 ? 0 : 1)) + " " + units[i];
}
function fmtUptime(s) {
  const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60);
  return (d ? d + " 天 " : "") + (h ? h + " 小时 " : "") + m + " 分钟";
}
function fmtLeft(expires) {
  const s = expires - Math.floor(Date.now() / 1000);
  if (s <= 0) return "马上过期";
  if (s < 3600) return Math.max(1, Math.round(s / 60)) + " 分钟后过期";
  return (s / 3600).toFixed(s < 36000 ? 1 : 0) + " 小时后过期";
}
function fmtClock(unix) {
  const d = new Date(unix * 1000), pad = n => String(n).padStart(2, "0");
  return (d.getMonth() + 1) + "月" + d.getDate() + "日 " +
         pad(d.getHours()) + ":" + pad(d.getMinutes());
}
function waitingText() {
  // Uploaded is not delivered. Say which one it is, and if the computer
  // is away, say nobody has to do anything when it comes back.
  if (pcOnline === false) return "已暂存 · 电脑上线后自动接收";
  if (pcOnline === true) return "已暂存 · 等电脑接收（电脑在线）";
  return "已暂存 · 等电脑接收";
}
function shareLine(code) {
  // Secondary on purpose: your own devices find each other without a
  // code. This is only for handing the file to somebody else.
  const box = document.createElement("div");
  box.className = "share";
  const b = document.createElement("b"); b.textContent = code;
  box.append(document.createTextNode("分享给别人：取件码 "), b);
  [["复制取件码", () => copyText(code, "取件码复制好了")],
   ["复制链接", () => copyText(downloadUrl(code), "链接复制好了")]
  ].forEach(([label, fn]) => {
    const btn = document.createElement("button");
    btn.className = "ghost"; btn.textContent = label; btn.onclick = fn;
    box.appendChild(btn);
  });
  return box;
}
async function copyText(text, done) {
  // navigator.clipboard needs HTTPS; this page is plain HTTP, so keep a fallback.
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
      toast(done); return;
    }
    throw new Error("insecure");
  } catch (e) {
    const ta = document.createElement("textarea");
    ta.value = text;
    ta.style.position = "fixed"; ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.focus(); ta.select();
    let ok = false;
    try { ok = document.execCommand("copy"); } catch (err) {}
    ta.remove();
    toast(ok ? done : "复制不了，长按手动复制吧：" + text);
  }
}
function downloadUrl(code) { return location.origin + "/d/" + code; }

async function api(path, options) {
  const opts = options || {};
  opts.headers = Object.assign({}, opts.headers, { "Authorization": "Bearer " + token });
  const res = await fetch(path, opts);
  let data = null;
  try { data = await res.json(); } catch (e) {}
  if (!res.ok) {
    const err = new Error((data && data.error) || ("出错了（" + res.status + "）"));
    err.status = res.status;
    throw err;
  }
  return data;
}
function showSignedIn(on) {
  $("tokenCard").classList.toggle("hidden", on);
  ["statusCard", "clipCard", "devicesCard", "uploadCard", "filesCard", "forget"].forEach(
    id => $(id).classList.toggle("hidden", !on));
}
function setMetric(prefix, percent, detail) {
  $(prefix + "Value").textContent = Math.round(percent) + "%";
  $(prefix + "Bar").style.width = Math.min(100, Math.max(0, percent)) + "%";
  $(prefix + "Detail").textContent = detail;
}
async function loadStatus() {
  const s = await api("/api/status");
  setMetric("cpu", s.cpu_percent, "负载 " + s.load1);
  setMetric("mem", s.mem_total_bytes ? 100 * s.mem_used_bytes / s.mem_total_bytes : 0,
            fmtBytes(s.mem_used_bytes) + " / " + fmtBytes(s.mem_total_bytes));
  setMetric("disk", s.disk_total_bytes ? 100 * s.disk_used_bytes / s.disk_total_bytes : 0,
            fmtBytes(s.disk_used_bytes) + " / " + fmtBytes(s.disk_total_bytes));
  $("statusMeta").textContent =
    s.hostname + " · 已开机 " + fmtUptime(s.uptime_s) + " · 中转站 v" + s.version;
  return s;
}
async function loadFiles() {
  const data = await api("/api/files");
  // Polled every few seconds: leave the DOM (and a finger on its way
  // to a button) alone unless a file, a receipt or presence changed.
  const signature = JSON.stringify(data) + "|" + pcOnline;
  if (signature === lastFilesSignature) return;
  lastFilesSignature = signature;
  const delivered = data.delivered || [];
  const list = $("files");
  list.textContent = "";
  $("filesEmpty").classList.toggle("hidden", data.files.length + delivered.length > 0);
  $("filesCount").textContent =
    data.files.length ? data.files.length + " 个在服务器上" : "";
  data.files.forEach(f => {
    const li = document.createElement("li");
    const name = document.createElement("div");
    name.className = "name"; name.textContent = f.name;
    const state = document.createElement("div");
    if (f.direction === "pc") {
      state.className = "state waiting";
      state.textContent = "已暂存，等待电脑接收" +
        (pcOnline === false ? "（电脑上线后自动接收）" : "");
    } else if (f.direction === "phone") {
      state.className = "state from-pc";
      state.textContent = "电脑发来的";
    } else {
      // No direction (uploaded before directions existed): nobody will
      // auto-receive it, so just offer it plainly.
      state.className = "state";
      state.textContent = "在服务器上 · 不会自动接收";
    }
    const info = document.createElement("div");
    info.className = "info";
    info.textContent = fmtBytes(f.size) + " · " + fmtLeft(f.expires_unix);
    const actions = document.createElement("div");
    actions.className = "actions";
    const mk = (label, cls, fn) => {
      const b = document.createElement("button");
      b.className = "small " + cls; b.textContent = label; b.onclick = fn;
      actions.appendChild(b);
    };
    if (f.direction === "pc") {
      mk("下载一份", "", () => { location.href = downloadUrl(f.code); });
    } else {
      mk("下载", "primary", () => { location.href = downloadUrl(f.code); });
    }
    mk("删除", "danger", async () => {
      if (!confirm("删掉「" + f.name + "」？删了就下不回来了。")) return;
      try {
        // Plain DELETE, no ?delivered=1: tidying up by hand must not
        // leave a receipt claiming the other device got it.
        await api("/api/files/" + f.code, { method: "DELETE" });
        toast("删掉啦"); loadFiles();
      } catch (e) { toast(e.message); }
    });
    li.append(name, state, info, actions, shareLine(f.code));
    list.appendChild(li);
  });
  delivered.forEach(r => {
    const li = document.createElement("li");
    li.className = "receipt";
    const name = document.createElement("div");
    name.className = "name"; name.textContent = r.name;
    const state = document.createElement("div");
    state.className = "state done";
    state.textContent =
      (r.direction === "phone" ? "✓ 已送达手机"
        : r.direction === "pc" ? "✓ 已送达电脑" : "✓ 已送达") +
      " · " + fmtClock(r.delivered_unix);
    const info = document.createElement("div");
    info.className = "info";
    info.textContent = fmtBytes(r.size) + " · 服务器上的那份已经删掉了";
    li.append(name, state, info);
    list.appendChild(li);
  });
  // Keep the card shown right after an upload honest too: it starts as
  // "staged" and must turn into "delivered" (with its now-dead code
  // removed) once the computer has actually taken the file.
  document.querySelectorAll("#uploadResults [data-code]").forEach(card => {
    const state = card.querySelector(".state");
    if (!state) return;
    const receipt = delivered.find(r => r.code === card.dataset.code);
    if (receipt) {
      state.className = "state done";
      state.textContent = "✓ 已送达电脑 · " + fmtClock(receipt.delivered_unix);
      const share = card.querySelector(".share");
      if (share) share.remove();
    } else if (data.files.some(f => f.code === card.dataset.code)) {
      state.className = "state waiting";
      state.textContent = waitingText();
    } else {
      state.className = "state";
      state.textContent = "已不在服务器上（可能过期，或者被删掉了）";
      const share = card.querySelector(".share");
      if (share) share.remove();
    }
  });
}
let clipLatest = null;
function fmtAgo(ts) {
  if (!ts) return "";
  const s = Math.max(0, Math.floor(Date.now() / 1000 - ts));
  if (s < 60) return "刚刚";
  if (s < 3600) return Math.floor(s / 60) + " 分钟前";
  if (s < 86400) return Math.floor(s / 3600) + " 小时前";
  return Math.floor(s / 86400) + " 天前";
}
async function loadClipboard() {
  const data = await api("/api/clipboard");
  clipLatest = data.unchanged ? null : data;
  $("clipText").textContent = clipLatest ? clipLatest.text : "还没有内容。";
  $("clipMeta").textContent = clipLatest
    ? "来自 " + (clipLatest.origin || "未知设备") + " · " + fmtAgo(clipLatest.ts)
    : "";
  $("clipCopy").disabled = !clipLatest;
}
async function loadDevices() {
  const data = await api("/api/devices");
  // Anything online that is not this web page is the computer (the
  // island). No such device -- or none ever seen -- means a file sent
  // now waits until the computer comes back, and the page says so.
  pcOnline = data.devices.some(
    d => d.online && d.kind !== "web" && d.device !== "phone-web");
  const box = $("devices");
  box.textContent = "";
  $("devicesEmpty").classList.toggle("hidden", data.devices.length > 0);
  data.devices.forEach(d => {
    const row = document.createElement("div");
    row.className = "device" + (d.online ? " on" : "");
    const dot = document.createElement("i"); dot.className = "dot";
    const name = document.createElement("span");
    name.textContent = d.device + (d.kind ? "（" + d.kind + "）" : "");
    const when = document.createElement("span");
    when.className = "when";
    when.textContent = d.online ? "在线" : fmtAgo(d.last_seen) + "见过";
    row.append(dot, name, when);
    box.appendChild(row);
  });
}
function heartbeat() {
  // Only while this page is open -- iOS gives a web page no background life.
  api("/api/heartbeat", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ device: "phone-web", kind: "web" })
  }).catch(() => {});
}
async function refreshAll() {
  try {
    await loadStatus();
    showSignedIn(true);
    heartbeat();
    // Devices first: the file list's wording depends on whether the
    // computer is actually there to receive anything.
    await loadDevices();
    await Promise.all([loadFiles(), loadClipboard()]);
    return true;
  } catch (e) {
    if (e.status === 401) {
      token = ""; localStorage.removeItem(TOKEN_KEY); showSignedIn(false);
    }
    toast(e.message || "连不上服务器");
    return false;
  }
}

function uploadOne(file, index, total) {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    // This page is the phone, so everything it sends is for the PC.
    // to=pc is what lets the island auto-receive it -- and, just as
    // important, never mistake its own outgoing files for these.
    xhr.open("POST", "/api/upload?to=pc&name=" + encodeURIComponent(file.name));
    xhr.setRequestHeader("Authorization", "Bearer " + token);
    xhr.setRequestHeader("Content-Type", "application/octet-stream");
    xhr.upload.onprogress = e => {
      if (e.lengthComputable) {
        const pct = Math.round(100 * e.loaded / e.total);
        $("progressBar").style.width = pct + "%";
        $("progressText").textContent =
          (total > 1 ? "(" + (index + 1) + "/" + total + ") " : "") +
          file.name + " · " + pct + "%";
      }
    };
    xhr.onload = () => {
      let data = null;
      try { data = JSON.parse(xhr.responseText); } catch (e) {}
      if (xhr.status >= 200 && xhr.status < 300 && data) resolve(data);
      else reject(new Error((data && data.error) || ("上传失败（" + xhr.status + "）")));
    };
    xhr.onerror = () => reject(new Error("上传时断线了"));
    xhr.send(file);
  });
}
async function uploadFiles(files) {
  const chosen = Array.from(files || []);
  if (!chosen.length) return;
  $("progress").classList.remove("hidden");
  for (let i = 0; i < chosen.length; i++) {
    const file = chosen[i];
    if (file.size > MAX_BYTES) {
      toast("「" + file.name + "」太大了，上限 200 MB");
      continue;
    }
    $("progressBar").style.width = "0%";
    $("progressText").textContent = "正在传 " + file.name + "…";
    try {
      const r = await uploadOne(file, i, chosen.length);
      const card = document.createElement("div");
      card.className = "code-card";
      card.dataset.code = r.code;  // loadFiles() keeps this card honest
      // Not "sent!": the file is on the server, the computer may not
      // have it yet. It only becomes 已送达电脑 when a receipt says so.
      const state = document.createElement("div");
      state.className = "state waiting";
      state.textContent = waitingText();
      const name = document.createElement("div");
      name.className = "name";
      name.textContent = r.name + " · " + fmtBytes(r.size) + " · " + fmtLeft(r.expires_unix);
      card.append(state, name, shareLine(r.code));
      $("uploadResults").prepend(card);
    } catch (e) {
      toast(e.message);
    }
  }
  $("progress").classList.add("hidden");
  $("fileInput").value = "";
  loadFiles().catch(() => {});
}

$("tokenSave").onclick = async () => {
  const value = $("tokenInput").value.trim();
  if (!value) { toast("先把令牌粘进来"); return; }
  token = value;
  if (await refreshAll()) {
    localStorage.setItem(TOKEN_KEY, token);
    $("tokenInput").value = "";
    toast("认门成功");
  }
};
$("tokenInput").addEventListener("keydown", e => { if (e.key === "Enter") $("tokenSave").click(); });
$("refresh").onclick = () => refreshAll();
$("forget").onclick = () => {
  token = ""; localStorage.removeItem(TOKEN_KEY); showSignedIn(false);
  toast("这台设备上的令牌忘掉啦");
};
$("fileInput").addEventListener("change", e => uploadFiles(e.target.files));
const drop = $("drop");
["dragenter", "dragover"].forEach(ev => drop.addEventListener(ev, e => {
  e.preventDefault(); drop.classList.add("over");
}));
["dragleave", "drop"].forEach(ev => drop.addEventListener(ev, e => {
  e.preventDefault(); drop.classList.remove("over");
}));
drop.addEventListener("drop", e => uploadFiles(e.dataTransfer.files));
$("codeGo").onclick = () => {
  const code = $("codeInput").value.trim().toUpperCase();
  if (!/^[A-HJ-NP-Z2-9]{8}$/.test(code)) { toast("取件码是 8 位，再检查一下"); return; }
  location.href = downloadUrl(code);
};
$("codeInput").addEventListener("keydown", e => { if (e.key === "Enter") $("codeGo").click(); });

$("clipRefresh").onclick = () => loadClipboard().catch(e => toast(e.message));
$("clipCopy").onclick = () => {
  if (clipLatest) copyText(clipLatest.text, "复制好了，去粘贴吧");
};
$("clipPaste").onclick = async () => {
  // Reading the clipboard needs a secure context and a tap; over plain
  // HTTP Safari simply will not, so point at the long-press instead.
  try {
    if (!navigator.clipboard || !window.isSecureContext) throw new Error("insecure");
    $("clipInput").value = await navigator.clipboard.readText();
    if (!$("clipInput").value) toast("手机剪贴板是空的");
  } catch (e) {
    $("clipInput").focus();
    toast("这个页面读不了剪贴板，长按输入框粘贴吧");
  }
};
$("clipSend").onclick = async () => {
  const text = $("clipInput").value;
  if (!text) { toast("先粘点文字进来"); return; }
  try {
    // No hash: the server computes the canonical sha256, same as the island.
    const r = await api("/api/clipboard", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ text: text, origin: "phone-web", ts: Date.now() / 1000 })
    });
    toast(r.unchanged ? "这段已经是最新剪贴板啦" : "发出去啦，电脑马上收到");
    loadClipboard().catch(() => {});
  } catch (e) { toast(e.message); }
};

if (token) refreshAll();
setInterval(() => {
  if (token && document.visibilityState === "visible") {
    heartbeat();
    loadStatus().catch(() => {});
    loadClipboard().catch(() => {});
    // Files too, so 已暂存 turns into ✓ 已送达电脑 on its own while she
    // is looking at it, instead of only after a manual refresh.
    loadDevices().then(() => loadFiles()).catch(() => {});
  }
}, 4000);
</script>
</body>
</html>
"""


# --------------------------------------------------------------------------
# Entry point
# --------------------------------------------------------------------------

def _read_token(data_dir):
    token = os.environ.get("MIYA_RELAY_TOKEN", "").strip()
    if token:
        return token
    candidates = []
    if os.environ.get("MIYA_RELAY_TOKEN_FILE"):
        candidates.append(Path(os.environ["MIYA_RELAY_TOKEN_FILE"]).expanduser())
    candidates += [data_dir / "token", data_dir.parent / "token"]
    for path in candidates:
        try:
            token = path.read_text(encoding="utf-8").strip()
        except OSError:
            continue
        if token:
            return token
    return ""


class _TlsServer(ThreadingHTTPServer):
    """HTTPS, with the handshake done in the request thread.

    Wrapping the listening socket instead would let one port scan, one
    plain-HTTP probe or one silent connection raise out of accept() and
    kill the TLS listener (or wedge it) for everyone.
    """

    daemon_threads = True
    tls_context = None

    def process_request_thread(self, request, client_address):
        try:
            request.settimeout(15)
            request = self.tls_context.wrap_socket(request, server_side=True)
        except (OSError, ssl.SSLError):
            try:
                request.close()
            except OSError:
                pass
            return
        super().process_request_thread(request, client_address)


def _tls_paths(data_dir):
    """(cert, key) from the environment, else the first place both exist."""
    cert = os.environ.get("MIYA_RELAY_TLS_CERT")
    key = os.environ.get("MIYA_RELAY_TLS_KEY")
    if cert and key:
        return Path(cert).expanduser(), Path(key).expanduser()
    for folder in (data_dir / "tls", data_dir.parent / "tls"):
        if (folder / "cert.pem").is_file() and (folder / "key.pem").is_file():
            return folder / "cert.pem", folder / "key.pem"
    return None, None


def _start_tls(host, port, data_dir):
    """Serve the same Handler over HTTPS in a thread.

    Returns the server, or None when TLS is unavailable for any reason
    (no certificate, unreadable key, port taken): plain HTTP must keep
    working either way, and /api/info then reports tls_port: null.
    """
    global TLS_PORT, TLS_FINGERPRINT
    if not port:
        return None
    cert, key = _tls_paths(data_dir)
    if cert is None:
        sys.stderr.write("miya-relay: no TLS certificate, HTTPS off (HTTP only)\n")
        return None
    try:
        fingerprint = hashlib.sha256(
            ssl.PEM_cert_to_DER_cert(cert.read_text(encoding="ascii"))
        ).hexdigest()
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.minimum_version = ssl.TLSVersion.TLSv1_2
        context.load_cert_chain(cert, key)
        server = _TlsServer((host, port), Handler)
        server.tls_context = context
    except (OSError, ValueError, ssl.SSLError) as exc:
        sys.stderr.write("miya-relay: HTTPS unavailable (%s), HTTP only\n" % (exc,))
        return None
    TLS_PORT = server.server_address[1]
    TLS_FINGERPRINT = fingerprint
    threading.Thread(target=server.serve_forever, daemon=True).start()
    sys.stderr.write(
        "miya-relay HTTPS on %s:%d, fingerprint %s\n" % (host, TLS_PORT, fingerprint)
    )
    sys.stderr.flush()
    return server


def main(argv=None):
    global DATA_DIR, FILES_DIR, TOKEN, TTL_SECONDS
    parser = argparse.ArgumentParser(description="MiyaIsland VPS relay")
    parser.add_argument("--host", default=os.environ.get("MIYA_RELAY_HOST", "0.0.0.0"))
    parser.add_argument(
        "--port", type=int, default=int(os.environ.get("MIYA_RELAY_PORT", "8765"))
    )
    parser.add_argument(
        "--tls-port",
        type=int,
        default=int(os.environ.get("MIYA_RELAY_TLS_PORT", "8766")),
        help="HTTPS port when a certificate is present (0 disables)",
    )
    parser.add_argument("--data", default=os.environ.get("MIYA_RELAY_DATA", "~/.miya-relay"))
    args = parser.parse_args(argv)

    DATA_DIR = Path(args.data).expanduser()
    FILES_DIR = DATA_DIR / "files"
    FILES_DIR.mkdir(parents=True, exist_ok=True)
    TTL_SECONDS = int(os.environ.get("MIYA_RELAY_TTL_SECONDS", str(24 * 60 * 60)))
    TOKEN = _read_token(DATA_DIR)
    if not TOKEN:
        sys.stderr.write(
            "miya-relay: no token. Set MIYA_RELAY_TOKEN, or put one in %s\n"
            "  python3 -c 'import secrets; print(secrets.token_hex(24))'\n"
            % (DATA_DIR / "token",)
        )
        return 2
    if len(TOKEN) < 24:
        sys.stderr.write("miya-relay: warning, that token is short; use a long random one\n")

    cleanup_expired(force=True)
    _load_state()
    tls_server = _start_tls(args.host, args.tls_port, DATA_DIR)
    server = ThreadingHTTPServer((args.host, args.port), Handler)
    server.daemon_threads = True
    sys.stderr.write(
        "miya-relay v%s listening on %s:%d, data %s\n"
        % (VERSION, args.host, args.port, DATA_DIR)
    )
    sys.stderr.flush()
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
        if tls_server is not None:
            tls_server.shutdown()
            tls_server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
