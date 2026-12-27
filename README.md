# URHomeProxy v1.2.2 · 家宽节点优选与代理管理

在 Windows、iPhone 或 iPad 上筛选 URnetwork 住宅节点、检测出口 IP，并将配置导入小火箭等代理客户端。

## [下载 v1.2.2](https://github.com/lvyremix/URHomeProxyIOS/releases/tag/v1.2.2)

| 使用场景 | 安装包 | 说明 |
| --- | --- | --- |
| iPhone / iPad 使用 LiveContainer 或小火箭 | [URHomeProxy-iOS-LC-Lite.ipa](https://github.com/lvyremix/URHomeProxyIOS/releases/download/v1.2.2/URHomeProxy-iOS-LC-Lite.ipa) | 轻量版，可筛选和导出节点，不含系统 VPN 扩展 |
| iPhone / iPad 使用内置 VPN | [URHomeProxy-iOS-unsigned.ipa](https://github.com/lvyremix/URHomeProxyIOS/releases/download/v1.2.2/URHomeProxy-iOS-unsigned.ipa) | 未签名完整版，签名需支持 NetworkExtension |
| Windows x64 | [URHomeProxy.exe](https://github.com/lvyremix/URHomeProxyIOS/releases/download/v1.2.2/URHomeProxy.exe) | 自包含单文件，下载后直接运行 |

## LiveContainer 订阅源

在 LiveContainer 打开「源 / Sources」，点右上角 **＋**，粘贴以下地址并确认添加。

```text
https://raw.githubusercontent.com/lvyremix/URHomeProxyIOS/main/apps.json
```

展开 **URHomeProxy**，选择 **URHomeProxy Lite** 安装。后续发布带有 Lite 安装包的正式版时，GitHub Actions 会更新订阅信息。在 LC 的源菜单点「刷新」即可查看新版，再手动安装。完整版请在 Releases 单独下载。

## v1.2.2 更新说明

- **上游连接改用 HTTPS。** Windows 本地代理、iOS 完整版 VPN，以及两端的节点检测和测速都通过 TLS 连接上游代理，并校验证书。连接时优先使用服务端返回的 HTTPS 主机名和端口。
- **默认导出 HTTPS 节点。** 小火箭的单节点链接和 Base64 订阅已同步更新。Clash / Stash、Surge、Loon、Quantumult X 和 Sing-box 的导出配置也已启用 TLS。
- **不自动降级到 HTTP。** 缺少有效的 HTTPS 地址或证书验证失败时，程序不会自动改用明文代理。若旧客户端只支持 HTTP，可在兼容模式下手动复制 HTTP 地址。该方式无法加密发往代理服务器的认证信息。

**从旧版升级**  
小火箭等客户端里已保存的 HTTP 节点不会自动变成 HTTPS。请重新导入节点或刷新订阅，确认节点类型为 HTTPS 并保持证书验证开启。使用 iOS 内置 VPN 的用户，请在主 App 内重新连接一次以更新配置。

本次加密覆盖客户端到上游代理的连接。Windows 本地 HTTP / SOCKS5 监听端口和局域网订阅下载地址仍沿用原协议。请仅在可信网络中传输订阅，避免泄露节点凭据。

[查看代码变更](https://github.com/lvyremix/URHomeProxyIOS/commit/9df2cd42682150ba77f94233feb5832851cab59a) · [iOS 双版本构建](https://github.com/lvyremix/URHomeProxyIOS/actions/runs/52039065386) · [Windows 测试与构建](https://github.com/lvyremix/URHomeProxyIOS/actions/runs/52039065407)

## [v1.2.1 · iOS 热修复](https://github.com/lvyremix/URHomeProxyIOS/releases/tag/v1.2.1)

修复部分真机启动本地探测代理时出现的 `NWError 22`。本地探测服务启动失败时，程序会释放代理槽位并停止本轮筛选，避免将正常节点误标为失效。

## v1.2.0 新功能亮点

1. **满 25 轮未命中可选择是否继续（Windows & iOS 双端同步）**
   - 新增三种满轮策略：**满轮询问（推荐）**、**无限续航直到出节点**、**到达上限直接停止**，并提供 `15 / 25 / 50 / 100` 快捷批次选择。
   - 到达上限时自动暂停并**完整保留当前 `StreamingCandidatePool` 候选池**，展示已扫描数与淘汰原因分布（机房/高风险/死节点/漂移/国家不符/运营商不符/黑名单），支持：
     - **继续 +25 轮 / +50 轮**
     - **智能放宽条件继续**（自动调整风险上限、取消强制原生、取消最低测速、放宽延迟）
     - **切换无限续航直到命中**
     - **停止优选**
   - Windows 端满轮暂停时自动弹窗 + 柔和提示音；后台自动自愈（Auto-Heal）强制使用 `stop` 策略，绝不阻塞等待人工点击。
2. **AI 与流媒体解锁一键检测（参考 `RegionRestrictionCheck` / `MediaUnlockTest`）**
   - 通过已锁定的家宽代理并发检测 **ChatGPT、Claude、Netflix（区分完整解锁与仅自制剧）、TikTok、YouTube Premium、Cloudflare Trace**，支持勾选「锁定后自动检测」。
3. **关键业务省流分流模式（`focused`）**
   - 除「智能分流」「全局家宽」外新增**关键业务分流**：仅将 AI / 社媒 / 跨境电商 / 支付（ChatGPT、Claude、Gemini、TikTok、Instagram、X、Netflix、PayPal、Stripe、Amazon 等）及自定义域名走家宽出口，其余流量全部直连，极大节省 URnetwork 免费流量。
4. **多平台 Webhook 推送通知 + 节点池批量测活**
   - 自动识别 **Telegram / Discord / Bark / 钉钉 / 飞书 / 企业微信 / 通用 JSON** Webhook，支持「锁定家宽」「满轮暂停询问」「防泄漏熔断/漂移告警」三档开关与一键测试推送。
   - 多国节点池新增**一键批量测活**（并发检测每个节点当前出口是否在线或漂移，显示延迟）。
5. **测试覆盖**：新增满轮暂停/放宽续筛、取消退出、无限续航、解锁检测、Webhook 多平台格式与 `focused` 分流测试，Windows 自动化测试扩展至 **25 项全部通过**。

---

## v1.1.1 关键修复

1. **彻底修复 URnetwork 账号授权码登录与 API Key 接口**
   - 修复 Windows 端所有 API 请求 DTO 缺失 `[JsonPropertyName]` 导致的 snake_case 反序列化失败（授权码 `auth_code`、API Key `api_key`、收藏回连 `provider_client_id`、系统代理接管 `force_takeover` 此前全部失效）。
   - 新增官方推荐的 **账号密码登录接口**（`POST /auth/login-with-password`，Windows & iOS 双端同步支持）。
   - 增强上游 `/auth/code-login` 与 `/account/api-key` 响应兼容（同时解析顶层与嵌套 `network.by_jwt` / `api_key` 对象），取消静默吞错并在失败时自动回退保留有效会话 JWT，API Key 输入自动清理引号与 `Bearer ` 前缀。
2. **彻底修复全部 iPhone 导入与扫码功能**
   - 小火箭（Shadowrocket）导入改用 **URL-Safe Base64（无 `=`、无 `/`）+ 紧凑 ASCII 备注**，区分「扫一扫纯节点 URI（v1.2.2 起使用 `https://...`）」与「Safari 一键唤起（`shadowrocket://add/...`）」及「`sub://` 订阅扫码」。
   - 内置纯 JS 离线二维码引擎升级至 **QR v1–v20（最高 858 字节，标准 4 模块静默区）**，不再因长 Token 生成失败。
   - Web 控制台默认监听局域网 `0.0.0.0:18789`（代理端口 `18790` 仍受局域网共享开关控制），优化真实物理网卡 IP 识别（过滤 Docker/Hyper-V/WSL/Tailscale/ZeroTier 等虚拟网卡）。
   - 修复 iPhone Safari HTTP 局域网下的**剪贴板复制失效**（预取导出缓存保持同步用户手势 + iOS 兼容降级与手动全选弹窗）。
   - 移除普通 iPhone 无法安装的受监管 `.mobileconfig`，新增 **Stash / Clash / Surge / Loon / Quantumult X** 完整配置（补齐 iOS 端 Clash `rules:`、Loon 密码引号、QX 的 TLS 设置，v1.2.2 起使用 `over-tls=true`）及 **iPhone Wi-Fi / PAC 指引弹窗**。
3. **测试覆盖**：新增 DTO 反序列化、嵌套 auth/api-key 解析与 URL-Safe Base64 测试，Windows 自动化测试扩展至 **19 项全部通过**。

---

## v1.1.0 重大升级

1. **彻底突破“IP 少”限制：流式无限翻页 + 全球州/省/城市精准选点**
   - 移除旧版 600 / 1,000 节点翻页上限，候选池即将耗尽时自动携带 `exclude_client_ids` 向后流式翻页，可遍历全量在线池（如美国 `27,200+` 节点）。
   - 新增接入 `POST /network/find-provider-locations`，支持直接搜索并锁定全球 **州/省/城市**（如 `California`、`Los Angeles`、`Tokyo`、`London`）。
   - 自动降权机房重灾城市（Ashburn、Fremont、Secaucus 等）并扩充 20+ 云厂商/机房识别词，显著提升免费池一发命中率。
2. **修复缓存误杀 + 家宽收藏夹（一键秒回连）**
   - 修正旧版将已通过验证的真家宽当作已测节点跳过 14 天的问题；历史真家宽节点不再被跳过，反而自动置顶优先复用并写入**家宽收藏夹**，支持下次一键指定 `client_id` 秒级重连。
3. **多账号池 + 一键建免费小号 + 多国聚合订阅 + 流量余额查询**
   - 支持添加多个 URnetwork 账号（Windows 使用 DPAPI `accounts.dpapi` 加密，iOS 使用 Keychain 加密），支持**一键自动注册免费账号并换取长期 API Key**。
   - 启用**多账号并发抽卡**突破单号 12 秒/次冷却限制，同时锁定多个国家的家宽节点，一键导出聚合 **Clash (`url-test` 自动优选) / Shadowrocket Base64 / Surge / Sing-box** 订阅。
   - 接入 `GET /subscription/balance` 实时显示每个账号剩余可用流量额度。
4. **防泄漏熔断（Kill Switch）+ 掉线自动自愈**
   - 看门狗双次确认节点掉线或出口 IP 漂移时，立即触发 **Fail-Closed Kill Switch** 阻断本地代理（HTTP CONNECT / 明文 HTTP / SOCKS5 均返回 `503` 绝不直连泄漏；iOS 自动断开 VPN 隧道或拦截转发）。
   - 支持后台自动自愈：优先重绑原 `provider_client_id`，失败则按原节点纯净度档位同国重筛。
5. **检测严谨性加固 + 下载吞吐测速 + Pro 原生独占家宽锁 + 前置代理**
   - 新增 `ipwho.is` 备援源，防止 `ip-api.com` 限流缺失运营商判断；要求至少 1 个住宅检测源返回 `ok`，杜绝全部超时时盲目放行。
   - 新增真实下载测速（Cloudflare 512KB 测速源）与面板**「一键测速」**、**最低下载速率门槛**。
   - 新增 **UR Pro 原生独占家宽硬件锁**（`unique_exit: true, exit_class: "residential", unique_exit_replace: "strict"`，非 Pro 或无供应时自动无缝回退枚举模式）。
   - Windows 端新增**前置代理（Bootstrap Proxy）**设置，解决国内网络直连 `api.bringyour.com` 不稳问题。

---

## 目录与输出文件

```text
├── dist/
│   ├── windows/
│   │   ├── URHomeProxy.exe                    # 自包含单文件 Windows x64 程序（双击即用，Release 下载）
│   │   └── 启动说明.txt
│   └── ios/
│       ├── URHomeProxy-iOS-unsigned.ipa       # 完整版（含内置系统 VPN 隧道，需支持 NetworkExtension 的签名）
│       ├── URHomeProxy-iOS-LC-Lite.ipa        # 轻量版（无 VPN 扩展/无特殊权限，LiveContainer / 免费自签）
│       ├── URHomeProxy-iOS-XcodeProject.zip   # 方案 B：完整原生 SwiftUI + VPN 工程压缩包
│       ├── build-ios-ipa.sh                   # macOS 一键编译打包双版本未签名 .ipa 脚本
│       └── iOS构建与安装说明.md                # 云构建 .ipa 与真机安装指南
├── windows/                                   # .NET 10 Windows 源码与 25 项自动化测试
├── ios/URHomeProxy/                           # Swift 5.9 / SwiftUI / NEPacketTunnelProvider 源码
└── .github/workflows/
    ├── build-windows.yml                      # Windows 自动测试与发布工作流
    └── build-ios-ipa.yml                      # macOS 云构建 URHomeProxy-iOS-unsigned.ipa 工作流
```

---

## 快速构建

### Windows 端（需 .NET 10 SDK）
```powershell
.\windows\build.ps1
```

### iOS 端（生成 `.ipa`）
- **LiveContainer / 免费 Apple ID 自签（推荐）**：下载 GitHub Release 中的 **`URHomeProxy-iOS-LC-Lite.ipa`**（无 `NetworkExtension` 权限与 `.appex` 扩展，锁定家宽后一键导入小火箭 / Clash / Surge / Loon）。
- **TrollStore（巨魔）/ 付费开发者证书**：下载 **`URHomeProxy-iOS-unsigned.ipa`**（完整版，支持内置系统 VPN 隧道）。
- **有 Mac**：解压 `dist/ios/URHomeProxy-iOS-XcodeProject.zip` 后执行 `./build-ios-ipa.sh`，或运行 `xcodegen generate && open URHomeProxy.xcodeproj`。

---

## 参考项目

[Muse-UR](https://github.com/a3974892-cmd/Muse-UR) · [urnetwork-desktop](https://github.com/kimlonger/urnetwork-desktop) · [urnetwork-reroll](https://github.com/giovannizhu/urnetwork-reroll) · [urnetwork/server](https://github.com/urnetwork/server) · ur-proxy-switcher · free-home-line

## 免责声明
本项目为非官方社区工具，与 URnetwork 官方无隶属关系。请在遵守 URnetwork 服务条款及当地法律法规的前提下合理使用。
