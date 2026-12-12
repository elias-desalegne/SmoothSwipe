using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class GestureRecognizerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static TouchFrame MakeFrame(DateTime t, int fingers, double cx, double cy)
    {
        var contacts = new List<TouchContact>(fingers);
        for (int i = 0; i < fingers; i++)
        {
            contacts.Add(new TouchContact((uint)i, cx, cy, true));
        }
        return new TouchFrame(t, contacts);
    }

    [Fact]
    public void SingleSwipeDown_WithFourthFingerGraze_FiresOnlyOnce()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 100 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.3));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(20), 3, 0.5, 0.45)); // fires 3-finger down
        // 4th finger accidentally grazes pad mid-swipe, then continues moving down
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(150), 4, 0.5, 0.48));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(170), 4, 0.5, 0.70));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(200), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.ThreeFingerSwipeDown, fired[0]);
    }

    [Fact]
    public void MidSwipeContactDropFlicker_DoesNotFireTwice()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 50 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.2));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(20), 3, 0.5, 0.35)); // fires
        // Brief 20ms contact dropout mid-swipe
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(80), 0, 0, 0));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(100), 3, 0.5, 0.45));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(120), 3, 0.5, 0.65));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(150), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.ThreeFingerSwipeDown, fired[0]);
    }

    [Fact]
    public void DiagonalAmbiguousMovement_DoesNotMisfire()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.5));
        // Exact 45-degree diagonal beyond threshold (dist = 0.141)
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(30), 3, 0.6, 0.6));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(60), 0, 0, 0));

        Assert.Empty(fired);
    }

    [Fact]
    public void ThreeFingerTap_FiresOnCleanLift()
    {
        var settings = new AppSettings { TapMaxDurationMs = 210, TapMaxMovement = 0.035, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.5));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(40), 3, 0.505, 0.505));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(80), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.ThreeFingerTap, fired[0]);
    }

    [Fact]
    public void OneFingerCursorTouchAfterSwipe_DoesNotPoisonSubsequentThreeFingerSwipe()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // First 3-finger swipe down
        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.2));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(25), 3, 0.5, 0.35));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(60), 0, 0, 0));

        // 25ms later (< 55ms LiftFlickerGraceMs), user places 1 finger down to move cursor
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(85), 1, 0.4, 0.4));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(500), 1, 0.6, 0.4));

        // Without lifting that 1 finger, user adds 2 more fingers and performs a brand-new 3-finger swipe
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(1000), 3, 0.5, 0.2));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(1030), 3, 0.5, 0.35));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(1060), 0, 0, 0));

        Assert.Equal(2, fired.Count);
        Assert.Equal(GestureTrigger.ThreeFingerSwipeDown, fired[0]);
        Assert.Equal(GestureTrigger.ThreeFingerSwipeDown, fired[1]);
    }

    [Fact]
    public void StaggeredMidSwipeContactDropFlicker_ZeroOneTwoThree_StillSuppressed()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 50 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.2));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(20), 3, 0.5, 0.35)); // fires
        // Brief staggered dropout: 0 -> 1 -> 2 -> 3 all within 30ms
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(80), 0, 0, 0));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(90), 1, 0.5, 0.40));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(100), 2, 0.5, 0.45));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(110), 3, 0.5, 0.50));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(130), 3, 0.5, 0.70));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(160), 0, 0, 0));

        Assert.Single(fired);
    }

    [Fact]
    public void FourFingerTap_WithUnevenFourToThreeLift_StillFiresFourFingerTapWithoutSwipeMisfire()
    {
        var settings = new AppSettings { TapMaxDurationMs = 210, TapMaxMovement = 0.035, SwipeThreshold = 0.10, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 4 fingers land at (0.50, 0.50)
        recognizer.ProcessFrame(MakeFrame(T0, 4, 0.50, 0.50));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(30), 4, 0.505, 0.505));
        // 1 finger lifts early -> 3 fingers remain, centroid shifts significantly to (0.65, 0.50)
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(50), 3, 0.65, 0.50));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(60), 3, 0.66, 0.50));
        // All fingers lift cleanly within TapMaxDurationMs
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(80), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.FourFingerTap, fired[0]);
    }

    [Fact]
    public void UnboundSwipeTrigger_DoesNotPolluteCooldownForSubsequentBoundSwipe()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 260 };
        // Only ThreeFingerSwipeDown is bound (ThreeFingerSwipeLeft is unbound for Windows Switch Apps)
        var recognizer = new GestureRecognizer(
            () => settings,
            _ => false,
            trigger => trigger == GestureTrigger.ThreeFingerSwipeDown);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // Unbound 3-finger swipe left
        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.5));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(25), 3, 0.35, 0.5));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(50), 0, 0, 0));
        Assert.Empty(fired);

        // 90ms later (< 260ms cooldown), user performs bound 3-finger swipe down -> MUST fire!
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(140), 3, 0.5, 0.3));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(165), 3, 0.5, 0.45));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(190), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.ThreeFingerSwipeDown, fired[0]);
    }

    [Fact]
    public void StaleSessionAfterMissedLiftPacket_ResetsCleanlyAndRecognizesNextSwipe()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // First swipe fires, then lift packet (count == 0) is dropped by firmware/sleep
        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.2));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(25), 3, 0.5, 0.35));
        Assert.Single(fired);

        // 2 seconds later, a brand new 3-finger swipe arrives without an intervening 0-contact frame
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(2000), 3, 0.5, 0.2));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(2025), 3, 0.5, 0.35));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(2060), 0, 0, 0));

        Assert.Equal(2, fired.Count);
        Assert.Equal(GestureTrigger.ThreeFingerSwipeDown, fired[1]);
    }

    [Fact]
    public void StaggeredFourFingerSwipe_DoesNotMisfireAsThreeFingerSwipe()
    {
        var settings = new AppSettings { SwipeThreshold = 0.11, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 3 fingers land first and shift slightly (< 1.4 * SwipeThreshold) within 20ms settle window
        recognizer.ProcessFrame(MakeFrame(T0, 3, 0.5, 0.30));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(15), 3, 0.5, 0.42));
        // 4th finger lands at 20ms, then all 4 swipe down
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(20), 4, 0.5, 0.43));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(60), 4, 0.5, 0.60));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(90), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.FourFingerSwipeDown, fired[0]);
    }

    [Fact]
    public void StaggeredThreeFingerTap_DoesNotMisfireAsTipTap()
    {
        var settings = new AppSettings { TapMaxDurationMs = 210, TapMaxMovement = 0.035, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 2 fingers land 20ms before 3rd finger, then 3rd lifts 15ms before the other 2
        recognizer.ProcessFrame(new TouchFrame(T0, [
            new TouchContact(1, 0.45, 0.50, true),
            new TouchContact(2, 0.55, 0.50, true)
        ]));
        recognizer.ProcessFrame(new TouchFrame(T0.AddMilliseconds(20), [
            new TouchContact(1, 0.45, 0.50, true),
            new TouchContact(2, 0.55, 0.50, true),
            new TouchContact(3, 0.65, 0.50, true)
        ]));
        recognizer.ProcessFrame(new TouchFrame(T0.AddMilliseconds(55), [
            new TouchContact(1, 0.45, 0.50, true),
            new TouchContact(2, 0.55, 0.50, true)
        ]));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(70), 0, 0, 0));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.ThreeFingerTap, fired[0]);
    }

    [Fact]
    public void RestingThumbAtBottomEdge_WithTwoMovingFingers_DoesNotTriggerThreeFingerSwipe()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, EnableRestingThumbFilter = true };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // Stationary thumb at y=0.90 + 2 fingers scrolling upward
        recognizer.ProcessFrame(new TouchFrame(T0, [
            new TouchContact(1, 0.30, 0.90, true),
            new TouchContact(2, 0.45, 0.55, true),
            new TouchContact(3, 0.55, 0.55, true)
        ]));
        recognizer.ProcessFrame(new TouchFrame(T0.AddMilliseconds(45), [
            new TouchContact(1, 0.30, 0.90, true),
            new TouchContact(2, 0.45, 0.35, true),
            new TouchContact(3, 0.55, 0.35, true)
        ]));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(80), 0, 0, 0));

        Assert.Empty(fired);
    }

    [Fact]
    public void NonCoherentThreeFingerMovement_TwoStationaryOneDragging_DoesNotFireSwipe()
    {
        var settings = new AppSettings { SwipeThreshold = 0.10, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 2 fingers stationary, only 1 finger drags far right (pulling centroid past 0.10)
        recognizer.ProcessFrame(new TouchFrame(T0, [
            new TouchContact(1, 0.40, 0.50, true),
            new TouchContact(2, 0.50, 0.50, true),
            new TouchContact(3, 0.60, 0.50, true)
        ]));
        recognizer.ProcessFrame(new TouchFrame(T0.AddMilliseconds(50), [
            new TouchContact(1, 0.40, 0.50, true),
            new TouchContact(2, 0.50, 0.50, true),
            new TouchContact(3, 0.96, 0.50, true)
        ]));
        recognizer.ProcessFrame(MakeFrame(T0.AddMilliseconds(80), 0, 0, 0));

        Assert.Empty(fired);
    }

    [Fact]
    public void FeelPresets_ConfigureExpectedThresholds()
    {
        var s = new AppSettings();
        s.ApplyFeelPreset(GestureFeelPreset.Snappy);
        Assert.Equal(0.08, s.SwipeThreshold);
        Assert.Equal(280, s.RadialHoldDurationMs);

        s.ApplyFeelPreset(GestureFeelPreset.Deliberate);
        Assert.Equal(0.14, s.SwipeThreshold);
        Assert.Equal(440, s.RadialHoldDurationMs);

        s.ApplyFeelPreset(GestureFeelPreset.Balanced);
        Assert.Equal(0.11, s.SwipeThreshold);
        Assert.Equal(350, s.RadialHoldDurationMs);
    }
}
