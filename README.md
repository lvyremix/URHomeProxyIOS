# URHomeProxy · 全平台自动家宽优选与锁定代理（Windows + iOS 原生版）

综合参考并融合了 [Muse-UR](https://github.com/a3974892-cmd/Muse-UR)、[urnetwork-desktop](https://github.com/kimlonger/urnetwork-desktop) 与 [urnetwork-reroll](https://github.com/giovannizhu/urnetwork-reroll) 三个项目的核心架构与优势，打造面向 **Windows 电脑** 与 **iPhone / iPad (iOS 原生 SwiftUI + VPN)** 的一站式**自动家宽筛选、单出口防漂移锁定与系统级代理**工具。

---

## 核心能力

1. **国家与家宽运营商自由选择**
   - 实时拉取 URnetwork 全部国家目录，内置中文国名、国旗与实时节点数，热门国家（美国、日本、韩国、新加坡、香港、台湾、英国、德国）置顶快选，支持指定主流家宽运营商（AT&T、Comcast、Spectrum、NTT、KDDI、KT、中华电信、HKT、Singtel、BT、Deutsche Telekom 等）。
2. **五阶段自动家宽分析 & 单出口防漂移锁定**
   - **Stage 1 · 5 探针单出口防漂移验证**：抢先发送 `Proxy-Authorization` 并发探测 5 个独立 IP 回显源，要求 ≥ 3/5 连通且返回 IP 100% 一致，测出真实 HTTPS 延迟。
   - **Stage 2 · `ip-api.com` 快速预筛**：淘汰 `hosting=true`、`proxy=true`、30+ 云厂商/机房关键词、国家/运营商不符节点。
   - **Stage 3 · `IPPure` 真家宽与原生验证**：经代理访问 `my.ippure.com/v1/info`，验证 `isResidential=true`、可选 `isBroadcast=false`（原生非广播）与风险分，并二次核对出口未漂移。
   - **Stage 4 · `proxycheck.io` + `Scamalytics` + `RDAP` 联合体检**：支持 429 限流优雅降级、黑名单命中检测与 RIR 归属诊断。
   - **Stage 5 · 锁定稳定性复测**：通过后等待确认期连测 3 次不漂移才最终锁定，同时支持 7 位前缀坏批次过滤与本地持久化缓存。
   - **强锁定策略**：同时结合 `find-providers2` 固定提供商锁定（`client_id`）与 `performance_profile` 单出口窗口（`window_size = 1/1/1`）。
3. **双端原生锁定并代理**
   - **Windows 端（`dist/windows/URHomeProxy.exe`）**：.NET 10 零外部依赖原生程序，内置系统托盘、浅/深色控制台、**HTTP/HTTPS CONNECT + SOCKS5 混合本地代理**（默认 `127.0.0.1:18790`，自动注入上游鉴权无弹窗）、**`wininet.dll` 系统代理安全接管 + `--proxy-watch` 崩溃自动恢复**、智能分流/全局家宽切换、DPAPI 本地凭据加密与局域网共享。
   - **iOS 端（方案 B：`ios/URHomeProxy/` + `dist/ios/`）**：纯 Swift 5.9 / SwiftUI / `Network.framework` / **`NEPacketTunnelProvider`** 原生 iOS 应用，内置无竞态回环鉴权探测桥（`LocalProxyBridge` + `URLSession`）、Keychain 加密、原生系统 VPN 隧道（仅监听 `127.0.0.1` 自动注入鉴权 + `NEProxySettings` 智能分流/全局家宽 + 实时隧道流量统计）、一键复测出口漂移，同时支持一键导出到小火箭 / Clash / Surge / Loon / Quantumult X，并附 **GitHub Actions `macos-15` 自动构建未签名 `.ipa` 工作流**。

---

## 目录与输出文件

```text
├── dist/
│   ├── windows/
│   │   ├── URHomeProxy.exe                    # 已编译 Windows x64 可执行程序（双击即用）
│   │   └── 启动说明.txt
│   └── ios/
│       ├── URHomeProxy-iOS-XcodeProject.zip   # 方案 B：完整原生 SwiftUI + VPN 工程压缩包
│       ├── build-ios-ipa.sh                   # macOS 一键编译打包未签名 .ipa 脚本
│       └── iOS构建与安装说明.md                # GitHub Actions 云构建 .ipa 与 Xcode 真机安装指南
├── windows/                                   # .NET 10 Windows 源码与自动化测试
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
- **无 Mac（推荐）**：推送仓库到 GitHub → **Actions → Build iOS IPA (Unsigned) → Run workflow** → 下载 `URHomeProxy-iOS-unsigned.ipa`（支持 TrollStore / AltStore / SideStore / Sideloadly）。
- **有 Mac**：解压 `dist/ios/URHomeProxy-iOS-XcodeProject.zip` 后执行 `./build-ios-ipa.sh`，或运行 `xcodegen generate && open URHomeProxy.xcodeproj`。

---

## 免责声明
本项目为非官方社区工具，与 URnetwork 官方无隶属关系。请在遵守 URnetwork 服务条款及当地法律法规的前提下合理使用。
