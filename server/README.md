# miya-relay

小岛的 VPS 中转站：服务器状态 + 电脑 ↔ 手机传文件（8 位取件码，24 小时自动删）。
单文件 Python 3 标准库，零依赖。

在 VPS 上安装：

```bash
curl -fsSL https://raw.githubusercontent.com/Miyayanyan/MiyaIsland/muse/vps-relay/server/install.sh | sudo bash
```

装完会打印地址和令牌，填进小岛设置就行；手机打开那个地址也能用。
再跑一次就是更新，令牌不变。

**⚠ 普通 HTTP，令牌和文件在路上没有加密**，只适合自己一个人用，令牌和取件码都别
发给别人。有域名之后可以在前面加 Caddy 上 HTTPS。

协议、环境变量、排错和 HTTPS 做法都在 [../docs/vps-relay.md](../docs/vps-relay.md)。
