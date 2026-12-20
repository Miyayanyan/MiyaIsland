# VPS 中转站（miya-relay）

小岛和一台自己的 VPS 之间的小服务：看服务器状态（CPU / 内存 / 硬盘 / 开机时长）、
电脑 ↔ 手机传文件（传完给一个 8 位取件码，24 小时后自动删）、
**双向剪贴板**（电脑之间全自动；iPhone 用网页或快捷指令点一下），以及哪些设备在线。

服务端只有一个文件 `server/miya-relay.py`，Python 3 标准库，零依赖、没有数据库。
手机打开同一个地址就是一个网页版：状态、剪贴板、设备、上传、文件列表、凭取件码下载。

## ⚠ 先说清楚：HTTPS 是自签的，HTTP 还在

安装时会生成一张 10 年的**自签证书**（`/opt/miya-relay/tls/`），8766 走 HTTPS，
8765 的普通 HTTP 保留。电脑小岛先问 `/api/info`（只含版本、TLS 端口和证书指纹，
没有秘密），自己切到 HTTPS 并**钉住那张证书的 SHA-256 指纹**——不用域名、不用 CA，
路上的人换不了证书，令牌、文件、剪贴板在电脑这条路上都是加密的。

诚实的另一半：

- **Safari 和快捷指令大概率不认自签证书**（Safari 会警告、可以手动继续；
  快捷指令的「获取 URL 内容」通常直接拒绝，没有「仍然继续」）。所以手机那边
  实际多半走 8765 的 HTTP——**那条路上令牌、文件、剪贴板都没有加密**，
  同一个 Wi-Fi 里或网络路径上有人抓包就能看到。
- 第一次钉指纹是「先信任」：小岛第一次连时拿到的指纹就是它以后认的那个。
  想核对的话，安装输出里的 `FINGERPRINT:` 就是标准答案。
- 只适合**自己一个人用**，令牌是安装时生成的 48 位随机串，别改短、别发给别人；
- 取件码等于文件本身（有码不用令牌就能下），别贴到公开的地方；
- 真正私密的东西别走 HTTP；文件默认 24 小时后自动删除，单文件上限 200 MB；
  剪贴板只存最新一条（上限 256 KB，`data/clipboard.json`，权限 600），
  它会一直留在服务器上直到被下一条覆盖——复制过密码的话，记得再随便复制点别的盖掉。

想让手机也走正经 HTTPS，唯一干净的办法是**有域名 + Caddy**（自动 Let's Encrypt
证书，Safari 和快捷指令都认），见文末。在那之前不要把这两个端口当公开文件站用。

## 安装

在 VPS 上粘这一行（Ubuntu / Debian + systemd）：

```bash
curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash
```

（已经是 root 登录、机器上又没有 sudo 的话，把最后的 `sudo bash` 换成 `bash` 就行。）

它会：检查 python3 → 下载 `miya-relay.py` 到 `/opt/miya-relay/` → 生成令牌
（`/opt/miya-relay/token`，权限 600）→ 用 openssl 生成自签证书
（10 年，SAN 带 localhost / 127.0.0.1 / 机器的第一个 IPv4；**没有 openssl 就跳过，
HTTPS 关、HTTP 照常**，装上 openssl 再跑一次即可）→ 建专用系统用户 `miya-relay`
（无 shell）→ 写 systemd 服务并启动 → ufw 开着的话放行 8765 + 8766 → 自检一遍，
然后打印（关键行故意用纯英文标签：VPS 网页控制台经常把中文显示成乱码）：

```
    ADDRESS:      http://<公网IP>:8765
    HTTPS:        https://<公网IP>:8766
    TOKEN:        <48 位随机串>
    FINGERPRINT:  <64 位十六进制>
```

把 `ADDRESS` 和 `TOKEN` 填进小岛设置就行，HTTPS 和指纹小岛会自己发现，不用手填。
手机打开那个地址，第一次粘一次令牌（存在浏览器 localStorage 里，
只通过请求头发送，不进 URL）。

**重复运行是安全的**：更新程序并重启服务，令牌、证书（所以钉住的指纹不变）、
剪贴板和还没过期的文件都保留。想换证书：删掉 `/opt/miya-relay/tls/` 里两个文件
再跑一次——小岛那边会发现指纹变了，按它的提示重新信任。

两个常见的连不上原因：

1. 脚本打印的 IP 是 `hostname -I` 的第一个地址；机器在 NAT 后面时它可能是内网 IP，
   去服务商面板确认公网 IP。
2. 服务商面板的防火墙 / 安全组没放行 TCP 8765 **和 8766**——脚本只能管机器里的 ufw。
   只放行了 8765 的症状是：能连上、但一直走 HTTP。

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

## 协议（版本 2）

鉴权：`Authorization: Bearer <令牌>`（常数时间比较）。错误一律是 JSON
`{"error": "…"}` 加对应的 HTTP 状态码。同一套路由同时挂在 8765（HTTP）和
8766（HTTPS，有证书时）。版本 1 的路由全部原样保留。

| 方法 | 路径 | 鉴权 | 说明 |
| --- | --- | --- | --- |
| GET | `/api/info` | ✗ | `{"version": 2, "tls_port": 8766, "tls_fingerprint": "<sha256 十六进制小写，无冒号>"}`；没证书时后两个是 `null`。不含任何秘密 |
| GET | `/api/status` | ✓ | 服务器状态，见下 |
| POST | `/api/upload?name=<URL 编码的文件名>` | ✓ | 请求体就是文件本身，必须带 `Content-Length`；超过 200 MB 返回 413 |
| GET | `/api/files` | ✓ | `{"files": [...]}`，新的在前 |
| DELETE | `/api/files/<code>` | ✓ | `{"ok": true}`，没有这个文件返回 404 |
| GET | `/d/<code>` | ✗ | 下载。取件码本身就是秘密；过期或不存在返回 404 |
| POST | `/api/clipboard` | ✓ | `{"text", "origin", "hash", "ts"}` → `{"ok": true, "seq": N, "unchanged": bool}` |
| GET | `/api/clipboard?since=<seq>` | ✓ | 最新一条，或 `{"seq": N, "unchanged": true}` |
| POST | `/api/heartbeat` | ✓ | `{"device", "kind"}` → `{"ok": true, "last_seen": …}` |
| GET | `/api/devices` | ✓ | `{"devices": [{"device", "kind", "last_seen", "online"}], "now": …}` |
| GET | `/` | ✗ | 手机网页版（无外部资源） |

剪贴板只有**最新一条**，带一个只在内容真的变了才涨的 `seq`：

- `hash` 是文本 UTF-8 的 SHA-256 十六进制。和最新一条的 hash 相同就直接回
  `unchanged: true`、**不涨 seq**——所以一台机器把刚收到的内容原样报回来，
  两台机器不会来回弹。`hash` 可以不给（网页、快捷指令算不了），服务端按同样
  规则替它算；`origin` / `ts` 不给也有默认。文本上限 256 KB（按 UTF-8 算，
  超了 413），落盘 `data/clipboard.json`（600、原子写），重启还在。
- 轮询带 `?since=<自己已有的 seq>`：没变就只回 `{"seq": N, "unchanged": true}`；
  变了回 `{"seq", "text", "origin", "hash", "ts"}`。不带 `since` 直接给最新一条；
  从来没有过内容时是 `{"seq": 0, "unchanged": true}`。

设备：客户端定期 `POST /api/heartbeat`；`last_seen` 距今 **< 90 秒**算 `online`。
最多记 32 台（超了丢最旧的），落盘 `data/devices.json`（600）。
网页版只在页面开着时报到（`phone-web`）——iOS 不给网页后台。

**iOS 不能静默同步剪贴板**：没有哪条路能让 iPhone 在后台自动读写剪贴板，
网页、快捷指令都不行。手机这边永远是「你点一下」：网页上的复制/发送按钮，
或者下面的快捷指令。电脑 ↔ 电脑才是全自动的。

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
  "version": "2"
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

## iPhone 快捷指令（两个，一收一发）

先说清限制：**快捷指令的「获取 URL 内容」基本会拒绝自签证书**，没有「仍然继续」
按钮，所以下面用 `http://<公网IP>:8765`——不加密，令牌和剪贴板在路上是明文。
在意的话就只用网页版在可信网络里点，或者上域名 + Caddy（文末），那时把下面
的地址换成 `https://你的域名`，其余不变。另外快捷指令也**不能后台自动同步**，
它只是把「打开网页 → 点按钮」缩成一次点按（可以放桌面、锁屏、操作按钮或
「轻点背面」）。令牌会明文存在快捷指令里，别把快捷指令分享出去。

鉴权头两个都一样：`Authorization` = `Bearer <令牌>`（就是安装输出的 `TOKEN`）。

**① 发到电脑**（把手机剪贴板推上去）

1. 「获取剪贴板」
2. 「获取 URL 内容」：
   - URL：`http://<公网IP>:8765/api/clipboard`
   - 方法：`POST`
   - 头：`Authorization` = `Bearer <令牌>`
   - 请求体：JSON，加两个字段——`text`（文本，值选上一步的「剪贴板」）、
     `origin`（文本，`iPhone`）。`hash` 和 `ts` 不用给，服务端会算。
3. 可选：「显示通知」写「发出去啦」。

**② 从电脑拿**（把最新剪贴板放进手机）

1. 「获取 URL 内容」：URL 同上，方法 `GET`，头同上。
2. 「从输入中获取词典」
3. 「获取词典值」：键 `text`
4. 「拷贝到剪贴板」（输入选上一步的词典值）

还没人发过剪贴板时，② 拿到的 JSON 没有 `text`，会拷进一个空值——发过一次之后
就不会再遇到。想更讲究可以在第 3 步后加「如果 词典值 有任何值」再拷贝。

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
| `MIYA_RELAY_PORT` | `8765` | HTTP 端口 |
| `MIYA_RELAY_TLS_PORT` | `8766` | HTTPS 端口（`0` 关掉 TLS；没证书时自动关） |
| `MIYA_RELAY_TLS_CERT` / `MIYA_RELAY_TLS_KEY` | `<数据目录>/tls/`，再找 `<数据目录>/../tls/` 里的 `cert.pem` / `key.pem` | 证书和私钥 |
| `MIYA_RELAY_TTL_SECONDS` | `86400` | 文件保存时长 |

手动跑想带 HTTPS，自己生成一对就行（和安装脚本同款）：

```bash
mkdir -p ~/.miya-relay/tls
openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
  -keyout ~/.miya-relay/tls/key.pem -out ~/.miya-relay/tls/cert.pem \
  -subj "/CN=miya-relay" -addext "subjectAltName=DNS:localhost,IP:127.0.0.1"
```

证书读不了、8766 被占之类的问题只会关掉 HTTPS 并在日志里说一句，
HTTP 照常起，`/api/info` 的 `tls_port` 回 `null`。

没有令牌时服务拒绝启动。日志只记时间、方法、路径（不含查询串）和状态码；
状态/剪贴板轮询、心跳、设备列表不记，令牌和剪贴板内容永远不进日志。

协议测试（本地起真服务、真证书，不用装任何东西）：

```bash
python3 server/test_miya_relay.py
```

## 以后有域名：Caddy 正经 HTTPS（手机也认）

自签证书够电脑用（指纹钉住就行），但 Safari / 快捷指令不认。有域名之后
在前面加 Caddy，证书是 Let's Encrypt 的，什么都认：

```caddyfile
relay.example.com {
    reverse_proxy 127.0.0.1:8765
}
```

同时把服务的 `MIYA_RELAY_HOST` 设成 `127.0.0.1`、关掉对外的 8765 和 8766
（`MIYA_RELAY_TLS_PORT=0`），小岛和快捷指令的地址都改成
`https://relay.example.com`。注意 Caddy 默认对请求体没有 200 MB
以下的小限制，但如果前面还套了别的代理，记得确认它允许大文件上传。
