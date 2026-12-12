using System.Text.Json.Serialization;

namespace SmoothSwipe.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GestureTrigger
{
    ThreeFingerSwipeDown,
    ThreeFingerSwipeUp,
    ThreeFingerSwipeLeft,
    ThreeFingerSwipeRight,
    ThreeFingerTap,
    FourFingerSwipeDown,
    FourFingerSwipeUp,
    FourFingerSwipeLeft,
    FourFingerSwipeRight,
    FourFingerTap,
    ThreeFingerHorizontalScrub,
    FourFingerVerticalScrub,
    TipTapLeft,
    TipTapRight,
    LeftEdgeVerticalSlide,
    RightEdgeVerticalSlide,
    TopEdgeHorizontalSlide,
    TopLeftCornerTap,
    TopRightCornerTap,
    FourFingerHold,
    TwoFingerDoubleTap,
    ThreeFingerHold,
    OneFingerRestTipTap,
    TwoFingerHold,
    OneFingerDoubleTapHold
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TouchscreenTrigger
{
    ScreenLeftEdgePull,
    ScreenRightEdgePull,
    ScreenTwoFingerSwipeRight,
    ScreenTwoFingerSwipeLeft,
    ScreenTwoFingerSwipeDown,
    ScreenTwoFingerSwipeUp,
    ScreenTwoFingerHold,
    ScreenThreeFingerTap,
    ScreenThreeFingerHold,
    ScreenThreeFingerSwipeRight,
    ScreenThreeFingerSwipeLeft,
    ScreenTopEdgeSlide,
    ScreenRightMarginVerticalSlide
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TouchscreenEdgeMode
{
    ClassicLeftBackRightForward,
    ErgonomicBothEdgesBack
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ActionType
{
    None,
    MinimizeWindow,
    RestoreLastWindow,
    ToggleGhostMode,
    TogglePinToTop,
    NavigateBack,
    NavigateForward,
    TogglePause,
    SnapWindowLeft,
    SnapWindowRight,
    MaximizeOrRestoreWindow,
    CloseWindow,
    VirtualDesktopLeft,
    VirtualDesktopRight,
    MediaPlayPause,
    ScrubVolume,
    ScrubWindowOpacity,
    ShelfWindowLeft,
    ShelfWindowRight,
    ToggleFocusSpotlight,
    SnapWindowCenter,
    ThrowToNextMonitor,
    ToggleGhostClickThrough,
    OpenRadialWheel,
    PreviousTab,
    NextTab,
    ScrubBrightness,
    MuteToggle,
    ReloadPage,
    StartRegionSnip,
    CaptureFullScreen,
    OpenSnipVault
}

public sealed class GestureBinding
{
    public GestureTrigger Trigger { get; set; }
    public ActionType Action { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// Optional global hotkey fallback string, e.g. "Ctrl+[", "Ctrl+Alt+T", or empty.
    /// </summary>
    public string Hotkey { get; set; } = string.Empty;
}

public sealed class TouchscreenBinding
{
    public TouchscreenTrigger Trigger { get; set; }
    public ActionType Action { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class AppProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string ProcessName { get; set; } = string.Empty; // e.g. "Code", "chrome", "valorant"
    public string DisplayName { get; set; } = string.Empty;
    public bool DisableAllGestures { get; set; } = false;
    public Dictionary<GestureTrigger, ActionType> Overrides { get; set; } = new();
    public Dictionary<TouchscreenTrigger, ActionType> TouchscreenOverrides { get; set; } = new();
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GestureFeelPreset
{
    Snappy,
    Balanced,
    Deliberate,
    Custom
}

public readonly record struct PredictiveEdgeState(
    bool IsVisible,
    bool IsLeftEdge,
    double NormalizedY,
    double Progress,
    bool IsArmed,
    ActionType Action);

public readonly record struct GestureDiagnosticEvent(
    DateTime TimestampUtc,
    bool Accepted,
    string Category,
    string Message);

public readonly record struct TouchContact(
    uint ContactId,
    double NormalizedX,
    double NormalizedY,
    bool TipSwitch);

public readonly record struct TouchFrame(
    DateTime TimestampUtc,
    IReadOnlyList<TouchContact> Contacts,
    double AspectRatio = 1.6);
