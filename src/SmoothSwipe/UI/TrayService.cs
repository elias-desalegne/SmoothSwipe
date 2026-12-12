using System.Drawing;
using System.Drawing.Drawing2D;
using SmoothSwipe.Native;
using WinForms = System.Windows.Forms;

namespace SmoothSwipe.UI;

/// <summary>
/// Lightweight native Windows 11 system tray icon with crisp vector rendering,
/// dark Fluent context menu, and Active vs Paused state indicators.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ContextMenuStrip _menu;
    private readonly Font _menuFont;
    private readonly Font _menuBoldFont;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;

    public event Action? OpenSettingsRequested;
    public event Action? TogglePauseRequested;
    public event Action? RestoreLastWindowRequested;
    public event Action? OpenRadialWheelRequested;
    public event Action? TakeRegionSnipRequested;
    public event Action? CaptureFullScreenRequested;
    public event Action? ToggleSpotlightRequested;
    public event Action? RestartAsAdminRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        _activeIcon = CreateVectorTrayIcon(paused: false);
        _pausedIcon = CreateVectorTrayIcon(paused: true);

        _menuFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        _menuBoldFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);

        _menu = new WinForms.ContextMenuStrip
        {
            ShowImageMargin = false,
            BackColor = Color.FromArgb(44, 44, 44),
            ForeColor = Color.FromArgb(255, 255, 255),
            Font = _menuFont,
            Padding = new WinForms.Padding(4),
            Renderer = new FluentDarkMenuRenderer()
        };
        _menu.Opened += (_, _) =>
        {
            if (_menu.IsHandleCreated)
            {
                int corner = Win32Interop.DWMWCP_ROUND;
                _ = Win32Interop.DwmSetWindowAttribute(_menu.Handle, Win32Interop.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }
        };

        var openItem = new WinForms.ToolStripMenuItem("SmoothSwipe Settings")
        {
            Font = _menuBoldFont,
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        openItem.Click += (_, _) => OpenSettingsRequested?.Invoke();

        _pauseItem = new WinForms.ToolStripMenuItem("Pause Gestures  (Ctrl+Alt+S)")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        _pauseItem.Click += (_, _) => TogglePauseRequested?.Invoke();

        var restoreItem = new WinForms.ToolStripMenuItem("Restore Last Window  (Ctrl+])")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        restoreItem.Click += (_, _) => RestoreLastWindowRequested?.Invoke();

        var radialItem = new WinForms.ToolStripMenuItem("Snip Vault  (Ctrl+Alt+Space)")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        radialItem.Click += (_, _) => OpenRadialWheelRequested?.Invoke();

        var snipItem = new WinForms.ToolStripMenuItem("Take Region Snip  (Ctrl+Alt+X)")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        snipItem.Click += (_, _) => TakeRegionSnipRequested?.Invoke();

        var fullScreenItem = new WinForms.ToolStripMenuItem("Capture Full Screen  (Ctrl+Alt+F)")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        fullScreenItem.Click += (_, _) => CaptureFullScreenRequested?.Invoke();

        var spotlightItem = new WinForms.ToolStripMenuItem("Toggle Focus Spotlight")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        spotlightItem.Click += (_, _) => ToggleSpotlightRequested?.Invoke();

        var exitItem = new WinForms.ToolStripMenuItem("Exit")
        {
            ForeColor = Color.FromArgb(243, 245, 249)
        };
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(openItem);
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add(restoreItem);
        _menu.Items.Add(radialItem);
        _menu.Items.Add(snipItem);
        _menu.Items.Add(fullScreenItem);
        _menu.Items.Add(spotlightItem);
        if (!Win32Interop.IsCurrentProcessElevated())
        {
            var adminItem = new WinForms.ToolStripMenuItem("Relaunch as Administrator")
            {
                ForeColor = Color.FromArgb(76, 194, 255)
            };
            adminItem.Click += (_, _) => RestartAsAdminRequested?.Invoke();
            _menu.Items.Add(adminItem);
        }
        _menu.Items.Add(new WinForms.ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _activeIcon,
            Text = "SmoothSwipe — Active",
            Visible = true,
            ContextMenuStrip = _menu
        };

        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void UpdatePauseState(bool isPaused)
    {
        _notifyIcon.Icon = isPaused ? _pausedIcon : _activeIcon;
        _notifyIcon.Text = isPaused ? "SmoothSwipe — Paused" : "SmoothSwipe — Active";
        _pauseItem.Text = isPaused ? "Resume Gestures  (Ctrl+Alt+S)" : "Pause Gestures  (Ctrl+Alt+S)";
    }

    private static Icon CreateVectorTrayIcon(bool paused)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        Color bg = Color.FromArgb(24, 28, 38);
        Color accent = paused ? Color.FromArgb(245, 158, 11) : Color.FromArgb(76, 194, 255);

        using var bgBrush = new SolidBrush(bg);
        using var borderPen = new Pen(accent, 2.2f);
        using var path = RoundedRect(new Rectangle(2, 2, 28, 28), 8);
        g.FillPath(bgBrush, path);
        g.DrawPath(borderPen, path);

        // Draw 3 sleek swipe lines representing multi-finger SmoothSwipe
        using var strokePen = new Pen(accent, 2.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        if (!paused)
        {
            g.DrawLine(strokePen, 9, 11, 22, 11);
            g.DrawLine(strokePen, 7, 16, 25, 16);
            g.DrawLine(strokePen, 11, 21, 23, 21);
        }
        else
        {
            // Pause bars
            g.DrawLine(strokePen, 12, 10, 12, 22);
            g.DrawLine(strokePen, 20, 10, 20, 22);
        }

        nint hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            _ = Win32Interop.DestroyIcon(hIcon);
        }
    }

    private sealed class FluentDarkMenuRenderer : WinForms.ToolStripProfessionalRenderer
    {
        public FluentDarkMenuRenderer() : base(new FluentDarkColorTable()) { }

        protected override void OnRenderToolStripBorder(WinForms.ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(61, 61, 61), 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected && e.Item.Enabled)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
                using var path = RoundedRect(rect, 4);
                using var brush = new SolidBrush(Color.FromArgb(56, 56, 56));
                e.Graphics.FillPath(brush, path);
            }
        }

        protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(Color.FromArgb(61, 61, 61), 1f);
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }
    }

    private sealed class FluentDarkColorTable : WinForms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(44, 44, 44);
        public override Color ImageMarginGradientBegin => Color.FromArgb(44, 44, 44);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(44, 44, 44);
        public override Color ImageMarginGradientEnd => Color.FromArgb(44, 44, 44);
        public override Color MenuBorder => Color.FromArgb(61, 61, 61);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Color.FromArgb(56, 56, 56);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var gp = new GraphicsPath();
        gp.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        gp.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        gp.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        gp.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        gp.CloseFigure();
        return gp;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _menuFont.Dispose();
        _menuBoldFont.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
    }
}
