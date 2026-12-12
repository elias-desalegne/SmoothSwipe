namespace SmoothSwipe.Models;

public enum WindowMinimizeAnimationStyle
{
    SpatialRecede,
    DockGlide,
    SilkDissolve,
    SpringPop,
    CardDrop,
    HorizonTuck,
    ZenScale,
    CurtainDrift,
    GlassFold,
    NativeWindows
}

public enum WindowMaximizeAnimationStyle
{
    FluidMorph,
    SpringExpand,
    SilkCrossfade,
    CenterBloom,
    LiftAndLock,
    VelvetSnap,
    StudioZoom,
    NativeWindows
}

public enum WindowAnimationCurve
{
    Silky,
    Snappy,
    Spring,
    Cinematic
}

public sealed class AppSettings
{
    public const int LatestSettingsVersion = 12;

    public int SettingsVersion { get; set; } = 1;
    public bool EnableNativeTouchpad { get; set; } = true;
    public bool EnableGlobalHotkeys { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool ShowOsdNotifications { get; set; } = false;
    public bool PlaySubtleSoundOnEmptyRestore { get; set; } = false;
    public bool AutoPauseInFullscreenGames { get; set; } = true;
    /// <summary>Treat paired split-screen apps on the same monitor as one window for SmoothSwipe actions (minimize/restore, Ghost Mode, pin, shelf, spotlight, monitor throw).</summary>
    public bool PairSplitScreenWindows { get; set; } = true;
    /// <summary>Use 120Hz GPU-synced Liquid Glass window animations for minimize, restore, and maximize.</summary>
    public bool EnablePremiumWindowAnimations { get; set; } = true;
    /// <summary>Visual style for window minimize and restore transitions.</summary>
    public WindowMinimizeAnimationStyle WindowMinimizeStyle { get; set; } = WindowMinimizeAnimationStyle.DockGlide;
    /// <summary>Visual style for window maximize and unmaximize transitions.</summary>
    public WindowMaximizeAnimationStyle WindowMaximizeStyle { get; set; } = WindowMaximizeAnimationStyle.FluidMorph;
    /// <summary>Animation speed scale (50% instant-snappy to 160% cinematic; 100% default).</summary>
    public int WindowAnimationSpeedPercent { get; set; } = 100;
    /// <summary>Motion physics curve (Silky, Snappy, Spring, Cinematic).</summary>
    public WindowAnimationCurve WindowAnimationCurve { get; set; } = WindowAnimationCurve.Silky;
    /// <summary>Motion depth & travel intensity (50% ultra-subtle to 150% expressive; 100% default).</summary>
    public int WindowAnimationDepthPercent { get; set; } = 100;
    /// <summary>Target corner rounding in DIPs during window motion (0..24).</summary>
    public int WindowAnimationCornerRadiusPx { get; set; } = 14;
    /// <summary>Show subtle diagonal studio glass sheen and 1px specular rim during motion.</summary>
    public bool WindowAnimationGlassSheen { get; set; } = true;
    /// <summary>Show soft ambient elevation shadow beneath moving windows.</summary>
    public bool WindowAnimationShadow { get; set; } = true;
    /// <summary>Show subtle cinema depth vignette behind the window during maximize/unmaximize.</summary>
    public bool WindowAnimationBackdropVignette { get; set; } = true;

    // Ghost Mode settings
    public int GhostModeOpacityPercent { get; set; } = 24; // 10..90% (60/255 ≈ 24%)
    public bool GhostModeSmoothFade { get; set; } = false;
    public bool GhostModeClickThrough { get; set; } = false;

    // Touchpad recognition tuning
    /// <summary>Normalized swipe distance threshold (0.04 to 0.25 of touchpad width/height).</summary>
    public double SwipeThreshold { get; set; } = 0.11;
    /// <summary>Maximum duration in milliseconds for a multi-finger tap.</summary>
    public int TapMaxDurationMs { get; set; } = 210;
    /// <summary>Maximum normalized movement allowed during a tap.</summary>
    public double TapMaxMovement { get; set; } = 0.035;
    /// <summary>Cooldown in ms after a discrete swipe triggers.</summary>
    public int GestureCooldownMs { get; set; } = 260;
    /// <summary>Enable continuous scrubbing (4-finger vertical for volume, or 3-finger hold+slide).</summary>
    public bool EnableContinuousScrubbing { get; set; } = false;
    /// <summary>Scrub sensitivity multiplier (0.5 to 2.5).</summary>
    public double ScrubSensitivity { get; set; } = 1.2;

    // Pro Super-Gesture & Window Magic settings
    /// <summary>Filter out a stationary resting thumb at the bottom edge so 2-finger scrolling doesn't trigger 3-finger gestures.</summary>
    public bool EnableRestingThumbFilter { get; set; } = true;
    /// <summary>Quick gesture feel preset (Snappy, Balanced, Deliberate, Custom).</summary>
    public GestureFeelPreset FeelPreset { get; set; } = GestureFeelPreset.Balanced;
    /// <summary>Show a liquid water-droplet refraction ripple at the cursor on major gesture triggers.</summary>
    public bool EnableVisualHaptics { get; set; } = true;
    /// <summary>Enable 1-finger horizontal slider along the top edge of the touchpad (Brightness).</summary>
    public bool EnableEdgeSliders { get; set; } = true;
    /// <summary>Enable quick 1-finger taps in top-left / top-right corners (off by default to prevent accidental misfires).</summary>
    public bool EnableCornerTaps { get; set; } = false;

    // Touchscreen Engine settings
    /// <summary>Master switch for SmoothSwipe's native Touchscreen Gesture Engine (edge back/forward, 2-finger swipes, hold wheel).</summary>
    public bool EnableTouchscreenGestures { get; set; } = true;
    /// <summary>Enable fast 1-finger rightward flick on a touchscreen to dismiss Windows notifications.</summary>
    public bool EnableTouchscreenNotificationFlick { get; set; } = true;
    /// <summary>Show the live animated Predictive Edge Capsule when pulling inward from left/right screen margins.</summary>
    public bool ShowPredictiveEdgeIndicator { get; set; } = true;
    /// <summary>Automatically yield to Chromium's native overscroll on deep cross-screen drags (>18%) to prevent double-back.</summary>
    public bool SmartBrowserEdgeGuard { get; set; } = true;
    /// <summary>Classic (Left = Back, Right = Forward) vs Ergonomic (Both Edges = Back).</summary>
    public TouchscreenEdgeMode TouchscreenEdgeMode { get; set; } = TouchscreenEdgeMode.ClassicLeftBackRightForward;
    /// <summary>Normalized inner-margin width (0.03 to 0.12) from left/right screen edge where Predictive Edge Pull starts.</summary>
    public double TouchscreenEdgeZoneWidth { get; set; } = 0.075;
    /// <summary>Normalized horizontal pull distance (0.035 to 0.12) required to arm Predictive Edge Back/Forward.</summary>
    public double TouchscreenEdgePullThreshold { get; set; } = 0.048;
    /// <summary>Normalized swipe distance (0.04 to 0.16) required for 2/3-finger touchscreen swipes.</summary>
    public double TouchscreenSwipeThreshold { get; set; } = 0.058;

    /// <summary>Hold duration in milliseconds for Radial Action Wheel.</summary>
    public int RadialHoldDurationMs { get; set; } = 350;
    /// <summary>Cinema dimming intensity (20..85%) for Focus Spotlight.</summary>
    public int FocusSpotlightDimPercent { get; set; } = 60;
    /// <summary>Global hotkey to summon the Radial Action Wheel at the cursor.</summary>
    public string RadialWheelHotkey { get; set; } = "Ctrl+Alt+Space";
    /// <summary>8 configurable slices for the Radial Action Wheel (clockwise starting from Top).</summary>
    public List<ActionType> RadialWheelActions { get; set; } = CreateDefaultRadialActions();

    // Master pause hotkey (always exempt from pause)
    public string MasterPauseHotkey { get; set; } = "Ctrl+Alt+S";

    // Dedicated Always-on-Top hotkey
    public string PinToTopHotkey { get; set; } = "Ctrl+Alt+P";

    public void ApplyFeelPreset(GestureFeelPreset preset)
    {
        FeelPreset = preset;
        switch (preset)
        {
            case GestureFeelPreset.Snappy:
                SwipeThreshold = 0.08;
                TapMaxDurationMs = 190;
                TapMaxMovement = 0.032;
                GestureCooldownMs = 200;
                RadialHoldDurationMs = 280;
                TouchscreenEdgePullThreshold = 0.040;
                TouchscreenSwipeThreshold = 0.048;
                break;
            case GestureFeelPreset.Balanced:
                SwipeThreshold = 0.11;
                TapMaxDurationMs = 210;
                TapMaxMovement = 0.035;
                GestureCooldownMs = 260;
                RadialHoldDurationMs = 350;
                TouchscreenEdgePullThreshold = 0.048;
                TouchscreenSwipeThreshold = 0.058;
                break;
            case GestureFeelPreset.Deliberate:
                SwipeThreshold = 0.14;
                TapMaxDurationMs = 240;
                TapMaxMovement = 0.040;
                GestureCooldownMs = 320;
                RadialHoldDurationMs = 440;
                TouchscreenEdgePullThreshold = 0.064;
                TouchscreenSwipeThreshold = 0.076;
                break;
        }
    }

    public void ApplyTouchscreenEdgeMode(TouchscreenEdgeMode mode)
    {
        TouchscreenEdgeMode = mode;
        var left = TouchscreenBindings.FirstOrDefault(b => b.Trigger == TouchscreenTrigger.ScreenLeftEdgePull);
        var right = TouchscreenBindings.FirstOrDefault(b => b.Trigger == TouchscreenTrigger.ScreenRightEdgePull);
        if (left is not null)
        {
            left.Action = ActionType.NavigateBack;
            left.Enabled = true;
        }
        if (right is not null)
        {
            right.Action = mode == TouchscreenEdgeMode.ErgonomicBothEdgesBack
                ? ActionType.NavigateBack
                : ActionType.NavigateForward;
            right.Enabled = true;
        }
    }

    public List<GestureBinding> Bindings { get; set; } = CreateDefaultBindings();
    public List<TouchscreenBinding> TouchscreenBindings { get; set; } = CreateDefaultTouchscreenBindings();
    public List<AppProfile> AppProfiles { get; set; } = CreateDefaultProfiles();

    public static List<ActionType> CreateDefaultRadialActions() =>
    [
        ActionType.ShelfWindowLeft,
        ActionType.ToggleFocusSpotlight,
        ActionType.ToggleGhostMode,
        ActionType.ToggleGhostClickThrough,
        ActionType.SnapWindowLeft,
        ActionType.SnapWindowRight,
        ActionType.ThrowToNextMonitor,
        ActionType.TogglePinToTop
    ];

    public static List<TouchscreenBinding> CreateDefaultTouchscreenBindings() =>
    [
        new() { Trigger = TouchscreenTrigger.ScreenLeftEdgePull, Action = ActionType.NavigateBack, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenRightEdgePull, Action = ActionType.NavigateForward, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenTwoFingerSwipeRight, Action = ActionType.NavigateBack, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenTwoFingerSwipeLeft, Action = ActionType.NavigateForward, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenTwoFingerSwipeDown, Action = ActionType.MinimizeWindow, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenTwoFingerSwipeUp, Action = ActionType.RestoreLastWindow, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenTwoFingerHold, Action = ActionType.OpenRadialWheel, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenThreeFingerTap, Action = ActionType.ToggleGhostMode, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenThreeFingerHold, Action = ActionType.OpenSnipVault, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenThreeFingerSwipeRight, Action = ActionType.PreviousTab, Enabled = false },
        new() { Trigger = TouchscreenTrigger.ScreenThreeFingerSwipeLeft, Action = ActionType.NextTab, Enabled = false },
        new() { Trigger = TouchscreenTrigger.ScreenTopEdgeSlide, Action = ActionType.ScrubBrightness, Enabled = true },
        new() { Trigger = TouchscreenTrigger.ScreenRightMarginVerticalSlide, Action = ActionType.ScrubVolume, Enabled = false }
    ];

    public static List<GestureBinding> CreateDefaultBindings() =>
    [
        new() { Trigger = GestureTrigger.ThreeFingerSwipeDown, Action = ActionType.MinimizeWindow, Enabled = true, Hotkey = "Ctrl+[" },
        new() { Trigger = GestureTrigger.ThreeFingerSwipeUp, Action = ActionType.RestoreLastWindow, Enabled = true, Hotkey = "Ctrl+]" },
        new() { Trigger = GestureTrigger.ThreeFingerSwipeLeft, Action = ActionType.NavigateBack, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.ThreeFingerSwipeRight, Action = ActionType.NavigateForward, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.ThreeFingerTap, Action = ActionType.None, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.FourFingerTap, Action = ActionType.ToggleGhostMode, Enabled = true, Hotkey = "Ctrl+Alt+T" },
        new() { Trigger = GestureTrigger.FourFingerSwipeLeft, Action = ActionType.NavigateForward, Enabled = true, Hotkey = "Ctrl+." },
        new() { Trigger = GestureTrigger.FourFingerSwipeRight, Action = ActionType.NavigateBack, Enabled = true, Hotkey = "Ctrl+," },
        new() { Trigger = GestureTrigger.FourFingerVerticalScrub, Action = ActionType.ScrubVolume, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.ThreeFingerHorizontalScrub, Action = ActionType.ScrubWindowOpacity, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.TipTapLeft, Action = ActionType.PreviousTab, Enabled = true, Hotkey = "" },
        new() { Trigger = GestureTrigger.TipTapRight, Action = ActionType.NextTab, Enabled = true, Hotkey = "" },
        new() { Trigger = GestureTrigger.OneFingerRestTipTap, Action = ActionType.ReloadPage, Enabled = true, Hotkey = "" },
        new() { Trigger = GestureTrigger.TwoFingerDoubleTap, Action = ActionType.None, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.OneFingerDoubleTapHold, Action = ActionType.None, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.TwoFingerHold, Action = ActionType.StartRegionSnip, Enabled = true, Hotkey = "Ctrl+Alt+X" },
        new() { Trigger = GestureTrigger.ThreeFingerHold, Action = ActionType.OpenSnipVault, Enabled = true, Hotkey = "" },
        new() { Trigger = GestureTrigger.FourFingerHold, Action = ActionType.None, Enabled = false, Hotkey = "" },
        new() { Trigger = GestureTrigger.TopEdgeHorizontalSlide, Action = ActionType.ScrubBrightness, Enabled = true, Hotkey = "" },
        new() { Trigger = GestureTrigger.TopLeftCornerTap, Action = ActionType.MediaPlayPause, Enabled = true, Hotkey = "" },
        new() { Trigger = GestureTrigger.TopRightCornerTap, Action = ActionType.CaptureFullScreen, Enabled = true, Hotkey = "Ctrl+Alt+F" }
    ];

    public static List<AppProfile> CreateDefaultProfiles() =>
    [
        new()
        {
            ProcessName = "Photoshop",
            DisplayName = "Adobe Photoshop",
            DisableAllGestures = true
        },
        new()
        {
            ProcessName = "chrome",
            DisplayName = "Google Chrome",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "msedge",
            DisplayName = "Microsoft Edge",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "firefox",
            DisplayName = "Mozilla Firefox",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "brave",
            DisplayName = "Brave Browser",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "Code",
            DisplayName = "Visual Studio Code",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "Cursor",
            DisplayName = "Cursor IDE",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "Antigravity",
            DisplayName = "Google Antigravity",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.PreviousTab,
                [GestureTrigger.TipTapRight] = ActionType.NextTab
            }
        },
        new()
        {
            ProcessName = "explorer",
            DisplayName = "File Explorer",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.NavigateBack,
                [GestureTrigger.TipTapRight] = ActionType.NavigateForward
            }
        },
        new()
        {
            ProcessName = "Spotify",
            DisplayName = "Spotify",
            DisableAllGestures = false,
            Overrides = new()
            {
                [GestureTrigger.TipTapLeft] = ActionType.MediaPlayPause,
                [GestureTrigger.TipTapRight] = ActionType.MuteToggle
            }
        }
    ];
}
