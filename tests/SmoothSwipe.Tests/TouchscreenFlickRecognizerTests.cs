using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class TouchscreenFlickRecognizerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FastRightwardFlick_EmitsStartCoordinates()
    {
        var rec = new TouchscreenFlickRecognizer();
        (double x, double y)? detected = null;
        rec.RightFlickDetected += (x, y) => detected = (x, y);

        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(30), [new TouchContact(1, 0.83, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(60), [new TouchContact(1, 0.87, 0.86, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(80), [], 16.0 / 9.0));

        Assert.NotNull(detected);
        Assert.Equal(0.80, detected!.Value.x, 4);
        Assert.Equal(0.85, detected!.Value.y, 4);
    }

    [Fact]
    public void SlowDrag_DoesNotTriggerFlick()
    {
        var rec = new TouchscreenFlickRecognizer();
        int count = 0;
        rec.RightFlickDetected += (_, _) => count++;

        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(350), [new TouchContact(1, 0.88, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(400), [], 16.0 / 9.0));

        Assert.Equal(0, count);
    }

    [Fact]
    public void LeftwardOrVerticalSwipe_DoesNotTriggerRightFlick()
    {
        var rec = new TouchscreenFlickRecognizer();
        int count = 0;
        rec.RightFlickDetected += (_, _) => count++;

        // Leftward
        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.88, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(50), [new TouchContact(1, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(70), [], 16.0 / 9.0));

        // Vertical downward
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(600), [new TouchContact(2, 0.80, 0.80, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(650), [new TouchContact(2, 0.82, 0.90, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(670), [], 16.0 / 9.0));

        Assert.Equal(0, count);
    }

    [Fact]
    public void MultiFingerTouch_CancelsFlick()
    {
        var rec = new TouchscreenFlickRecognizer();
        int count = 0;
        rec.RightFlickDetected += (_, _) => count++;

        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(20),
            [new TouchContact(1, 0.82, 0.85, true), new TouchContact(2, 0.84, 0.88, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(50), [new TouchContact(1, 0.88, 0.85, true)], 16.0 / 9.0));

        Assert.Equal(0, count);
    }

    [Fact]
    public void Cooldown_PreventsDoubleTriggerWithinCooldownWindow()
    {
        var rec = new TouchscreenFlickRecognizer { CooldownMs = 450 };
        int count = 0;
        rec.RightFlickDetected += (_, _) => count++;

        // First flick at T0..60ms
        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(60), [new TouchContact(1, 0.86, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(80), [], 16.0 / 9.0));

        // Second flick 150ms later (within cooldown)
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(150), [new TouchContact(2, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(210), [new TouchContact(2, 0.86, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(230), [], 16.0 / 9.0));

        // Third flick after cooldown (> 450ms from 60ms)
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(600), [new TouchContact(3, 0.80, 0.85, true)], 16.0 / 9.0));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(660), [new TouchContact(3, 0.86, 0.85, true)], 16.0 / 9.0));

        Assert.Equal(2, count);
    }
}
