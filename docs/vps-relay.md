# VPS 中转站（miya-relay）

小岛和一台自己的 VPS 之间的小服务：看服务器状态（CPU / 内存 / 硬盘 / 开机时长），
以及电脑 ↔ 手机传文件（传完给一个 8 位取件码，24 小时后自动删）。

服务端只有一个文件 `server/miya-relay.py`，Python 3 标准库，零依赖、没有数据库。
手机打开同一个地址就是一个网页版：状态、上传、文件列表、凭取件码下载。

## ⚠ 先说清楚：这是普通 HTTP

**令牌和文件在路上都没有加密。** 同一个 Wi-Fi 里、或者网络路径上有人抓包，
就能看到令牌和文件内容。所以：

- 只适合**自己一个人用**，令牌是安装时生成的 48 位随机串，别改短、别发给别人；
- 取件码等于文件本身（有码不用令牌就能下），别贴到公开的地方；
- 真正私密的东西别走这里，或者先自己压个带密码的包；
- 文件默认 24 小时后自动删除，单文件上限 200 MB。

以后如果有域名，可以在前面加一层 Caddy 自动 HTTPS（`reverse_proxy 127.0.0.1:8765`），
小岛里的地址换成 `https://你的域名` 就行，服务端代码不用改。那之前不要把这个端口
当成公开文件站用。

## 安装

在 VPS 上粘这一行（Ubuntu / Debian + systemd）：

```bash
curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash
```

（已经是 root 登录、机器上又没有 sudo 的话，把最后的 `sudo bash` 换成 `bash` 就行。）

它会：检查 python3 → 下载 `miya-relay.py` 到 `/opt/miya-relay/` → 生成令牌
（`/opt/miya-relay/token`，权限 600）→ 建专用系统用户 `miya-relay`（无 shell）→
写 systemd 服务并启动 → ufw 开着的话放行 8765 → 自检一遍，然后打印：

```
地址：  http://<公网IP>:8765
令牌：  <48 位随机串>
```

把这两行填进小岛设置就行。手机打开那个地址，第一次粘一次令牌（存在浏览器
localStorage 里，只通过请求头发送，不进 URL）。

**重复运行是安全的**：更新程序并重启服务，令牌和还没过期的文件都保留。

两个常见的连不上原因：

1. 脚本打印的 IP 是 `hostname -I` 的第一个地址；机器在 NAT 后面时它可能是内网 IP，
   去服务商面板确认公网 IP。
2. 服务商面板的防火墙 / 安全组没放行 TCP 8765——脚本只能管机器里的 ufw。

常用命令：

```bash
systemctl status miya-relay
journalctl -u miya-relay -f
sudo systemctl restart miya-relay
cat /opt/miya-relay/token        # 忘了令牌（需要 root）
```

换令牌：删掉 `/opt/miya-relay/token` 再跑一次安装命令，或者手动写入新令牌后重启服务；
小岛和手机上填的旧令牌要跟着换。

卸载：`sudo systemctl disable --now miya-relay`，再删
`/etc/systemd/system/miya-relay.service` 和 `/opt/miya-relay`。

## 协议（版本 1）

鉴权：`Authorization: Bearer <令牌>`（常数时间比较）。错误一律是 JSON
`{"error": "…"}` 加对应的 HTTP 状态码。

| 方法 | 路径 | 鉴权 | 说明 |
| --- | --- | --- | --- |
| GET | `/api/status` | ✓ | 服务器状态，见下 |
| POST | `/api/upload?name=<URL 编码的文件名>` | ✓ | 请求体就是文件本身，必须带 `Content-Length`；超过 200 MB 返回 413 |
| GET | `/api/files` | ✓ | `{"files": [...]}`，新的在前 |
| DELETE | `/api/files/<code>` | ✓ | `{"ok": true}`，没有这个文件返回 404 |
| GET | `/d/<code>` | ✗ | 下载。取件码本身就是秘密；过期或不存在返回 404 |
| GET | `/` | ✗ | 手机网页版（无外部资源） |

`GET /api/status`：

```json
{
  "ok": true,
  "hostname": "tokyo-1",
  "uptime_s": 123456,
  "cpu_percent": 7.5,
  "mem_total_bytes": 2621440000,
  "mem_used_bytes": 734003200,
  "disk_total_bytes": 21474836480,
  "disk_used_bytes": 5368709120,
  "load1": 0.12,
  "version": "1"
}
```

`cpu_percent` 是和上一次采样之间的 `/proc/stat` 差值（第一次调用会自己采一个短差值，
不是开机以来的平均）；内存已用 = `MemTotal - MemAvailable`；硬盘是数据目录所在分区。
整数都是 JSON 整数，只有 `cpu_percent` 和 `load1` 是小数。

上传成功：

```json
{ "code": "K7QX2MNP", "name": "照片.jpg", "size": 204800, "expires_unix": 1767225600 }
```

取件码 8 位，字母表去掉 `0 O 1 I l`（`ABCDEFGHJKLMNPQRSTUVWXYZ23456789`，
`secrets` 生成），下载时大小写不敏感。同一 IP 10 分钟内猜错 30 次之后 `/d/` 返回 429。

文件名只当显示名用：路径部分和控制字符会被去掉，落盘路径只由正则校验过的取件码决定
（`data/files/<CODE>` + `<CODE>.json`），所以文件名没法穿越目录。下载的
`Content-Disposition` 同时带 ASCII 兜底名和 `filename*=UTF-8''…`，中文名不会丢。
上传和下载都是流式的，200 MB 文件不会整个进内存。

## 不用安装脚本、手动跑

```bash
MIYA_RELAY_TOKEN="$(python3 -c 'import secrets; print(secrets.token_hex(24))')" \
  python3 server/miya-relay.py --port 8765
```

环境变量：

| 变量 | 默认 | 说明 |
| --- | --- | --- |
| `MIYA_RELAY_TOKEN` | — | 令牌本身，优先于文件 |
| `MIYA_RELAY_TOKEN_FILE` | `<数据目录>/token`，再找 `<数据目录>/../token` | 令牌文件 |
| `MIYA_RELAY_DATA` | `~/.miya-relay` | 数据目录（安装版是 `/opt/miya-relay/data`） |
| `MIYA_RELAY_HOST` | `0.0.0.0` | 监听地址（放 Caddy 后面时设 `127.0.0.1`） |
| `MIYA_RELAY_PORT` | `8765` | 端口 |
| `MIYA_RELAY_TTL_SECONDS` | `86400` | 文件保存时长 |

没有令牌时服务拒绝启动。日志只记时间、方法、路径（不含查询串）和状态码，
状态轮询不记，令牌永远不进日志。

## 以后加 HTTPS（有域名的时候）

```caddyfile
relay.example.com {
    reverse_proxy 127.0.0.1:8765
}
```

同时把服务的 `MIYA_RELAY_HOST` 设成 `127.0.0.1`、关掉对外的 8765，
小岛地址改成 `https://relay.example.com`。注意 Caddy 默认对请求体没有 200 MB
以下的小限制，但如果前面还套了别的代理，记得确认它允许大文件上传。
