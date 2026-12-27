namespace URHomeProxy.WebUI;

public static class IndexHtml
{
    public static string Render(string apiToken, int webPort, int proxyPort)
    {
        return Template
            .Replace("__API_TOKEN__", apiToken)
            .Replace("__WEB_PORT__", webPort.ToString())
            .Replace("__PROXY_PORT__", proxyPort.ToString());
    }

    private const string Template = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover" />
<meta name="apple-mobile-web-app-capable" content="yes" />
<meta name="apple-mobile-web-app-status-bar-style" content="black-translucent" />
<meta name="apple-mobile-web-app-title" content="UR家宽优选" />
<link rel="manifest" href="/manifest.webmanifest" />
<title>URHomeProxy · 自动家宽优选与锁定代理</title>
<style>
:root {
  --bg: #f1f5f9;
  --surface: #ffffff;
  --surface2: #f8fafc;
  --border: #e2e8f0;
  --tx: #0f172a;
  --tx2: #475569;
  --tx3: #64748b;
  --ac: #4f46e5;
  --ac-h: #4338ca;
  --ac-soft: rgba(79,70,229,0.10);
  --ok: #059669;
  --ok-bg: #ecfdf5;
  --ok-bd: #a7f3d0;
  --warn: #d97706;
  --warn-bg: #fffbeb;
  --warn-bd: #fde68a;
  --err: #dc2626;
  --err-bg: #fef2f2;
  --err-bd: #fecaca;
  --log-bg: #0f172a;
  --log-tx: #e2e8f0;
  --r: 14px;
  --mono: "Cascadia Code","JetBrains Mono",Consolas,ui-monospace,monospace;
}
[data-theme="dark"] {
  --bg: #0b0f19;
  --surface: #131927;
  --surface2: #1a2235;
  --border: #263147;
  --tx: #f1f5f9;
  --tx2: #94a3b8;
  --tx3: #64748b;
  --ac: #6366f1;
  --ac-h: #818cf8;
  --ac-soft: rgba(99,102,241,0.16);
  --ok: #34d399;
  --ok-bg: rgba(16,185,129,0.14);
  --ok-bd: rgba(52,211,153,0.3);
  --warn: #fbbf24;
  --warn-bg: rgba(245,158,11,0.14);
  --warn-bd: rgba(251,191,36,0.3);
  --err: #fb7185;
  --err-bg: rgba(244,63,94,0.15);
  --err-bd: rgba(251,113,133,0.32);
  --log-bg: #070a12;
  --log-tx: #cbd5e1;
}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--tx);font:14px/1.55 -apple-system,BlinkMacSystemFont,"Segoe UI","PingFang SC","Microsoft YaHei",sans-serif;padding-bottom:40px}
.wrap{max-width:1120px;margin:0 auto;padding:16px}
.topbar{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap;margin-bottom:16px}
.brand{display:flex;align-items:center;gap:10px}
.logo{width:38px;height:38px;border-radius:11px;background:linear-gradient(135deg,#4f46e5,#06b6d4);display:grid;place-items:center;color:#fff;font-weight:800;font-size:17px;box-shadow:0 6px 18px rgba(79,70,229,0.28)}
.brand h1{margin:0;font-size:18px;letter-spacing:-0.01em}
.brand small{display:block;color:var(--tx3);font-size:12px}
.top-actions{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.pill{display:inline-flex;align-items:center;gap:6px;padding:5px 11px;border-radius:999px;font-size:12.5px;font-weight:600;border:1px solid var(--border);background:var(--surface)}
.pill.ok{background:var(--ok-bg);color:var(--ok);border-color:var(--ok-bd)}
.pill.warn{background:var(--warn-bg);color:var(--warn);border-color:var(--warn-bd)}
.pill.err{background:var(--err-bg);color:var(--err);border-color:var(--err-bd)}
.dot{width:8px;height:8px;border-radius:50%;background:currentColor}
.grid{display:grid;grid-template-columns:1.05fr 0.95fr;gap:16px}
@media(max-width:900px){.grid{grid-template-columns:1fr}}
.card{background:var(--surface);border:1px solid var(--border);border-radius:var(--r);padding:16px 18px;box-shadow:0 2px 10px rgba(15,23,42,0.04);margin-bottom:16px}
.card-h{display:flex;align-items:center;justify-content:space-between;gap:8px;margin-bottom:12px}
.card-h h2{margin:0;font-size:15.5px;display:flex;align-items:center;gap:8px}
.sub{color:var(--tx3);font-size:12px}
.row{display:flex;gap:8px;align-items:center;flex-wrap:wrap}
.row.stretch > *{flex:1;min-width:140px}
input,select,textarea{width:100%;padding:9px 11px;border:1px solid var(--border);border-radius:10px;background:var(--surface2);color:var(--tx);font:inherit;outline:none;transition:.15s border-color}
input:focus,select:focus{border-color:var(--ac)}
label.field{display:block;margin-bottom:10px}
label.field > span{display:block;font-size:12px;color:var(--tx2);margin-bottom:4px;font-weight:500}
button{border:1px solid var(--border);background:var(--surface2);color:var(--tx);padding:8px 13px;border-radius:10px;cursor:pointer;font:inherit;font-weight:600;display:inline-flex;align-items:center;justify-content:center;gap:6px;transition:.15s}
button:hover{border-color:var(--ac)}
button:disabled{opacity:.5;cursor:not-allowed}
button.primary{background:linear-gradient(135deg,#4f46e5,#2563eb);color:#fff;border:none;box-shadow:0 4px 14px rgba(79,70,229,0.28)}
button.primary:hover{filter:brightness(1.06)}
button.danger{background:var(--err);color:#fff;border:none}
button.ok{background:var(--ok);color:#fff;border:none}
button.sm{padding:5px 10px;font-size:12px;border-radius:8px}
button.big{width:100%;padding:13px 16px;font-size:15px;border-radius:12px}
.tabs{display:flex;gap:6px;margin-bottom:12px;background:var(--surface2);padding:4px;border-radius:10px;border:1px solid var(--border)}
.tab{flex:1;text-align:center;padding:6px 8px;border-radius:8px;cursor:pointer;font-size:12.5px;font-weight:600;color:var(--tx2);border:none;background:transparent}
.tab.active{background:var(--surface);color:var(--ac);box-shadow:0 1px 4px rgba(0,0,0,0.08)}
.chips{display:flex;gap:6px;flex-wrap:wrap;margin:8px 0 12px}
.chip{padding:5px 10px;border-radius:999px;font-size:12px;font-weight:600;border:1px solid var(--border);background:var(--surface2);cursor:pointer;user-select:none}
.chip.active{background:var(--ac-soft);border-color:var(--ac);color:var(--ac)}
.check{display:inline-flex;align-items:center;gap:6px;font-size:13px;cursor:pointer;user-select:none}
.check input{width:auto;margin:0}
.locked-hero{background:linear-gradient(135deg,rgba(16,185,129,0.12),rgba(79,70,229,0.09));border:1px solid var(--ok-bd);border-radius:12px;padding:14px;margin-bottom:12px}
.ip-big{font-family:var(--mono);font-size:22px;font-weight:800;letter-spacing:-0.02em;margin:4px 0}
.kv-grid{display:grid;grid-template-columns:repeat(2,1fr);gap:8px;margin-top:10px}
.kv{background:var(--surface);border:1px solid var(--border);border-radius:10px;padding:8px 10px}
.kv small{display:block;color:var(--tx3);font-size:11px}
.kv b{font-size:13px;word-break:break-all}
.badges{display:flex;gap:6px;flex-wrap:wrap;margin-top:8px}
.badge{font-size:11.5px;padding:3px 8px;border-radius:6px;font-weight:600;background:var(--surface2);border:1px solid var(--border)}
.badge.ok{background:var(--ok-bg);color:var(--ok);border-color:var(--ok-bd)}
.badge.warn{background:var(--warn-bg);color:var(--warn);border-color:var(--warn-bd)}
.badge.err{background:var(--err-bg);color:var(--err);border-color:var(--err-bd)}
.logbox{background:var(--log-bg);color:var(--log-tx);font-family:var(--mono);font-size:12px;line-height:1.55;border-radius:12px;padding:12px;height:300px;overflow-y:auto}
.log-line{margin-bottom:3px;word-break:break-word}
.log-tm{color:#64748b;margin-right:6px}
.log-ok{color:#34d399}
.log-warn{color:#fbbf24}
.log-error{color:#fb7185}
.stats-bar{display:grid;grid-template-columns:repeat(4,1fr);gap:8px;margin-bottom:12px}
.stat{background:var(--surface2);border:1px solid var(--border);border-radius:10px;padding:8px;text-align:center}
.stat small{display:block;font-size:11px;color:var(--tx3)}
.stat b{font-size:16px;font-family:var(--mono)}
.export-grid{display:grid;grid-template-columns:repeat(2,1fr);gap:8px;margin-top:10px}
@media(max-width:520px){.export-grid,.kv-grid,.stats-bar{grid-template-columns:repeat(2,1fr)}}
.modal-mask{position:fixed;inset:0;background:rgba(15,23,42,0.55);display:none;align-items:center;justify-content:center;z-index:50;padding:16px}
.modal-mask.open{display:flex}
.modal{background:var(--surface);border:1px solid var(--border);border-radius:16px;max-width:440px;width:100%;padding:20px;box-shadow:0 24px 60px rgba(0,0,0,0.35)}
.qr-wrap{display:flex;justify-content:center;padding:14px;background:#fff;border-radius:12px;margin:12px 0}
.toast{position:fixed;bottom:20px;left:50%;transform:translateX(-50%);background:#0f172a;color:#fff;padding:10px 16px;border-radius:999px;font-size:13px;font-weight:600;z-index:60;display:none;box-shadow:0 10px 30px rgba(0,0,0,0.28)}
details summary{cursor:pointer;font-weight:600;color:var(--tx2);font-size:13px;margin:8px 0}
a{color:var(--ac);text-decoration:none}
a:hover{text-decoration:underline}
</style>
</head>
<body>
<div class="wrap">
  <div class="topbar">
    <div class="brand">
      <div class="logo">UR</div>
      <div>
        <h1>URHomeProxy 家宽优选代理 <span style="font-size:11px;font-weight:700;padding:2px 7px;border-radius:999px;background:var(--ac-soft);color:var(--ac)">v1.2.0 · HTTPS</span></h1>
        <small>满轮续筛询问 · AI/流媒体解锁检测 · 关键业务省流分流 · 多平台 Webhook · Windows &amp; iOS 全平台直连</small>
      </div>
    </div>
    <div class="top-actions">
      <span id="statusPill" class="pill"><span class="dot"></span><span>待机</span></span>
      <button class="sm" onclick="openQrModal('mobile')">📱 iPhone 手机端扫码</button>
      <button class="sm" onclick="toggleTheme()" id="themeBtn">🌗 主题</button>
    </div>
  </div>

  <div class="grid">
    <!-- Left Column: Account + Country + Hunt Controls -->
    <div>
      <!-- Account Card -->
      <div class="card">
        <div class="card-h">
          <h2>1. URnetwork 账号</h2>
          <span id="accBadge" class="badge">未连接</span>
        </div>

        <div id="accDisconnected">
          <div class="tabs">
            <button class="tab active" onclick="switchAuthTab('password', this)">账号密码</button>
            <button class="tab" onclick="switchAuthTab('code', this)">授权码</button>
            <button class="tab" onclick="switchAuthTab('apikey', this)">API Key</button>
            <button class="tab" onclick="switchAuthTab('guest', this)">访客</button>
          </div>

          <div id="authTab-password">
            <p class="sub" style="margin-top:0">
              使用 <a href="https://ur.io/app" target="_blank">ur.io</a> 邮箱/用户名和密码登录（官方接口 <code>/auth/login-with-password</code>，自动换取长期 API Key）：
            </p>
            <div class="row" style="margin-bottom:8px">
              <input id="pwUserInput" placeholder="邮箱或用户名..." autocomplete="username" />
            </div>
            <div class="row">
              <input id="pwPassInput" type="password" placeholder="密码..." autocomplete="current-password" />
              <button class="primary" onclick="loginWithPassword()">登录</button>
            </div>
            <div style="margin-top:8px">
              <label class="check">
                <input type="checkbox" id="persistPwApiKey" checked />
                <span>自动换取长期 API Key 并使用 Windows DPAPI 本地加密保存</span>
              </label>
            </div>
          </div>

          <div id="authTab-code" style="display:none">
            <p class="sub" style="margin-top:0">
              前往 <a href="https://ur.io/app/account/settings" target="_blank">ur.io 账号设置页</a> 生成一次性授权码并粘贴（免费版即支持）：
            </p>
            <div class="row">
              <input id="authCodeInput" placeholder="粘贴 URnetwork 授权码..." autocomplete="off" />
              <button class="primary" onclick="loginWithCode()">连接账号</button>
            </div>
            <div style="margin-top:8px">
              <label class="check">
                <input type="checkbox" id="persistApiKey" checked />
                <span>自动换取长期 API Key 并使用 Windows DPAPI 本地加密保存</span>
              </label>
            </div>
          </div>

          <div id="authTab-apikey" style="display:none">
            <div class="row">
              <input id="apiKeyInput" type="password" placeholder="粘贴 URnetwork API Key..." autocomplete="off" />
              <button class="primary" onclick="loginWithApiKey()">连接</button>
            </div>
            <div style="margin-top:8px">
              <label class="check">
                <input type="checkbox" id="persistDirectKey" checked />
                <span>本地加密记住此 API Key</span>
              </label>
            </div>
          </div>

          <div id="authTab-guest" style="display:none">
            <p class="sub" style="margin-top:0">尝试一键申请 URnetwork 匿名访客身份（若官方对访客限制代理槽位，建议使用免费账号授权码登录）。</p>
            <button class="primary" onclick="loginAsGuest()">一键开通访客身份</button>
          </div>
        </div>

        <div id="accConnected" style="display:none">
          <div class="row" style="justify-content:space-between">
            <div>
              <b id="accIdentity">-</b>
              <div class="sub" id="accPlanText">-</div>
            </div>
            <div class="row">
              <button class="sm" onclick="refreshBalances()">💧 刷新流量</button>
              <button class="sm" onclick="inspectCurrent()">🔍 检测当前代理</button>
              <button class="sm" onclick="logoutAccount()">清空退出</button>
            </div>
          </div>

          <div id="accountPoolWrap" style="margin-top:10px;padding-top:10px;border-top:1px solid var(--border)">
            <div class="row" style="justify-content:space-between;margin-bottom:6px">
              <span class="sub">多账号池（<b id="accPoolCount">1</b> 个账号 · 并发抽卡提速 / 同时锁多国）</span>
              <div class="row">
                <button class="sm" onclick="autoCreateAccount()">✨ 一键建免费小号</button>
                <button class="sm" onclick="toggleAddAccountBox()">+ 添加账号</button>
              </div>
            </div>
            <div id="accountPoolList" style="display:flex;flex-direction:column;gap:6px"></div>
            <div id="addAccountBox" style="display:none;margin-top:8px;padding:10px;border-radius:10px;background:var(--surface2);border:1px solid var(--border)">
              <div class="row">
                <input id="extraApiKeyInput" type="password" placeholder="粘贴另一个账号的 API Key 或授权码..." autocomplete="off" />
                <button class="sm primary" onclick="addExtraAccount()">加入账号池</button>
              </div>
            </div>
          </div>
        </div>
      </div>

      <!-- Country & Screening Card -->
      <div class="card">
        <div class="card-h">
          <h2>2. 选择国家 &amp; 自动优选家宽</h2>
          <button class="sm" onclick="loadLocations(true)">刷新国家列表</button>
        </div>

        <label class="field">
          <span>快速选择热门国家</span>
          <div class="chips" id="pinnedCountries"></div>
        </label>

        <div class="row stretch">
          <label class="field">
            <span>搜索国家 / 州省 / 城市（如 美国 / California / Los Angeles / Tokyo）</span>
            <div class="row" style="margin-bottom:6px">
              <input id="countrySearch" placeholder="输入中文或英文搜索国家/城市..." oninput="renderCountrySelect()" style="flex:1" />
              <button class="sm" onclick="searchCityLocations()">搜全球城市</button>
            </div>
            <select id="countrySelect" onchange="onCountryChanged()"></select>
          </label>
        </div>

        <label class="field">
          <span>家宽筛选档位</span>
          <div class="chips">
            <span class="chip active" id="preset-std" onclick="applyPreset('standard')">🏠 标准家宽（推荐）</span>
            <span class="chip" id="preset-strict" onclick="applyPreset('strict')">💎 严选原生纯净家宽</span>
            <span class="chip" id="preset-fast" onclick="applyPreset('fast')">⚡ 极速低延迟家宽</span>
          </div>
        </label>

        <details>
          <summary>高级筛选与锁定参数（运营商 / 模式 / 风险分 / 延迟 / 防漂移复测）</summary>
          <div class="row stretch" style="margin-top:8px">
            <label class="field">
              <span>锁定模式</span>
              <select id="modeSelect">
                <option value="fixed">固定住宅节点锁定（推荐 · 流式无限翻页）</option>
                <option value="pro_native">UR Pro 原生独占家宽秒锁（自动回退枚举）</option>
                <option value="random">国家单出口抽卡（window_size=1）</option>
              </select>
            </label>
            <label class="field">
              <span>指定家宽运营商（可选）</span>
              <select id="ispSelect"><option value="">不限（所有家宽运营商）</option></select>
            </label>
          </div>
          <div class="row stretch">
            <label class="field">
              <span>最高风险分 (0-100)</span>
              <input id="fraudMax" type="number" min="0" max="100" value="30" />
            </label>
            <label class="field">
              <span>延迟上限 (ms)</span>
              <input id="latencyMax" type="number" min="300" max="15000" value="3500" />
            </label>
            <label class="field">
              <span>最大尝试次数</span>
              <input id="maxAttempts" type="number" min="1" max="200" value="25" />
            </label>
            <label class="field">
              <span>防漂移复测等待 (秒)</span>
              <input id="confirmWait" type="number" min="0" max="120" value="12" />
            </label>
            <label class="field">
              <span>最低下载速率 (KB/s, 0不限)</span>
              <input id="minSpeedKbps" type="number" min="0" max="50000" value="0" />
            </label>
          </div>
          <div class="row" style="gap:14px;margin-top:4px">
            <label class="check"><input type="checkbox" id="reqRes" checked /> <span>必须真家宽 (IPPure + ip-api + ipwho + proxycheck)</span></label>
            <label class="check"><input type="checkbox" id="reqNative" /> <span>必须原生 IP (非广播)</span></label>
            <label class="check"><input type="checkbox" id="reqCleanBl" checked /> <span>黑名单干净</span></label>
            <label class="check"><input type="checkbox" id="parallelMultiAcc" checked /> <span>多账号并发加速优选</span></label>
            <label class="check"><input type="checkbox" id="skipCached" checked /> <span>跳过历史机房/死节点缓存</span></label>
            <label class="check"><input type="checkbox" id="replaceOld" checked /> <span>自动替换旧槽位代理</span></label>
            <label class="check"><input type="checkbox" id="autoConnect" checked /> <span>锁定后自动启动本地代理</span></label>
            <label class="check"><input type="checkbox" id="autoSysProxy" checked /> <span>自动开启 Windows 系统代理</span></label>
            <label class="check"><input type="checkbox" id="autoUnlockCheck" /> <span>🎬 锁定后自动检测流媒体 / AI 解锁</span></label>
          </div>
          <div class="row" style="margin-top:8px;justify-content:space-between">
            <span class="sub">节点缓存：<b id="cacheCount">0</b> 条（自动跳过坏节点，保留优质真家宽）</span>
            <button class="sm" onclick="clearCache()">清空坏节点缓存</button>
          </div>
        </details>

        <div class="row stretch" style="margin-top:10px;align-items:flex-end">
          <label class="field" style="margin-bottom:0;flex:1.4">
            <span>满轮未命中策略（解决 25 轮不出节点）</span>
            <select id="onBatchExhausted">
              <option value="ask">⏸ 满轮询问是否继续（推荐）</option>
              <option value="auto">♾ 无限续航直到出节点</option>
              <option value="stop">⏹ 到达上限直接停止</option>
            </select>
          </label>
          <div style="flex:1">
            <div style="font-size:12px;color:var(--tx2);margin-bottom:4px;font-weight:500">每批轮数快捷选择</div>
            <div class="chips" style="margin:0" id="batchQuickChips">
              <span class="chip" onclick="setBatchSize(15, this)">15</span>
              <span class="chip active" onclick="setBatchSize(25, this)">25</span>
              <span class="chip" onclick="setBatchSize(50, this)">50</span>
              <span class="chip" onclick="setBatchSize(100, this)">100</span>
            </div>
          </div>
        </div>

        <details style="margin-top:6px" ontoggle="if(this.open) loadFavorites()">
          <summary>⭐ 家宽收藏夹（<span id="favCountBadge">0</span> 条 · 历史真家宽一键秒回连）</summary>
          <div id="favoritesList" style="margin-top:8px;display:flex;flex-direction:column;gap:6px">
            <div class="sub">暂无收藏节点，每次优选锁定成功后会自动保存。</div>
          </div>
        </details>

        <div id="checkpointBanner" style="display:none;margin-top:12px;padding:12px;border-radius:12px;background:var(--warn-bg);border:1px solid var(--warn-bd)">
          <div style="font-weight:700;color:var(--warn);margin-bottom:4px" id="cpBannerTitle">⏸ 已满轮未命中家宽，已保留候选池等待决定</div>
          <div class="sub" id="cpBannerBody" style="margin-bottom:8px"></div>
          <div class="row" style="gap:6px">
            <button class="primary sm" onclick="submitContinue(true, 25, false, false)">▶ 继续 +25 轮</button>
            <button class="sm" onclick="submitContinue(true, 50, false, false)">▶ 继续 +50 轮</button>
            <button class="sm" id="cpRelaxBtn" onclick="submitContinue(true, 25, false, true)">✨ 放宽条件 +25 轮</button>
            <button class="sm" onclick="submitContinue(true, 25, true, false)">♾ 无限续航</button>
            <button class="danger sm" onclick="submitContinue(false, 0, false, false)">⏹ 停止</button>
          </div>
        </div>

        <div style="margin-top:14px">
          <button id="huntBtn" class="primary big" onclick="toggleHunt()">🚀 一键优选家宽并锁定代理</button>
        </div>

        <div class="stats-bar" style="margin-top:12px">
          <div class="stat"><small>已尝试</small><b id="stAttempts">0</b></div>
          <div class="stat"><small>已淘汰</small><b id="stRejected">0</b></div>
          <div class="stat"><small>候选池</small><b id="stCandidates">-</b></div>
          <div class="stat"><small>已锁定</small><b id="stQualified" style="color:var(--ok)">0</b></div>
        </div>
        <div id="verdictBar" class="badges" style="display:none;margin-top:0"></div>
      </div>
    </div>

    <!-- Right Column: Locked Residential Proxy + Local/System Proxy + iOS Export + Logs -->
    <div>
      <!-- Locked Node & Proxy Control -->
      <div class="card">
        <div class="card-h">
          <h2>3. 已锁定家宽 &amp; 本地代理</h2>
          <span id="driftBadge" class="badge">未连接</span>
        </div>

        <div id="noLockedBox" style="padding:18px 8px;text-align:center;color:var(--tx3)">
          尚未锁定家宽节点。请在左侧连接账号、选择国家并点击「一键优选家宽并锁定代理」。
        </div>

        <div id="lockedBox" style="display:none">
          <div id="killSwitchBanner" style="display:none;margin-bottom:10px;padding:10px 12px;border-radius:10px;background:var(--err-bg);border:1px solid var(--err-bd);color:var(--err)">
            <div class="row" style="justify-content:space-between">
              <b id="killSwitchText">🛡 防泄漏熔断已触发，已阻断代理防止 IP 泄漏</b>
              <button class="sm danger" onclick="resetKillSwitch()">解除熔断</button>
            </div>
          </div>

          <div class="locked-hero">
            <div class="row" style="justify-content:space-between">
              <span class="badge ok" id="lockedTypeTag">✅ 已锁定原生家宽</span>
              <span class="sub" id="lockedMeta">单出口 5/5 · 延迟 -ms</span>
            </div>
            <div class="ip-big" id="lockedIp">-</div>
            <div class="sub" id="lockedGeo">-</div>
            <div class="badges" id="diagBadges"></div>
            <div class="badges" id="unlockBadges" style="display:none;margin-top:6px"></div>
          </div>

          <div id="poolSwitcher" style="display:none;margin-bottom:10px">
            <div class="row" style="justify-content:space-between;margin-bottom:4px">
              <span class="sub">在线多国节点池（点击切换出口 · 导出自动聚合全部节点）：</span>
              <button class="sm" id="poolHealthBtn" onclick="checkPoolHealth()">🩺 批量测活</button>
            </div>
            <div class="chips" id="poolChips" style="margin:0"></div>
          </div>

          <div class="kv-grid">
            <div class="kv"><small>本地代理地址 (HTTP + SOCKS5)</small><b id="localProxyAddr">-</b></div>
            <div class="kv"><small>实时速率 / 活跃连接</small><b id="trafficStats">-</b></div>
          </div>

          <div class="row" style="margin-top:12px">
            <button id="sysProxyBtn" class="ok" style="flex:1" onclick="toggleSystemProxy(false)">开启 Windows 系统代理</button>
            <button class="sm" onclick="runUnlockCheck()" id="unlockBtn">🎬 解锁检测</button>
            <button class="sm" onclick="runSpeedTest()" id="speedBtn">⚡ 一键测速</button>
            <button class="sm" onclick="disconnectProxy()">断开代理</button>
          </div>

          <details style="margin-top:10px">
            <summary>代理端口 / 分流模式 / 防泄漏 / Webhook 推送 / 局域网共享</summary>
            <div class="row stretch" style="margin-top:8px">
              <label class="field">
                <span>本地监听端口</span>
                <input id="prefProxyPort" type="number" value="__PROXY_PORT__" />
              </label>
              <label class="field">
                <span>分流模式</span>
                <select id="prefRoutingMode">
                  <option value="smart">智能分流（国内/局域网直连，海外走家宽）</option>
                  <option value="focused">关键业务分流（仅 AI / 社媒 / 跨境电商走家宽，最省流量）</option>
                  <option value="global">全局家宽（所有非局域网流量走家宽）</option>
                </select>
              </label>
            </div>
            <label class="field">
              <span>关键业务分流自定义走家宽域名（逗号分隔，仅 focused 模式生效）</span>
              <input id="prefProxyDomains" placeholder="example.ai, myshop.com" />
            </label>
            <label class="field">
              <span>前置代理（Bootstrap Proxy，解决直连官方 API 超时，可选）</span>
              <input id="prefBootstrapProxy" placeholder="如 http://127.0.0.1:7890" />
            </label>
            <label class="field">
              <span>额外直连域名（逗号分隔，可选）</span>
              <input id="prefBypassDomains" placeholder="example.com, internal.corp" />
            </label>
            <label class="field">
              <span>proxycheck.io API Key（可选，不填每天免费约 100 次）</span>
              <input id="prefPcKey" type="password" placeholder="可选填写以提升每日查询配额" />
            </label>
            <label class="field">
              <span>Webhook 推送地址（支持 Telegram / Discord / Bark / 钉钉 / 飞书 / 企业微信 / 通用 JSON）</span>
              <div class="row">
                <input id="prefWebhookUrl" placeholder="https://api.day.app/xxx 或 Telegram/Discord/钉钉 Webhook" style="flex:1" />
                <button class="sm" onclick="testWebhook()">🔔 测试推送</button>
              </div>
            </label>
            <div class="row" style="gap:14px;margin-top:4px">
              <label class="check"><input type="checkbox" id="prefNotifyLock" checked /> <span>锁定家宽通知</span></label>
              <label class="check"><input type="checkbox" id="prefNotifyCheckpoint" checked /> <span>满轮暂停通知</span></label>
              <label class="check"><input type="checkbox" id="prefNotifyAlert" checked /> <span>熔断/漂移告警</span></label>
            </div>
            <div class="row" style="gap:14px;margin-top:6px">
              <label class="check"><input type="checkbox" id="prefKillSwitch" checked /> <span>防泄漏保护 (Kill Switch：漂移/掉线立即断网)</span></label>
              <label class="check"><input type="checkbox" id="prefAutoHeal" checked /> <span>掉线后台自动自愈重绑/同档重筛</span></label>
              <label class="check"><input type="checkbox" id="prefLanShare" /> <span>允许局域网设备（iPhone）直连</span></label>
            </div>
            <div class="row" style="justify-content:flex-end;margin-top:8px">
              <button class="sm primary" onclick="saveProxySettings()">保存设置</button>
            </div>
          </details>

          <!-- iOS & Multi-client Export -->
          <div style="margin-top:14px;padding-top:12px;border-top:1px solid var(--border)">
            <div class="card-h" style="margin-bottom:6px">
              <h2 style="font-size:14px">📱 iPhone / 多客户端一键导入</h2>
              <button class="sm" onclick="openQrModal('shadowrocket')">扫码导入</button>
            </div>
            <div class="export-grid">
              <button class="primary sm" onclick="openShadowrocket()">🚀 小火箭 HTTPS 一键/扫码</button>
              <button class="sm" onclick="openQrModal('sr_sub')">📦 小火箭订阅扫码</button>
              <button class="sm" onclick="openStashOrClash()">⚡ Stash / Clash 导入</button>
              <button class="sm" onclick="openWifiGuideModal()">📶 iPhone Wi-Fi / PAC</button>
              <button class="sm" onclick="copyExport('shadowrocket_uri')">📋 复制小火箭节点</button>
              <button class="sm" onclick="copyExport('https_url')">📋 复制 HTTPS 代理</button>
              <button class="sm" onclick="if(confirm('HTTP 代理认证信息未经 TLS 加密，确认复制？')) copyExport('http_url')">兼容模式 · 复制 HTTP</button>
              <button class="sm" onclick="copyExport('clash_yaml')">📋 复制 Clash YAML</button>
              <button class="sm" onclick="copyExport('surge_line')">📋 复制 Surge 节点</button>
              <button class="sm" onclick="copyExport('loon_line')">📋 复制 Loon 节点</button>
              <button class="sm" onclick="copyExport('qx_line')">📋 复制 Quantumult X</button>
              <button class="sm" onclick="downloadSub('clash.yaml')">⬇ 下载 Clash YAML</button>
              <button class="sm" onclick="downloadSub('shadowrocket.txt')">⬇ 下载 Base64 订阅</button>
            </div>
          </div>
        </div>
      </div>

      <!-- Live Logs Card -->
      <div class="card">
        <div class="card-h">
          <h2>4. 实时检测与优选日志</h2>
          <button class="sm" onclick="clearLogView()">清屏</button>
        </div>
        <div id="logBox" class="logbox"></div>
      </div>
    </div>
  </div>
</div>

<!-- QR Code Modal -->
<div id="qrModal" class="modal-mask" onclick="if(event.target===this)closeQrModal()">
  <div class="modal">
    <div class="card-h">
      <h2 id="qrTitle">扫码连接</h2>
      <button class="sm" onclick="closeQrModal()">关闭</button>
    </div>
    <div class="tabs" id="qrTabs" style="margin-bottom:10px">
      <button class="tab" data-qrmode="shadowrocket" onclick="openQrModal('shadowrocket')">小火箭节点</button>
      <button class="tab" data-qrmode="sr_sub" onclick="openQrModal('sr_sub')">订阅码</button>
      <button class="tab" data-qrmode="clash_sub" onclick="openQrModal('clash_sub')">Clash/Stash</button>
      <button class="tab" data-qrmode="mobile" onclick="openQrModal('mobile')">控制台</button>
    </div>
    <p id="qrDesc" class="sub" style="margin:0"></p>
    <div class="qr-wrap" id="qrCanvas"></div>
    <textarea id="qrUrlText" readonly rows="3" style="font-family:var(--mono);font-size:11.5px;resize:none"></textarea>
    <div class="row" style="margin-top:10px;justify-content:flex-end">
      <button class="sm" id="qrOpenBtn" style="display:none" onclick="openQrDeepLink()">直接拉起 App</button>
      <button class="primary sm" onclick="copyText(document.getElementById('qrUrlText').value)">复制链接</button>
    </div>
  </div>
</div>

<!-- Checkpoint Continue Modal -->
<div id="checkpointModal" class="modal-mask">
  <div class="modal">
    <div class="card-h">
      <h2 id="cpModalTitle">⏸ 已满轮未命中家宽</h2>
      <button class="sm" onclick="document.getElementById('checkpointModal').classList.remove('open')">稍后处理</button>
    </div>
    <p id="cpModalDesc" class="sub" style="margin:0 0 10px"></p>
    <div id="cpModalVerdicts" class="badges" style="margin-bottom:12px"></div>
    <div id="cpModalRelaxHint" class="sub" style="display:none;margin-bottom:12px;padding:8px 10px;border-radius:9px;background:var(--surface2);border:1px solid var(--border)"></div>
    <div style="display:flex;flex-direction:column;gap:8px">
      <button class="primary" onclick="submitContinue(true, 25, false, false)">▶ 继续优选 +25 轮（保留候选池）</button>
      <button onclick="submitContinue(true, 50, false, false)">▶ 继续优选 +50 轮</button>
      <button id="cpModalRelaxBtn" onclick="submitContinue(true, 25, false, true)">✨ 智能放宽条件并继续 +25 轮</button>
      <button onclick="submitContinue(true, 25, true, false)">♾ 切换无限续航直到命中</button>
      <button class="danger" onclick="submitContinue(false, 0, false, false)">⏹ 停止优选</button>
    </div>
  </div>
</div>

<!-- Manual Copy / Wi-Fi PAC Modal -->
<div id="infoModal" class="modal-mask" onclick="if(event.target===this)closeInfoModal()">
  <div class="modal">
    <div class="card-h">
      <h2 id="infoTitle">提示</h2>
      <button class="sm" onclick="closeInfoModal()">关闭</button>
    </div>
    <div id="infoBody" class="sub" style="margin-bottom:10px;white-space:pre-wrap"></div>
    <textarea id="infoText" readonly rows="5" style="font-family:var(--mono);font-size:12px"></textarea>
    <div class="row" style="margin-top:10px;justify-content:flex-end">
      <button class="primary sm" onclick="selectInfoText()">全选文本</button>
      <button class="sm" onclick="copyText(document.getElementById('infoText').value)">尝试复制</button>
    </div>
  </div>
</div>

<div id="toast" class="toast"></div>

<script>
const API_TOKEN = "__API_TOKEN__";
let appState = null;
let countriesData = [];
let ispMap = {};
let exportsCache = null;
let lastExportNodeId = null;
let currentQrDeepLink = '';
let lastCheckpointKey = '';
let poolHealthMap = {};

function playSoftChime(){
  try{
    const Ctx = window.AudioContext || window.webkitAudioContext;
    if(!Ctx) return;
    const ctx = new Ctx();
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = 'sine';
    osc.frequency.setValueAtTime(587.33, ctx.currentTime);
    osc.frequency.exponentialRampToValueAtTime(880, ctx.currentTime + 0.16);
    gain.gain.setValueAtTime(0.06, ctx.currentTime);
    gain.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + 0.45);
    osc.connect(gain); gain.connect(ctx.destination);
    osc.start(); osc.stop(ctx.currentTime + 0.46);
  }catch{}
}

function setBatchSize(n, el){
  document.getElementById('maxAttempts').value = n;
  document.querySelectorAll('#batchQuickChips .chip').forEach(c => c.classList.remove('active'));
  if(el) el.classList.add('active');
}

async function submitContinue(shouldContinue, extraRounds, unlimited, relax){
  document.getElementById('checkpointModal').classList.remove('open');
  try{
    await api('/api/hunt/continue','POST',{
      continue: shouldContinue,
      extra_rounds: extraRounds || 25,
      unlimited: !!unlimited,
      relax: !!relax
    });
    toast(shouldContinue ? (unlimited ? '已切换无限续航继续优选' : `继续优选 +${extraRounds} 轮`) : '已停止优选');
    await refreshState();
  }catch(e){ toast('操作失败：' + e.message); }
}

async function runUnlockCheck(){
  const btn = document.getElementById('unlockBtn');
  btn.disabled = true; btn.textContent = '检测中…';
  try{
    const res = await api('/api/proxy/unlock-check','POST',{});
    const okCount = (res.unlocks || []).filter(x => x.status === 'unlocked').length;
    toast(`解锁检测完成：${okCount}/${(res.unlocks || []).length} 项完整解锁`);
    await refreshState();
  }catch(e){ toast('解锁检测失败：' + e.message); }
  finally { btn.disabled = false; btn.textContent = '🎬 解锁检测'; }
}

async function checkPoolHealth(){
  const btn = document.getElementById('poolHealthBtn');
  btn.disabled = true; btn.textContent = '测活中…';
  try{
    const res = await api('/api/pool/health','POST',{});
    poolHealthMap = {};
    for(const item of (res.items || [])) poolHealthMap[item.id] = item;
    toast(`已完成 ${(res.items || []).length} 个节点批量测活`);
    if(appState) renderState(appState);
  }catch(e){ toast('批量测活失败：' + e.message); }
  finally { btn.disabled = false; btn.textContent = '🩺 批量测活'; }
}

async function testWebhook(){
  const url = document.getElementById('prefWebhookUrl').value.trim();
  if(!url) return toast('请先填写 Webhook 地址');
  try{
    const res = await api('/api/notify/test','POST',{ webhook_url: url });
    toast(res.detail || '测试推送已发送');
  }catch(e){ toast('测试失败：' + e.message); }
}

function buildVerdictChips(byVerdict){
  const labels = [
    ['datacenter','机房','warn'],
    ['high_risk','高风险','warn'],
    ['dead','死节点','err'],
    ['unstable','漂移/超速','warn'],
    ['country_mismatch','国家不符',''],
    ['isp_mismatch','运营商不符',''],
    ['blacklist','黑名单','err'],
    ['detector_failed','检测受限','']
  ];
  return labels
    .map(([k, lbl, cls]) => {
      const c = (byVerdict && byVerdict[k]) || 0;
      return c > 0 ? `<span class="badge ${cls}">${lbl} ${c}</span>` : '';
    })
    .filter(Boolean)
    .join('');
}

// Theme
(function initTheme(){
  const saved = localStorage.getItem('ur_theme');
  const dark = saved ? saved === 'dark' : window.matchMedia('(prefers-color-scheme: dark)').matches;
  document.documentElement.setAttribute('data-theme', dark ? 'dark' : 'light');
})();
function toggleTheme(){
  const cur = document.documentElement.getAttribute('data-theme');
  const next = cur === 'dark' ? 'light' : 'dark';
  document.documentElement.setAttribute('data-theme', next);
  localStorage.setItem('ur_theme', next);
}

function toast(msg){
  const el = document.getElementById('toast');
  el.textContent = msg;
  el.style.display = 'block';
  clearTimeout(toast._t);
  toast._t = setTimeout(()=>{ el.style.display = 'none'; }, 2800);
}

async function api(path, method='GET', body=null){
  const opts = { method, headers: { 'X-UR-Token': API_TOKEN } };
  if(body !== null){
    opts.headers['Content-Type'] = 'application/json';
    opts.body = JSON.stringify(body);
  }
  const resp = await fetch(path, opts);
  const data = await resp.json().catch(()=>({}));
  if(!resp.ok) throw new Error(data.error || ('HTTP ' + resp.status));
  return data;
}

function flagEmoji(code){
  if(!code || code.length !== 2) return '🌐';
  return String.fromCodePoint(...[...code.toUpperCase()].map(c => 127397 + c.charCodeAt(0)));
}

function formatBytes(b){
  if(!b) return '0 B';
  const u = ['B','KB','MB','GB'];
  let i=0, v=b;
  while(v>=1024 && i<u.length-1){ v/=1024; i++; }
  return v.toFixed(i?1:0) + ' ' + u[i];
}

function switchAuthTab(tab, btn){
  ['password','code','apikey','guest'].forEach(t => document.getElementById('authTab-'+t).style.display = t===tab ? 'block' : 'none');
  document.querySelectorAll('#accDisconnected .tab').forEach(b => b.classList.remove('active'));
  btn.classList.add('active');
}

async function loginWithPassword(){
  const user_auth = document.getElementById('pwUserInput').value.trim();
  const password = document.getElementById('pwPassInput').value;
  const persist = document.getElementById('persistPwApiKey').checked;
  if(!user_auth || !password) return toast('请输入账号和密码');
  try{
    await api('/api/auth/password-login','POST',{ user_auth, password, persist_as_api_key: persist });
    document.getElementById('pwPassInput').value = '';
    toast('URnetwork 账号已连接');
    await refreshState();
  }catch(e){ toast('登录失败：' + e.message); }
}

async function loginWithCode(){
  const code = document.getElementById('authCodeInput').value.trim();
  const persist = document.getElementById('persistApiKey').checked;
  if(!code) return toast('请先粘贴授权码');
  try{
    await api('/api/auth/code-login','POST',{ auth_code: code, persist_as_api_key: persist });
    document.getElementById('authCodeInput').value = '';
    toast('URnetwork 账号已连接');
    await refreshState();
  }catch(e){ toast('登录失败：' + e.message); }
}

async function loginWithApiKey(){
  const key = document.getElementById('apiKeyInput').value.trim();
  const persist = document.getElementById('persistDirectKey').checked;
  if(!key) return toast('请粘贴 API Key');
  try{
    await api('/api/auth/api-key','POST',{ api_key: key, persist });
    document.getElementById('apiKeyInput').value = '';
    toast('API Key 已连接');
    await refreshState();
  }catch(e){ toast('连接失败：' + e.message); }
}

async function loginAsGuest(){
  try{
    await api('/api/auth/guest','POST',{});
    toast('访客身份已开通');
    await refreshState();
  }catch(e){ toast('访客开通失败：' + e.message); }
}

async function logoutAccount(){
  if(!confirm('确认退出当前账号并关闭本地代理？')) return;
  await api('/api/auth/logout','POST',{});
  toast('已安全退出');
  await refreshState();
}

async function inspectCurrent(){
  toast('正在无损检测当前代理...');
  try{
    const res = await api('/api/inspect','POST',{});
    if(!res.found) return toast(res.message || '当前没有活跃代理');
    toast(res.passed ? '当前代理已通过家宽检测并锁定！' : '当前代理未达家宽标准：' + (res.eval?.reason || ''));
    await refreshState();
  }catch(e){ toast('检测失败：' + e.message); }
}

async function loadLocations(force=false){
  try{
    const data = await api('/api/locations');
    countriesData = data.countries || [];
    ispMap = data.isps || {};
    renderPinnedCountries();
    renderCountrySelect();
    onCountryChanged();
    if(force) toast(`已刷新 ${countriesData.length} 个国家`);
  }catch(e){
    toast('加载国家列表失败：' + e.message);
  }
}

function renderPinnedCountries(){
  const box = document.getElementById('pinnedCountries');
  const pinned = countriesData.filter(c => c.pinned);
  box.innerHTML = pinned.map(c =>
    `<span class="chip" data-cc="${c.country_code}" onclick="selectCountryCode('${c.country_code}')">${flagEmoji(c.country_code)} ${c.chinese_name} (${c.provider_count})</span>`
  ).join('');
  highlightPinned();
}

function selectCountryCode(code){
  document.getElementById('countrySearch').value = '';
  renderCountrySelect();
  const sel = document.getElementById('countrySelect');
  const match = countriesData.find(c => c.country_code === code);
  if(match){
    sel.value = match.location_id;
    onCountryChanged();
  }
}

function highlightPinned(){
  const selId = document.getElementById('countrySelect').value;
  const cur = countriesData.find(c => c.location_id === selId);
  document.querySelectorAll('#pinnedCountries .chip').forEach(el => {
    el.classList.toggle('active', cur && el.dataset.cc === cur.country_code);
  });
}

function renderCountrySelect(){
  const q = (document.getElementById('countrySearch').value || '').trim().toLowerCase();
  const sel = document.getElementById('countrySelect');
  const prev = sel.value;
  const list = countriesData.filter(c => !q ||
    c.chinese_name.toLowerCase().includes(q) ||
    c.name.toLowerCase().includes(q) ||
    c.country_code.toLowerCase().includes(q));
  sel.innerHTML = list.map(c =>
    `<option value="${c.location_id}">${flagEmoji(c.country_code)} ${c.chinese_name} (${c.country_code}) · ${c.provider_count} 节点</option>`
  ).join('');
  if(prev && list.some(c => c.location_id === prev)) sel.value = prev;
  else if(list.some(c => c.country_code === 'US')) sel.value = list.find(c => c.country_code === 'US').location_id;
  highlightPinned();
}

function onCountryChanged(){
  highlightPinned();
  const selId = document.getElementById('countrySelect').value;
  const cur = countriesData.find(c => c.location_id === selId);
  const ispSel = document.getElementById('ispSelect');
  const list = (cur && ispMap[cur.country_code]) ? ispMap[cur.country_code] : [];
  ispSel.innerHTML = '<option value="">不限（所有家宽运营商）</option>' +
    list.map(i => `<option value="${i.name}">${i.name}${i.recommended ? ' ★推荐' : ''}</option>`).join('');
}

function applyPreset(name){
  ['std','strict','fast'].forEach(k => document.getElementById('preset-'+k).classList.remove('active'));
  if(name === 'standard'){
    document.getElementById('preset-std').classList.add('active');
    document.getElementById('reqRes').checked = true;
    document.getElementById('reqNative').checked = false;
    document.getElementById('reqCleanBl').checked = true;
    document.getElementById('fraudMax').value = 30;
    document.getElementById('latencyMax').value = 3500;
    document.getElementById('confirmWait').value = 12;
  } else if(name === 'strict'){
    document.getElementById('preset-strict').classList.add('active');
    document.getElementById('reqRes').checked = true;
    document.getElementById('reqNative').checked = true;
    document.getElementById('reqCleanBl').checked = true;
    document.getElementById('fraudMax').value = 20;
    document.getElementById('latencyMax').value = 3000;
    document.getElementById('confirmWait').value = 18;
  } else {
    document.getElementById('preset-fast').classList.add('active');
    document.getElementById('reqRes').checked = true;
    document.getElementById('reqNative').checked = false;
    document.getElementById('reqCleanBl').checked = false;
    document.getElementById('fraudMax').value = 40;
    document.getElementById('latencyMax').value = 1500;
    document.getElementById('confirmWait').value = 6;
  }
}

async function searchCityLocations(){
  const q = (document.getElementById('countrySearch').value || '').trim();
  if(!q) return toast('请先输入城市或州名（如 California / Los Angeles / Tokyo）');
  try{
    const res = await api('/api/locations/search?q=' + encodeURIComponent(q));
    const found = res.locations || [];
    if(!found.length) return toast('未找到匹配的城市/州：' + q);
    const ids = new Set(countriesData.map(x => x.location_id));
    let added = 0;
    for(const item of found){
      if(!ids.has(item.location_id)){ countriesData.push(item); ids.add(item.location_id); added++; }
    }
    renderCountrySelect();
    document.getElementById('countrySelect').value = found[0].location_id;
    onCountryChanged();
    toast(`已找到 ${found.length} 个地区/城市节点（新增 ${added} 项）`);
  }catch(e){ toast('搜索地区失败：' + e.message); }
}

async function autoCreateAccount(){
  toast('正在自动注册免费 URnetwork 小号...');
  try{
    const res = await api('/api/accounts/auto-create','POST',{});
    toast('已自动创建账号：' + (res.created?.name || 'OK'));
    await refreshState();
  }catch(e){ toast('自动建号失败：' + e.message); }
}

function toggleAddAccountBox(){
  const box = document.getElementById('addAccountBox');
  box.style.display = box.style.display === 'none' ? 'block' : 'none';
}

async function addExtraAccount(){
  const val = document.getElementById('extraApiKeyInput').value.trim();
  if(!val) return toast('请粘贴 API Key 或授权码');
  try{
    if(val.startsWith('urn_') || val.length > 80){
      await api('/api/auth/api-key','POST',{ api_key: val, persist: true });
    } else {
      await api('/api/auth/code-login','POST',{ auth_code: val, persist_as_api_key: true });
    }
    document.getElementById('extraApiKeyInput').value = '';
    document.getElementById('addAccountBox').style.display = 'none';
    toast('新账号已加入账号池');
    await refreshState();
  }catch(e){ toast('添加失败：' + e.message); }
}

async function selectAccount(id){
  await api('/api/accounts/select','POST',{ id });
  await refreshState();
}

async function removeAccount(id){
  if(!confirm('确定从账号池移除此账号？')) return;
  await api('/api/accounts/' + encodeURIComponent(id), 'DELETE');
  await refreshState();
}

async function refreshBalances(){
  toast('正在查询账号剩余流量...');
  await api('/api/accounts/balance','POST',{});
  await refreshState();
  toast('流量余额已更新');
}

async function loadFavorites(){
  try{
    const res = await api('/api/favorites');
    const list = res.favorites || [];
    const box = document.getElementById('favoritesList');
    if(!list.length){
      box.innerHTML = '<div class="sub">暂无收藏节点，每次优选锁定成功后会自动保存。</div>';
      return;
    }
    box.innerHTML = list.map(f =>
      `<div class="row" style="justify-content:space-between;padding:7px 9px;border-radius:9px;background:var(--surface2);border:1px solid var(--border)">
        <div style="font-size:12px">
          <b>${flagEmoji(f.country_code)} ${escapeHtml(f.last_ip)}</b> · ${escapeHtml(f.isp || '住宅')}
          <span class="sub">(${escapeHtml(f.purity_tier || '')} · ${f.purity_score}分)</span>
        </div>
        <div class="row">
          <button class="sm primary" onclick="reconnectFav('${escapeHtml(f.provider_client_id)}')">秒回连</button>
          <button class="sm" onclick="removeFav('${escapeHtml(f.provider_client_id)}')">删</button>
        </div>
      </div>`
    ).join('');
  }catch{}
}

async function reconnectFav(pid){
  toast('正在回连收藏家宽...');
  try{
    await api('/api/favorites/reconnect','POST',{ provider_client_id: pid });
    toast('已秒回连收藏家宽！');
    await refreshState();
  }catch(e){ toast('回连失败：' + e.message); }
}

async function removeFav(pid){
  await api('/api/favorites/' + encodeURIComponent(pid),'DELETE');
  await loadFavorites();
  await refreshState();
}

async function activatePoolNode(id){
  await api('/api/pool/activate/' + encodeURIComponent(id),'POST',{});
  toast('已切换当前本地代理出口节点');
  await refreshState();
}

async function runSpeedTest(){
  const btn = document.getElementById('speedBtn');
  btn.disabled = true; btn.textContent = '测速中…';
  try{
    const res = await api('/api/proxy/speedtest','POST',{});
    toast(`实测下载速率：${Math.round(res.speed_kbps)} KB/s (${res.speed_mbps} Mbps)`);
    await refreshState();
  }catch(e){ toast('测速失败：' + e.message); }
  finally { btn.disabled = false; btn.textContent = '⚡ 一键测速'; }
}

async function resetKillSwitch(){
  await api('/api/proxy/killswitch/reset','POST',{});
  toast('已解除防泄漏熔断');
  await refreshState();
}

async function toggleHunt(){
  if(appState && appState.hunting){
    await api('/api/hunt/stop','POST',{});
    toast('正在停止优选...');
    await refreshState();
    return;
  }
  const selId = document.getElementById('countrySelect').value;
  const country = countriesData.find(c => c.location_id === selId);
  if(!country) return toast('请先选择目标国家');
  const ispVal = document.getElementById('ispSelect').value;
  const body = {
    country_location_id: country.location_id,
    country_code: country.country_code,
    country_name: country.chinese_name,
    mode: document.getElementById('modeSelect').value,
    isps: ispVal ? [ispVal] : [],
    require_residential: document.getElementById('reqRes').checked,
    require_native: document.getElementById('reqNative').checked,
    require_clean_blacklist: document.getElementById('reqCleanBl').checked,
    require_not_proxy: true,
    fraud_max: parseInt(document.getElementById('fraudMax').value || '30', 10),
    latency_max_ms: parseInt(document.getElementById('latencyMax').value || '3500', 10),
    max_attempts: parseInt(document.getElementById('maxAttempts').value || '25', 10),
    warmup_seconds: 4,
    confirm_wait_sec: parseInt(document.getElementById('confirmWait').value || '12', 10),
    min_speed_kbps: parseInt(document.getElementById('minSpeedKbps').value || '0', 10),
    parallel_multi_account: document.getElementById('parallelMultiAcc').checked,
    use_pro_native_residential_lock: true,
    skip_cached: document.getElementById('skipCached').checked,
    replace_existing_proxy: document.getElementById('replaceOld').checked,
    auto_connect_proxy: document.getElementById('autoConnect').checked,
    auto_enable_system_proxy: document.getElementById('autoSysProxy').checked,
    auto_unlock_check: document.getElementById('autoUnlockCheck').checked,
    on_batch_exhausted: document.getElementById('onBatchExhausted').value || 'ask'
  };
  try{
    await api('/api/hunt/start','POST', body);
    toast(`开始优选 ${country.chinese_name} 家宽...`);
    await refreshState();
  }catch(e){ toast('启动失败：' + e.message); }
}

async function clearCache(){
  await api('/api/cache/clear','POST',{});
  toast('节点缓存已清空');
  await refreshState();
}

async function toggleSystemProxy(forceTakeover){
  const cur = appState?.proxy_status?.system_proxy_enabled;
  try{
    await api('/api/proxy/system','POST',{ enabled: !cur, force_takeover: forceTakeover });
    toast(!cur ? 'Windows 系统代理已开启' : 'Windows 系统代理已关闭');
    await refreshState();
  }catch(e){
    if(!cur && !forceTakeover && confirm(e.message + '\n\n是否强制接管 Windows 系统代理？')){
      await toggleSystemProxy(true);
    } else {
      toast(e.message);
    }
  }
}

async function disconnectProxy(){
  await api('/api/proxy/disconnect','POST',{});
  toast('已断开本地代理');
  await refreshState();
}

async function saveProxySettings(){
  const domains = (document.getElementById('prefBypassDomains').value || '')
    .split(',').map(s=>s.trim()).filter(Boolean);
  const proxyDomains = (document.getElementById('prefProxyDomains').value || '')
    .split(',').map(s=>s.trim()).filter(Boolean);
  try{
    await api('/api/proxy/settings','POST',{
      proxy_port: parseInt(document.getElementById('prefProxyPort').value || '18790', 10),
      web_port: __WEB_PORT__,
      routing_mode: document.getElementById('prefRoutingMode').value,
      lan_share: document.getElementById('prefLanShare').checked,
      custom_bypass_domains: domains,
      custom_proxy_domains: proxyDomains,
      drift_watchdog_enabled: true,
      drift_check_interval_sec: 180,
      proxycheck_api_key: document.getElementById('prefPcKey').value.trim() || null,
      kill_switch_enabled: document.getElementById('prefKillSwitch').checked,
      auto_heal_enabled: document.getElementById('prefAutoHeal').checked,
      bootstrap_proxy_url: document.getElementById('prefBootstrapProxy').value.trim() || null,
      webhook_url: document.getElementById('prefWebhookUrl').value.trim() || null,
      notify_on_lock: document.getElementById('prefNotifyLock').checked,
      notify_on_checkpoint: document.getElementById('prefNotifyCheckpoint').checked,
      notify_on_alert: document.getElementById('prefNotifyAlert').checked
    });
    toast('设置已保存');
    await refreshState();
  }catch(e){ toast('保存失败：' + e.message); }
}

async function fetchExports(force=false){
  if(!force && exportsCache) return exportsCache;
  exportsCache = await api('/api/export');
  return exportsCache;
}

function prefetchExports(nodeId){
  if(!nodeId){ exportsCache = null; lastExportNodeId = null; return; }
  if(nodeId === lastExportNodeId && exportsCache) return;
  lastExportNodeId = nodeId;
  api('/api/export').then(ex => { exportsCache = ex; }).catch(()=>{});
}

function copyExport(key){
  // Use cached export synchronously so iOS Safari preserves user-gesture clipboard permission!
  if(exportsCache && exportsCache[key]){
    copyText(exportsCache[key]);
    return;
  }
  fetchExports(true).then(ex => {
    const val = ex[key] || '';
    if(!val) return toast('当前格式暂无数据');
    copyText(val);
  }).catch(e => toast('导出失败：' + e.message));
}

function openShadowrocket(){
  const isIos = /iPhone|iPad|iPod/i.test(navigator.userAgent);
  if(isIos && exportsCache?.shadowrocket_deeplink){
    window.location.href = exportsCache.shadowrocket_deeplink;
    return;
  }
  fetchExports(true).then(ex => {
    if(isIos){
      window.location.href = ex.shadowrocket_deeplink;
    } else {
      openQrModal('shadowrocket');
    }
  }).catch(e => toast('生成小火箭链接失败：' + e.message));
}

function openStashOrClash(){
  const isIos = /iPhone|iPad|iPod/i.test(navigator.userAgent);
  if(isIos && exportsCache?.stash_deeplink){
    window.location.href = exportsCache.stash_deeplink;
    return;
  }
  fetchExports(true).then(ex => {
    if(isIos && ex.stash_deeplink){
      window.location.href = ex.stash_deeplink;
    } else {
      openQrModal('clash_sub');
    }
  }).catch(e => toast('生成 Clash/Stash 订阅失败：' + e.message));
}

function downloadSub(file){
  if(!appState?.sub_base) return;
  window.open(appState.sub_base + '/' + file + '?download=1', '_blank');
}

function openWifiGuideModal(){
  const lanProxy = exportsCache?.lan_http_proxy || (appState?.lan_ip ? `${appState.lan_ip}:${appState.preferences.proxy_port}` : `电脑IP:${appState?.preferences?.proxy_port || 18790}`);
  const pacUrl = exportsCache?.pac_url || appState?.pac_url || '';
  const lanOn = !!appState?.preferences?.lan_share;
  document.getElementById('infoTitle').textContent = '📶 iPhone Wi-Fi 代理 / PAC 设置指引';
  document.getElementById('infoBody').textContent =
    (lanOn ? '✅ 已开启局域网共享。' : '⚠ 请先展开上方「代理端口 / 防泄漏保护」勾选「允许局域网设备（iPhone）直连」并保存设置。') +
    '\n普通 iPhone 不支持企业受监管 .mobileconfig 描述文件，请直接在 iPhone：\n' +
    '设置 → Wi-Fi → 当前 Wi-Fi 右侧 ⓘ → 配置代理 → 选「自动」填入下方 PAC 地址，或选「手动」填入服务器和端口：\n' +
    `服务器: ${lanProxy.split(':')[0]}   端口: ${lanProxy.split(':')[1] || 18790}\n` +
    '（如连不上，请检查 Windows 防火墙是否放行 18789 / 18790 端口）';
  document.getElementById('infoText').value = pacUrl || lanProxy;
  document.getElementById('infoModal').classList.add('open');
}

function closeInfoModal(){ document.getElementById('infoModal').classList.remove('open'); }
function selectInfoText(){
  const el = document.getElementById('infoText');
  el.focus(); el.select();
  try { el.setSelectionRange(0, el.value.length); } catch {}
}

function fallbackExecCopy(txt){
  try{
    const ta = document.createElement('textarea');
    ta.value = txt;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.top = '0';
    ta.style.left = '-9999px';
    ta.style.fontSize = '16px';
    ta.contentEditable = 'true';
    ta.readOnly = false;
    document.body.appendChild(ta);
    ta.focus();
    ta.select();
    ta.setSelectionRange(0, txt.length);
    const ok = document.execCommand('copy');
    document.body.removeChild(ta);
    return ok;
  }catch{
    return false;
  }
}

function copyText(txt){
  if(!txt) return toast('没有可复制的内容');
  // Try synchronous execCommand first on non-secure HTTP contexts (e.g. iPhone Safari over LAN)
  if(!window.isSecureContext){
    if(fallbackExecCopy(txt)){
      toast('已复制到剪贴板');
      return;
    }
    document.getElementById('infoTitle').textContent = '请手动长按复制';
    document.getElementById('infoBody').textContent = '当前浏览器限制自动剪贴板写入（HTTP 局域网），请点击「全选文本」后长按复制：';
    document.getElementById('infoText').value = txt;
    document.getElementById('infoModal').classList.add('open');
    setTimeout(selectInfoText, 120);
    return;
  }
  if(navigator.clipboard && navigator.clipboard.writeText){
    navigator.clipboard.writeText(txt).then(()=>{
      toast('已复制到剪贴板');
    }).catch(()=>{
      if(fallbackExecCopy(txt)) toast('已复制到剪贴板');
      else {
        document.getElementById('infoTitle').textContent = '请手动长按复制';
        document.getElementById('infoBody').textContent = '自动复制失败，请全选下方内容后复制：';
        document.getElementById('infoText').value = txt;
        document.getElementById('infoModal').classList.add('open');
        setTimeout(selectInfoText, 120);
      }
    });
  } else if(fallbackExecCopy(txt)){
    toast('已复制到剪贴板');
  } else {
    document.getElementById('infoTitle').textContent = '请手动长按复制';
    document.getElementById('infoBody').textContent = '自动复制失败，请全选下方内容后复制：';
    document.getElementById('infoText').value = txt;
    document.getElementById('infoModal').classList.add('open');
    setTimeout(selectInfoText, 120);
  }
}

function appendLog(ev){
  const box = document.getElementById('logBox');
  const d = new Date(ev.time || Date.now());
  const tm = d.toTimeString().slice(0,8);
  const cls = ev.level === 'ok' ? 'log-ok' : ev.level === 'warn' ? 'log-warn' : ev.level === 'error' ? 'log-error' : '';
  const div = document.createElement('div');
  div.className = 'log-line ' + cls;
  div.innerHTML = `<span class="log-tm">${tm}</span>` + escapeHtml(ev.message || '');
  box.appendChild(div);
  while(box.children.length > 260) box.removeChild(box.firstChild);
  box.scrollTop = box.scrollHeight;
}

function clearLogView(){ document.getElementById('logBox').innerHTML = ''; }
function escapeHtml(s){ return String(s).replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c])); }

function renderState(s){
  appState = s;
  const pill = document.getElementById('statusPill');
  if(s.hunting){
    pill.className = 'pill warn';
    pill.innerHTML = `<span class="dot"></span><span>优选进行中 · 第 ${s.stats.attempts} 次</span>`;
  } else if(s.locked && s.proxy_status.running){
    pill.className = 'pill ok';
    pill.innerHTML = `<span class="dot"></span><span>已锁定 ${s.locked.country_name} 家宽 · ${s.locked.ip}</span>`;
  } else {
    pill.className = 'pill';
    pill.innerHTML = `<span class="dot"></span><span>待机</span>`;
  }

  // Account
  const acc = s.account;
  document.getElementById('accDisconnected').style.display = acc.connected ? 'none' : 'block';
  document.getElementById('accConnected').style.display = acc.connected ? 'block' : 'none';
  const accBadge = document.getElementById('accBadge');
  accBadge.textContent = acc.connected ? (acc.plan_pro ? 'Pro 账号' : '已连接 · 免费版') : '未连接';
  accBadge.className = 'badge ' + (acc.connected ? 'ok' : '');
  if(acc.connected){
    const balStr = acc.balance_available_bytes != null ? ` · 剩余流量 ${formatBytes(acc.balance_available_bytes)}` : '';
    document.getElementById('accIdentity').textContent = acc.email_masked || acc.network_name || ('模式: ' + acc.auth_mode);
    document.getElementById('accPlanText').textContent = `代理槽位：${acc.active_proxy_count}/${acc.slot_limit}${balStr} · ${acc.persist_credentials ? 'DPAPI 已加密保存' : '仅内存临时会话'}`;
  }
  const poolAccs = s.accounts || [];
  document.getElementById('accPoolCount').textContent = poolAccs.length;
  document.getElementById('accountPoolList').innerHTML = poolAccs.map(a => {
    const b = a.balance_available_bytes != null ? formatBytes(a.balance_available_bytes) : '未查';
    const lk = a.locked_ip ? ` · 锁 ${a.locked_ip}` : '';
    return `<div class="row" style="justify-content:space-between;padding:6px 9px;border-radius:9px;background:var(--surface2);border:1px solid ${a.is_current ? 'var(--ac)' : 'var(--border)'}">
      <div style="font-size:12px">
        <b>${escapeHtml(a.name)}</b> ${a.plan_pro ? '<span class="badge ok">Pro</span>' : ''} ${a.is_current ? '<span class="badge">当前</span>' : ''}
        <span class="sub">剩余 ${b}${escapeHtml(lk)}</span>
      </div>
      <div class="row">
        ${a.is_current ? '' : `<button class="sm" onclick="selectAccount('${escapeHtml(a.id)}')">切换</button>`}
        <button class="sm" onclick="removeAccount('${escapeHtml(a.id)}')">删</button>
      </div>
    </div>`;
  }).join('');
  document.getElementById('favCountBadge').textContent = s.favorites_count || 0;

  // Hunt button & stats
  const hBtn = document.getElementById('huntBtn');
  if(s.hunting){
    hBtn.className = 'danger big';
    hBtn.textContent = '⏹ 停止优选并清理未确认节点';
  } else {
    hBtn.className = 'primary big';
    hBtn.textContent = '🚀 一键优选家宽并锁定代理';
  }
  document.getElementById('stAttempts').textContent = s.stats.attempts;
  document.getElementById('stRejected').textContent = s.stats.rejected;
  document.getElementById('stCandidates').textContent = s.stats.candidates_total || '-';
  document.getElementById('stQualified').textContent = s.stats.qualified;
  document.getElementById('cacheCount').textContent = s.cache_count;

  const vBar = document.getElementById('verdictBar');
  const vHtml = buildVerdictChips(s.stats.by_verdict);
  if(s.stats.rejected > 0 && vHtml){
    vBar.style.display = 'flex';
    vBar.innerHTML = vHtml;
  } else {
    vBar.style.display = 'none';
  }

  // Batch Checkpoint UI (25 rounds pause prompt)
  const cpBanner = document.getElementById('checkpointBanner');
  const cpModal = document.getElementById('checkpointModal');
  if(s.awaiting_continue && s.checkpoint){
    const cp = s.checkpoint;
    cpBanner.style.display = 'block';
    document.getElementById('cpBannerTitle').textContent = `⏸ 已尝试 ${cp.attempts} 轮未命中家宽，已暂停保留候选池`;
    document.getElementById('cpBannerBody').textContent = `已扫描 ${cp.total_scanned} 个节点（池内剩余 ${cp.candidates_remaining} 个） · ${cp.summary}`;
    document.getElementById('cpRelaxBtn').style.display = cp.can_relax ? 'inline-flex' : 'none';
    if(cp.can_relax) document.getElementById('cpRelaxBtn').textContent = `✨ 放宽条件 +${cp.batch_size || 25} 轮`;

    const key = `${cp.attempts}:${cp.current_limit}`;
    if(key !== lastCheckpointKey){
      lastCheckpointKey = key;
      document.getElementById('cpModalTitle').textContent = `⏸ 已尝试 ${cp.attempts} 轮仍未出节点`;
      document.getElementById('cpModalDesc').textContent = `已扫描 ${cp.total_scanned} 个候选节点，队列中还剩 ${cp.candidates_remaining} 个未测试节点。选择继续将无缝衔接现有候选池，不会重复扫描。`;
      document.getElementById('cpModalVerdicts').innerHTML = buildVerdictChips(cp.by_verdict);
      const rh = document.getElementById('cpModalRelaxHint');
      const rb = document.getElementById('cpModalRelaxBtn');
      if(cp.can_relax){
        rh.style.display = 'block';
        rh.textContent = '✨ 智能放宽将自动调整：' + (cp.relax_description || '');
        rb.style.display = 'inline-flex';
      } else {
        rh.style.display = 'none';
        rb.style.display = 'none';
      }
      cpModal.classList.add('open');
      playSoftChime();
    }
  } else {
    cpBanner.style.display = 'none';
    if(!s.awaiting_continue) lastCheckpointKey = '';
  }

  // Preferences sync (only when not focused)
  if(document.activeElement?.id !== 'prefProxyPort') document.getElementById('prefProxyPort').value = s.preferences.proxy_port;
  if(document.activeElement?.id !== 'prefRoutingMode') document.getElementById('prefRoutingMode').value = s.preferences.routing_mode;
  if(document.activeElement?.id !== 'prefBootstrapProxy') document.getElementById('prefBootstrapProxy').value = s.preferences.bootstrap_proxy_url || '';
  if(document.activeElement?.id !== 'prefBypassDomains') document.getElementById('prefBypassDomains').value = (s.preferences.custom_bypass_domains || []).join(', ');
  if(document.activeElement?.id !== 'prefProxyDomains') document.getElementById('prefProxyDomains').value = (s.preferences.custom_proxy_domains || []).join(', ');
  if(document.activeElement?.id !== 'prefWebhookUrl') document.getElementById('prefWebhookUrl').value = s.preferences.webhook_url || '';
  document.getElementById('prefLanShare').checked = !!s.preferences.lan_share;
  document.getElementById('prefKillSwitch').checked = s.preferences.kill_switch_enabled !== false;
  document.getElementById('prefAutoHeal').checked = s.preferences.auto_heal_enabled !== false;
  document.getElementById('prefNotifyLock').checked = s.preferences.notify_on_lock !== false;
  document.getElementById('prefNotifyCheckpoint').checked = s.preferences.notify_on_checkpoint !== false;
  document.getElementById('prefNotifyAlert').checked = s.preferences.notify_on_alert !== false;

  // Locked card
  const locked = s.locked;
  const ps = s.proxy_status;
  document.getElementById('noLockedBox').style.display = locked ? 'none' : 'block';
  document.getElementById('lockedBox').style.display = locked ? 'block' : 'none';

  const db = document.getElementById('driftBadge');
  if(!locked){
    prefetchExports(null);
    db.textContent = '未连接'; db.className = 'badge';
  } else if(ps.drift_status && ps.drift_status.startsWith('drifted:')){
    db.textContent = '⚠ 出口漂移'; db.className = 'badge err';
  } else if(ps.running){
    db.textContent = ps.system_proxy_enabled ? '🟢 系统代理生效中' : '🟢 本地代理运行中';
    db.className = 'badge ok';
  } else {
    db.textContent = '已锁定（代理未启）'; db.className = 'badge warn';
  }

  if(locked){
    prefetchExports(locked.id);
    const ksBanner = document.getElementById('killSwitchBanner');
    ksBanner.style.display = (ps.kill_switch_enabled && ps.kill_switch_tripped) ? 'block' : 'none';
    if(ps.kill_switch_reason) document.getElementById('killSwitchText').textContent = '🛡 防泄漏熔断已触发：' + ps.kill_switch_reason;

    document.getElementById('lockedTypeTag').textContent = locked.purity_tier || (locked.is_native === true ? '✅ 已锁定原生住宅家宽' : '✅ 已锁定住宅家宽');
    const spd = locked.speed_kbps != null ? ` · ${Math.round(locked.speed_kbps)} KB/s` : '';
    document.getElementById('lockedMeta').textContent =
      `单出口 ${locked.single_exit_probes} · 纯净度 ${locked.purity_score}/100 · ${Math.round(locked.latency_ms)}ms${spd}`;
    document.getElementById('lockedIp').textContent = locked.ip;
    document.getElementById('lockedGeo').textContent =
      `${flagEmoji(locked.country_code)} ${locked.country_name} ${locked.region || ''} ${locked.city || ''} · ${locked.isp || locked.org || '住宅宽带'} ${locked.asn || ''}`;

    const poolNodes = s.pool || [];
    const poolWrap = document.getElementById('poolSwitcher');
    if(poolNodes.length > 1){
      poolWrap.style.display = 'block';
      document.getElementById('poolChips').innerHTML = poolNodes.map(n => {
        const h = poolHealthMap[n.id];
        const hTag = h ? (h.status === 'ok' ? ` · ✓ ${Math.round(h.latency_ms)}ms` : h.status === 'drifted' ? ' · ⚠ 漂移' : ' · ✕ 离线') : '';
        return `<span class="chip ${n.id === locked.id ? 'active' : ''}" onclick="activatePoolNode('${escapeHtml(n.id)}')">${flagEmoji(n.country_code)} ${n.country_name} · ${escapeHtml(n.ip)}${hTag}</span>`;
      }).join('');
    } else {
      poolWrap.style.display = 'none';
    }

    const diag = locked.diagnostics || {};
    const badges = [];
    if(diag.ippure_residential === true) badges.push(`<span class="badge ok">IPPure 家宽 ✓</span>`);
    if(diag.ippure_broadcast === false) badges.push(`<span class="badge ok">原生 IP ✓</span>`);
    if(diag.ippure_fraud_score != null) badges.push(`<span class="badge">IPPure 风险 ${diag.ippure_fraud_score}</span>`);
    if(diag.proxycheck_type) badges.push(`<span class="badge ok">proxycheck: ${diag.proxycheck_type}</span>`);
    if(diag.scamalytics_score != null) badges.push(`<span class="badge">Scamalytics ${diag.scamalytics_score}</span>`);
    if(diag.rdap_port43) badges.push(`<span class="badge">RIR ${diag.rdap_port43}</span>`);
    document.getElementById('diagBadges').innerHTML = badges.join('');

    const uBox = document.getElementById('unlockBadges');
    const unlocks = locked.unlocks || [];
    if(unlocks.length > 0){
      uBox.style.display = 'flex';
      uBox.innerHTML = unlocks.map(u => {
        const cls = u.status === 'unlocked' ? 'ok' : (u.status === 'originals_only' ? 'warn' : (u.status === 'blocked' ? 'err' : ''));
        const icon = u.status === 'unlocked' ? '✓' : (u.status === 'originals_only' ? '◐' : (u.status === 'blocked' ? '✕' : '?'));
        return `<span class="badge ${cls}" title="${escapeHtml(u.summary)}">${escapeHtml(u.service)} ${icon}${u.region ? ' ' + escapeHtml(u.region) : ''}</span>`;
      }).join('');
    } else {
      uBox.style.display = 'none';
    }

    document.getElementById('localProxyAddr').textContent = ps.running
      ? `${ps.bind_address}:${ps.port}`
      : '未启动';
    document.getElementById('trafficStats').textContent =
      `↓ ${formatBytes(ps.speed_down_bps)}/s · ↑ ${formatBytes(ps.speed_up_bps)}/s · ${ps.active_connections} 连接`;

    const sysBtn = document.getElementById('sysProxyBtn');
    if(ps.system_proxy_enabled){
      sysBtn.className = 'danger';
      sysBtn.textContent = '关闭 Windows 系统代理';
    } else {
      sysBtn.className = 'ok';
      sysBtn.textContent = '开启 Windows 系统代理（立即生效）';
    }
  }
}

async function refreshState(){
  try{
    const s = await api('/api/state');
    renderState(s);
  }catch(e){}
}

// SSE Connection
function connectSse(){
  const es = new EventSource('/api/events?token=' + encodeURIComponent(API_TOKEN));
  es.onmessage = (e) => {
    try{
      const ev = JSON.parse(e.data);
      appendLog(ev);
      if(['hunt_started','hunt_succeeded','hunt_stopped','hunt_error','hunt_exhausted','hunt_checkpoint','hunt_continued','attempt_rejected','proxy','auth','state','drift','unlock'].includes(ev.type)){
        refreshState();
      }
    }catch{}
  };
  es.onerror = () => {
    es.close();
    setTimeout(connectSse, 3000);
  };
}

// Minimal Pure-JS Offline QR Matrix (Byte mode, QR v1-v20, ECC-L, up to 858 bytes)
const QR = (function(){
  const EXP=new Uint8Array(512), LOG=new Uint8Array(256);
  for(let i=0,x=1;i<255;i++){ EXP[i]=x; LOG[x]=i; x=(x<<1)^(x>=128?0x11d:0); }
  for(let i=255;i<512;i++) EXP[i]=EXP[i-255];
  function mul(a,b){ return a&&b ? EXP[LOG[a]+LOG[b]] : 0; }
  function polyMul(p,q){ const r=new Uint8Array(p.length+q.length-1); for(let i=0;i<p.length;i++)for(let j=0;j<q.length;j++)r[i+j]^=mul(p[i],q[j]); return r; }
  function rsGen(n){ let p=new Uint8Array([1]); for(let i=0;i<n;i++) p=polyMul(p,new Uint8Array([1,EXP[i]])); return p; }
  function rsEcc(data, ecLen){
    const gen = rsGen(ecLen), msg = new Uint8Array(data.length + ecLen); msg.set(data);
    for(let i=0;i<data.length;i++){ const c=msg[i]; if(c) for(let j=0;j<gen.length;j++) msg[i+j]^=mul(gen[j],c); }
    return msg.slice(data.length);
  }
  // [ver]: [totalCodewords, ecPerBlock, blocksG1, dataG1, blocksG2, dataG2, alignPos]
  const V = {
    1:[26,7,1,19,0,0,[]], 2:[44,10,1,34,0,0,[6,18]], 3:[70,15,1,55,0,0,[6,22]],
    4:[100,20,1,80,0,0,[6,26]], 5:[134,26,1,108,0,0,[6,30]], 6:[172,18,2,68,0,0,[6,34]],
    7:[196,20,2,78,0,0,[6,22,38]], 8:[242,24,2,97,0,0,[6,24,42]], 9:[292,30,2,116,0,0,[6,26,46]],
    10:[346,18,2,68,2,69,[6,28,50]], 11:[404,20,4,81,0,0,[6,30,54]], 12:[466,24,2,92,2,93,[6,32,58]],
    13:[532,26,4,107,0,0,[6,34,62]], 14:[581,30,3,115,1,116,[6,26,46,66]], 15:[655,22,5,87,1,88,[6,26,48,70]],
    16:[733,24,5,98,1,99,[6,26,50,74]], 17:[815,28,1,107,5,108,[6,30,54,78]], 18:[901,30,5,120,1,121,[6,30,56,82]],
    19:[991,28,3,113,4,114,[6,30,58,86]], 20:[1085,28,3,107,5,108,[6,34,62,90]]
  };
  function encode(text){
    const bytes = new TextEncoder().encode(text);
    let ver = 1;
    while(ver <= 20){
      const cap = V[ver][2]*V[ver][3] + V[ver][4]*V[ver][5];
      const hdrBytes = ver < 10 ? 2 : 3;
      if(bytes.length + hdrBytes <= cap) break;
      ver++;
    }
    if(ver > 20) return null;
    const [, ecPer, b1, d1, b2, d2, align] = V[ver];
    const cap = b1*d1 + b2*d2;
    const bits = [];
    const push = (val, len) => { for(let i=len-1;i>=0;i--) bits.push((val>>i)&1); };
    push(0b0100, 4);
    push(bytes.length, ver < 10 ? 8 : 16);
    bytes.forEach(b => push(b, 8));
    push(0, Math.min(4, cap*8 - bits.length));
    while(bits.length % 8) bits.push(0);
    const cw = [];
    for(let i=0;i<bits.length;i+=8){ let v=0; for(let j=0;j<8;j++) v=(v<<1)|bits[i+j]; cw.push(v); }
    for(let i=0; cw.length < cap; i++) cw.push(i%2===0 ? 0xEC : 0x11);
    const blocks=[], ecs=[];
    let off=0;
    for(let i=0;i<b1;i++){ const sl=new Uint8Array(cw.slice(off,off+d1)); off+=d1; blocks.push(sl); ecs.push(rsEcc(sl,ecPer)); }
    for(let i=0;i<b2;i++){ const sl=new Uint8Array(cw.slice(off,off+d2)); off+=d2; blocks.push(sl); ecs.push(rsEcc(sl,ecPer)); }
    const stream=[];
    const maxD = Math.max(d1,d2);
    for(let i=0;i<maxD;i++) blocks.forEach(b=>{ if(i<b.length) stream.push(b[i]); });
    for(let i=0;i<ecPer;i++) ecs.forEach(e=>stream.push(e[i]));

    const sz = ver*4 + 17;
    const m = Array.from({length:sz}, ()=>new Int8Array(sz));
    const func = Array.from({length:sz}, ()=>new Uint8Array(sz));
    const setF = (r,c,v) => { if(r>=0&&c>=0&&r<sz&&c<sz){ m[r][c]=v?1:0; func[r][c]=1; } };
    const finder = (r0,c0) => {
      for(let r=-1;r<=7;r++) for(let c=-1;c<=7;c++){
        const d = Math.max(Math.abs(r-3), Math.abs(c-3));
        setF(r0+r, c0+c, d!==2 && d<=3);
      }
    };
    finder(0,0); finder(0,sz-7); finder(sz-7,0);
    for(let i=8;i<sz-8;i++){ setF(6,i,i%2===0); setF(i,6,i%2===0); }
    for(const r of align) for(const c of align){
      if((r===6&&c===6)||(r===6&&c===sz-7)||(r===sz-7&&c===6)) continue;
      for(let dr=-2;dr<=2;dr++) for(let dc=-2;dc<=2;dc++) setF(r+dr,c+dc,Math.max(Math.abs(dr),Math.abs(dc))!==1);
    }
    for(let i=0;i<=8;i++){ if(i!==6){ setF(8,i,0); setF(i,8,0); } }
    for(let i=0;i<8;i++){ setF(8,sz-1-i,0); setF(sz-1-i,8,0); }
    setF(sz-8,8,1);
    if(ver>=7){
      let rem=ver; for(let i=0;i<12;i++) rem=(rem<<1)^((rem>>11)*0x1F25);
      const vb = (ver<<12)|rem;
      for(let i=0;i<18;i++){ const b=(vb>>i)&1; setF(Math.floor(i/3), sz-11+(i%3), b); setF(sz-11+(i%3), Math.floor(i/3), b); }
    }
    // Place data bits with mask 0 ((r+c)%2==0)
    let bi=0;
    for(let col=sz-1; col>=1; col-=2){
      if(col===6) col--;
      const up = ((sz-1-col)>>1)%2===0;
      for(let k=0;k<sz;k++){
        const r = up ? sz-1-k : k;
        for(const c of [col, col-1]){
          if(func[r][c]) continue;
          const bit = bi < stream.length*8 ? ((stream[bi>>3] >> (7-(bi&7))) & 1) : 0;
          bi++;
          m[r][c] = bit ^ (((r+c)%2===0)?1:0);
        }
      }
    }
    // Format info for ECC-L (01) + Mask 0 (000) => 0b01000 => BCH = 0x77C4
    const fmt = 0x77C4;
    for(let i=0;i<=5;i++) m[8][i]=(fmt>>(14-i))&1;
    m[8][7]=(fmt>>8)&1; m[8][8]=(fmt>>7)&1; m[7][8]=(fmt>>6)&1;
    for(let i=9;i<15;i++) m[14-i][8]=(fmt>>(14-i))&1;
    for(let i=0;i<8;i++) m[8][sz-1-i]=(fmt>>i)&1;
    for(let i=8;i<15;i++) m[sz-15+i][8]=(fmt>>i)&1;
    return m;
  }
  function toSvg(text, px=220){
    const m = encode(text);
    if(!m) return `<div style="color:#333;padding:12px">链接较长，请直接点击下方复制链接按钮</div>`;
    const sz = m.length, q = 4, tot = sz + q*2;
    let d = '';
    for(let r=0;r<sz;r++) for(let c=0;c<sz;c++) if(m[r][c]) d += `M${c+q},${r+q}h1v1h-1z`;
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${px}" height="${px}" viewBox="0 0 ${tot} ${tot}"><rect width="${tot}" height="${tot}" fill="#fff"/><path d="${d}" fill="#0f172a"/></svg>`;
  }
  return { toSvg };
})();

function openQrDeepLink(){
  if(currentQrDeepLink) window.location.href = currentQrDeepLink;
}

async function openQrModal(mode){
  const modal = document.getElementById('qrModal');
  const title = document.getElementById('qrTitle');
  const desc = document.getElementById('qrDesc');
  const canvas = document.getElementById('qrCanvas');
  const inp = document.getElementById('qrUrlText');
  const openBtn = document.getElementById('qrOpenBtn');

  document.querySelectorAll('#qrTabs .tab').forEach(b => b.classList.toggle('active', b.dataset.qrmode === mode));
  currentQrDeepLink = '';
  openBtn.style.display = 'none';

  if(mode === 'mobile'){
    if(!appState?.mobile_url) return toast('未检测到局域网 IP');
    title.textContent = '📱 iPhone 扫码打开手机控制台';
    desc.textContent = '与电脑同一 Wi-Fi 后用 iPhone 相机扫码打开（Web 控制台默认监听局域网；若打不开请放行 Windows 防火墙 TCP 18789）。';
    inp.value = appState.mobile_url;
    canvas.innerHTML = QR.toSvg(appState.mobile_url, 240);
  } else {
    try{
      const ex = await fetchExports(true);
      if(mode === 'sr_sub'){
        const qrText = ex.shadowrocket_sub_qr || '';
        if(!qrText) return toast('未获取到订阅地址');
        title.textContent = '📦 小火箭订阅扫码导入';
        desc.textContent = '打开 iPhone 小火箭扫一扫添加订阅（自动聚合全部锁定节点；需与电脑在同一 Wi-Fi 并放行 TCP 18789）。';
        inp.value = ex.shadowrocket_sub_url || qrText;
        canvas.innerHTML = QR.toSvg(qrText, 240);
        currentQrDeepLink = ex.shadowrocket_sub_deeplink || '';
      } else if(mode === 'clash_sub'){
        const subUrl = ex.clash_sub_url || (appState?.sub_base ? appState.sub_base + '/clash.yaml' : '');
        if(!subUrl) return toast('未获取到 Clash/Stash 订阅地址');
        title.textContent = '⚡ Stash / Clash 订阅导入';
        desc.textContent = '复制订阅 URL 填入 Stash / Clash / Mihomo，或在 iPhone Safari 点「直接拉起 App」。';
        inp.value = subUrl;
        canvas.innerHTML = QR.toSvg(subUrl, 240);
        currentQrDeepLink = ex.stash_deeplink || ex.clash_deeplink || '';
      } else {
        const uri = ex.shadowrocket_uri || ex.uri;
        title.textContent = '🚀 小火箭 (Shadowrocket) HTTPS 节点扫码';
        desc.textContent = '使用小火箭扫一扫，导入后核对类型为 HTTPS，并保持证书验证开启。';
        inp.value = uri;
        canvas.innerHTML = QR.toSvg(uri, 240);
        currentQrDeepLink = ex.shadowrocket_deeplink || '';
      }
      if(currentQrDeepLink) openBtn.style.display = 'inline-flex';
    }catch(e){ return toast('请先锁定一个家宽节点'); }
  }
  modal.classList.add('open');
}
function closeQrModal(){ document.getElementById('qrModal').classList.remove('open'); }

// Init
loadLocations();
refreshState();
connectSse();
setInterval(refreshState, 2500);
</script>
</body>
</html>
""";
}
