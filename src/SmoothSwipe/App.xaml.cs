using System.Threading;
using System.Windows;
using SmoothSwipe.Actions;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.Native;
using SmoothSwipe.Services;
using SmoothSwipe.UI;

namespace SmoothSwipe;

public partial class App : System.Windows.Application
{
    private static readonly uint ShowSettingsMessage = Win32Interop.RegisterWindowMessage("SmoothSwipe_ShowSettings_v1");

    private Mutex? _singleInstanceMutex;
    private SettingsService? _settingsService;
    private GestureCoordinator? _coordinator;
    private OsdWindow? _osdWindow;
    private RadialWheelWindow? _radialWheelWindow;
    private SnipVaultService? _snipVaultService;
    private SnipVaultWindow? _snipVaultWindow;
    private RegionSnipWindow? _regionSnipWindow;
    private WaterRippleWindow? _waterRippleWindow;
    private PredictiveEdgeOverlayWindow? _predictiveEdgeWindow;
    private readonly Dictionary<nint, ShelfEdgeTabWindow> _shelfTabs = new();
    private TrayService? _trayService;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF caps Timeline/render pacing at 60 fps unless overridden; window transitions must follow the display refresh rate.
        System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
            typeof(System.Windows.Media.Animation.Timeline),
            new FrameworkPropertyMetadata(240));

        base.OnStartup(e);

        Win32Interop.EnableDarkMenus();

        _singleInstanceMutex = new Mutex(true, @"Global\SmoothSwipe_SingleInstance_Mutex_v1", out bool createdNew);
        if (!createdNew)
        {
            if (ShowSettingsMessage != 0)
            {
                _ = Win32Interop.AllowSetForegroundWindow(Win32Interop.ASFW_ANY);
                _ = Win32Interop.PostMessage(Win32Interop.HWND_BROADCAST, ShowSettingsMessage, 0, 0);
            }
            Shutdown();
            return;
        }

        _settingsService = new SettingsService();
        _snipVaultService = new SnipVaultService();
        _coordinator = new GestureCoordinator(_settingsService, () => new SpotlightOverlayWindow());
        _trayService = new TrayService();

        _coordinator.FeedbackRequested += OnFeedbackRequested;
        _coordinator.SliderFeedbackRequested += OnSliderFeedbackRequested;
        _coordinator.RadialWheelRequestedAt += OnRadialWheelRequested;
        _coordinator.RadialWheelVectorUpdated += OnRadialWheelVectorUpdated;
        _coordinator.RadialWheelTouchReleased += OnRadialWheelTouchReleased;
        _coordinator.SnipVaultRequestedAt += OnSnipVaultRequested;
        _coordinator.RegionSnipRequested += OnRegionSnipRequested;
        _coordinator.LiveSnipTouchReleased += () => _regionSnipWindow?.CommitFromTouchRelease();
        _coordinator.FullScreenCaptureRequested += OnFullScreenCaptureRequested;
        _coordinator.VisualHapticRequestedAt += OnVisualHapticRequested;
        _coordinator.PredictiveEdgeChanged += state => EnsurePredictiveEdgeWindow().UpdateState(state);
        _coordinator.PauseStateChanged += paused => _trayService.UpdatePauseState(paused);

        _coordinator.ShelfService.WindowShelved += OnWindowShelved;
        _coordinator.ShelfService.WindowUnshelved += OnWindowUnshelved;

        _trayService.OpenSettingsRequested += ShowSettingsWindow;
        _trayService.TogglePauseRequested += () => _coordinator.TogglePause();
        _trayService.RestoreLastWindowRequested += () => _coordinator.TriggerManualAction(ActionType.RestoreLastWindow);
        _trayService.OpenRadialWheelRequested += () => _coordinator.TriggerManualAction(ActionType.OpenSnipVault);
        _trayService.TakeRegionSnipRequested += OnRegionSnipRequested;
        _trayService.CaptureFullScreenRequested += OnFullScreenCaptureRequested;
        _trayService.ToggleSpotlightRequested += () => _coordinator.TriggerManualAction(ActionType.ToggleFocusSpotlight);
        _trayService.RestartAsAdminRequested += RestartAsAdministrator;
        _trayService.ExitRequested += ExitApplication;

        _coordinator.Start();

        // Allow non-elevated second-instance launches to wake an elevated SmoothSwipe Settings window
        if (_coordinator.MessageWindowHandle != 0)
        {
            if (ShowSettingsMessage != 0)
            {
                _ = Win32Interop.ChangeWindowMessageFilterEx(
                    _coordinator.MessageWindowHandle,
                    ShowSettingsMessage,
                    Win32Interop.MSGFLT_ALLOW,
                    0);
            }
            _ = Win32Interop.AddClipboardFormatListener(_coordinator.MessageWindowHandle);
            _coordinator.AddMessageHook(OnSingleInstanceMessage);
        }

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            ShowSettingsWindow();
        }
        else
        {
            if (_settingsService.Current.ShowOsdNotifications)
            {
                EnsureOsdWindow().ShowFeedback(new ActionFeedback("\uE8AB", "SmoothSwipe Active", "Running in system tray"));
            }
            Win32Interop.TrimWorkingSet();
        }
    }

    private void OnFeedbackRequested(ActionFeedback feedback)
    {
        if (_settingsService?.Current.ShowOsdNotifications == true)
        {
            EnsureOsdWindow().ShowFeedback(feedback);
        }
    }

    private void OnSliderFeedbackRequested(ActionFeedback feedback)
    {
        // Always show minimal slider pill while actively scrubbing Volume / Brightness / Opacity
        EnsureOsdWindow().ShowFeedback(feedback);
    }

    private void OnRadialWheelRequested(bool openedByTouch, (int X, int Y)? screenPx)
    {
        if (_settingsService is null) return;
        EnsureRadialWheelWindow().OpenAtCursor(_settingsService.Current.RadialWheelActions, openedByTouch, screenPx);
    }

    private void OnRadialWheelVectorUpdated(double dx, double dy)
    {
        _radialWheelWindow?.UpdateFromTouchVector(dx, dy);
    }

    private void OnRadialWheelTouchReleased()
    {
        _radialWheelWindow?.CommitTouchRelease();
    }

    private void OnSnipVaultRequested((int X, int Y)? screenPx)
    {
        EnsureSnipVaultWindow().ToggleAtCursor(screenPx);
    }

    private void OnRegionSnipRequested()
    {
        _snipVaultWindow?.DismissIfOpen();
        EnsureRegionSnipWindow().BeginSnip();
    }

    private void OnFullScreenCaptureRequested()
    {
        _snipVaultService?.CaptureActiveMonitor();
    }

    private void OnVisualHapticRequested(ActionType action, (int X, int Y)? screenPx)
    {
        if (_settingsService?.Current.EnableVisualHaptics != true)
            return;

        var tone = action switch
        {
            ActionType.ToggleGhostMode or ActionType.ToggleFocusSpotlight => RippleTone.Violet,
            ActionType.TogglePinToTop or ActionType.OpenRadialWheel => RippleTone.Mint,
            _ => RippleTone.PureWater
        };

        bool isPopup = action is ActionType.OpenSnipVault or ActionType.OpenRadialWheel;
        bool isSnip = action == ActionType.StartRegionSnip;
        bool allowLiveRecapture = !isPopup && !isSnip;
        float durationScale = isSnip ? 0.58f : 1.0f;

        Func<nint>? behindProvider = action switch
        {
            ActionType.OpenSnipVault => () => _snipVaultWindow?.ActiveHandle ?? 0,
            ActionType.OpenRadialWheel => () => _radialWheelWindow?.ActiveHandle ?? 0,
            ActionType.StartRegionSnip => () => _regionSnipWindow?.OverlayHandle ?? 0,
            _ => null
        };

        EnsureWaterRippleWindow().TriggerAtCursor(tone, allowLiveRecapture, durationScale, behindProvider, screenPx);
    }

    private WaterRippleWindow EnsureWaterRippleWindow() =>
        _waterRippleWindow ??= new WaterRippleWindow();

    private PredictiveEdgeOverlayWindow EnsurePredictiveEdgeWindow() =>
        _predictiveEdgeWindow ??= new PredictiveEdgeOverlayWindow();

    private void OnWindowShelved(ShelvedWindowState state)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_shelfTabs.TryGetValue(state.Hwnd, out var existing))
            {
                existing.Close();
                _shelfTabs.Remove(state.Hwnd);
            }

            var tab = new ShelfEdgeTabWindow(state);
            tab.PeekRequested += hwnd => _coordinator?.ShelfService.PeekWindow(hwnd);
            tab.RetractPeekRequested += hwnd => _coordinator?.ShelfService.RetractPeek(hwnd);
            tab.UnshelfRequested += hwnd => _coordinator?.ShelfService.UnshelfWindow(hwnd);
            _shelfTabs[state.Hwnd] = tab;
            tab.Show();
        });
    }

    private void OnWindowUnshelved(nint hwnd)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_shelfTabs.Remove(hwnd, out var tab))
            {
                tab.Close();
            }
        });
    }

    private OsdWindow EnsureOsdWindow() => _osdWindow ??= new OsdWindow();

    private RadialWheelWindow EnsureRadialWheelWindow()
    {
        if (_radialWheelWindow is null)
        {
            _radialWheelWindow = new RadialWheelWindow();
            _radialWheelWindow.ActionSelected += action => _coordinator?.TriggerManualAction(action);
        }
        return _radialWheelWindow;
    }

    private SnipVaultWindow EnsureSnipVaultWindow()
    {
        if (_snipVaultWindow is null)
        {
            _snipVaultWindow = new SnipVaultWindow(_snipVaultService!);
            _snipVaultWindow.RequestRegionSnip += OnRegionSnipRequested;
            _snipVaultWindow.RequestFullScreenCapture += OnFullScreenCaptureRequested;
        }
        return _snipVaultWindow;
    }

    private RegionSnipWindow EnsureRegionSnipWindow() =>
        _regionSnipWindow ??= new RegionSnipWindow(_snipVaultService!);

    private nint OnSingleInstanceMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (ShowSettingsMessage != 0 && (uint)msg == ShowSettingsMessage)
        {
            Dispatcher.BeginInvoke(ShowSettingsWindow);
            handled = true;
        }
        else if ((uint)msg == Win32Interop.WM_CLIPBOARDUPDATE)
        {
            _ = Task.Delay(45).ContinueWith(_ =>
                Dispatcher.BeginInvoke(() => _snipVaultService?.CaptureClipboardImageIfNew()),
                TaskScheduler.Default);
        }
        return 0;
    }

    public void ShowOsdPreview(ActionFeedback feedback)
    {
        EnsureOsdWindow().ShowFeedback(feedback);
    }

    public void RestartAsAdministrator()
    {
        string? exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exePath)) return;

        // Release single-instance mutex before spawning elevated instance so it doesn't exit immediately
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };
            System.Diagnostics.Process.Start(psi);
            ExitApplication();
        }
        catch
        {
            // User cancelled UAC prompt; re-acquire single-instance mutex
            _singleInstanceMutex = new Mutex(true, @"Global\SmoothSwipe_SingleInstance_Mutex_v1", out _);
        }
    }

    private void ShowSettingsWindow()
    {
        if (_settingsService is null || _coordinator is null) return;

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settingsService, _coordinator, ShowOsdPreview);
        }

        if (!_settingsWindow.IsVisible)
        {
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        _settingsWindow.Activate();
        nint hwnd = new System.Windows.Interop.WindowInteropHelper(_settingsWindow).Handle;
        if (hwnd != 0)
        {
            _ = Win32Interop.ForceForegroundWindow(hwnd);
        }
    }

    private void ExitApplication()
    {
        _settingsWindow?.PrepareForExit();
        _settingsWindow?.Close();
        _snipVaultWindow?.PrepareForExit();
        _snipVaultWindow?.Close();
        _regionSnipWindow?.Close();
        _predictiveEdgeWindow?.Close();
        _waterRippleWindow?.Close();
        _radialWheelWindow?.Close();
        foreach (var tab in _shelfTabs.Values.ToList())
        {
            tab.Close();
        }
        _shelfTabs.Clear();
        _osdWindow?.Close();
        if (_coordinator?.MessageWindowHandle is nint msgHwnd && msgHwnd != 0)
        {
            _ = Win32Interop.RemoveClipboardFormatListener(msgHwnd);
        }
        _trayService?.Dispose();
        _coordinator?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
