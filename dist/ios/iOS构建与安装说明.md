# URHomeProxy iOS 端（方案 B：原生 SwiftUI + 系统 VPN 隧道 App）构建与安装指南

本目录输出的是 **URHomeProxy iOS 原生应用完整工程（方案 B）**，使用纯 Swift 5.9 / SwiftUI / Apple `Network.framework` / `NetworkExtension (NEPacketTunnelProvider)` 编写，零第三方 CocoaPods / SPM 依赖，打开即可在 iPhone 上独立完成：

- **国家选择与家宽 ISP 筛选**（支持搜索、热门国家置顶、30+ 国家主流家宽运营商、3 档筛选预设）
- **5 阶段自动家宽分析 & 单出口防漂移锁定**（`LocalProxyBridge` + `URLSession` 无竞态并发 5 探针 + `ip-api` + `IPPure` + `proxycheck.io` + `Scamalytics` + `RDAP` + 持久化节点缓存 + 稳定性复测）
- **iOS 系统级 VPN 代理隧道（`NEPacketTunnelProvider`）**：内置仅监听 `127.0.0.1` 的轻量化本地鉴权中继与 `NEProxySettings`，一键接管 iOS 系统流量（支持智能国内直连 / 全局家宽两种模式与实时隧道流量统计）
- **兼顾第三方客户端导出**：内置一键导入小火箭 (`shadowrocket://add/...`) 及 Clash / Stash / Surge / Loon / Quantumult X 复制

---

## 输出文件

- `URHomeProxy-iOS-XcodeProject.zip`：完整可编译的原生 iOS 源码与 XcodeGen 配置（含 `URHomeProxy` 主 App、`URHomeProxyTunnel` 网络扩展、`1024×1024` 应用图标及 `build-ios-ipa.sh`）。
- `build-ios-ipa.sh`：macOS 一键编译打包 `URHomeProxy-iOS-unsigned.ipa` 脚本。
- 仓库内置 GitHub Actions 工作流：`.github/workflows/build-ios-ipa.yml`（免费云端 `macos-15` 自动构建 `.ipa`）。

---

## 如何获取 `.ipa` 并安装到 iPhone

### 方式一：无需 Mac，用 GitHub Actions 一键云编译 `.ipa`（推荐）

1. 将整个项目目录推送到你的 GitHub 仓库（公开或私有仓库均可）。
2. 在 GitHub 仓库页面点击顶部 **Actions** → 左侧选择 **Build iOS IPA (Unsigned)** → 点击 **Run workflow**。
3. 等待约 2 分钟编译完成后，在页面底部 **Artifacts** 下载 **`URHomeProxy-iOS-unsigned-ipa`**，解压得到 **`URHomeProxy-iOS-unsigned.ipa`**。
4. 安装到 iPhone：
   - **TrollStore（巨魔商店，推荐）**：直接导入 `.ipa` 永久安装，完整支持 `NEPacketTunnelProvider` 系统 VPN 隧道，无需 7 天重签。
   - **AltStore / SideStore / Sideloadly / 轻松签（带开发者证书）**：签名安装到 iPhone。
   > 注：启用 iOS `NetworkExtension`（系统 VPN 隧道）功能需要支持 `packet-tunnel-provider` 权限的签名环境（TrollStore 或带 Network Extensions 权限的开发者证书）；普通免费 7 天 Apple ID 证书也可正常运行主 App 的自动家宽筛选、锁定与一键导入小火箭功能。

### 方式二：在 Mac 上用 Xcode 直接编译安装或打包 `.ipa`

1. 将 `URHomeProxy-iOS-XcodeProject.zip` 解压到 Mac（或直接使用仓库中的 `ios/URHomeProxy` 目录）。
2. **命令行一键出 `.ipa`**：
   ```bash
   cd URHomeProxy
   chmod +x build-ios-ipa.sh
   ./build-ios-ipa.sh
   ```
   产物将生成在当前目录：`URHomeProxy-iOS-unsigned.ipa`。
3. **Xcode 真机签名直装**：
   ```bash
   cd URHomeProxy
   brew install xcodegen
   xcodegen generate
   open URHomeProxy.xcodeproj
   ```
   在 Xcode 中分别为 `URHomeProxy` 与 `URHomeProxyTunnel` 两个 Target 选择你的 Signing Team（并确认 App Groups `group.com.urhomeproxy.app` 与 Network Extensions 权限已勾选），连接 iPhone 点击运行即可安装。
