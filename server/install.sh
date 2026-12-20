#!/usr/bin/env bash
# MiyaIsland VPS relay -- one-command install (Ubuntu / Debian, systemd).
#
#   curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash
#
# Idempotent: running it again updates miya-relay.py and restarts the
# service, but keeps the existing token and any files still in transit.
#
# It installs to /opt/miya-relay, runs as a dedicated unprivileged system
# user (miya-relay, no shell), and listens on port 8765.
#
# WARNING: the relay speaks plain HTTP. The token and transferred files
# are NOT encrypted on the wire. This is for one person's own VPS with a
# long random token -- not a public file host. See docs/vps-relay.md for
# putting Caddy/HTTPS in front of it later.

set -euo pipefail

BASE_URL="${MIYA_RELAY_BASE_URL:-https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server}"
PORT="${MIYA_RELAY_PORT:-8765}"
INSTALL_DIR="/opt/miya-relay"
DATA_DIR="${INSTALL_DIR}/data"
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
  say "ufw 是开着的，已经放行 ${PORT}/tcp。"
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

# --- the two lines she needs ------------------------------------------------
# hostname -I lists this machine's addresses; on most VPSes the first one
# is the public IPv4, but behind NAT it can be a private address.
IP="$(hostname -I 2>/dev/null | awk '{print $1}')"
[ -n "${IP:-}" ] || IP="你的VPS的公网IP"
TOKEN="$(cat "$TOKEN_FILE")"

cat <<EOF

================================================================
 装好啦，Miya 小岛的中转站已经在跑了。

 把这两行填进小岛设置：

     地址：  http://${IP}:${PORT}
     令牌：  ${TOKEN}

 手机上直接打开 http://${IP}:${PORT} 也能用（第一次粘一次令牌）。

 几句提醒：
 · 上面的 IP 是这台机器自己报的第一个地址。如果小岛连不上，
   去 VPS 服务商的面板里确认一下公网 IP 是不是这个。
 · 如果服务商面板里有防火墙 / 安全组，记得放行 TCP ${PORT} 端口，
   脚本只能管机器里面的 ufw，管不到面板那层。
 · 这是普通 HTTP，令牌和文件在路上没有加密，只适合自己用，
   令牌和取件码都别发给别人。文件 24 小时后自动删。
 · 看状态： systemctl status miya-relay
   看日志： journalctl -u miya-relay -f
   更新：   再跑一次这条安装命令就行，令牌不会变。
================================================================
EOF
