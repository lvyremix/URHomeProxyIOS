using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace URHomeProxy.Platform;

public sealed class TrayApplication : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _toggleSysProxyItem;
    private readonly string _dashboardUrl;
    private readonly Func<bool> _isSystemProxyOn;
    private readonly Action _onToggleSystemProxy;
    private readonly Action _onExitRequested;
    private readonly Icon _iconIdle;
    private readonly Icon _iconHunting;
    private readonly Icon _iconLocked;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly Func<(string State, string Label)> _stateProvider;

    public TrayApplication(
        string dashboardUrl,
        Func<(string State, string Label)> stateProvider,
        Func<bool> isSystemProxyOn,
        Action onToggleSystemProxy,
        Action onExitRequested)
    {
        _dashboardUrl = dashboardUrl;
        _stateProvider = stateProvider;
        _isSystemProxyOn = isSystemProxyOn;
        _onToggleSystemProxy = onToggleSystemProxy;
        _onExitRequested = onExitRequested;

        _iconIdle = CreateBadgeIcon(Color.FromArgb(100, 116, 139));
        _iconHunting = CreateBadgeIcon(Color.FromArgb(245, 158, 11));
        _iconLocked = CreateBadgeIcon(Color.FromArgb(16, 185, 129));

        _statusItem = new ToolStripMenuItem("状态：待机") { Enabled = false };
        _toggleSysProxyItem = new ToolStripMenuItem("开启 Windows 系统代理", null, (_, _) => _onToggleSystemProxy());

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("打开控制台", null, (_, _) => OpenDashboard()));
        menu.Items.Add(_toggleSysProxyItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("退出（自动恢复系统代理）", null, (_, _) => ExitCleanly()));

        _notifyIcon = new NotifyIcon
        {
            Icon = _iconIdle,
            Text = "URHomeProxy 家宽优选代理",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenDashboard();

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _refreshTimer.Tick += (_, _) => RefreshVisualState();
        _refreshTimer.Start();

        OpenDashboard();
    }

    private void RefreshVisualState()
    {
        try
        {
            var (state, label) = _stateProvider();
            _statusItem.Text = label;
            _notifyIcon.Icon = state switch
            {
                "locked" => _iconLocked,
                "hunting" => _iconHunting,
                _ => _iconIdle
            };
            var tip = $"URHomeProxy · {label}";
            _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
            _toggleSysProxyItem.Text = _isSystemProxyOn() ? "关闭 Windows 系统代理" : "开启 Windows 系统代理";
        }
        catch { }
    }

    private void OpenDashboard()
    {
        try
        {
            Process.Start(new ProcessStartInfo(_dashboardUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void ExitCleanly()
    {
        _refreshTimer.Stop();
        _notifyIcon.Visible = false;
        _onExitRequested();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Dispose();
            _notifyIcon.Dispose();
            _iconIdle.Dispose();
            _iconHunting.Dispose();
            _iconLocked.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Icon CreateBadgeIcon(Color fillColor)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(fillColor);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);

        using var pen = new Pen(Color.White, 2.2f);
        g.DrawEllipse(pen, 8, 8, 16, 16);
        g.DrawLine(pen, 8, 16, 24, 16);
        g.DrawArc(pen, 12, 8, 8, 16, 0, 360);

        var hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }
}
