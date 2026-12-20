namespace URHomeProxy.Server;

public static class LoginHtml
{
    public const string Page = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover" />
<meta name="apple-mobile-web-app-capable" content="yes" />
<meta name="apple-mobile-web-app-title" content="UR家宽优选" />
<link rel="manifest" href="/manifest.webmanifest" />
<title>URHomeProxy Server · 登录</title>
<style>
:root{--bg:#f1f5f9;--surface:#ffffff;--bd:#e2e8f0;--tx:#0f172a;--tx2:#475569;--ac:#4f46e5;--ac-h:#4338ca;--err:#dc2626;--err-bg:#fef2f2}
@media(prefers-color-scheme:dark){:root{--bg:#0b0f19;--surface:#131927;--bd:#263147;--tx:#f1f5f9;--tx2:#94a3b8;--ac:#6366f1;--ac-h:#818cf8;--err:#fb7185;--err-bg:rgba(244,63,94,.16)}}
*{box-sizing:border-box}
body{margin:0;min-height:100vh;display:grid;place-items:center;padding:20px;background:var(--bg);color:var(--tx);font:14px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI","PingFang SC","Microsoft YaHei",sans-serif}
.card{width:100%;max-width:380px;background:var(--surface);border:1px solid var(--bd);border-radius:18px;padding:28px 24px;box-shadow:0 12px 36px rgba(15,23,42,.12)}
.brand{display:flex;align-items:center;gap:12px;margin-bottom:18px}
.logo{width:42px;height:42px;border-radius:12px;background:linear-gradient(135deg,#4f46e5,#06b6d4);display:grid;place-items:center;color:#fff;font-weight:800;font-size:18px;box-shadow:0 6px 18px rgba(79,70,229,.32)}
h1{margin:0;font-size:19px}
.sub{color:var(--tx2);font-size:12.5px;margin-top:2px}
label{display:block;font-size:12.5px;color:var(--tx2);margin:14px 0 6px;font-weight:600}
input{width:100%;padding:11px 13px;border:1px solid var(--bd);border-radius:11px;background:transparent;color:var(--tx);font:inherit;font-size:15px;outline:none}
input:focus{border-color:var(--ac);box-shadow:0 0 0 3px rgba(79,70,229,.16)}
button{width:100%;margin-top:16px;padding:11px 16px;border:0;border-radius:11px;background:var(--ac);color:#fff;font:inherit;font-size:15px;font-weight:700;cursor:pointer;transition:.15s background}
button:hover{background:var(--ac-h)}
button:disabled{opacity:.6;cursor:wait}
.err{display:none;margin-top:12px;padding:9px 11px;border-radius:10px;background:var(--err-bg);color:var(--err);font-size:13px}
.hint{margin-top:16px;color:var(--tx2);font-size:12px;text-align:center}
</style>
</head>
<body>
<form class="card" id="loginForm">
  <div class="brand">
    <div class="logo">UR</div>
    <div>
      <h1>URHomeProxy Server</h1>
      <div class="sub">云端家宽优选 · 手机 / PC 浏览器直连</div>
    </div>
  </div>
  <label for="pwd">访问密码</label>
  <input id="pwd" type="password" placeholder="输入 URHOME_PASSWORD 或启动日志中的密码" autocomplete="current-password" autofocus required />
  <button id="btn" type="submit">进入控制台</button>
  <div class="err" id="err"></div>
  <div class="hint">登录状态仅保存在 HttpOnly 安全 Cookie 中</div>
</form>
<script>
const form = document.getElementById('loginForm');
const pwd = document.getElementById('pwd');
const btn = document.getElementById('btn');
const err = document.getElementById('err');
form.addEventListener('submit', async (e) => {
  e.preventDefault();
  err.style.display = 'none';
  btn.disabled = true;
  try {
    const res = await fetch('/api/server/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ password: pwd.value })
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) {
      err.textContent = data.error || '密码错误';
      err.style.display = 'block';
      btn.disabled = false;
      return;
    }
    const next = new URLSearchParams(location.search).get('next');
    location.href = (next && next.startsWith('/') && !next.startsWith('//')) ? next : '/';
  } catch (ex) {
    err.textContent = '网络请求失败，请稍后重试';
    err.style.display = 'block';
    btn.disabled = false;
  }
});
</script>
</body>
</html>
""";

    public const string ServerToolbarSnippet = """
<div id="urServerBar" style="position:fixed;right:14px;bottom:14px;z-index:9999;display:flex;gap:6px;align-items:center;padding:6px 10px;border-radius:999px;background:rgba(15,23,42,.88);color:#e2e8f0;font:12px/1.2 -apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;box-shadow:0 6px 20px rgba(0,0,0,.28);backdrop-filter:blur(8px)">
  <span>☁ 服务器模式</span>
  <button type="button" onclick="window._urRotateSub()" style="border:1px solid rgba(255,255,255,.22);background:transparent;color:#fde68a;padding:4px 8px;border-radius:999px;font:inherit;cursor:pointer">重置订阅</button>
  <button type="button" onclick="window._urServerLogout()" style="border:1px solid rgba(255,255,255,.22);background:transparent;color:#fca5a5;padding:4px 8px;border-radius:999px;font:inherit;cursor:pointer">退出</button>
</div>
<script>
window._urServerLogout = async () => {
  await fetch('/api/server/logout', { method: 'POST' });
  location.href = '/login';
};
window._urRotateSub = async () => {
  if (!confirm('重置后旧的订阅链接将立即失效，确定要生成新订阅链接吗？')) return;
  const r = await fetch('/api/server/rotate-sub-token', { method: 'POST' });
  if (r.ok) { alert('订阅链接已重置，页面将刷新。'); location.reload(); }
};
</script>
""";
}
