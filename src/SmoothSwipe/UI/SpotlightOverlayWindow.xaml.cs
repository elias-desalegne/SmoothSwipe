using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using SmoothSwipe.Actions;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

public partial class SpotlightOverlayWindow : Window, ISpotlightOverlay
{
    private nint _hwnd;
    private bool _isClosed;
    private int _animGeneration;

    public nint Handle => _hwnd;

    public SpotlightOverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtr(_hwnd, Win32Interop.GWL_EXSTYLE);
        Win32Interop.SetWindowLongPtr(
            _hwnd,
            Win32Interop.GWL_EXSTYLE,
            (nint)(exStyle | Win32Interop.WS_EX_TRANSPARENT | Win32Interop.WS_EX_NOACTIVATE | Win32Interop.WS_EX_TOOLWINDOW));
    }

    public void ShowBehind(nint targetHwnd, double dimOpacity)
    {
        if (_isClosed) return;

        Dispatcher.Invoke(() =>
        {
            if (_isClosed) return;
            _animGeneration++;

            if (!IsVisible)
            {
                Show();
            }

            if (_hwnd == 0)
            {
                _hwnd = new WindowInteropHelper(this).Handle;
            }

            if (_hwnd != 0 && targetHwnd != 0)
            {
                // Use exact physical virtual-screen pixels so mixed-DPI multi-monitor setups are covered cleanly.
                var vRect = Win32Interop.GetVirtualScreenRect();
                int vW = Math.Max(1, vRect.Right - vRect.Left);
                int vH = Math.Max(1, vRect.Bottom - vRect.Top);

                bool targetIsTopMost = (Win32Interop.GetWindowLongPtr(targetHwnd, Win32Interop.GWL_EXSTYLE) & Win32Interop.WS_EX_TOPMOST) != 0;
                if (!targetIsTopMost)
                {
                    Win32Interop.SetWindowPos(
                        _hwnd,
                        Win32Interop.HWND_NOTOPMOST,
                        vRect.Left, vRect.Top, vW, vH,
                        Win32Interop.SWP_NOACTIVATE);
                }

                Win32Interop.SetWindowPos(
                    _hwnd,
                    targetHwnd,
                    vRect.Left, vRect.Top, vW, vH,
                    Win32Interop.SWP_NOACTIVATE);
            }

            var fade = new DoubleAnimation(Math.Clamp(dimOpacity, 0.15, 0.90), TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
        });
    }

    public void HideOverlay()
    {
        if (_isClosed) return;

        Dispatcher.Invoke(() =>
        {
            if (_isClosed || !IsVisible) return;
            int gen = ++_animGeneration;

            var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            fade.Completed += (_, _) =>
            {
                if (!_isClosed && gen == _animGeneration && Opacity <= 0.02)
                {
                    Hide();
                }
            };
            BeginAnimation(OpacityProperty, fade);
        });
    }

    public void CloseOverlay()
    {
        if (_isClosed) return;
        _isClosed = true;
        if (!Dispatcher.HasShutdownStarted)
        {
            Dispatcher.Invoke(Close);
        }
    }
}
