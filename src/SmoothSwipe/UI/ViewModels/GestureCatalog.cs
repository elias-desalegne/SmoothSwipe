using SmoothSwipe.Models;

namespace SmoothSwipe.UI.ViewModels;

public enum GestureCategory
{
    All,
    Swipes,
    TapsAndHolds,
    TipTaps,
    ScrubAndEdges
}

public sealed record ActionChoice(ActionType Value, string DisplayName, string Description)
{
    public override string ToString() => DisplayName;
}

public sealed record TriggerChoice(GestureTrigger Value, string DisplayName, string Hint, GestureCategory Category, string Glyph)
{
    public override string ToString() => DisplayName;
}

public sealed record TouchscreenTriggerChoice(TouchscreenTrigger Value, string DisplayName, string Hint, string Glyph)
{
    public override string ToString() => DisplayName;
}

public static class GestureCatalog
{
    public static readonly string[] RadialDirectionLabels =
    [
        "1. Top", "2. Top-Right", "3. Right", "4. Bottom-Right",
        "5. Bottom", "6. Bottom-Left", "7. Left", "8. Top-Left"
    ];

    public static readonly IReadOnlyList<ActionChoice> AllActions =
    [
        new(ActionType.None, "None (Do Nothing)", "Leave this gesture unhandled so Windows handles it natively."),
        new(ActionType.MinimizeWindow, "Minimize Active Window", "Smoothly minimizes the active foreground window onto the restore stack."),
        new(ActionType.RestoreLastWindow, "Restore Last Minimized Window", "Restores and focuses the most recently minimized window."),
        new(ActionType.ToggleGhostMode, "Ghost Mode (Translucent Window)", "Toggles window transparency so you can see behind the active window."),
        new(ActionType.ToggleGhostClickThrough, "Ghost Mode+ (Click-Through Toggle)", "Toggles WS_EX_TRANSPARENT click-through on a translucent window."),
        new(ActionType.TogglePinToTop, "Always on Top", "Keeps the active window floating above all other windows."),
        new(ActionType.ShelfWindowLeft, "Window Shelf (Tuck Left Edge)", "Tucks the active window onto a subtle left-edge peek tab."),
        new(ActionType.ShelfWindowRight, "Window Shelf (Tuck Right Edge)", "Tucks the active window onto a subtle right-edge peek tab."),
        new(ActionType.ToggleFocusSpotlight, "Focus Spotlight (Cinema Dimming)", "Softly dims everything behind the active foreground window."),
        new(ActionType.OpenRadialWheel, "Open Radial Action Wheel", "Summons the 8-slice Pro Radial Action Wheel right under your fingers or cursor."),
        new(ActionType.OpenSnipVault, "Open Snip Vault (Screenshot Clipboard)", "Opens SmoothSwipe's persistent screenshot & snip vault for instant paste."),
        new(ActionType.StartRegionSnip, "Take Region Snip", "Opens the region snip overlay (touch-drag or click-drag), copies & saves to Snip Vault."),
        new(ActionType.CaptureFullScreen, "Capture Full Screen Screenshot", "Captures the active monitor, auto-copies to clipboard & saves to Snip Vault."),
        new(ActionType.ReloadPage, "Reload Page (Ctrl+R)", "Reloads the active browser tab or app view."),
        new(ActionType.NavigateBack, "Navigate Back (Browser / Explorer / IDE)", "Sends universal Back navigation without modifier key interference."),
        new(ActionType.NavigateForward, "Navigate Forward (Browser / Explorer / IDE)", "Sends universal Forward navigation without modifier key interference."),
        new(ActionType.PreviousTab, "Previous Tab (Ctrl+Shift+Tab)", "Switches to the previous tab in browsers, VS Code, or tabbed apps."),
        new(ActionType.NextTab, "Next Tab (Ctrl+Tab)", "Switches to the next tab in browsers, VS Code, or tabbed apps."),
        new(ActionType.MaximizeOrRestoreWindow, "Maximize / Restore Window Size", "Toggles the active window between maximized and normal size."),
        new(ActionType.SnapWindowLeft, "Snap Window to Left Half", "Snaps the active window to the left half of the current monitor."),
        new(ActionType.SnapWindowRight, "Snap Window to Right Half", "Snaps the active window to the right half of the current monitor."),
        new(ActionType.SnapWindowCenter, "Center Window on Monitor", "Cleanly centers the active window on the current monitor."),
        new(ActionType.ThrowToNextMonitor, "Throw Window to Next Monitor", "Moves the active window to the next display preserving proportions & maximized state."),
        new(ActionType.CloseWindow, "Close Active Window", "Cleanly closes the active foreground window."),
        new(ActionType.VirtualDesktopLeft, "Switch to Previous Virtual Desktop", "Switches one Windows Virtual Desktop to the left."),
        new(ActionType.VirtualDesktopRight, "Switch to Next Virtual Desktop", "Switches one Windows Virtual Desktop to the right."),
        new(ActionType.MediaPlayPause, "Media Play / Pause", "Toggles system media playback."),
        new(ActionType.MuteToggle, "Toggle System Audio Mute", "Mutes or unmutes Windows master audio."),
        new(ActionType.ScrubVolume, "Continuous Volume Slider", "Smoothly adjusts system audio volume while sliding fingers."),
        new(ActionType.ScrubBrightness, "Continuous Brightness Slider", "Smoothly adjusts display brightness while sliding fingers."),
        new(ActionType.ScrubWindowOpacity, "Continuous Window Opacity Slider", "Smoothly adjusts active window transparency while sliding fingers."),
        new(ActionType.TogglePause, "Pause / Resume SmoothSwipe", "Temporarily pauses or resumes all SmoothSwipe gestures.")
    ];

    public static TriggerChoice DescribeTrigger(GestureTrigger trigger) => trigger switch
    {
        GestureTrigger.ThreeFingerSwipeDown => new(trigger, "3-Finger Swipe Down", "Swipe 3 fingers downward", GestureCategory.Swipes, "\uE74B"),
        GestureTrigger.ThreeFingerSwipeUp => new(trigger, "3-Finger Swipe Up", "Swipe 3 fingers upward", GestureCategory.Swipes, "\uE74A"),
        GestureTrigger.ThreeFingerSwipeLeft => new(trigger, "3-Finger Swipe Left", "Swipe 3 fingers left", GestureCategory.Swipes, "\uE72B"),
        GestureTrigger.ThreeFingerSwipeRight => new(trigger, "3-Finger Swipe Right", "Swipe 3 fingers right", GestureCategory.Swipes, "\uE72A"),
        GestureTrigger.FourFingerSwipeDown => new(trigger, "4-Finger Swipe Down", "Swipe 4 fingers downward", GestureCategory.Swipes, "\uE74B"),
        GestureTrigger.FourFingerSwipeUp => new(trigger, "4-Finger Swipe Up", "Swipe 4 fingers upward", GestureCategory.Swipes, "\uE74A"),
        GestureTrigger.FourFingerSwipeLeft => new(trigger, "4-Finger Swipe Left", "Swipe 4 fingers left", GestureCategory.Swipes, "\uE72B"),
        GestureTrigger.FourFingerSwipeRight => new(trigger, "4-Finger Swipe Right", "Swipe 4 fingers right", GestureCategory.Swipes, "\uE72A"),

        GestureTrigger.ThreeFingerTap => new(trigger, "3-Finger Tap", "Quick tap with 3 fingers", GestureCategory.TapsAndHolds, "\uE815"),
        GestureTrigger.FourFingerTap => new(trigger, "4-Finger Tap", "Quick tap with 4 fingers", GestureCategory.TapsAndHolds, "\uE815"),
        GestureTrigger.TwoFingerDoubleTap => new(trigger, "2-Finger Double-Tap", "Two quick 2-finger taps", GestureCategory.TapsAndHolds, "\uE815"),
        GestureTrigger.TwoFingerHold => new(trigger, "2-Finger Hold", "Rest 2 fingers still (Live Region Snip)", GestureCategory.TapsAndHolds, "\uE7C8"),
        GestureTrigger.ThreeFingerHold => new(trigger, "3-Finger Hold", "Rest 3 fingers still (Snip Vault)", GestureCategory.TapsAndHolds, "\uE7C8"),
        GestureTrigger.FourFingerHold => new(trigger, "4-Finger Hold", "Rest 4 fingers still (Radial Wheel)", GestureCategory.TapsAndHolds, "\uE7C8"),
        GestureTrigger.OneFingerDoubleTapHold => new(trigger, "1-Finger Double-Tap & Hold", "Double-tap and keep finger down", GestureCategory.TapsAndHolds, "\uE7C8"),

        GestureTrigger.TipTapLeft => new(trigger, "TipTap Left (2 Rest + Tap)", "Rest 2 fingers, tap left with 3rd", GestureCategory.TipTaps, "\uE892"),
        GestureTrigger.TipTapRight => new(trigger, "TipTap Right (2 Rest + Tap)", "Rest 2 fingers, tap right with 3rd", GestureCategory.TipTaps, "\uE893"),
        GestureTrigger.OneFingerRestTipTap => new(trigger, "1-Finger Rest + Tap", "Rest 1 finger, tap with 2nd", GestureCategory.TipTaps, "\uE8AB"),

        GestureTrigger.FourFingerVerticalScrub => new(trigger, "4-Finger Vertical Scrub", "Slide 4 fingers up/down continuously", GestureCategory.ScrubAndEdges, "\uE767"),
        GestureTrigger.ThreeFingerHorizontalScrub => new(trigger, "3-Finger Horizontal Scrub", "Slide 3 fingers left/right continuously", GestureCategory.ScrubAndEdges, "\uE793"),
        GestureTrigger.TopEdgeHorizontalSlide => new(trigger, "Top-Edge Horizontal Slide", "Slide 1 finger along top 11% edge", GestureCategory.ScrubAndEdges, "\uE706"),
        GestureTrigger.LeftEdgeVerticalSlide => new(trigger, "Left-Edge Vertical Slide", "Slide 1 finger along left edge", GestureCategory.ScrubAndEdges, "\uE767"),
        GestureTrigger.RightEdgeVerticalSlide => new(trigger, "Right-Edge Vertical Slide", "Slide 1 finger along right edge", GestureCategory.ScrubAndEdges, "\uE767"),
        GestureTrigger.TopLeftCornerTap => new(trigger, "Top-Left Corner Tap", "Quick 1-finger tap in top-left corner", GestureCategory.ScrubAndEdges, "\uE768"),
        GestureTrigger.TopRightCornerTap => new(trigger, "Top-Right Corner Tap", "Quick 1-finger tap in top-right corner", GestureCategory.ScrubAndEdges, "\uE722"),
        _ => new(trigger, trigger.ToString(), string.Empty, GestureCategory.All, "\uE8AB")
    };

    public static TouchscreenTriggerChoice DescribeTouchscreenTrigger(TouchscreenTrigger trigger) => trigger switch
    {
        TouchscreenTrigger.ScreenLeftEdgePull => new(trigger, "Left Screen-Margin Pull", "Pull 1 finger inward from left margin (avoids Windows Widgets)", "\uE72B"),
        TouchscreenTrigger.ScreenRightEdgePull => new(trigger, "Right Screen-Margin Pull", "Pull 1 finger inward from right margin (avoids Notification Center)", "\uE72A"),
        TouchscreenTrigger.ScreenTwoFingerSwipeRight => new(trigger, "2-Finger Parallel Swipe Right", "Glide 2 fingers right anywhere on screen (pinch-zoom immune)", "\uE72B"),
        TouchscreenTrigger.ScreenTwoFingerSwipeLeft => new(trigger, "2-Finger Parallel Swipe Left", "Glide 2 fingers left anywhere on screen (pinch-zoom immune)", "\uE72A"),
        TouchscreenTrigger.ScreenTwoFingerSwipeDown => new(trigger, "2-Finger Parallel Swipe Down", "Glide 2 fingers downward anywhere on screen", "\uE74B"),
        TouchscreenTrigger.ScreenTwoFingerSwipeUp => new(trigger, "2-Finger Parallel Swipe Up", "Glide 2 fingers upward anywhere on screen", "\uE74A"),
        TouchscreenTrigger.ScreenTwoFingerHold => new(trigger, "2-Finger Screen Hold", "Hold 2 fingers still on glass to open Radial Wheel under fingers", "\uE790"),
        TouchscreenTrigger.ScreenThreeFingerTap => new(trigger, "3-Finger Screen Tap", "Tap 3 fingers anywhere on the touchscreen", "\uE815"),
        TouchscreenTrigger.ScreenThreeFingerHold => new(trigger, "3-Finger Screen Hold", "Hold 3 fingers still on glass to open Snip Vault under fingers", "\uE8C8"),
        TouchscreenTrigger.ScreenThreeFingerSwipeRight => new(trigger, "3-Finger Screen Swipe Right", "Swipe 3 fingers right on screen (if Windows 3-finger touch is off)", "\uE72B"),
        TouchscreenTrigger.ScreenThreeFingerSwipeLeft => new(trigger, "3-Finger Screen Swipe Left", "Swipe 3 fingers left on screen (if Windows 3-finger touch is off)", "\uE72A"),
        TouchscreenTrigger.ScreenTopEdgeSlide => new(trigger, "Top Screen-Edge Slide", "Slide 1 finger horizontally along top screen border", "\uE706"),
        TouchscreenTrigger.ScreenRightMarginVerticalSlide => new(trigger, "Right Screen-Margin Vertical Slide", "Slide 1 finger up/down along far-right screen margin", "\uE767"),
        _ => new(trigger, trigger.ToString(), string.Empty, "\uE8AB")
    };

    public static readonly IReadOnlyList<TriggerChoice> AllTriggers =
        Enum.GetValues<GestureTrigger>().Select(DescribeTrigger).ToList();

    public static readonly IReadOnlyList<TouchscreenTriggerChoice> AllTouchscreenTriggers =
        Enum.GetValues<TouchscreenTrigger>().Select(DescribeTouchscreenTrigger).ToList();
}
