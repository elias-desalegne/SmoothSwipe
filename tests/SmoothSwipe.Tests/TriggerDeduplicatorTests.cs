using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class TriggerDeduplicatorTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FastSwipe_SuppressesTrailingWindowsHotkeyEcho()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);

        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(50)));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(110));

        // Windows Touchpad Advanced Gesture injects Ctrl+[ 30ms after lift
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(140)));
    }

    [Fact]
    public void SlowSwipeDrag_SuppressesHotkeyEchoEvenAfter1500Ms()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);

        // HID fires at 120ms, user keeps fingers down until 1500ms
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(120)));
        dedup.OnTouchFrame(3, T0.AddMilliseconds(900));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(1500));

        // Windows injects Ctrl+[ at 1550ms (> 600ms after HID fire, but only 50ms after lift)
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(1550)));
    }

    [Fact]
    public void CrossMappedHotkeyEcho_DuringSameTouchSession_IsSuppressed()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(4, T0);

        Assert.True(dedup.ShouldAllow(GestureTrigger.FourFingerSwipeLeft, ActionType.VirtualDesktopLeft, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(60)));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(130));

        // Windows Advanced Gesture mapped 4-finger left to Ctrl+. (NavigateForward)
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeRight, ActionType.NavigateForward, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(210)));
    }

    [Fact]
    public void HotkeyArrivingBeforeTouchpadTap_SuppressesTrailingTouchpadDuplicate()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);

        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerTap, ActionType.ToggleGhostMode, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(90)));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(100));

        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerTap, ActionType.ToggleGhostMode, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(110)));
    }

    [Fact]
    public void PhysicalKeyboardHotkeys_WorkNormallyAndDebounceBounce()
    {
        var dedup = new TriggerDeduplicator();

        // First press allowed
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0));
        // Key bounce 50ms later suppressed
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(50)));
        // Intentional second press 250ms later allowed
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(250)));
    }

    [Fact]
    public void TwoConsecutiveTouchpadSwipes_EachWithHotkeyEcho_FireExactlyTwice()
    {
        var dedup = new TriggerDeduplicator();

        // Swipe 1
        dedup.OnTouchFrame(3, T0);
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(50)));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(110));
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(140)));

        // Swipe 2
        dedup.OnTouchFrame(3, T0.AddMilliseconds(420));
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(470)));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(530));
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(560)));
    }

    [Fact]
    public void SlowDragWithBriefFingerFlutter_StillSuppressesHotkeyEcho()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(60)));

        // Momentary 20ms flutter 3 -> 2 -> 3 mid-drag
        dedup.OnTouchFrame(2, T0.AddMilliseconds(200));
        dedup.OnTouchFrame(3, T0.AddMilliseconds(220));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(1000));

        // Hotkey echo right after final lift must still be suppressed
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(1060)));
    }

    [Fact]
    public void CrossMappedHotkeyArrivingBeforeTouchpad_DuringSameSession_SuppressesTrailingTouchpad()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(4, T0);

        // Windows Advanced Gesture fires Ctrl+. (NavigateForward) BEFORE SmoothSwipe's HID threshold is reached
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeRight, ActionType.NavigateForward, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(40)));

        // 25ms later, Raw HID reaches SwipeThreshold for FourFingerSwipeLeft (VirtualDesktopLeft)
        Assert.False(dedup.ShouldAllow(GestureTrigger.FourFingerSwipeLeft, ActionType.VirtualDesktopLeft, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(65)));
    }

    [Fact]
    public void SameActionHotkeyArrivingBeforeTouchpad_DuringSlowDrag_StillSuppressesSecondEcho()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);

        // Hotkey wins the race at 40ms
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(40)));
        // Trailing HID trigger suppressed at 65ms
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(65)));
        // User lifts at 1000ms; any trailing cross-mapped echo at 1050ms must also be suppressed
        dedup.OnTouchFrame(0, T0.AddMilliseconds(1000));
        Assert.False(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeRight, ActionType.NavigateForward, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(1050)));
    }

    [Fact]
    public void StandaloneDirectHotkey_DoesNotCollideWithFourFingerTapInEitherDirection()
    {
        var dedup = new TriggerDeduplicator();

        // 4-finger tap (Ghost Mode) followed 150ms later by Ctrl+Alt+P (Pin to Top)
        dedup.OnTouchFrame(4, T0);
        dedup.OnTouchFrame(0, T0.AddMilliseconds(80));
        Assert.True(dedup.ShouldAllow(GestureTrigger.FourFingerTap, ActionType.ToggleGhostMode, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(80)));
        Assert.True(dedup.ShouldAllow(null, ActionType.TogglePinToTop, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(230)));

        // Ctrl+Alt+P followed 250ms later by 4-finger tap (Ghost Mode)
        Assert.True(dedup.ShouldAllow(null, ActionType.TogglePinToTop, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(1000)));
        dedup.OnTouchFrame(4, T0.AddMilliseconds(1180));
        dedup.OnTouchFrame(0, T0.AddMilliseconds(1250));
        Assert.True(dedup.ShouldAllow(GestureTrigger.FourFingerTap, ActionType.ToggleGhostMode, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(1250)));
    }

    [Fact]
    public void Reset_ClearsStuckMultiFingerSession_SoHotkeysWorkAfterPause()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(50)));

        // Simulate Pause -> fingers lifted while paused (no OnTouchFrame(0)) -> Resume calls Reset()
        dedup.Reset();

        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeUp, ActionType.RestoreLastWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(300)));
    }

    [Fact]
    public void StaleTouchSessionAfterMissedLift_AutoRecovers_SoHotkeysNeverLockOut()
    {
        var dedup = new TriggerDeduplicator();
        dedup.OnTouchFrame(3, T0);
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceTouchpad, T0.AddMilliseconds(50)));

        // Missed lift packet (no OnTouchFrame(0)): 2 seconds later, physical keyboard hotkey must still work
        Assert.True(dedup.ShouldAllow(GestureTrigger.ThreeFingerSwipeDown, ActionType.MinimizeWindow, TriggerDeduplicator.SourceHotkey, T0.AddMilliseconds(2000)));
    }
}
