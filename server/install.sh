#!/usr/bin/env bash
# MiyaIsland VPS relay -- one-command install (Ubuntu / Debian, systemd).
#
#   curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash
#
# Idempotent: running it again updates miya-relay.py and restarts the
# service, but keeps the existing token, the TLS certificate (so the
# fingerprint the island pinned never changes under it), the clipboard
# and any files still in transit.
#
# It installs to /opt/miya-relay, runs as a dedicated unprivileged system
# user (miya-relay, no shell), and listens on 8765 (HTTP) + 8766 (HTTPS,
# long-lived self-signed certificate generated here with openssl; the
# desktop client discovers it via /api/info and pins its fingerprint).
# No openssl -> HTTPS is simply skipped and HTTP keeps working.
#
# WARNING: the HTTP port is NOT encrypted. Token, files and clipboard
# travel in the clear there; it stays only because Safari/Shortcuts may
# reject a self-signed certificate. This is for one person's own VPS
# with a long random token -- not a public host. See docs/vps-relay.md.

set -euo pipefail

BASE_URL="${MIYA_RELAY_BASE_URL:-https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server}"
PORT="${MIYA_RELAY_PORT:-8765}"
TLS_PORT="${MIYA_RELAY_TLS_PORT:-8766}"
INSTALL_DIR="/opt/miya-relay"
DATA_DIR="${INSTALL_DIR}/data"
TLS_DIR="${INSTALL_DIR}/tls"
CERT_FILE="${TLS_DIR}/cert.pem"
KEY_FILE="${TLS_DIR}/key.pem"
TOKEN_FILE="${INSTALL_DIR}/token"
SERVICE_USER="miya-relay"
UNIT_FILE="/etc/systemd/system/miya-relay.service"

say() { printf '%s\n' "$*"; }
die() { printf '出错了：%s\n' "$*" >&2; exit 1; }

# --- root -------------------------------------------------------------------
if [ "$(id -u)" -ne 0 ]; then
  # Re-exec through sudo when we are a real file; a `curl | bash` pipe has
  # no file to re-exec, so say exactly what to run instead.
  if [ -f "${0:-}" ] && command -v sudo >/dev/null 2>&1; then
    exec sudo bash "$0" "$@"
  fi
  die "需要 root 权限。请用 sudo 运行：  curl -fsSL ${BASE_URL}/install.sh | sudo bash"
fi

command -v systemctl >/dev/null 2>&1 || die "这台机器没有 systemd，这个脚本装不了。"

# --- python3 ----------------------------------------------------------------
if ! command -v python3 >/dev/null 2>&1; then
  say "没有 python3，装一下…"
  if command -v apt-get >/dev/null 2>&1; then
    DEBIAN_FRONTEND=noninteractive apt-get update -qq
    DEBIAN_FRONTEND=noninteractive apt-get install -y -qq python3
  else
    die "找不到 python3，也没有 apt-get。请先手动装 Python 3。"
  fi
fi
PYTHON3="$(command -v python3)"

fetch() {  # fetch <url> <dest>
  if command -v curl >/dev/null 2>&1; then
    curl -fsSL "$1" -o "$2"
  elif command -v wget >/dev/null 2>&1; then
    wget -qO "$2" "$1"
  else
    "$PYTHON3" -c 'import sys, urllib.request; urllib.request.urlretrieve(sys.argv[1], sys.argv[2])' "$1" "$2"
  fi
}

# --- user + directories -----------------------------------------------------
if ! id "$SERVICE_USER" >/dev/null 2>&1; then
  useradd --system --home-dir "$INSTALL_DIR" --no-create-home \
          --shell /usr/sbin/nologin "$SERVICE_USER"
fi
mkdir -p "$DATA_DIR"
chmod 755 "$INSTALL_DIR"
chmod 700 "$DATA_DIR"

# --- program (download, syntax-check, then put in place) --------------------
TMP_PY="$(mktemp)"
trap 'rm -f "$TMP_PY"' EXIT
say "下载 miya-relay.py …"
fetch "${BASE_URL}/miya-relay.py" "$TMP_PY" || die "下载失败：${BASE_URL}/miya-relay.py"
[ -s "$TMP_PY" ] || die "下载下来的文件是空的。"
"$PYTHON3" -m py_compile "$TMP_PY" || die "下载下来的 miya-relay.py 有语法错误，先不装了（旧版本还在）。"
install -m 0644 "$TMP_PY" "${INSTALL_DIR}/miya-relay.py"

# --- token: generated once, kept on reinstall -------------------------------
if [ -s "$TOKEN_FILE" ]; then
  say "沿用原来的令牌（小岛里填好的不用改）。"
else
  say "生成一个新令牌…"
  ( umask 077
    "$PYTHON3" -c 'import secrets; print(secrets.token_hex(24))' > "$TOKEN_FILE" )
fi
chmod 600 "$TOKEN_FILE"
chown "${SERVICE_USER}:${SERVICE_USER}" "$TOKEN_FILE" "$DATA_DIR"

# --- TLS certificate: generated once, kept on reinstall --------------------
# Self-signed on purpose: the island pins this exact fingerprint, which
# needs no domain and no CA. Regenerating it would look exactly like a
# man-in-the-middle to a client that already pinned the old one, so an
# existing pair is never touched -- delete both files by hand to rotate.
# hostname -I lists this machine's addresses; on most VPSes the first one
# is the public IPv4, but behind NAT it can be a private address. It only
# goes in the SAN as a courtesy (pinning does not depend on it) and in the
# address printed at the end.
IP="$(hostname -I 2>/dev/null | awk '{print $1}')"
mkdir -p "$TLS_DIR"
chmod 700 "$TLS_DIR"
if [ -s "$CERT_FILE" ] && [ -s "$KEY_FILE" ]; then
  say "沿用原来的 HTTPS 证书（小岛钉住的指纹不变）。"
elif command -v openssl >/dev/null 2>&1; then
  say "生成自签 HTTPS 证书（10 年）…"
  SAN="DNS:localhost,IP:127.0.0.1"
  case "${IP:-}" in
    *[!0-9.]*|"") : ;;                      # not a plain IPv4: skip it
    *.*.*.*) SAN="${SAN},IP:${IP}" ;;
  esac
  ( umask 077
    openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
      -keyout "$KEY_FILE" -out "$CERT_FILE" \
      -subj "/CN=miya-relay" -addext "subjectAltName=${SAN}" >/dev/null 2>&1 \
    || openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
      -keyout "$KEY_FILE" -out "$CERT_FILE" \
      -subj "/CN=miya-relay" >/dev/null 2>&1 ) \
    || say "WARNING: certificate generation failed, HTTPS off (HTTP only)."
else
  say "WARNING: openssl not found, HTTPS off (HTTP only). Install openssl and rerun to enable it."
fi
FINGERPRINT=""
if [ -s "$CERT_FILE" ] && [ -s "$KEY_FILE" ]; then
  chmod 644 "$CERT_FILE"
  chmod 600 "$KEY_FILE"
  chown -R "${SERVICE_USER}:${SERVICE_USER}" "$TLS_DIR"
  # Same computation as the server: sha256 of the DER, hex, no colons.
  FINGERPRINT="$("$PYTHON3" -c '
import hashlib, ssl, sys
print(hashlib.sha256(ssl.PEM_cert_to_DER_cert(open(sys.argv[1]).read())).hexdigest())
' "$CERT_FILE" 2>/dev/null || true)"
fi

# --- systemd unit -----------------------------------------------------------
cat > "$UNIT_FILE" <<EOF
[Unit]
Description=MiyaIsland VPS relay (status + short-lived file transfer)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=${SERVICE_USER}
Group=${SERVICE_USER}
Environment=MIYA_RELAY_DATA=${DATA_DIR}
Environment=MIYA_RELAY_TOKEN_FILE=${TOKEN_FILE}
Environment=MIYA_RELAY_PORT=${PORT}
Environment=MIYA_RELAY_TLS_PORT=${TLS_PORT}
Environment=MIYA_RELAY_TLS_CERT=${CERT_FILE}
Environment=MIYA_RELAY_TLS_KEY=${KEY_FILE}
ExecStart=${PYTHON3} ${INSTALL_DIR}/miya-relay.py
Restart=on-failure
RestartSec=3
NoNewPrivileges=true
PrivateTmp=true
PrivateDevices=true
ProtectHome=true
ProtectSystem=strict
ReadWritePaths=${DATA_DIR}
ProtectKernelTunables=true
ProtectControlGroups=true
RestrictSUIDSGID=true
LockPersonality=true

[Install]
WantedBy=multi-user.target
EOF

systemctl daemon-reload
systemctl enable miya-relay >/dev/null 2>&1 || systemctl enable miya-relay
systemctl restart miya-relay

# --- firewall (only if ufw is actually on) ----------------------------------
if command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -qi '^Status: active'; then
  ufw allow "${PORT}/tcp" >/dev/null
  ufw allow "${TLS_PORT}/tcp" >/dev/null
  say "ufw 是开着的，已经放行 ${PORT}/tcp 和 ${TLS_PORT}/tcp。"
fi

# --- is it actually up? -----------------------------------------------------
UP=""
for _ in 1 2 3 4 5 6 7 8 9 10; do
  if "$PYTHON3" -c '
import sys, urllib.request
try:
    with urllib.request.urlopen("http://127.0.0.1:%s/" % sys.argv[1], timeout=2) as r:
        sys.exit(0 if r.status == 200 else 1)
except Exception:
    sys.exit(1)
' "$PORT"; then
    UP="yes"; break
  fi
  sleep 0.5
done
if [ -z "$UP" ]; then
  say ""
  say "服务没起来，看一下日志："
  say "    journalctl -u miya-relay -n 30 --no-pager"
  exit 1
fi

# --- the lines she needs ----------------------------------------------------
# Key lines are plain ASCII with English labels on purpose: VPS web
# consoles (noVNC and friends) regularly garble Chinese, and these are
# the lines that must survive being read off a blurry console screenshot.
[ -n "${IP:-}" ] || IP="YOUR-VPS-PUBLIC-IP"
TOKEN="$(cat "$TOKEN_FILE")"
HTTPS_LINE="https://${IP}:${TLS_PORT}"
[ -n "$FINGERPRINT" ] || HTTPS_LINE="(off - no certificate)"

cat <<EOF

================================================================
 Miya relay is running. / 装好啦，中转站已经在跑了。

     ADDRESS:      http://${IP}:${PORT}
     HTTPS:        ${HTTPS_LINE}
     TOKEN:        ${TOKEN}
     FINGERPRINT:  ${FINGERPRINT:-(none, HTTPS off)}

 Put ADDRESS + TOKEN into the island settings; it finds HTTPS by
 itself and pins the fingerprint. / 把地址和令牌填进小岛设置就行，
 小岛会自己找到 HTTPS 并钉住指纹，不用手动填。

 Phone: open http://${IP}:${PORT} (paste the token once).

 Notes / 几句提醒：
 - FIREWALL: allow TCP ${PORT} and TCP ${TLS_PORT} in your VPS
   provider panel too; this script can only open ufw on the machine.
   （服务商面板的防火墙 / 安全组要放行这两个端口，不然 HTTPS 连不上。）
 - The IP above is the first address this machine reports. If the
   island cannot connect, check the public IP in the provider panel.
 - HTTP (${PORT}) is unencrypted and kept only because Safari and
   Shortcuts may reject the self-signed certificate. The island
   prefers HTTPS (${TLS_PORT}). Never share TOKEN or file codes.
 - Files are deleted after 24 hours. Rerunning this installer updates
   the program and keeps token + certificate + clipboard.
 - Status: systemctl status miya-relay
   Logs:   journalctl -u miya-relay -f
================================================================
EOF
