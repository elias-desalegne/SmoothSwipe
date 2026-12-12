using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SmoothSwipe.Models;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

public partial class RadialWheelWindow : Window
{
    private const double Center = 155.0;
    private const double InnerRadius = 50.0;
    private const double OuterRadius = 140.0;
    private const double LabelRadius = 96.0;
    private const double CursorDeadzoneDip = 44.0;
    private const double TouchDeadzoneNorm = 0.032;

    private static readonly SolidColorBrush SliceIdleFill = new(System.Windows.Media.Color.FromArgb(170, 26, 31, 42));
    private static readonly SolidColorBrush SliceHoverFill = new(System.Windows.Media.Color.FromArgb(225, 38, 92, 132));
    private static readonly SolidColorBrush SliceIdleStroke = new(System.Windows.Media.Color.FromArgb(75, 255, 255, 255));
    private static readonly SolidColorBrush SliceHoverStroke = new(System.Windows.Media.Color.FromArgb(255, 76, 194, 255));
    private static readonly SolidColorBrush AccentBrush = new(System.Windows.Media.Color.FromRgb(76, 194, 255));
    private static readonly SolidColorBrush TextPrimary = new(System.Windows.Media.Color.FromRgb(244, 246, 250));
    private static readonly SolidColorBrush TextMuted = new(System.Windows.Media.Color.FromRgb(176, 186, 204));

    private readonly DispatcherTimer _cursorTimer;
    private readonly List<Path> _slicePaths = [];
    private IReadOnlyList<ActionType> _actions = AppSettings.CreateDefaultRadialActions();
    private int _selectedIndex = -1;
    private bool _openedByTouch;
    private bool _isOpen;
    private nint _hwnd;
    private bool _wasLeftDown;
    private bool _wasRightDown;

    public nint ActiveHandle => _isOpen ? _hwnd : 0;

    public event Action<ActionType>? ActionSelected;

    public RadialWheelWindow()
    {
        InitializeComponent();
        _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _cursorTimer.Tick += OnCursorPollTick;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtr(_hwnd, Win32Interop.GWL_EXSTYLE);
        Win32Interop.SetWindowLongPtr(
            _hwnd,
            Win32Interop.GWL_EXSTYLE,
            (nint)(exStyle | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE));
    }

    public void OpenAtCursor(IReadOnlyList<ActionType> actions, bool openedByTouch, (int X, int Y)? screenPx = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // Pressing the hotkey while the wheel is already open toggles it cleanly closed
            if (!openedByTouch && _isOpen)
            {
                CancelAndClose();
                return;
            }

            _actions = actions.Count == 8 ? actions : AppSettings.CreateDefaultRadialActions();
            _openedByTouch = openedByTouch;
            _selectedIndex = -1;
            _isOpen = true;
            _wasLeftDown = (Win32Interop.GetAsyncKeyState(0x01) & 0x8000) != 0;
            _wasRightDown = (Win32Interop.GetAsyncKeyState(0x02) & 0x8000) != 0;

            RebuildSlices();
            UpdateSelection(-1);

            if (!IsVisible)
            {
                // Show off-screen first if needed so PresentationSource is ready for DPI scaling
                Show();
            }

            PositionCenteredAtPoint(screenPx);

            var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var scaleAnim = new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fadeIn);
            WheelScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
            WheelScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);

            _cursorTimer.Start();
        });
    }

    public void UpdateFromTouchVector(double dx, double dy)
    {
        if (!_isOpen) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isOpen) return;
            int idx = ComputeSliceIndex(dx, dy, TouchDeadzoneNorm);
            UpdateSelection(idx);
        });
    }

    public void CommitTouchRelease()
    {
        if (!_isOpen || !_openedByTouch) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isOpen) return;

            if (_selectedIndex is >= 0 and < 8)
            {
                CommitAndClose();
            }
            else
            {
                // User lifted 4 fingers without sliding onto a slice -> stay open in cursor mode
                // so they can move 1 finger to hover & click any slice (or right-click / Esc to close).
                _openedByTouch = false;
                _wasLeftDown = (Win32Interop.GetAsyncKeyState(0x01) & 0x8000) != 0;
                _wasRightDown = (Win32Interop.GetAsyncKeyState(0x02) & 0x8000) != 0;
                CenterLabel.Text = "Tap or Click";
            }
        });
    }

    public void CancelAndClose()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isOpen) return;
            _isOpen = false;
            _cursorTimer.Stop();
            Hide();
        });
    }

    /// <summary>
    /// Maps a 2D vector (dx, dy) from center to one of 8 clockwise slices starting at Top (index 0),
    /// or -1 if inside the deadzone radius.
    /// </summary>
    public static int ComputeSliceIndex(double dx, double dy, double deadzone)
    {
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < deadzone) return -1;

        // Angle in degrees where 0° = Top (12 o'clock), increasing clockwise [0, 360)
        double deg = Math.Atan2(dy, dx) * (180.0 / Math.PI) + 90.0;
        if (deg < 0) deg += 360.0;

        // Each slice spans 45°, centered on 0°, 45°, 90°, ...
        int index = (int)Math.Floor(((deg + 22.5) % 360.0) / 45.0);
        return Math.Clamp(index, 0, 7);
    }

    private void OnCursorPollTick(object? sender, EventArgs e)
    {
        if (!_isOpen)
        {
            _cursorTimer.Stop();
            return;
        }

        // Escape cancels immediately without stealing keyboard focus
        if ((Win32Interop.GetAsyncKeyState(0x1B) & 0x8000) != 0)
        {
            CancelAndClose();
            return;
        }

        // If opened via hotkey (not touch hold), track mouse cursor relative to wheel center
        // using PointFromScreen (100% accurate on mixed-DPI multi-monitor setups) and handle
        // outside-bounds left/right clicks so the wheel never gets stuck open.
        if (!_openedByTouch && Win32Interop.GetCursorPos(out var pt))
        {
            try
            {
                var local = PointFromScreen(new System.Windows.Point(pt.X, pt.Y));
                double dx = local.X - Center;
                double dy = local.Y - Center;
                int idx = ComputeSliceIndex(dx, dy, CursorDeadzoneDip);
                UpdateSelection(idx);
            }
            catch
            {
                // Ignore if window visual is not yet connected to a PresentationSource
            }

            bool leftDown = (Win32Interop.GetAsyncKeyState(0x01) & 0x8000) != 0;
            bool rightDown = (Win32Interop.GetAsyncKeyState(0x02) & 0x8000) != 0;

            if (rightDown && !_wasRightDown)
            {
                _wasRightDown = true;
                CancelAndClose();
                return;
            }
            if (!leftDown && _wasLeftDown)
            {
                _wasLeftDown = false;
                CommitAndClose();
                return;
            }

            _wasLeftDown = leftDown;
            _wasRightDown = rightDown;
        }
    }

    private void PositionCenteredAtPoint((int X, int Y)? overridePx)
    {
        int pxX, pxY;
        if (overridePx is { } customPt)
        {
            pxX = customPt.X;
            pxY = customPt.Y;
        }
        else if (Win32Interop.GetCursorPos(out var pt))
        {
            pxX = pt.X;
            pxY = pt.Y;
        }
        else
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
            Top = (SystemParameters.PrimaryScreenHeight - Height) / 2.0;
            return;
        }

        GetDpiScale(out double scaleX, out double scaleY);
        double cx = pxX * scaleX;
        double cy = pxY * scaleY;

        double targetLeft = cx - Width / 2.0;
        double targetTop = cy - Height / 2.0;

        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        Left = Math.Clamp(targetLeft, vLeft + 8, Math.Max(vLeft + 8, vRight - Width - 8));
        Top = Math.Clamp(targetTop, vTop + 8, Math.Max(vTop + 8, vBottom - Height - 8));
    }

    private void GetDpiScale(out double scaleX, out double scaleY)
    {
        scaleX = 1.0;
        scaleY = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            scaleX = source.CompositionTarget.TransformFromDevice.M11;
            scaleY = source.CompositionTarget.TransformFromDevice.M22;
        }
    }

    private void RebuildSlices()
    {
        SlicesCanvas.Children.Clear();
        _slicePaths.Clear();

        for (int i = 0; i < 8; i++)
        {
            double startDeg = -90.0 + i * 45.0 - 22.5 + 1.2;
            double endDeg = -90.0 + i * 45.0 + 22.5 - 1.2;

            var path = new Path
            {
                Data = CreateWedgeGeometry(Center, Center, InnerRadius, OuterRadius, startDeg, endDeg),
                Fill = SliceIdleFill,
                Stroke = SliceIdleStroke,
                StrokeThickness = 1.0
            };
            SlicesCanvas.Children.Add(path);
            _slicePaths.Add(path);

            double midRad = (-90.0 + i * 45.0) * (Math.PI / 180.0);
            double lx = Center + LabelRadius * Math.Cos(midRad);
            double ly = Center + LabelRadius * Math.Sin(midRad);

            var (icon, label) = FormatActionBadge(_actions[i]);
            var stack = new StackPanel
            {
                Width = 64,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                IsHitTestVisible = false
            };
            stack.Children.Add(new TextBlock
            {
                Text = icon,
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = AccentBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 9.5,
                FontWeight = FontWeights.Medium,
                Foreground = TextMuted,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });

            Canvas.SetLeft(stack, lx - 32);
            Canvas.SetTop(stack, ly - 16);
            SlicesCanvas.Children.Add(stack);
        }
    }

    private void UpdateSelection(int index)
    {
        if (index == _selectedIndex && _slicePaths.Count == 8) return;
        _selectedIndex = index;

        for (int i = 0; i < _slicePaths.Count; i++)
        {
            bool active = i == _selectedIndex;
            _slicePaths[i].Fill = active ? SliceHoverFill : SliceIdleFill;
            _slicePaths[i].Stroke = active ? SliceHoverStroke : SliceIdleStroke;
            _slicePaths[i].StrokeThickness = active ? 1.6 : 1.0;
        }

        if (_selectedIndex is >= 0 and < 8)
        {
            var (icon, label) = FormatActionBadge(_actions[_selectedIndex]);
            CenterIcon.Text = icon;
            CenterLabel.Text = label;
            CenterLabel.Foreground = TextPrimary;
        }
        else
        {
            CenterIcon.Text = "\uE8AB";
            CenterLabel.Text = _openedByTouch ? "Slide or Lift" : "Click Slice";
            CenterLabel.Foreground = TextMuted;
        }
    }

    private void CommitAndClose()
    {
        if (!_isOpen) return;
        int chosen = _selectedIndex;
        _isOpen = false;
        _cursorTimer.Stop();
        Hide();

        if (chosen is >= 0 and < 8)
        {
            var action = _actions[chosen];
            if (action != ActionType.None)
            {
                ActionSelected?.Invoke(action);
            }
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(this);
        UpdateSelection(ComputeSliceIndex(pos.X - Center, pos.Y - Center, CursorDeadzoneDip));
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(this);
        int idx = ComputeSliceIndex(pos.X - Center, pos.Y - Center, CursorDeadzoneDip);
        UpdateSelection(idx);
        if (idx >= 0)
            CommitAndClose();
        else
            CancelAndClose();
    }

    private void Window_PreviewTouchDown(object sender, TouchEventArgs e)
    {
        var pos = e.GetTouchPoint(this).Position;
        UpdateSelection(ComputeSliceIndex(pos.X - Center, pos.Y - Center, CursorDeadzoneDip));
    }

    private void Window_PreviewTouchMove(object sender, TouchEventArgs e)
    {
        var pos = e.GetTouchPoint(this).Position;
        UpdateSelection(ComputeSliceIndex(pos.X - Center, pos.Y - Center, CursorDeadzoneDip));
    }

    private void Window_PreviewTouchUp(object sender, TouchEventArgs e)
    {
        var pos = e.GetTouchPoint(this).Position;
        int idx = ComputeSliceIndex(pos.X - Center, pos.Y - Center, CursorDeadzoneDip);
        UpdateSelection(idx);
        e.Handled = true;
        if (idx >= 0)
            CommitAndClose();
        else
            CancelAndClose();
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        CancelAndClose();
    }

    private static PathGeometry CreateWedgeGeometry(double cx, double cy, double innerR, double outerR, double startDeg, double endDeg)
    {
        double startRad = startDeg * Math.PI / 180.0;
        double endRad = endDeg * Math.PI / 180.0;

        var p1 = new System.Windows.Point(cx + outerR * Math.Cos(startRad), cy + outerR * Math.Sin(startRad));
        var p2 = new System.Windows.Point(cx + outerR * Math.Cos(endRad), cy + outerR * Math.Sin(endRad));
        var p3 = new System.Windows.Point(cx + innerR * Math.Cos(endRad), cy + innerR * Math.Sin(endRad));
        var p4 = new System.Windows.Point(cx + innerR * Math.Cos(startRad), cy + innerR * Math.Sin(startRad));

        var fig = new PathFigure { StartPoint = p1, IsClosed = true };
        fig.Segments.Add(new ArcSegment(p2, new System.Windows.Size(outerR, outerR), 0, false, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(p3, true));
        fig.Segments.Add(new ArcSegment(p4, new System.Windows.Size(innerR, innerR), 0, false, SweepDirection.Counterclockwise, true));

        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }

    private static (string Icon, string Label) FormatActionBadge(ActionType action) => action switch
    {
        ActionType.ShelfWindowLeft => ("\uE76B", "Shelf Left"),
        ActionType.ShelfWindowRight => ("\uE76C", "Shelf Right"),
        ActionType.ToggleFocusSpotlight => ("\uE706", "Spotlight"),
        ActionType.ToggleGhostMode => ("\uED1A", "Ghost Mode"),
        ActionType.ToggleGhostClickThrough => ("\uE8B0", "Click-Thru"),
        ActionType.SnapWindowLeft => ("\uE76B", "Snap Left"),
        ActionType.SnapWindowRight => ("\uE76C", "Snap Right"),
        ActionType.SnapWindowCenter => ("\uE73F", "Center"),
        ActionType.ThrowToNextMonitor => ("\uE7F4", "Next Display"),
        ActionType.TogglePinToTop => ("\uE840", "Pin Top"),
        ActionType.MinimizeWindow => ("\uE921", "Minimize"),
        ActionType.RestoreLastWindow => ("\uE923", "Restore"),
        ActionType.MaximizeOrRestoreWindow => ("\uE922", "Maximize"),
        ActionType.CloseWindow => ("\uE8BB", "Close"),
        ActionType.PreviousTab => ("\uE72B", "Prev Tab"),
        ActionType.NextTab => ("\uE72A", "Next Tab"),
        ActionType.MediaPlayPause => ("\uE768", "Play/Pause"),
        ActionType.MuteToggle => ("\uE74F", "Mute"),
        ActionType.NavigateBack => ("\uE72B", "Back"),
        ActionType.NavigateForward => ("\uE72A", "Forward"),
        ActionType.OpenSnipVault => ("\uE8C8", "Snip Vault"),
        ActionType.StartRegionSnip => ("\uE7A6", "Region Snip"),
        ActionType.CaptureFullScreen => ("\uE722", "Screenshot"),
        ActionType.ReloadPage => ("\uE72C", "Reload"),
        ActionType.VirtualDesktopLeft => ("\uE76B", "Desk Left"),
        ActionType.VirtualDesktopRight => ("\uE76C", "Desk Right"),
        ActionType.TogglePause => ("\uE769", "Pause"),
        _ => ("\uE711", "None")
    };
}
