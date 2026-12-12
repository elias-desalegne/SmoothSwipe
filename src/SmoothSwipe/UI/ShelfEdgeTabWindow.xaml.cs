using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SmoothSwipe.Actions;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

public partial class ShelfEdgeTabWindow : Window
{
    private readonly ShelvedWindowState _state;

    public nint TargetHwnd => _state.Hwnd;

    public event Action<nint>? PeekRequested;
    public event Action<nint>? RetractPeekRequested;
    public event Action<nint>? UnshelfRequested;

    public ShelfEdgeTabWindow(ShelvedWindowState state)
    {
        InitializeComponent();
        _state = state;

        ToolTip = $"{state.Title}\nHover to peek • Click to restore • Right-click to hide peek";

        if (state.Edge == ShelfEdge.Right)
        {
            TabPill.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            TabPill.CornerRadius = new CornerRadius(10, 0, 0, 10);
            AccentBar.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            ChevronIcon.Text = "\uE76B"; // ChevronLeft
            ChevronIcon.Margin = new Thickness(0, 0, 4, 0);
        }
        else
        {
            TabPill.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            TabPill.CornerRadius = new CornerRadius(0, 10, 10, 0);
            AccentBar.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            ChevronIcon.Text = "\uE76C"; // ChevronRight
            ChevronIcon.Margin = new Thickness(4, 0, 0, 0);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE);
        Win32Interop.SetWindowLongPtr(
            hwnd,
            Win32Interop.GWL_EXSTYLE,
            (nint)(exStyle | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE));

        PositionOnEdge(hwnd);
    }

    private void PositionOnEdge(nint hwnd)
    {
        double dpiScaleX = 1.0, dpiScaleY = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        int physW = Math.Max(16, (int)Math.Round(Width * dpiScaleX));
        int physH = Math.Max(64, (int)Math.Round(Height * dpiScaleY));
        var work = _state.MonitorWorkArea;

        int physX = _state.Edge == ShelfEdge.Left
            ? work.Left
            : work.Right - physW;

        int baseTop = work.Top + (int)Math.Round((work.Height - physH) * 0.38);
        int gap = (int)Math.Round(10 * dpiScaleY);
        int offset = (_state.SlotIndex % 5) * (physH + gap);
        int physY = Math.Clamp(baseTop + offset, work.Top + 20, work.Top + Math.Max(20, work.Height - physH - 20));

        Win32Interop.SetWindowPos(
            hwnd,
            Win32Interop.HWND_TOPMOST,
            physX, physY, physW, physH,
            Win32Interop.SWP_NOACTIVATE);
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        TabPill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(100)));
        TabPill.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(245, 32, 38, 52));
        PeekRequested?.Invoke(_state.Hwnd);
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        TabPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0.88, TimeSpan.FromMilliseconds(140)));
        TabPill.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 26, 30, 40));
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        UnshelfRequested?.Invoke(_state.Hwnd);
    }

    private void Window_PreviewTouchUp(object sender, TouchEventArgs e)
    {
        e.Handled = true;
        UnshelfRequested?.Invoke(_state.Hwnd);
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_state.IsPeeking)
        {
            RetractPeekRequested?.Invoke(_state.Hwnd);
        }
        else
        {
            UnshelfRequested?.Invoke(_state.Hwnd);
        }
    }
}
