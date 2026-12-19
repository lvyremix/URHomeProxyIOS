# URHomeProxy · 全平台自动家宽优选与锁定代理（v1.1.0）

综合参考并融合了 [Muse-UR](https://github.com/a3974892-cmd/Muse-UR)、[urnetwork-desktop](https://github.com/kimlonger/urnetwork-desktop)、[urnetwork-reroll](https://github.com/giovannizhu/urnetwork-reroll) 与社区最新实践（`urnetwork/server` 最新官方协议、`ur-proxy-switcher`、`free-home-line`），打造面向 **Windows 电脑** 与 **iPhone / iPad (iOS 原生 SwiftUI + VPN)** 的一站式**自动家宽筛选、单出口防漂移锁定、多账号并发与防泄漏系统级代理**工具。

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
│       ├── URHomeProxy-iOS-unsigned.ipa       # GitHub Actions macOS-15 编译的未签名 .ipa 安装包
│       ├── URHomeProxy-iOS-XcodeProject.zip   # 方案 B：完整原生 SwiftUI + VPN 工程压缩包
│       ├── build-ios-ipa.sh                   # macOS 一键编译打包未签名 .ipa 脚本
│       └── iOS构建与安装说明.md                # 云构建 .ipa 与真机安装指南
├── windows/                                   # .NET 10 Windows 源码与 17 项自动化测试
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
- **无 Mac（推荐）**：直接下载 GitHub Release 中的 `URHomeProxy-iOS-unsigned.ipa`（支持 TrollStore / AltStore / SideStore / Sideloadly）。
- **有 Mac**：解压 `dist/ios/URHomeProxy-iOS-XcodeProject.zip` 后执行 `./build-ios-ipa.sh`，或运行 `xcodegen generate && open URHomeProxy.xcodeproj`。

---

## 免责声明
本项目为非官方社区工具，与 URnetwork 官方无隶属关系。请在遵守 URnetwork 服务条款及当地法律法规的前提下合理使用。
