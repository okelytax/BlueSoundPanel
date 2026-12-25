using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BlueSoundPanel.Models;

namespace BlueSoundPanel.UI;

public sealed class TrayIconManager : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _disconnectItem;
    private readonly ToolStripMenuItem _forceRepairItem;
    private readonly ToolStripMenuItem _startupItem;

    private Icon? _currentIcon;
    private IntPtr _currentHIcon = IntPtr.Zero;
    private bool _disposed;

    public event Action? LeftClicked;
    public event Action? DisconnectClicked;
    public event Action? ForceRepairClicked;
    public event Action<bool>? StartWithWindowsToggled;
    public event Action? ExitClicked;

    public TrayIconManager(bool startWithWindows)
    {
        _menu = new ContextMenuStrip();

        _statusItem = new ToolStripMenuItem("BlueSoundPanel • Idle") { Enabled = false };
        var openItem = new ToolStripMenuItem("Open Sound & Bluetooth Panel", null, (_, _) => LeftClicked?.Invoke());
        _forceRepairItem = new ToolStripMenuItem("Force Re-pair", null, (_, _) => ForceRepairClicked?.Invoke()) { Enabled = false };
        _disconnectItem = new ToolStripMenuItem("Disconnect", null, (_, _) => DisconnectClicked?.Invoke()) { Enabled = false };
        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = true,
            Checked = startWithWindows
        };
        _startupItem.Click += (_, _) => StartWithWindowsToggled?.Invoke(_startupItem.Checked);
        var exitItem = new ToolStripMenuItem("Exit", null, (_, _) => ExitClicked?.Invoke());

        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(openItem);
        _menu.Items.Add(_forceRepairItem);
        _menu.Items.Add(_disconnectItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_startupItem);
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            Text = "BlueSoundPanel — Ready",
            ContextMenuStrip = _menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                LeftClicked?.Invoke();
        };

        UpdateVisualState(WatchdogPhase.Idle, isScanning: false, statusText: "Ready");
    }

    public void UpdateVisualState(WatchdogPhase phase, bool isScanning, string statusText)
    {
        if (_disposed)
            return;

        Color badgeColor = (phase, isScanning) switch
        {
            (WatchdogPhase.LockedConnected, _) => Color.FromArgb(0x22, 0xC5, 0x5E),
            (WatchdogPhase.AutoRepairing or WatchdogPhase.ForceRepairing, _) => Color.FromArgb(0xF5, 0x9E, 0x0B),
            (WatchdogPhase.Disconnecting, _) => Color.FromArgb(0xEF, 0x44, 0x44),
            (WatchdogPhase.Idle, true) => Color.FromArgb(0x3B, 0x82, 0xF6),
            (WatchdogPhase.Idle, false) => Color.FromArgb(0x94, 0xA3, 0xB8),
            _ => Color.FromArgb(0x3B, 0x82, 0xF6)
        };

        bool isActive = phase != WatchdogPhase.Idle;
        _disconnectItem.Enabled = isActive;
        _forceRepairItem.Enabled = isActive;
        _statusItem.Text = $"BlueSoundPanel • {Truncate(statusText, 48)}";
        _notifyIcon.Text = Truncate($"BlueSoundPanel — {statusText}", 63);

        ReplaceIcon(RenderTrayIcon(badgeColor));
    }

    public void SyncStartupChecked(bool isEnabled)
    {
        if (_disposed) return;
        _startupItem.Checked = isEnabled;
    }

    private void ReplaceIcon(Icon newIcon)
    {
        var oldIcon = _currentIcon;
        var oldHIcon = _currentHIcon;

        _currentIcon = newIcon;
        _currentHIcon = newIcon.Handle;
        _notifyIcon.Icon = newIcon;

        oldIcon?.Dispose();
        if (oldHIcon != IntPtr.Zero)
            DestroyIcon(oldHIcon);
    }

    private static Icon RenderTrayIcon(Color statusDotColor)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Minimal crisp Bluetooth-audio wave + headphone arc glyph
        using var mainPen = new Pen(Color.FromArgb(245, 248, 255), 2.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        // Headphone headband arc
        g.DrawArc(mainPen, 5, 4, 22, 20, 185, 170);

        // Left & right earcups
        using var cupBrush = new SolidBrush(Color.FromArgb(245, 248, 255));
        g.FillRectangle(cupBrush, 4, 15, 5, 10);
        g.FillRectangle(cupBrush, 23, 15, 5, 10);

        // Status dot bottom-right with dark outline
        using var outlineBrush = new SolidBrush(Color.FromArgb(24, 24, 28));
        using var dotBrush = new SolidBrush(statusDotColor);
        g.FillEllipse(outlineBrush, 18, 18, 13, 13);
        g.FillEllipse(dotBrush, 20, 20, 9, 9);

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    private static string Truncate(string text, int maxLen)
        => text.Length <= maxLen ? text : text[..(maxLen - 1)] + "…";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
        if (_currentHIcon != IntPtr.Zero)
            DestroyIcon(_currentHIcon);
    }
}
