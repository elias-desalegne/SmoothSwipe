using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using SmoothSwipe.Actions;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.Native;
using SmoothSwipe.Services;
using SmoothSwipe.UI.ViewModels;

namespace SmoothSwipe.UI;

public partial class SettingsWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly GestureCoordinator _coordinator;
    private readonly SettingsViewModel _viewModel;
    private readonly Action<ActionFeedback> _testOsdAction;
    private bool _allowClose;
    private IReadOnlyList<TouchContact> _lastPadContacts = [];
    private IReadOnlyList<TouchContact> _lastScreenContacts = [];

    public SettingsWindow(
        SettingsService settingsService,
        GestureCoordinator coordinator,
        Action<ActionFeedback> testOsdAction)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _coordinator = coordinator;
        _testOsdAction = testOsdAction;
        _viewModel = new SettingsViewModel(settingsService, coordinator);
        DataContext = _viewModel;

        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        Closed += OnClosed;

        _coordinator.PauseStateChanged += OnPauseStateChanged;
        _coordinator.TelemetryFrameReceived += OnTelemetryFrameReceived;
        _coordinator.TouchscreenTelemetryFrameReceived += OnTouchscreenTelemetryReceived;
        _coordinator.ActivityLogged += OnActivityLogged;
        _coordinator.DiagnosticLogged += OnDiagnosticLogged;
        _settingsService.SettingsChanged += OnExternalSettingsChanged;

        UpdatePauseVisuals(_coordinator.IsPaused);
    }

    public void PrepareForExit() => _allowClose = true;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.ApplyWindows11MicaDark(hwnd);
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            Win32Interop.TrimWorkingSet();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _coordinator.PauseStateChanged -= OnPauseStateChanged;
        _coordinator.TelemetryFrameReceived -= OnTelemetryFrameReceived;
        _coordinator.TouchscreenTelemetryFrameReceived -= OnTouchscreenTelemetryReceived;
        _coordinator.ActivityLogged -= OnActivityLogged;
        _coordinator.DiagnosticLogged -= OnDiagnosticLogged;
        _settingsService.SettingsChanged -= OnExternalSettingsChanged;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageGestures is null || PageTouchscreen is null || PageOverlays is null ||
            PageBehavior is null || PageProfiles is null || PageDiagnostics is null)
            return;

        PageGestures.Visibility = NavGestures.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageTouchscreen.Visibility = NavTouchscreen.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageOverlays.Visibility = NavOverlays.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageBehavior.Visibility = NavBehavior.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageProfiles.Visibility = NavProfiles.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDiagnostics.Visibility = NavDiagnostics.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavProfiles.IsChecked == true)
        {
            _viewModel.RefreshRunningProcesses();
        }
        else if (NavDiagnostics.IsChecked == true)
        {
            _viewModel.RefreshSystemStatus();
            RenderVisualizer();
        }
    }

    private void TestOsdBtn_Click(object sender, RoutedEventArgs e)
    {
        _testOsdAction(new ActionFeedback("\uE8AB", "SmoothSwipe Ready", "Touchpad & Touchscreen active", 72));
    }

    private void PreviewMinimizeBtn_Click(object sender, RoutedEventArgs e)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            _coordinator.PreviewWindowAnimation(hwnd, WindowTransitionKind.Minimize, _viewModel.BuildPreviewTransitionOptions());
        }
    }

    private void PreviewMaximizeBtn_Click(object sender, RoutedEventArgs e)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            _coordinator.PreviewWindowAnimation(hwnd, WindowTransitionKind.Maximize, _viewModel.BuildPreviewTransitionOptions());
        }
    }

    private void OnPauseStateChanged(bool paused) =>
        Dispatcher.BeginInvoke(() => UpdatePauseVisuals(paused));

    private void OnActivityLogged(string activity) =>
        Dispatcher.BeginInvoke(() => _viewModel.LastActivity = activity);

    private void OnDiagnosticLogged(GestureDiagnosticEvent diag) =>
        Dispatcher.BeginInvoke(() => _viewModel.AppendDiagnostic(diag));

    private void OnExternalSettingsChanged(AppSettings s) =>
        Dispatcher.BeginInvoke(() => _viewModel.RefreshSystemStatus());

    private void UpdatePauseVisuals(bool paused)
    {
        _viewModel.IsPaused = paused;
        if (paused)
        {
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("DangerBrush");
            StatusLabel.Text = "Paused";
            QuickPauseBtn.Content = "Resume";
        }
        else
        {
            StatusDot.Fill = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            StatusLabel.Text = "Active";
            QuickPauseBtn.Content = "Pause";
        }
    }

    private void OnTelemetryFrameReceived(TouchFrame frame)
    {
        if (NavDiagnostics.IsChecked != true)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            _lastPadContacts = frame.Contacts;
            RenderVisualizer();
        });
    }

    private void OnTouchscreenTelemetryReceived(TouchFrame frame)
    {
        if (NavDiagnostics.IsChecked != true)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            _lastScreenContacts = frame.Contacts;
            RenderVisualizer();
        });
    }

    private void RenderVisualizer()
    {
        TouchpadVisualizerCanvas.Children.Clear();
        double w = TouchpadVisualizerCanvas.ActualWidth;
        double h = TouchpadVisualizerCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        // Top-edge brightness zone guide
        var topZone = new System.Windows.Shapes.Rectangle
        {
            Width = w,
            Height = h * 0.11,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(14, 96, 205, 255))
        };
        Canvas.SetLeft(topZone, 0);
        Canvas.SetTop(topZone, 0);
        TouchpadVisualizerCanvas.Children.Add(topZone);

        // Left & right Predictive Screen-Margin guides
        double edgeW = w * 0.062;
        var leftEdge = new System.Windows.Shapes.Rectangle
        {
            Width = edgeW,
            Height = h,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(14, 108, 203, 95))
        };
        Canvas.SetLeft(leftEdge, 0);
        Canvas.SetTop(leftEdge, 0);
        TouchpadVisualizerCanvas.Children.Add(leftEdge);

        var rightEdge = new System.Windows.Shapes.Rectangle
        {
            Width = edgeW,
            Height = h,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(14, 108, 203, 95))
        };
        Canvas.SetLeft(rightEdge, w - edgeW);
        Canvas.SetTop(rightEdge, 0);
        TouchpadVisualizerCanvas.Children.Add(rightEdge);

        DrawContacts(_lastPadContacts, w, h,
            (System.Windows.Media.Brush)FindResource("AccentBrush"),
            new SolidColorBrush(System.Windows.Media.Color.FromArgb(64, 96, 205, 255)),
            "P");

        DrawContacts(_lastScreenContacts, w, h,
            (System.Windows.Media.Brush)FindResource("SuccessBrush"),
            new SolidColorBrush(System.Windows.Media.Color.FromArgb(64, 108, 203, 95)),
            "S");
    }

    private void DrawContacts(
        IReadOnlyList<TouchContact> contacts,
        double w,
        double h,
        System.Windows.Media.Brush dotBrush,
        System.Windows.Media.Brush haloBrush,
        string prefix)
    {
        foreach (var c in contacts)
        {
            double x = c.NormalizedX * w;
            double y = c.NormalizedY * h;

            var halo = new Ellipse { Width = 34, Height = 34, Fill = haloBrush };
            Canvas.SetLeft(halo, x - 17);
            Canvas.SetTop(halo, y - 17);
            TouchpadVisualizerCanvas.Children.Add(halo);

            var dot = new Ellipse { Width = 14, Height = 14, Fill = dotBrush };
            Canvas.SetLeft(dot, x - 7);
            Canvas.SetTop(dot, y - 7);
            TouchpadVisualizerCanvas.Children.Add(dot);

            var label = new TextBlock
            {
                Text = $"{prefix}#{c.ContactId}",
                FontSize = 10,
                Foreground = System.Windows.Media.Brushes.White
            };
            Canvas.SetLeft(label, x + 10);
            Canvas.SetTop(label, y - 8);
            TouchpadVisualizerCanvas.Children.Add(label);
        }
    }
}
