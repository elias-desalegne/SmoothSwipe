using SmoothSwipe.Actions;
using SmoothSwipe.Models;
using SmoothSwipe.Native;
using SmoothSwipe.Services;

namespace SmoothSwipe.Engine;

/// <summary>
/// Central coordinator uniting Precision Touchpad Raw Input, Touchscreen Gesture Engine,
/// Global Hotkeys, Per-App Profiles, Fullscreen Game Auto-Pause, Actions, Predictive Edge UI, and OSD feedback.
/// </summary>
public sealed class GestureCoordinator : IDisposable
{
    private static readonly HashSet<string> ChromiumProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "vivaldi", "arc", "opera", "thorium", "chromium"
    };

    private readonly SettingsService _settingsService;
    private readonly PrecisionTouchpadListener _touchpadListener;
    private readonly TouchscreenListener _touchscreenListener;
    private readonly TouchscreenFlickRecognizer _touchscreenFlickRecognizer;
    private readonly TouchscreenGestureRecognizer _touchscreenRecognizer;
    private readonly NotificationDismissService _notificationDismissService;
    private readonly GestureRecognizer _recognizer;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly WindowActionService _actionService;
    private readonly TriggerDeduplicator _deduplicator = new();
    private PrecisionTouchpadConfig _windowsTouchpadConfig = PrecisionTouchpadConfig.LoadFromRegistry();
    private bool? _lastAppliedStartWithWindows;

    public bool IsPaused { get; private set; }
    public bool IsTouchpadDetected => _touchpadListener.IsTouchpadDetected;
    public bool IsTouchscreenDetected => _touchscreenListener.IsTouchscreenDetected;
    public PrecisionTouchpadConfig WindowsTouchpadConfig => _windowsTouchpadConfig;
    public string LastGestureSummary { get; private set; } = "Ready";
    public WindowShelfService ShelfService => _actionService.ShelfService;
    public FocusSpotlightService SpotlightService => _actionService.SpotlightService;

    public event Action<bool>? PauseStateChanged;
    public event Action<ActionFeedback>? FeedbackRequested;
    public event Action<ActionFeedback>? SliderFeedbackRequested;
    public event Action<bool>? RadialWheelRequested;
    public event Action<bool, (int X, int Y)?>? RadialWheelRequestedAt;
    public event Action<double, double>? RadialWheelVectorUpdated;
    public event Action? RadialWheelTouchReleased;
    public event Action? SnipVaultRequested;
    public event Action<(int X, int Y)?>? SnipVaultRequestedAt;
    public event Action? RegionSnipRequested;
    public event Action? LiveSnipTouchReleased;
    public event Action? FullScreenCaptureRequested;
    public event Action<ActionType>? VisualHapticRequested;
    public event Action<ActionType, (int X, int Y)?>? VisualHapticRequestedAt;
    public event Action? WindowTransitionStarting;
    public event Action<PredictiveEdgeState>? PredictiveEdgeChanged;
    public event Action<TouchFrame>? TelemetryFrameReceived;
    public event Action<TouchFrame>? TouchscreenTelemetryFrameReceived;
    public event Action<string>? ActivityLogged;
    public event Action<GestureDiagnosticEvent>? DiagnosticLogged;

    public GestureCoordinator(
        SettingsService settingsService,
        Func<ISpotlightOverlay>? spotlightOverlayFactory = null)
    {
        _settingsService = settingsService;
        _touchpadListener = new PrecisionTouchpadListener();
        _touchscreenListener = new TouchscreenListener();
        _touchscreenFlickRecognizer = new TouchscreenFlickRecognizer();
        _notificationDismissService = new NotificationDismissService();
        _actionService = new WindowActionService(() => _settingsService.Current, spotlightOverlayFactory: spotlightOverlayFactory);
        _hotkeyManager = new GlobalHotkeyManager();
        _recognizer = new GestureRecognizer(() => _settingsService.Current, IsScrubTriggerBound, IsTriggerBound);
        _touchscreenRecognizer = new TouchscreenGestureRecognizer(
            () => _settingsService.Current,
            ResolveActiveTouchscreenAction,
            IsChromiumForeground);

        _touchpadListener.FrameReceived += OnTouchFrame;
        _touchscreenListener.FrameReceived += OnTouchscreenFrame;

        _touchscreenFlickRecognizer.RightFlickDetected += OnTouchscreenRightFlick;
        _notificationDismissService.NotificationDismissed += detail =>
        {
            LastGestureSummary = detail;
            ActivityLogged?.Invoke(detail);
        };

        _recognizer.GestureTriggered += OnGestureTriggered;
        _recognizer.ScrubDelta += OnScrubDelta;
        _recognizer.RadialWheelOpened += OnRadialWheelOpenedByTouchpad;
        _recognizer.RadialWheelMoved += OnRadialWheelMovedByTouch;
        _recognizer.RadialWheelReleased += OnRadialWheelReleasedByTouch;
        _recognizer.LiveSnipReleased += () => LiveSnipTouchReleased?.Invoke();
        _recognizer.DiagnosticLogged += diag => DiagnosticLogged?.Invoke(diag);

        _touchscreenRecognizer.GestureTriggered += OnTouchscreenGestureTriggered;
        _touchscreenRecognizer.ScrubDelta += OnTouchscreenScrubDelta;
        _touchscreenRecognizer.PredictiveEdgeChanged += state => PredictiveEdgeChanged?.Invoke(state);
        _touchscreenRecognizer.RadialWheelOpened += OnRadialWheelOpenedByTouchscreen;
        _touchscreenRecognizer.RadialWheelMoved += OnRadialWheelMovedByTouch;
        _touchscreenRecognizer.RadialWheelReleased += OnRadialWheelReleasedByTouch;
        _touchscreenRecognizer.DiagnosticLogged += diag => DiagnosticLogged?.Invoke(diag);

        _hotkeyManager.HotkeyTriggerFired += OnHotkeyTriggered;
        _hotkeyManager.DirectActionHotkeyFired += OnDirectActionHotkeyFired;
        _hotkeyManager.MasterPauseHotkeyFired += TogglePause;
        _settingsService.SettingsChanged += ApplySettings;
    }

    public void Start()
    {
        _touchpadListener.Start();
        _touchscreenListener.Start();
        _touchpadListener.AddMessageHook(OnSystemMessage);
        _hotkeyManager.Attach(_touchpadListener);
        ApplySettings(_settingsService.Current);
    }

    public void RefreshWindowsTouchpadConfig() =>
        _windowsTouchpadConfig = PrecisionTouchpadConfig.LoadFromRegistry();

    private nint OnSystemMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_SETTINGCHANGE = 0x001A;
        if (msg == WM_SETTINGCHANGE)
        {
            RefreshWindowsTouchpadConfig();
            _hotkeyManager.RegisterFromSettings(_settingsService.Current, _windowsTouchpadConfig);
        }
        return 0;
    }

    public nint MessageWindowHandle => _touchpadListener.WindowHandle;
    public void AddMessageHook(System.Windows.Interop.HwndSourceHook hook) => _touchpadListener.AddMessageHook(hook);

    public void ApplySettings(AppSettings settings)
    {
        RefreshWindowsTouchpadConfig();
        _touchpadListener.IsEnabled = settings.EnableNativeTouchpad;
        _touchscreenListener.IsEnabled = settings.EnableTouchscreenGestures || settings.EnableTouchscreenNotificationFlick;
        _touchscreenFlickRecognizer.Reset();
        _touchscreenRecognizer.Reset();
        _recognizer.Reset();
        _deduplicator.Reset();
        _hotkeyManager.RegisterFromSettings(settings, _windowsTouchpadConfig);
        _actionService.SpotlightService.UpdateDimOpacity(settings.FocusSpotlightDimPercent / 100.0);

        if (settings.StartWithWindows || _lastAppliedStartWithWindows == true)
        {
            StartupManager.SetStartupEnabled(settings.StartWithWindows);
        }
        _lastAppliedStartWithWindows = settings.StartWithWindows;
    }

    public void TogglePause()
    {
        IsPaused = !IsPaused;
        _touchscreenFlickRecognizer.Reset();
        _touchscreenRecognizer.Reset();
        _recognizer.Reset();
        _deduplicator.Reset();
        _hotkeyManager.SetSuspended(IsPaused, _settingsService.Current, _windowsTouchpadConfig);
        PauseStateChanged?.Invoke(IsPaused);

        var fb = IsPaused
            ? new ActionFeedback("\uE769", "SmoothSwipe Paused", "Gestures temporarily disabled")
            : new ActionFeedback("\uE768", "SmoothSwipe Active", "Gestures resumed");

        if (_settingsService.Current.ShowOsdNotifications)
        {
            FeedbackRequested?.Invoke(fb);
        }
        ActivityLogged?.Invoke(IsPaused ? "Paused" : "Resumed");
    }

    public void PreviewWindowAnimation(nint hwnd, WindowTransitionKind kind, WindowTransitionOptions options)
    {
        WindowTransitionStarting?.Invoke();
        _actionService.PreviewWindowAnimation(hwnd, kind, options);
    }

    public void TriggerManualAction(ActionType action)
    {
        if (action == ActionType.OpenRadialWheel)
        {
            var threeHold = _settingsService.Current.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.ThreeFingerHold);
            var fourHold = _settingsService.Current.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerHold);
            if ((threeHold is not null && threeHold.Enabled && threeHold.Action == ActionType.OpenSnipVault) ||
                (fourHold is not null && fourHold.Enabled && fourHold.Action == ActionType.OpenSnipVault))
            {
                EmitSnipVault(null);
                return;
            }
            EmitRadialWheel(openedByTouch: false, screenPx: null);
            return;
        }
        if (action == ActionType.OpenSnipVault)
        {
            EmitSnipVault(null);
            return;
        }
        if (action == ActionType.StartRegionSnip)
        {
            RegionSnipRequested?.Invoke();
            return;
        }
        if (action == ActionType.CaptureFullScreen)
        {
            FullScreenCaptureRequested?.Invoke();
            return;
        }
        if (action == ActionType.TogglePause)
        {
            TogglePause();
            return;
        }
        if (IsWindowTransitionAction(action))
        {
            WindowTransitionStarting?.Invoke();
        }
        var fb = _actionService.Execute(action);
        if (fb is not null && _settingsService.Current.ShowOsdNotifications)
        {
            FeedbackRequested?.Invoke(fb.Value);
        }
    }

    private void OnTouchFrame(TouchFrame frame)
    {
        TelemetryFrameReceived?.Invoke(frame);
        if (IsPaused) return;
        _deduplicator.OnTouchFrame(frame.Contacts.Count, frame.TimestampUtc);
        _recognizer.ProcessFrame(frame);
    }

    private void OnTouchscreenFrame(TouchFrame frame)
    {
        TouchscreenTelemetryFrameReceived?.Invoke(frame);
        if (IsPaused) return;

        var settings = _settingsService.Current;
        if (settings.EnableTouchscreenNotificationFlick)
        {
            _touchscreenFlickRecognizer.ProcessFrame(frame);
        }

        if (settings.EnableTouchscreenGestures)
        {
            _touchscreenRecognizer.ProcessFrame(frame);
        }
    }

    private void OnTouchscreenRightFlick(double startX, double startY)
    {
        if (IsPaused || !_settingsService.Current.EnableTouchscreenNotificationFlick)
            return;

        _notificationDismissService.TryDismissAtNormalizedPointAsync(startX, startY);
    }

    private void OnHotkeyTriggered(GestureTrigger trigger)
    {
        if (IsPaused) return;
        ExecuteTrigger(trigger, source: TriggerDeduplicator.SourceHotkey);
    }

    private void OnDirectActionHotkeyFired(ActionType action)
    {
        if (IsPaused) return;
        if (ShouldAutoPauseForCurrentApp(out _)) return;

        if (!_deduplicator.ShouldAllow(null, action, TriggerDeduplicator.SourceHotkey, DateTime.UtcNow))
            return;

        LastGestureSummary = $"Hotkey → {action}";
        ActivityLogged?.Invoke(LastGestureSummary);

        if (action == ActionType.OpenRadialWheel)
        {
            var threeHold = _settingsService.Current.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.ThreeFingerHold);
            var fourHold = _settingsService.Current.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerHold);
            if ((threeHold is not null && threeHold.Enabled && threeHold.Action == ActionType.OpenSnipVault) ||
                (fourHold is not null && fourHold.Enabled && fourHold.Action == ActionType.OpenSnipVault))
            {
                EmitSnipVault(null);
                return;
            }
            EmitRadialWheel(openedByTouch: false, screenPx: null);
            return;
        }

        if (IsWindowTransitionAction(action))
        {
            WindowTransitionStarting?.Invoke();
        }

        var fb = _actionService.Execute(action);
        if (fb is not null && _settingsService.Current.ShowOsdNotifications)
        {
            FeedbackRequested?.Invoke(fb.Value);
        }
    }

    private void OnRadialWheelOpenedByTouchpad()
    {
        if (IsPaused) return;
        if (ShouldAutoPauseForCurrentApp(out var profile)) return;

        var action = ResolveAction(GestureTrigger.FourFingerHold, profile);
        if (action == ActionType.OpenSnipVault)
        {
            LastGestureSummary = "FourFingerHold → OpenSnipVault (touchpad)";
            ActivityLogged?.Invoke(LastGestureSummary);
            EmitVisualHaptic(action, null);
            EmitSnipVault(null);
            return;
        }

        if (action == ActionType.StartRegionSnip)
        {
            LastGestureSummary = "FourFingerHold → StartRegionSnip (touchpad)";
            ActivityLogged?.Invoke(LastGestureSummary);
            EmitVisualHaptic(action, null);
            RegionSnipRequested?.Invoke();
            return;
        }

        LastGestureSummary = "FourFingerHold → OpenRadialWheel (touchpad)";
        ActivityLogged?.Invoke(LastGestureSummary);
        EmitVisualHaptic(ActionType.OpenRadialWheel, null);
        EmitRadialWheel(openedByTouch: true, screenPx: null);
    }

    private void OnRadialWheelOpenedByTouchscreen(double normX, double normY)
    {
        if (IsPaused) return;
        if (ShouldAutoPauseForCurrentApp(out _)) return;

        var screenPx = Win32Interop.NormalizedToPrimaryScreenPx(normX, normY);
        LastGestureSummary = "Touchscreen Hold → OpenRadialWheel";
        ActivityLogged?.Invoke(LastGestureSummary);
        EmitVisualHaptic(ActionType.OpenRadialWheel, screenPx);
        EmitRadialWheel(openedByTouch: true, screenPx: screenPx);
    }

    private void OnRadialWheelMovedByTouch(double dx, double dy) =>
        RadialWheelVectorUpdated?.Invoke(dx, dy);

    private void OnRadialWheelReleasedByTouch() =>
        RadialWheelTouchReleased?.Invoke();

    private void OnGestureTriggered(GestureTrigger trigger)
    {
        if (IsPaused) return;
        ExecuteTrigger(trigger, source: TriggerDeduplicator.SourceTouchpad);
    }

    private void OnTouchscreenGestureTriggered(TouchscreenTrigger trigger, double normX, double normY)
    {
        if (IsPaused) return;
        if (ShouldAutoPauseForCurrentApp(out var profile))
        {
            DiagnosticLogged?.Invoke(new GestureDiagnosticEvent(DateTime.UtcNow, false, "Profile", $"{trigger} paused for {profile?.DisplayName ?? "fullscreen app"}"));
            return;
        }

        var action = ResolveTouchscreenAction(trigger, profile);
        if (action == ActionType.None)
            return;

        if (!_deduplicator.ShouldAllow(null, action, TriggerDeduplicator.SourceTouchscreen, DateTime.UtcNow))
            return;

        var screenPx = Win32Interop.NormalizedToPrimaryScreenPx(normX, normY);
        ExecuteResolvedAction($"{trigger}", action, TriggerDeduplicator.SourceTouchscreen, screenPx);
    }

    private void OnScrubDelta(GestureTrigger trigger, double delta)
    {
        if (IsPaused) return;
        if (ShouldAutoPauseForCurrentApp(out var profile)) return;

        var action = ResolveAction(trigger, profile);
        if (action == ActionType.None) return;

        var fb = _actionService.ExecuteScrub(action, delta);
        if (fb is not null)
        {
            SliderFeedbackRequested?.Invoke(fb.Value);
        }
    }

    private void OnTouchscreenScrubDelta(TouchscreenTrigger trigger, double delta)
    {
        if (IsPaused) return;
        if (ShouldAutoPauseForCurrentApp(out var profile)) return;

        var action = ResolveTouchscreenAction(trigger, profile);
        if (action == ActionType.None) return;

        var fb = _actionService.ExecuteScrub(action, delta);
        if (fb is not null)
        {
            SliderFeedbackRequested?.Invoke(fb.Value);
        }
    }

    private void ExecuteTrigger(GestureTrigger trigger, string source)
    {
        if (source == TriggerDeduplicator.SourceTouchpad && _windowsTouchpadConfig.IsNativeWindowsAction(trigger))
        {
            DiagnosticLogged?.Invoke(new GestureDiagnosticEvent(DateTime.UtcNow, false, "Override", $"{trigger} handled by Windows native gesture"));
            return;
        }

        if (ShouldAutoPauseForCurrentApp(out var profile))
        {
            DiagnosticLogged?.Invoke(new GestureDiagnosticEvent(DateTime.UtcNow, false, "Profile", $"{trigger} paused for {profile?.DisplayName ?? "fullscreen app"}"));
            return;
        }

        var action = ResolveAction(trigger, profile);
        if (action == ActionType.None)
            return;

        if (!_deduplicator.ShouldAllow(trigger, action, source, DateTime.UtcNow))
            return;

        ExecuteResolvedAction($"{trigger}", action, source, screenPx: null);
    }

    private void ExecuteResolvedAction(string triggerName, ActionType action, string source, (int X, int Y)? screenPx)
    {
        if (action == ActionType.TogglePause)
        {
            TogglePause();
            return;
        }

        if (action == ActionType.OpenRadialWheel)
        {
            LastGestureSummary = $"{triggerName} → OpenRadialWheel ({source})";
            ActivityLogged?.Invoke(LastGestureSummary);
            EmitVisualHaptic(action, screenPx);
            EmitRadialWheel(openedByTouch: false, screenPx: screenPx);
            return;
        }

        if (action == ActionType.OpenSnipVault)
        {
            LastGestureSummary = $"{triggerName} → OpenSnipVault ({source})";
            ActivityLogged?.Invoke(LastGestureSummary);
            EmitVisualHaptic(action, screenPx);
            EmitSnipVault(screenPx);
            return;
        }

        if (action == ActionType.StartRegionSnip)
        {
            LastGestureSummary = $"{triggerName} → StartRegionSnip ({source})";
            ActivityLogged?.Invoke(LastGestureSummary);
            EmitVisualHaptic(action, screenPx);
            RegionSnipRequested?.Invoke();
            return;
        }

        if (action == ActionType.CaptureFullScreen)
        {
            LastGestureSummary = $"{triggerName} → CaptureFullScreen ({source})";
            ActivityLogged?.Invoke(LastGestureSummary);
            EmitVisualHaptic(action, screenPx);
            FullScreenCaptureRequested?.Invoke();
            return;
        }

        LastGestureSummary = $"{triggerName} → {action} ({source})";
        ActivityLogged?.Invoke(LastGestureSummary);

        if (IsWindowTransitionAction(action))
        {
            WindowTransitionStarting?.Invoke();
        }
        else if (action is ActionType.ToggleGhostMode or ActionType.ToggleFocusSpotlight or ActionType.TogglePinToTop ||
                 source == TriggerDeduplicator.SourceTouchscreen)
        {
            EmitVisualHaptic(action, screenPx);
        }

        var fb = _actionService.Execute(action);
        if (fb is not null && _settingsService.Current.ShowOsdNotifications)
        {
            FeedbackRequested?.Invoke(fb.Value);
        }
    }

    private void EmitRadialWheel(bool openedByTouch, (int X, int Y)? screenPx)
    {
        RadialWheelRequested?.Invoke(openedByTouch);
        RadialWheelRequestedAt?.Invoke(openedByTouch, screenPx);
    }

    private void EmitSnipVault((int X, int Y)? screenPx)
    {
        SnipVaultRequested?.Invoke();
        SnipVaultRequestedAt?.Invoke(screenPx);
    }

    private void EmitVisualHaptic(ActionType action, (int X, int Y)? screenPx)
    {
        VisualHapticRequested?.Invoke(action);
        VisualHapticRequestedAt?.Invoke(action, screenPx);
    }

    private bool IsTriggerBound(GestureTrigger trigger)
    {
        if (IsPaused) return false;
        if (_windowsTouchpadConfig.IsNativeWindowsAction(trigger)) return false;
        if (ShouldAutoPauseForCurrentApp(out var profile)) return false;
        return ResolveAction(trigger, profile) != ActionType.None;
    }

    private bool IsScrubTriggerBound(GestureTrigger trigger)
    {
        if (IsPaused) return false;
        if (IsScrubBlockedByWindowsConfig(trigger, _windowsTouchpadConfig)) return false;
        if (ShouldAutoPauseForCurrentApp(out var profile)) return false;
        var action = ResolveAction(trigger, profile);
        return action is ActionType.ScrubVolume or ActionType.ScrubBrightness or ActionType.ScrubWindowOpacity;
    }

    public static bool IsWindowTransitionAction(ActionType action) => action is
        ActionType.MinimizeWindow or
        ActionType.RestoreLastWindow or
        ActionType.MaximizeOrRestoreWindow or
        ActionType.SnapWindowLeft or
        ActionType.SnapWindowRight or
        ActionType.SnapWindowCenter or
        ActionType.ThrowToNextMonitor or
        ActionType.ShelfWindowLeft or
        ActionType.ShelfWindowRight or
        ActionType.CloseWindow or
        ActionType.VirtualDesktopLeft or
        ActionType.VirtualDesktopRight;

    public static bool IsScrubBlockedByWindowsConfig(GestureTrigger trigger, PrecisionTouchpadConfig config) => trigger switch
    {
        GestureTrigger.FourFingerVerticalScrub =>
            config.IsNativeWindowsAction(GestureTrigger.FourFingerSwipeUp) ||
            config.IsNativeWindowsAction(GestureTrigger.FourFingerSwipeDown),
        GestureTrigger.ThreeFingerHorizontalScrub =>
            config.IsNativeWindowsAction(GestureTrigger.ThreeFingerSwipeLeft) ||
            config.IsNativeWindowsAction(GestureTrigger.ThreeFingerSwipeRight),
        _ => false
    };

    private static bool IsChromiumForeground()
    {
        string proc = Win32Interop.GetForegroundProcessName();
        return !string.IsNullOrWhiteSpace(proc) && ChromiumProcesses.Contains(proc);
    }

    private bool ShouldAutoPauseForCurrentApp(out AppProfile? matchedProfile)
    {
        matchedProfile = null;
        var settings = _settingsService.Current;

        if (settings.AutoPauseInFullscreenGames && FullscreenDetector.IsFullscreenAppActive())
            return true;

        string proc = Win32Interop.GetForegroundProcessName();
        if (!string.IsNullOrWhiteSpace(proc))
        {
            matchedProfile = settings.AppProfiles.FirstOrDefault(p =>
                string.Equals(p.ProcessName, proc, StringComparison.OrdinalIgnoreCase));

            if (matchedProfile is not null && matchedProfile.DisableAllGestures)
                return true;
        }

        return false;
    }

    private ActionType ResolveAction(GestureTrigger trigger, AppProfile? profile)
    {
        if (profile is not null && profile.Overrides.TryGetValue(trigger, out var overridden))
        {
            return overridden;
        }

        var binding = _settingsService.Current.Bindings.FirstOrDefault(b => b.Trigger == trigger);
        if (binding is null || !binding.Enabled)
            return ActionType.None;

        return binding.Action;
    }

    private ActionType ResolveActiveTouchscreenAction(TouchscreenTrigger trigger)
    {
        if (IsPaused || ShouldAutoPauseForCurrentApp(out var profile))
            return ActionType.None;

        return ResolveTouchscreenAction(trigger, profile);
    }

    private ActionType ResolveTouchscreenAction(TouchscreenTrigger trigger, AppProfile? profile)
    {
        if (profile is not null && profile.TouchscreenOverrides.TryGetValue(trigger, out var overridden))
        {
            return overridden;
        }

        var binding = _settingsService.Current.TouchscreenBindings.FirstOrDefault(b => b.Trigger == trigger);
        if (binding is null || !binding.Enabled)
            return ActionType.None;

        return binding.Action;
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= ApplySettings;
        _hotkeyManager.Dispose();
        _touchscreenListener.Dispose();
        _touchpadListener.Dispose();
        _actionService.Dispose();
    }
}
