using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SmoothSwipe.Actions;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

public partial class OsdWindow : Window
{
    private readonly DispatcherTimer _hideTimer;
    private int _animGeneration;

    public OsdWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _hideTimer.Tick += (_, _) => FadeOut();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE);
        Win32Interop.SetWindowLongPtr(
            hwnd,
            Win32Interop.GWL_EXSTYLE,
            (nint)(exStyle | Win32Interop.WS_EX_TRANSPARENT | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE));
    }

    public void ShowFeedback(ActionFeedback feedback)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _animGeneration++;

            IconText.Text = feedback.Icon;
            TitleText.Text = feedback.Title;
            SubtitleText.Text = feedback.Subtitle;
            SubtitleText.Visibility = string.IsNullOrWhiteSpace(feedback.Subtitle)
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (feedback.ProgressPercent is double pct)
            {
                ProgressTrack.Visibility = Visibility.Visible;
                double maxW = 215.0;
                ProgressFill.Width = Math.Clamp(pct / 100.0, 0.0, 1.0) * maxW;
            }
            else
            {
                ProgressTrack.Visibility = Visibility.Collapsed;
            }

            PositionBottomCenter();

            bool wasHidden = !IsVisible || Opacity < 0.05;
            if (!IsVisible)
            {
                PillTransform.Y = 8;
                Show();
            }

            var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fadeIn);

            if (wasHidden)
            {
                var slideIn = new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                PillTransform.BeginAnimation(TranslateTransform.YProperty, slideIn);
            }
            else
            {
                PillTransform.BeginAnimation(TranslateTransform.YProperty, null);
                PillTransform.Y = 0;
            }

            _hideTimer.Stop();
            _hideTimer.Start();
        });
    }

    private void FadeOut()
    {
        _hideTimer.Stop();
        int gen = ++_animGeneration;

        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (gen == _animGeneration && Opacity <= 0.02)
            {
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fadeOut);

        var slideOut = new DoubleAnimation(6.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        PillTransform.BeginAnimation(TranslateTransform.YProperty, slideOut);
    }

    private void PositionBottomCenter()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Left + (work.Width - Width) / 2.0;
        Top = work.Bottom - 110;
    }
}
