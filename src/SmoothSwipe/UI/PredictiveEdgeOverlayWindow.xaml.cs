using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SmoothSwipe.Models;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

public partial class PredictiveEdgeOverlayWindow : Window
{
    private static readonly SolidColorBrush ArmedBorderBrush = new(System.Windows.Media.Color.FromArgb(235, 96, 205, 255));
    private static readonly SolidColorBrush IdleBorderBrush = new(System.Windows.Media.Color.FromArgb(65, 255, 255, 255));
    private static readonly SolidColorBrush ArmedBadgeBrush = new(System.Windows.Media.Color.FromArgb(52, 96, 205, 255));
    private static readonly SolidColorBrush IdleBadgeBrush = new(System.Windows.Media.Color.FromArgb(26, 255, 255, 255));
    private static readonly SolidColorBrush AccentGlyphBrush = new(System.Windows.Media.Color.FromRgb(96, 205, 255));
    private static readonly SolidColorBrush IdleGlyphBrush = new(System.Windows.Media.Color.FromRgb(210, 218, 232));

    private bool _wasArmed;
    private bool _isShowing;

    public PredictiveEdgeOverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE);
        Win32Interop.SetWindowLongPtr(
            hwnd,
            Win32Interop.GWL_EXSTYLE,
            (nint)(exStyle | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TRANSPARENT));
    }

    public void UpdateState(PredictiveEdgeState state)
    {
        Dispatcher.BeginInvoke(() => ApplyState(state));
    }

    private void ApplyState(PredictiveEdgeState state)
    {
        if (!state.IsVisible)
        {
            if (_isShowing)
            {
                _isShowing = false;
                _wasArmed = false;
                var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                fadeOut.Completed += (_, _) =>
                {
                    if (!_isShowing) Hide();
                };
                BeginAnimation(OpacityProperty, fadeOut);
            }
            return;
        }

        if (!IsVisible)
        {
            Show();
        }
        _isShowing = true;

        BeginAnimation(OpacityProperty, null);

        var (glyph, label) = DescribeAction(state.Action);
        ActionGlyph.Text = glyph;
        ActionLabel.Text = label;

        var (pxX, pxY) = Win32Interop.NormalizedToPrimaryScreenPx(state.IsLeftEdge ? 0.0 : 1.0, state.NormalizedY);
        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            scaleX = src.CompositionTarget.TransformFromDevice.M11;
            scaleY = src.CompositionTarget.TransformFromDevice.M22;
        }

        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double targetY = Math.Clamp(pxY * scaleY - Height / 2.0, 24.0, Math.Max(24.0, screenH - Height - 48.0));
        Top = targetY;

        // Rubber-band pull distance in DIPs (0 .. 32px)
        double clampedProg = Math.Clamp(state.Progress, 0.0, 1.35);
        double slidePx = Math.Min(32.0, clampedProg * 24.0);

        if (state.IsLeftEdge)
        {
            CapsuleBorder.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            Left = Math.Max(0, pxX * scaleX);
            CapsuleSlide.X = -14.0 + slidePx;
        }
        else
        {
            CapsuleBorder.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            Left = Math.Max(0, screenW - Width);
            CapsuleSlide.X = 14.0 - slidePx;
        }

        Opacity = Math.Clamp(0.25 + clampedProg * 0.75, 0.0, 1.0);
        double scale = state.IsArmed ? 1.04 : (0.88 + Math.Min(1.0, clampedProg) * 0.12);
        CapsuleScale.ScaleX = scale;
        CapsuleScale.ScaleY = scale;

        if (state.IsArmed != _wasArmed)
        {
            _wasArmed = state.IsArmed;
        }

        CapsuleBorder.BorderBrush = state.IsArmed ? ArmedBorderBrush : IdleBorderBrush;
        IconBadge.Background = state.IsArmed ? ArmedBadgeBrush : IdleBadgeBrush;
        ActionGlyph.Foreground = state.IsArmed ? AccentGlyphBrush : IdleGlyphBrush;
    }

    private static (string Glyph, string Label) DescribeAction(ActionType action) => action switch
    {
        ActionType.NavigateBack => ("\uE72B", "Back"),
        ActionType.NavigateForward => ("\uE72A", "Forward"),
        ActionType.PreviousTab => ("\uE72B", "Prev Tab"),
        ActionType.NextTab => ("\uE72A", "Next Tab"),
        ActionType.MinimizeWindow => ("\uE921", "Minimize"),
        ActionType.RestoreLastWindow => ("\uE923", "Restore"),
        ActionType.ToggleGhostMode => ("\uED1A", "Ghost"),
        ActionType.OpenRadialWheel => ("\uE790", "Radial"),
        ActionType.OpenSnipVault => ("\uE8C8", "Snip Vault"),
        ActionType.StartRegionSnip => ("\uE7A6", "Region Snip"),
        _ => ("\uE8AB", action.ToString())
    };
}
