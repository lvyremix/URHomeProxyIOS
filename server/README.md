# URHomeProxy Server（云端 Web 版）

跑在 Linux 服务器 / NAS / Docker 上的 **URHomeProxy** 服务端：  
**手机、PC 打开浏览器就能直接优选家宽、看实时日志、测速、测解锁、生成 Clash / 小火箭 / Surge / Loon / Sing-Box 自动订阅链接。**

无需 iOS 侧载、无需续签证书、无需 LiveContainer。

## 快速部署（Docker Compose）

```bash
git clone https://github.com/lvyremix/URHomeProxyIOS.git
cd URHomeProxyIOS/server

# 设置你的登录密码（可选；不设置则首次启动随机生成并打印在日志里）
export URHOME_PASSWORD="改成你的强密码"
# 可选：如果你前面挂了域名 HTTPS 反代，填上你的公网地址
export URHOME_PUBLIC_URL="https://ur.example.com"

docker compose up -d --build
docker logs urhomeproxy-server
```

浏览器打开 `http://你的服务器IP:18789`（或你的域名），输入密码即可进入完整控制台。

- **iPhone 使用技巧**：用 Safari 打开后点「分享」→「添加到主屏幕」，体验和原生 App 一样，锁定家宽后直接点一键导入小火箭或复制订阅链接。
- **自动订阅链接**：所有订阅 URL 使用独立随机 `SubToken`（与登录密码隔离，容器重启不失效）；如果怀疑泄露，点右下角「**重置订阅**」即可立刻轮换。

## 搭配 Caddy 开启 HTTPS（推荐）

```caddyfile
ur.example.com {
    reverse_proxy 127.0.0.1:18789 {
        flush_interval -1
    }
}
```

> `flush_interval -1` 用于保证实时日志 SSE 流不被反代缓存。

## 环境变量说明

| 变量 | 默认值 | 说明 |
|------|--------|------|
| `URHOME_PORT` | `18789` | Web 服务监听端口 |
| `URHOME_BIND` | `0.0.0.0` | 监听网卡 |
| `URHOME_PASSWORD` | 自动生成 | 控制台访问密码（PBKDF2-SHA256 哈希保存） |
| `URHOME_DATA_DIR` | `/data` | 持久化目录（加密账号、锁定节点池、订阅 Token、缓存） |
| `URHOME_PUBLIC_URL` | 自动识别 | 公网基础地址（优先级高于 `X-Forwarded-*`） |
| `URHOME_MASTER_KEY` | 自动生成 | AES-256-GCM 加密主密钥（留空自动存 `.master.key`） |
| `URHOME_TRUST_PROXY` | `true` | 是否信任反代传递的 `X-Forwarded-Proto/Host` |

## 直接用 .NET 10 运行（不用 Docker）

```bash
dotnet run --project server/URHomeProxy.Server/URHomeProxy.Server.csproj -c Release
```
