# miya-relay

小岛的 VPS 中转站：服务器状态 + 电脑 ↔ 手机传文件（8 位取件码，24 小时自动删）+
双向剪贴板（电脑之间自动，iPhone 点一下）+ 设备在线。
单文件 Python 3 标准库，零依赖。

在 VPS 上安装：

```bash
curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash
```

装完会打印 `ADDRESS` / `HTTPS` / `TOKEN` / `FINGERPRINT`（英文标签，防控制台乱码），
地址和令牌填进小岛设置就行——小岛会自己找到 HTTPS 并钉住证书指纹。
手机打开那个地址也能用。再跑一次就是更新，令牌和证书都不变。
服务商面板的防火墙记得放行 TCP 8765 **和 8766**。

**⚠ 8766 是自签 HTTPS（电脑钉指纹，加密）；8765 是普通 HTTP，不加密**，
留着是因为 Safari / 快捷指令可能不认自签证书。只适合自己一个人用，
令牌和取件码都别发给别人。有域名之后可以在前面加 Caddy 上正经 HTTPS。

协议、iPhone 快捷指令做法、环境变量、排错都在
[../docs/vps-relay.md](../docs/vps-relay.md)。协议测试：`python3 test_miya_relay.py`。
