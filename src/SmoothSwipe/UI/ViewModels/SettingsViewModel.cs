using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.Services;

namespace SmoothSwipe.UI.ViewModels;

public sealed class BindingRowViewModel : ObservableObject
{
    private ActionType _action;
    private bool _enabled;
    private string _hotkey = string.Empty;

    public GestureTrigger Trigger { get; init; }
    public string TriggerLabel { get; init; } = string.Empty;
    public string TriggerHint { get; init; } = string.Empty;
    public GestureCategory Category { get; init; }
    public string Glyph { get; init; } = "\uE8AB";

    public ActionType Action
    {
        get => _action;
        set
        {
            if (SetProperty(ref _action, value))
            {
                OnPropertyChanged(nameof(ActionDescription));
            }
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public string Hotkey
    {
        get => _hotkey;
        set => SetProperty(ref _hotkey, value);
    }

    public IReadOnlyList<ActionChoice> AvailableActions => GestureCatalog.AllActions;

    public string ActionDescription =>
        GestureCatalog.AllActions.FirstOrDefault(a => a.Value == _action)?.Description ?? string.Empty;
}

public sealed class TouchscreenBindingRowViewModel : ObservableObject
{
    private ActionType _action;
    private bool _enabled;

    public TouchscreenTrigger Trigger { get; init; }
    public string TriggerLabel { get; init; } = string.Empty;
    public string TriggerHint { get; init; } = string.Empty;
    public string Glyph { get; init; } = "\uE8AB";

    public ActionType Action
    {
        get => _action;
        set
        {
            if (SetProperty(ref _action, value))
            {
                OnPropertyChanged(nameof(ActionDescription));
            }
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public IReadOnlyList<ActionChoice> AvailableActions => GestureCatalog.AllActions;

    public string ActionDescription =>
        GestureCatalog.AllActions.FirstOrDefault(a => a.Value == _action)?.Description ?? string.Empty;
}

public sealed class RadialSliceViewModel : ObservableObject
{
    private ActionType _action;

    public int Index { get; init; }
    public string DirectionLabel { get; init; } = string.Empty;

    public ActionType Action
    {
        get => _action;
        set => SetProperty(ref _action, value);
    }

    public IReadOnlyList<ActionChoice> AvailableActions => GestureCatalog.AllActions;
}

public sealed class ProfileOverrideViewModel : ObservableObject
{
    private ActionType _action;

    public string ProfileId { get; init; } = string.Empty;
    public GestureTrigger Trigger { get; init; }
    public string TriggerLabel { get; init; } = string.Empty;

    public ActionType Action
    {
        get => _action;
        set => SetProperty(ref _action, value);
    }

    public IReadOnlyList<ActionChoice> AvailableActions => GestureCatalog.AllActions;
}

public sealed class AppProfileViewModel : ObservableObject
{
    private string _processName = string.Empty;
    private string _displayName = string.Empty;
    private bool _disableAllGestures;
    private GestureTrigger _newOverrideTrigger = GestureTrigger.TipTapLeft;
    private ActionType _newOverrideAction = ActionType.PreviousTab;

    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];

    public string ProcessName
    {
        get => _processName;
        set => SetProperty(ref _processName, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public bool DisableAllGestures
    {
        get => _disableAllGestures;
        set => SetProperty(ref _disableAllGestures, value);
    }

    public GestureTrigger NewOverrideTrigger
    {
        get => _newOverrideTrigger;
        set => SetProperty(ref _newOverrideTrigger, value);
    }

    public ActionType NewOverrideAction
    {
        get => _newOverrideAction;
        set => SetProperty(ref _newOverrideAction, value);
    }

    public ObservableCollection<ProfileOverrideViewModel> Overrides { get; } = [];
    public IReadOnlyList<TriggerChoice> AvailableTriggers => GestureCatalog.AllTriggers;
    public IReadOnlyList<ActionChoice> AvailableActions => GestureCatalog.AllActions;
}

public sealed class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly GestureCoordinator _coordinator;

    private string _searchQuery = string.Empty;
    private GestureCategory _selectedCategory = GestureCategory.All;
    private string _newProfileProcess = string.Empty;
    private string _newProfileName = string.Empty;
    private bool _isPaused;
    private string _hardwareStatus = "Precision Touchpad ready";
    private string _windowsTouchpadSummary = string.Empty;
    private string _lastActivity = "Ready";
    private string _saveStatusMessage = string.Empty;

    // Touchpad & general settings
    private bool _enableNativeTouchpad;
    private bool _enableGlobalHotkeys;
    private bool _startWithWindows;
    private bool _showOsdNotifications;
    private bool _playSubtleSoundOnEmptyRestore;
    private bool _autoPauseInFullscreenGames;
    private bool _pairSplitScreenWindows;
    private int _ghostModeOpacityPercent;
    private bool _ghostModeSmoothFade;
    private bool _ghostModeClickThrough;
    private int _swipeThresholdPercent;
    private int _tapMaxDurationMs;
    private int _gestureCooldownMs;
    private bool _enableContinuousScrubbing;
    private double _scrubSensitivity;
    private bool _enableRestingThumbFilter;
    private GestureFeelPreset _feelPreset;
    private bool _enableVisualHaptics;
    private bool _enablePremiumWindowAnimations;
    private WindowMinimizeAnimationStyle _windowMinimizeStyle;
    private WindowMaximizeAnimationStyle _windowMaximizeStyle;
    private WindowAnimationCurve _windowAnimationCurve = WindowAnimationCurve.Silky;
    private int _windowAnimationSpeedPercent = 100;
    private int _windowAnimationDepthPercent = 100;
    private int _windowAnimationCornerRadiusPx = 14;
    private bool _windowAnimationGlassSheen = true;
    private bool _windowAnimationShadow = true;
    private bool _windowAnimationBackdropVignette = true;
    private bool _enableEdgeSliders;
    private bool _enableCornerTaps;

    // Touchscreen settings
    private bool _enableTouchscreenGestures;
    private bool _enableTouchscreenNotificationFlick;
    private bool _showPredictiveEdgeIndicator;
    private bool _smartBrowserEdgeGuard;
    private TouchscreenEdgeMode _touchscreenEdgeMode;
    private int _touchscreenEdgePullPercent;
    private int _touchscreenSwipePercent;

    private int _radialHoldDurationMs;
    private int _focusSpotlightDimPercent;
    private string _radialWheelHotkey = string.Empty;
    private string _pinToTopHotkey = string.Empty;
    private string _masterPauseHotkey = string.Empty;

    public ObservableCollection<BindingRowViewModel> BindingRows { get; } = [];
    public ICollectionView FilteredBindings { get; }
    public ObservableCollection<TouchscreenBindingRowViewModel> TouchscreenRows { get; } = [];
    public ObservableCollection<RadialSliceViewModel> RadialSlices { get; } = [];
    public ObservableCollection<AppProfileViewModel> Profiles { get; } = [];
    public ObservableCollection<string> DiagnosticLines { get; } = [];
    public ObservableCollection<string> RunningProcesses { get; } = [];

    public ICommand SaveCommand { get; }
    public ICommand ResetDefaultsCommand { get; }
    public ICommand TogglePauseCommand { get; }
    public ICommand ApplyFeelPresetCommand { get; }
    public ICommand SetEdgeModeCommand { get; }
    public ICommand AddProfileCommand { get; }
    public ICommand RemoveProfileCommand { get; }
    public ICommand AddOverrideCommand { get; }
    public ICommand RemoveOverrideCommand { get; }
    public ICommand RefreshSystemCommand { get; }
    public ICommand SetCategoryCommand { get; }

    public SettingsViewModel(SettingsService settingsService, GestureCoordinator coordinator)
    {
        _settingsService = settingsService;
        _coordinator = coordinator;

        FilteredBindings = CollectionViewSource.GetDefaultView(BindingRows);
        FilteredBindings.Filter = FilterBindingRow;

        SaveCommand = new RelayCommand(_ => SaveSettings());
        ResetDefaultsCommand = new RelayCommand(_ => ResetDefaults());
        TogglePauseCommand = new RelayCommand(_ => _coordinator.TogglePause());
        ApplyFeelPresetCommand = new RelayCommand(p =>
        {
            if (p is string s && Enum.TryParse<GestureFeelPreset>(s, out var preset))
                ApplyFeelPreset(preset);
        });
        SetEdgeModeCommand = new RelayCommand(p =>
        {
            if (p is string s && Enum.TryParse<TouchscreenEdgeMode>(s, out var mode))
                ApplyTouchscreenEdgeMode(mode);
        });
        AddProfileCommand = new RelayCommand(_ => AddProfile());
        RemoveProfileCommand = new RelayCommand(p =>
        {
            if (p is AppProfileViewModel vm) Profiles.Remove(vm);
        });
        AddOverrideCommand = new RelayCommand(p =>
        {
            if (p is AppProfileViewModel vm) AddOverride(vm);
        });
        RemoveOverrideCommand = new RelayCommand(p =>
        {
            if (p is ProfileOverrideViewModel ov) RemoveOverride(ov);
        });
        RefreshSystemCommand = new RelayCommand(_ => RefreshSystemStatus());
        SetCategoryCommand = new RelayCommand(p =>
        {
            if (p is string s && Enum.TryParse<GestureCategory>(s, out var cat))
                SelectedCategory = cat;
        });

        LoadFromSettings(_settingsService.Current);
        RefreshSystemStatus();
        RefreshRunningProcesses();
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
                FilteredBindings.Refresh();
        }
    }

    public GestureCategory SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value))
                FilteredBindings.Refresh();
        }
    }

    public string NewProfileProcess { get => _newProfileProcess; set => SetProperty(ref _newProfileProcess, value); }
    public string NewProfileName { get => _newProfileName; set => SetProperty(ref _newProfileName, value); }
    public bool IsPaused { get => _isPaused; set => SetProperty(ref _isPaused, value); }
    public string HardwareStatus { get => _hardwareStatus; set => SetProperty(ref _hardwareStatus, value); }
    public string WindowsTouchpadSummary { get => _windowsTouchpadSummary; set => SetProperty(ref _windowsTouchpadSummary, value); }
    public string LastActivity { get => _lastActivity; set => SetProperty(ref _lastActivity, value); }
    public string SaveStatusMessage { get => _saveStatusMessage; set => SetProperty(ref _saveStatusMessage, value); }

    public bool EnableNativeTouchpad { get => _enableNativeTouchpad; set => SetProperty(ref _enableNativeTouchpad, value); }
    public bool EnableGlobalHotkeys { get => _enableGlobalHotkeys; set => SetProperty(ref _enableGlobalHotkeys, value); }
    public bool StartWithWindows { get => _startWithWindows; set => SetProperty(ref _startWithWindows, value); }
    public bool ShowOsdNotifications { get => _showOsdNotifications; set => SetProperty(ref _showOsdNotifications, value); }
    public bool PlaySubtleSoundOnEmptyRestore { get => _playSubtleSoundOnEmptyRestore; set => SetProperty(ref _playSubtleSoundOnEmptyRestore, value); }
    public bool AutoPauseInFullscreenGames { get => _autoPauseInFullscreenGames; set => SetProperty(ref _autoPauseInFullscreenGames, value); }
    public bool PairSplitScreenWindows { get => _pairSplitScreenWindows; set => SetProperty(ref _pairSplitScreenWindows, value); }

    public int GhostModeOpacityPercent { get => _ghostModeOpacityPercent; set => SetProperty(ref _ghostModeOpacityPercent, value); }
    public bool GhostModeSmoothFade { get => _ghostModeSmoothFade; set => SetProperty(ref _ghostModeSmoothFade, value); }
    public bool GhostModeClickThrough { get => _ghostModeClickThrough; set => SetProperty(ref _ghostModeClickThrough, value); }

    public int SwipeThresholdPercent
    {
        get => _swipeThresholdPercent;
        set
        {
            if (SetProperty(ref _swipeThresholdPercent, value))
                FeelPreset = GestureFeelPreset.Custom;
        }
    }

    public int TapMaxDurationMs
    {
        get => _tapMaxDurationMs;
        set
        {
            if (SetProperty(ref _tapMaxDurationMs, value))
                FeelPreset = GestureFeelPreset.Custom;
        }
    }

    public int GestureCooldownMs
    {
        get => _gestureCooldownMs;
        set
        {
            if (SetProperty(ref _gestureCooldownMs, value))
                FeelPreset = GestureFeelPreset.Custom;
        }
    }

    public bool EnableContinuousScrubbing { get => _enableContinuousScrubbing; set => SetProperty(ref _enableContinuousScrubbing, value); }
    public double ScrubSensitivity { get => _scrubSensitivity; set => SetProperty(ref _scrubSensitivity, value); }
    public bool EnableRestingThumbFilter { get => _enableRestingThumbFilter; set => SetProperty(ref _enableRestingThumbFilter, value); }
    public GestureFeelPreset FeelPreset { get => _feelPreset; set => SetProperty(ref _feelPreset, value); }
    public bool EnableVisualHaptics { get => _enableVisualHaptics; set => SetProperty(ref _enableVisualHaptics, value); }
    public bool EnableEdgeSliders { get => _enableEdgeSliders; set => SetProperty(ref _enableEdgeSliders, value); }
    public bool EnableCornerTaps { get => _enableCornerTaps; set => SetProperty(ref _enableCornerTaps, value); }

    public bool EnableTouchscreenGestures { get => _enableTouchscreenGestures; set => SetProperty(ref _enableTouchscreenGestures, value); }
    public bool EnableTouchscreenNotificationFlick { get => _enableTouchscreenNotificationFlick; set => SetProperty(ref _enableTouchscreenNotificationFlick, value); }
    public bool ShowPredictiveEdgeIndicator { get => _showPredictiveEdgeIndicator; set => SetProperty(ref _showPredictiveEdgeIndicator, value); }
    public bool SmartBrowserEdgeGuard { get => _smartBrowserEdgeGuard; set => SetProperty(ref _smartBrowserEdgeGuard, value); }

    public TouchscreenEdgeMode TouchscreenEdgeMode
    {
        get => _touchscreenEdgeMode;
        set
        {
            if (SetProperty(ref _touchscreenEdgeMode, value))
            {
                OnPropertyChanged(nameof(IsClassicEdgeMode));
                OnPropertyChanged(nameof(IsErgonomicEdgeMode));
            }
        }
    }

    public bool IsClassicEdgeMode
    {
        get => TouchscreenEdgeMode == TouchscreenEdgeMode.ClassicLeftBackRightForward;
        set
        {
            if (value) ApplyTouchscreenEdgeMode(TouchscreenEdgeMode.ClassicLeftBackRightForward);
        }
    }

    public bool IsErgonomicEdgeMode
    {
        get => TouchscreenEdgeMode == TouchscreenEdgeMode.ErgonomicBothEdgesBack;
        set
        {
            if (value) ApplyTouchscreenEdgeMode(TouchscreenEdgeMode.ErgonomicBothEdgesBack);
        }
    }

    public int TouchscreenEdgePullPercent { get => _touchscreenEdgePullPercent; set => SetProperty(ref _touchscreenEdgePullPercent, value); }
    public int TouchscreenSwipePercent { get => _touchscreenSwipePercent; set => SetProperty(ref _touchscreenSwipePercent, value); }

    public int RadialHoldDurationMs
    {
        get => _radialHoldDurationMs;
        set
        {
            if (SetProperty(ref _radialHoldDurationMs, value))
                FeelPreset = GestureFeelPreset.Custom;
        }
    }

    public int FocusSpotlightDimPercent { get => _focusSpotlightDimPercent; set => SetProperty(ref _focusSpotlightDimPercent, value); }
    public bool EnablePremiumWindowAnimations { get => _enablePremiumWindowAnimations; set => SetProperty(ref _enablePremiumWindowAnimations, value); }
    public WindowMinimizeAnimationStyle WindowMinimizeStyle { get => _windowMinimizeStyle; set => SetProperty(ref _windowMinimizeStyle, value); }
    public WindowMaximizeAnimationStyle WindowMaximizeStyle { get => _windowMaximizeStyle; set => SetProperty(ref _windowMaximizeStyle, value); }
    public WindowAnimationCurve WindowAnimationCurve { get => _windowAnimationCurve; set => SetProperty(ref _windowAnimationCurve, value); }
    public int WindowAnimationSpeedPercent { get => _windowAnimationSpeedPercent; set => SetProperty(ref _windowAnimationSpeedPercent, value); }
    public int WindowAnimationDepthPercent { get => _windowAnimationDepthPercent; set => SetProperty(ref _windowAnimationDepthPercent, value); }
    public int WindowAnimationCornerRadiusPx { get => _windowAnimationCornerRadiusPx; set => SetProperty(ref _windowAnimationCornerRadiusPx, value); }
    public bool WindowAnimationGlassSheen { get => _windowAnimationGlassSheen; set => SetProperty(ref _windowAnimationGlassSheen, value); }
    public bool WindowAnimationShadow { get => _windowAnimationShadow; set => SetProperty(ref _windowAnimationShadow, value); }
    public bool WindowAnimationBackdropVignette { get => _windowAnimationBackdropVignette; set => SetProperty(ref _windowAnimationBackdropVignette, value); }

    public Actions.WindowTransitionOptions BuildPreviewTransitionOptions() => new(
        WindowMinimizeStyle,
        WindowMaximizeStyle,
        WindowAnimationSpeedPercent,
        WindowAnimationCornerRadiusPx,
        WindowAnimationGlassSheen,
        WindowAnimationShadow,
        WindowAnimationCurve,
        WindowAnimationDepthPercent,
        WindowAnimationBackdropVignette);

    public IReadOnlyList<KeyValuePair<WindowMinimizeAnimationStyle, string>> AvailableMinimizeStyles { get; } =
    [
        new(WindowMinimizeAnimationStyle.SpatialRecede, "Spatial Recede — Z-depth recession & velvet dissolve"),
        new(WindowMinimizeAnimationStyle.DockGlide, "Dock Glide — Proportional glide to taskbar lane"),
        new(WindowMinimizeAnimationStyle.SilkDissolve, "Silk Dissolve — Minimalist 94% micro-scale fade"),
        new(WindowMinimizeAnimationStyle.SpringPop, "Spring Pop — Tactile compression & spring restore"),
        new(WindowMinimizeAnimationStyle.CardDrop, "Card Drop — Subtle 2° glass tilt & gravity drop"),
        new(WindowMinimizeAnimationStyle.HorizonTuck, "Horizon Tuck — Sleek vertical tuck toward bottom"),
        new(WindowMinimizeAnimationStyle.ZenScale, "Zen Scale — Pure centered symmetrical scale"),
        new(WindowMinimizeAnimationStyle.CurtainDrift, "Curtain Drift — Airy whisper float & soft dissolve"),
        new(WindowMinimizeAnimationStyle.GlassFold, "Glass Fold — Architectural horizontal tighten & tuck"),
        new(WindowMinimizeAnimationStyle.NativeWindows, "Native Windows — Stock OS animation")
    ];

    public IReadOnlyList<KeyValuePair<WindowMaximizeAnimationStyle, string>> AvailableMaximizeStyles { get; } =
    [
        new(WindowMaximizeAnimationStyle.FluidMorph, "Fluid Morph — Precision architectural expansion"),
        new(WindowMaximizeAnimationStyle.SpringExpand, "Spring Expand — Tactile responsive settle"),
        new(WindowMaximizeAnimationStyle.SilkCrossfade, "Silk Crossfade — Ultra-fast minimal-motion morph"),
        new(WindowMaximizeAnimationStyle.CenterBloom, "Center Bloom — Symmetrical outward expansion"),
        new(WindowMaximizeAnimationStyle.LiftAndLock, "Lift & Lock — Elevation lift into full screen"),
        new(WindowMaximizeAnimationStyle.VelvetSnap, "Velvet Snap — Fast launch with long buttery glide"),
        new(WindowMaximizeAnimationStyle.StudioZoom, "Studio Zoom — Luminous glass rim & focus bloom"),
        new(WindowMaximizeAnimationStyle.NativeWindows, "Native Windows — Stock OS animation")
    ];

    public IReadOnlyList<KeyValuePair<WindowAnimationCurve, string>> AvailableAnimationCurves { get; } =
    [
        new(WindowAnimationCurve.Silky, "Silky — Quintic deceleration (buttery VisionOS feel)"),
        new(WindowAnimationCurve.Snappy, "Snappy — Exponential fast-out (instant pro workflow)"),
        new(WindowAnimationCurve.Spring, "Spring — Critically-damped micro-spring settle"),
        new(WindowAnimationCurve.Cinematic, "Cinematic — Weighted, poised S-curve luxury")
    ];

    public string RadialWheelHotkey { get => _radialWheelHotkey; set => SetProperty(ref _radialWheelHotkey, value); }
    public string PinToTopHotkey { get => _pinToTopHotkey; set => SetProperty(ref _pinToTopHotkey, value); }
    public string MasterPauseHotkey { get => _masterPauseHotkey; set => SetProperty(ref _masterPauseHotkey, value); }

    public void LoadFromSettings(AppSettings s)
    {
        EnableNativeTouchpad = s.EnableNativeTouchpad;
        EnableGlobalHotkeys = s.EnableGlobalHotkeys;
        StartWithWindows = s.StartWithWindows;
        ShowOsdNotifications = s.ShowOsdNotifications;
        PlaySubtleSoundOnEmptyRestore = s.PlaySubtleSoundOnEmptyRestore;
        AutoPauseInFullscreenGames = s.AutoPauseInFullscreenGames;
        PairSplitScreenWindows = s.PairSplitScreenWindows;
        GhostModeOpacityPercent = s.GhostModeOpacityPercent;
        GhostModeSmoothFade = s.GhostModeSmoothFade;
        GhostModeClickThrough = s.GhostModeClickThrough;
        SwipeThresholdPercent = (int)Math.Round(s.SwipeThreshold * 100);
        TapMaxDurationMs = s.TapMaxDurationMs;
        GestureCooldownMs = s.GestureCooldownMs;
        EnableContinuousScrubbing = s.EnableContinuousScrubbing;
        ScrubSensitivity = s.ScrubSensitivity;
        EnableRestingThumbFilter = s.EnableRestingThumbFilter;
        EnableVisualHaptics = s.EnableVisualHaptics;
        EnablePremiumWindowAnimations = s.EnablePremiumWindowAnimations;
        WindowMinimizeStyle = s.WindowMinimizeStyle;
        WindowMaximizeStyle = s.WindowMaximizeStyle;
        WindowAnimationCurve = s.WindowAnimationCurve;
        WindowAnimationSpeedPercent = Math.Clamp(s.WindowAnimationSpeedPercent, 50, 160);
        WindowAnimationDepthPercent = Math.Clamp(s.WindowAnimationDepthPercent, 50, 150);
        WindowAnimationCornerRadiusPx = Math.Clamp(s.WindowAnimationCornerRadiusPx, 0, 24);
        WindowAnimationGlassSheen = s.WindowAnimationGlassSheen;
        WindowAnimationShadow = s.WindowAnimationShadow;
        WindowAnimationBackdropVignette = s.WindowAnimationBackdropVignette;
        EnableEdgeSliders = s.EnableEdgeSliders;
        EnableCornerTaps = s.EnableCornerTaps;

        EnableTouchscreenGestures = s.EnableTouchscreenGestures;
        EnableTouchscreenNotificationFlick = s.EnableTouchscreenNotificationFlick;
        ShowPredictiveEdgeIndicator = s.ShowPredictiveEdgeIndicator;
        SmartBrowserEdgeGuard = s.SmartBrowserEdgeGuard;
        TouchscreenEdgeMode = s.TouchscreenEdgeMode;
        TouchscreenEdgePullPercent = (int)Math.Round(s.TouchscreenEdgePullThreshold * 100);
        TouchscreenSwipePercent = (int)Math.Round(s.TouchscreenSwipeThreshold * 100);

        RadialHoldDurationMs = s.RadialHoldDurationMs;
        FocusSpotlightDimPercent = s.FocusSpotlightDimPercent;
        FeelPreset = s.FeelPreset;
        RadialWheelHotkey = s.RadialWheelHotkey;
        PinToTopHotkey = s.PinToTopHotkey;
        MasterPauseHotkey = s.MasterPauseHotkey;

        BindingRows.Clear();
        var existingMap = s.Bindings.ToDictionary(b => b.Trigger);
        foreach (var info in GestureCatalog.AllTriggers)
        {
            existingMap.TryGetValue(info.Value, out var b);
            BindingRows.Add(new BindingRowViewModel
            {
                Trigger = info.Value,
                TriggerLabel = info.DisplayName,
                TriggerHint = info.Hint,
                Category = info.Category,
                Glyph = info.Glyph,
                Action = b?.Action ?? ActionType.None,
                Enabled = b?.Enabled ?? false,
                Hotkey = b?.Hotkey ?? string.Empty
            });
        }

        TouchscreenRows.Clear();
        var tsSource = s.TouchscreenBindings ?? AppSettings.CreateDefaultTouchscreenBindings();
        var tsMap = tsSource.ToDictionary(b => b.Trigger);
        foreach (var info in GestureCatalog.AllTouchscreenTriggers)
        {
            tsMap.TryGetValue(info.Value, out var tb);
            TouchscreenRows.Add(new TouchscreenBindingRowViewModel
            {
                Trigger = info.Value,
                TriggerLabel = info.DisplayName,
                TriggerHint = info.Hint,
                Glyph = info.Glyph,
                Action = tb?.Action ?? ActionType.None,
                Enabled = tb?.Enabled ?? false
            });
        }

        RadialSlices.Clear();
        var radial = s.RadialWheelActions.Count == 8 ? s.RadialWheelActions : AppSettings.CreateDefaultRadialActions();
        for (int i = 0; i < 8; i++)
        {
            RadialSlices.Add(new RadialSliceViewModel
            {
                Index = i,
                DirectionLabel = GestureCatalog.RadialDirectionLabels[i],
                Action = radial[i]
            });
        }

        Profiles.Clear();
        foreach (var p in s.AppProfiles)
        {
            var vm = new AppProfileViewModel
            {
                Id = p.Id,
                ProcessName = p.ProcessName,
                DisplayName = p.DisplayName,
                DisableAllGestures = p.DisableAllGestures
            };
            foreach (var kv in p.Overrides)
            {
                vm.Overrides.Add(new ProfileOverrideViewModel
                {
                    ProfileId = p.Id,
                    Trigger = kv.Key,
                    TriggerLabel = GestureCatalog.DescribeTrigger(kv.Key).DisplayName,
                    Action = kv.Value
                });
            }
            Profiles.Add(vm);
        }
    }

    public AppSettings BuildSettings()
    {
        var current = _settingsService.Current;
        var existingProfilesById = current.AppProfiles.ToDictionary(p => p.Id);

        var s = new AppSettings
        {
            SettingsVersion = AppSettings.LatestSettingsVersion,
            EnableNativeTouchpad = EnableNativeTouchpad,
            EnableGlobalHotkeys = EnableGlobalHotkeys,
            StartWithWindows = StartWithWindows,
            ShowOsdNotifications = ShowOsdNotifications,
            PlaySubtleSoundOnEmptyRestore = PlaySubtleSoundOnEmptyRestore,
            AutoPauseInFullscreenGames = AutoPauseInFullscreenGames,
            PairSplitScreenWindows = PairSplitScreenWindows,
            GhostModeOpacityPercent = GhostModeOpacityPercent,
            GhostModeSmoothFade = GhostModeSmoothFade,
            GhostModeClickThrough = GhostModeClickThrough,
            SwipeThreshold = Math.Clamp(SwipeThresholdPercent / 100.0, 0.04, 0.25),
            TapMaxDurationMs = TapMaxDurationMs,
            TapMaxMovement = current.TapMaxMovement,
            GestureCooldownMs = GestureCooldownMs,
            EnableContinuousScrubbing = EnableContinuousScrubbing,
            ScrubSensitivity = Math.Round(ScrubSensitivity, 2),
            EnableRestingThumbFilter = EnableRestingThumbFilter,
            FeelPreset = FeelPreset,
            EnableVisualHaptics = EnableVisualHaptics,
            EnablePremiumWindowAnimations = EnablePremiumWindowAnimations,
            WindowMinimizeStyle = WindowMinimizeStyle,
            WindowMaximizeStyle = WindowMaximizeStyle,
            WindowAnimationCurve = WindowAnimationCurve,
            WindowAnimationSpeedPercent = Math.Clamp(WindowAnimationSpeedPercent, 50, 160),
            WindowAnimationDepthPercent = Math.Clamp(WindowAnimationDepthPercent, 50, 150),
            WindowAnimationCornerRadiusPx = Math.Clamp(WindowAnimationCornerRadiusPx, 0, 24),
            WindowAnimationGlassSheen = WindowAnimationGlassSheen,
            WindowAnimationShadow = WindowAnimationShadow,
            WindowAnimationBackdropVignette = WindowAnimationBackdropVignette,
            EnableEdgeSliders = EnableEdgeSliders,
            EnableCornerTaps = EnableCornerTaps,
            EnableTouchscreenGestures = EnableTouchscreenGestures,
            EnableTouchscreenNotificationFlick = EnableTouchscreenNotificationFlick,
            ShowPredictiveEdgeIndicator = ShowPredictiveEdgeIndicator,
            SmartBrowserEdgeGuard = SmartBrowserEdgeGuard,
            TouchscreenEdgeMode = TouchscreenEdgeMode,
            TouchscreenEdgeZoneWidth = current.TouchscreenEdgeZoneWidth,
            TouchscreenEdgePullThreshold = Math.Clamp(TouchscreenEdgePullPercent / 100.0, 0.035, 0.14),
            TouchscreenSwipeThreshold = Math.Clamp(TouchscreenSwipePercent / 100.0, 0.04, 0.18),
            RadialHoldDurationMs = RadialHoldDurationMs,
            FocusSpotlightDimPercent = FocusSpotlightDimPercent,
            RadialWheelHotkey = RadialWheelHotkey.Trim(),
            PinToTopHotkey = PinToTopHotkey.Trim(),
            MasterPauseHotkey = MasterPauseHotkey.Trim(),
            RadialWheelActions = RadialSlices.Select(r => r.Action).ToList(),
            Bindings = BindingRows.Select(r => new GestureBinding
            {
                Trigger = r.Trigger,
                Action = r.Action,
                Enabled = r.Enabled,
                Hotkey = r.Hotkey.Trim()
            }).ToList(),
            TouchscreenBindings = TouchscreenRows.Select(r => new TouchscreenBinding
            {
                Trigger = r.Trigger,
                Action = r.Action,
                Enabled = r.Enabled
            }).ToList(),
            AppProfiles = Profiles.Select(p => new AppProfile
            {
                Id = p.Id,
                ProcessName = p.ProcessName.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(p.DisplayName) ? p.ProcessName.Trim() : p.DisplayName.Trim(),
                DisableAllGestures = p.DisableAllGestures,
                Overrides = p.Overrides.ToDictionary(o => o.Trigger, o => o.Action),
                TouchscreenOverrides = existingProfilesById.TryGetValue(p.Id, out var orig)
                    ? new Dictionary<TouchscreenTrigger, ActionType>(orig.TouchscreenOverrides)
                    : new Dictionary<TouchscreenTrigger, ActionType>()
            }).ToList()
        };
        return s;
    }

    public void SaveSettings()
    {
        var s = BuildSettings();
        _settingsService.Save(s);
        SaveStatusMessage = $"Saved at {DateTime.Now:HH:mm:ss}";
    }

    public void ResetDefaults()
    {
        _settingsService.ResetToDefaults();
        LoadFromSettings(_settingsService.Current);
        SaveStatusMessage = "Restored factory defaults";
    }

    public void ApplyFeelPreset(GestureFeelPreset preset)
    {
        var temp = new AppSettings();
        temp.ApplyFeelPreset(preset);
        SwipeThresholdPercent = (int)Math.Round(temp.SwipeThreshold * 100);
        TapMaxDurationMs = temp.TapMaxDurationMs;
        GestureCooldownMs = temp.GestureCooldownMs;
        RadialHoldDurationMs = temp.RadialHoldDurationMs;
        TouchscreenEdgePullPercent = (int)Math.Round(temp.TouchscreenEdgePullThreshold * 100);
        TouchscreenSwipePercent = (int)Math.Round(temp.TouchscreenSwipeThreshold * 100);
        FeelPreset = preset;
    }

    public void ApplyTouchscreenEdgeMode(TouchscreenEdgeMode mode)
    {
        TouchscreenEdgeMode = mode;
        var left = TouchscreenRows.FirstOrDefault(r => r.Trigger == TouchscreenTrigger.ScreenLeftEdgePull);
        var right = TouchscreenRows.FirstOrDefault(r => r.Trigger == TouchscreenTrigger.ScreenRightEdgePull);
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

    public void AddProfile()
    {
        string proc = NewProfileProcess.Trim();
        if (string.IsNullOrWhiteSpace(proc))
            return;

        if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            proc = proc[..^4];

        string name = string.IsNullOrWhiteSpace(NewProfileName) ? proc : NewProfileName.Trim();
        Profiles.Add(new AppProfileViewModel
        {
            ProcessName = proc,
            DisplayName = name,
            DisableAllGestures = false
        });
        NewProfileProcess = string.Empty;
        NewProfileName = string.Empty;
    }

    private static void AddOverride(AppProfileViewModel profile)
    {
        var existing = profile.Overrides.FirstOrDefault(o => o.Trigger == profile.NewOverrideTrigger);
        if (existing is not null)
        {
            existing.Action = profile.NewOverrideAction;
            return;
        }

        profile.Overrides.Add(new ProfileOverrideViewModel
        {
            ProfileId = profile.Id,
            Trigger = profile.NewOverrideTrigger,
            TriggerLabel = GestureCatalog.DescribeTrigger(profile.NewOverrideTrigger).DisplayName,
            Action = profile.NewOverrideAction
        });
    }

    private void RemoveOverride(ProfileOverrideViewModel ov)
    {
        var profile = Profiles.FirstOrDefault(p => p.Id == ov.ProfileId);
        profile?.Overrides.Remove(ov);
    }

    public void RefreshSystemStatus()
    {
        _coordinator.RefreshWindowsTouchpadConfig();
        IsPaused = _coordinator.IsPaused;

        bool pad = _coordinator.IsTouchpadDetected;
        bool screen = _coordinator.IsTouchscreenDetected;
        HardwareStatus = (pad, screen) switch
        {
            (true, true) => "Precision Touchpad + Touchscreen active",
            (true, false) => "Precision Touchpad active (120Hz+ Raw HID)",
            (false, true) => "Touchscreen active (Raw HID)",
            _ => "Keyboard shortcuts active"
        };

        var cfg = _coordinator.WindowsTouchpadConfig;
        WindowsTouchpadSummary =
            $"Touchpad: {(pad ? "Detected" : "None")} (3-Finger: {cfg.GetState(GestureTrigger.ThreeFingerSwipeDown).Mode}, " +
            $"4-Finger: {cfg.GetState(GestureTrigger.FourFingerSwipeDown).Mode})  •  " +
            $"Touchscreen: {(screen ? "Detected & Active" : "Not detected")}";
        LastActivity = _coordinator.LastGestureSummary;
    }

    public void RefreshRunningProcesses()
    {
        RunningProcesses.Clear();
        try
        {
            var names = Process.GetProcesses()
                .Where(p => p.MainWindowHandle != 0 && !string.IsNullOrWhiteSpace(p.ProcessName))
                .Select(p => p.ProcessName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var name in names)
                RunningProcesses.Add(name);
        }
        catch
        {
            // Ignore process enumeration permission errors
        }
    }

    public void AppendDiagnostic(GestureDiagnosticEvent diag)
    {
        string prefix = diag.Accepted ? "OK" : "--";
        string line = $"[{diag.TimestampUtc.ToLocalTime():HH:mm:ss.fff}] [{prefix}] {diag.Category}: {diag.Message}";
        DiagnosticLines.Insert(0, line);
        while (DiagnosticLines.Count > 80)
        {
            DiagnosticLines.RemoveAt(DiagnosticLines.Count - 1);
        }
    }

    private bool FilterBindingRow(object obj)
    {
        if (obj is not BindingRowViewModel row)
            return false;

        if (SelectedCategory != GestureCategory.All && row.Category != SelectedCategory)
            return false;

        if (string.IsNullOrWhiteSpace(SearchQuery))
            return true;

        string q = SearchQuery.Trim();
        return row.TriggerLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.TriggerHint.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.ActionDescription.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               row.Action.ToString().Contains(q, StringComparison.OrdinalIgnoreCase);
    }
}
