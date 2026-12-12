using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// Recognizes fast single-finger rightward flicks on a touchscreen.
/// Emits the normalized start coordinates (startX, startY) so callers can hit-test
/// what was under the finger when the flick began (e.g. a Windows notification).
/// </summary>
public sealed class TouchscreenFlickRecognizer
{
    public double MinDistanceNorm { get; set; } = 0.04;
    public double MaxFlickDurationMs { get; set; } = 320.0;
    public double MinVelocityNormPerSec { get; set; } = 0.22;
    public double MaxVerticalToHorizontalRatio { get; set; } = 0.65;
    public double CooldownMs { get; set; } = 450.0;

    private bool _tracking;
    private uint _contactId;
    private double _startX;
    private double _startY;
    private DateTime _startTimeUtc;
    private bool _triggeredInCurrentTouch;
    private DateTime _lastTriggerUtc = DateTime.MinValue;

    public event Action<double, double>? RightFlickDetected;

    public void Reset()
    {
        _tracking = false;
        _triggeredInCurrentTouch = false;
    }

    public void ProcessFrame(TouchFrame frame)
    {
        var contacts = frame.Contacts;

        if (contacts.Count == 0)
        {
            _tracking = false;
            _triggeredInCurrentTouch = false;
            return;
        }

        // Cancel if multiple fingers touch the screen (pinch/zoom/etc.)
        if (contacts.Count > 1)
        {
            _tracking = false;
            _triggeredInCurrentTouch = true;
            return;
        }

        var c = contacts[0];

        if (!_tracking)
        {
            if (_triggeredInCurrentTouch)
                return;

            _tracking = true;
            _contactId = c.ContactId;
            _startX = c.NormalizedX;
            _startY = c.NormalizedY;
            _startTimeUtc = frame.TimestampUtc;
            return;
        }

        if (c.ContactId != _contactId)
        {
            // Different contact took over; restart tracking cleanly
            _contactId = c.ContactId;
            _startX = c.NormalizedX;
            _startY = c.NormalizedY;
            _startTimeUtc = frame.TimestampUtc;
            _triggeredInCurrentTouch = false;
            return;
        }

        if (_triggeredInCurrentTouch)
            return;

        double dx = c.NormalizedX - _startX;
        double dy = c.NormalizedY - _startY;
        double elapsedMs = (frame.TimestampUtc - _startTimeUtc).TotalMilliseconds;

        if (elapsedMs > MaxFlickDurationMs)
        {
            // Slow drag, not a quick flick — stop evaluating this touch
            _triggeredInCurrentTouch = true;
            return;
        }

        if (dx >= MinDistanceNorm && Math.Abs(dy) <= dx * MaxVerticalToHorizontalRatio)
        {
            double elapsedSec = Math.Max(elapsedMs / 1000.0, 0.004);
            double velocity = dx / elapsedSec;
            if (velocity >= MinVelocityNormPerSec)
            {
                if ((frame.TimestampUtc - _lastTriggerUtc).TotalMilliseconds >= CooldownMs)
                {
                    _lastTriggerUtc = frame.TimestampUtc;
                    _triggeredInCurrentTouch = true;
                    RightFlickDetected?.Invoke(_startX, _startY);
                }
                else
                {
                    _triggeredInCurrentTouch = true;
                }
            }
        }
    }
}
