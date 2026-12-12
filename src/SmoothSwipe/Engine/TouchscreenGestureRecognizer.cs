using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// Dedicated high-precision Touchscreen Gesture Engine for Windows 11 touch laptops &amp; 2-in-1s:
/// - 1-finger inner-margin Predictive Edge Pull (Left / Right) with live elastic progress, cancel hysteresis,
///   outer-bezel exclusion (preserving Windows Widgets &amp; Notification Center), scrollbar protection, and
///   Smart Chromium Overscroll Guard (preventing double-back).
/// - 2-finger parallel swipes (Back, Forward, Minimize, Restore) with strict Pinch-to-Zoom &amp; Palm rejection,
///   firing cleanly on finger lift so zero active pointer capture blocks navigation in WinUI / Explorer / Browsers.
/// - 2-finger &amp; 3-finger stationary holds (summoning the Radial Action Wheel or Snip Vault directly under fingers).
/// - 3-finger tap &amp; swipes, plus optional top-edge brightness &amp; right-margin volume scrubbing.
/// </summary>
public sealed class TouchscreenGestureRecognizer
{
    private const double OuterBezelGuardX = 0.0; // Allow touches right from physical screen edge (X = 0.000)
    private const double TaskbarGuardY = 0.945;
    private const double EdgeMinEngageDx = 0.010;
    private const double EdgeVerticalDisqualifyDy = 0.055;
    private const double EdgeHorizontalDominance = 1.10;
    private const double EdgeDisarmRatio = 0.72;
    private const double BrowserNativeOverscrollYieldDx = 0.115;

    private const double MaxTwoFingerInitialSpan = 0.60;
    private const double PinchRejectSpanDelta = 0.075;
    private const double SwipeDirectionalDominance = 1.25;
    private const double MaxSwipeDurationMs = 680.0;
    private const double StaleSessionTimeoutMs = 600.0;

    private const double TopScreenSlideMaxY = 0.045;
    private const double TopScreenSlideMinX = 0.07;
    private const double TopScreenSlideMaxX = 0.90; // Avoid window Close/Maximize/Minimize caption buttons

    private readonly Dictionary<uint, (double X, double Y)> _contactStarts = new(8);

    private int _activeFingers;
    private int _peakFingers;
    private DateTime _sessionStartUtc;
    private DateTime _lastFrameUtc = DateTime.MinValue;
    private DateTime _lastTriggerUtc = DateTime.MinValue;

    private double _anchorX;
    private double _anchorY;
    private double _lastX;
    private double _lastY;
    private double _maxDisplacement;
    private bool _sessionConsumed;

    // 1-finger Predictive Edge Pull & Edge Scrub state
    private bool _edgePullCandidate;
    private bool _edgePullEngaged;
    private bool _edgePullIsLeft;
    private bool _edgePullArmed;
    private bool _edgeYieldedToBrowser;
    private double _edgeStartX;
    private double _edgeStartY;
    private double _edgeLastY;

    private bool _topSlideCandidate;
    private bool _rightVolSlideCandidate;
    private bool _isScrubbing;
    private TouchscreenTrigger _activeScrubTrigger;

    // 2-finger pinch rejection & coherence state
    private double _twoInitialSpan;
    private bool _pinchRejected;
    private bool _multiFingerCoherent;

    // Radial wheel live-hold state
    private bool _radialWheelActive;
    private bool _radialWheelLifting;
    private int _radialHoldFingerCount;

    public Func<AppSettings> SettingsProvider { get; }
    public Func<TouchscreenTrigger, ActionType> ActionResolver { get; }
    public Func<bool> IsChromiumBrowserActive { get; }

    public event Action<TouchscreenTrigger, double, double>? GestureTriggered;
    public event Action<TouchscreenTrigger, double>? ScrubDelta;
    public event Action<PredictiveEdgeState>? PredictiveEdgeChanged;
    public event Action<double, double>? RadialWheelOpened;
    public event Action<double, double>? RadialWheelMoved;
    public event Action? RadialWheelReleased;
    public event Action<GestureDiagnosticEvent>? DiagnosticLogged;

    public TouchscreenGestureRecognizer(
        Func<AppSettings> settingsProvider,
        Func<TouchscreenTrigger, ActionType> actionResolver,
        Func<bool>? isChromiumBrowserActive = null)
    {
        SettingsProvider = settingsProvider;
        ActionResolver = actionResolver;
        IsChromiumBrowserActive = isChromiumBrowserActive ?? (() => false);
    }

    public void ProcessFrame(TouchFrame frame)
    {
        var settings = SettingsProvider();
        if (!settings.EnableTouchscreenGestures)
        {
            if (_activeFingers > 0 || _edgePullEngaged || _radialWheelActive)
            {
                Reset();
            }
            return;
        }

        if (frame.Contacts.Count > 0 && _activeFingers > 0 && _lastFrameUtc != DateTime.MinValue &&
            (frame.TimestampUtc - _lastFrameUtc).TotalMilliseconds > StaleSessionTimeoutMs)
        {
            CancelActiveOverlays();
            ResetSession();
        }
        _lastFrameUtc = frame.TimestampUtc;

        var contacts = frame.Contacts;
        int count = contacts.Count;

        if (count == 0)
        {
            HandleAllFingersLifted(frame.TimestampUtc, settings);
            return;
        }

        var (cx, cy) = TouchMath.ComputeCentroid(contacts);

        if (_radialWheelActive)
        {
            _activeFingers = count;
            if (count < _radialHoldFingerCount)
            {
                _radialWheelLifting = true;
            }
            else if (!_radialWheelLifting)
            {
                RadialWheelMoved?.Invoke(cx - _anchorX, cy - _anchorY);
            }
            return;
        }

        if (count != _activeFingers)
        {
            HandleFingerCountChanged(frame.TimestampUtc, contacts, count, cx, cy, settings);
            return;
        }

        switch (_activeFingers)
        {
            case 1:
                ProcessOneFingerSteady(frame.TimestampUtc, contacts[0], settings);
                break;
            case 2:
                ProcessTwoFingerSteady(frame.TimestampUtc, contacts, cx, cy, settings);
                break;
            case 3:
                ProcessThreeFingerSteady(frame.TimestampUtc, contacts, cx, cy, settings);
                break;
        }
    }

    private void HandleFingerCountChanged(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        int count,
        double cx,
        double cy,
        AppSettings settings)
    {
        int prev = _activeFingers;

        // If a 2nd finger touches during a 1-finger edge pull, cancel edge pull cleanly
        if (prev == 1 && count > 1)
        {
            if (_edgePullEngaged)
            {
                PredictiveEdgeChanged?.Invoke(new PredictiveEdgeState(false, _edgePullIsLeft, _edgeLastY, 0, false, ActionType.None));
            }
            _edgePullCandidate = false;
            _edgePullEngaged = false;
            _edgePullArmed = false;
            _topSlideCandidate = false;
            _rightVolSlideCandidate = false;
            _isScrubbing = false;
        }

        if (count == 1 && prev == 0)
        {
            var c = contacts[0];
            _sessionStartUtc = timestampUtc;
            _anchorX = c.NormalizedX;
            _anchorY = c.NormalizedY;
            _lastX = c.NormalizedX;
            _lastY = c.NormalizedY;
            _maxDisplacement = 0;

            double edgeZone = Math.Clamp(settings.TouchscreenEdgeZoneWidth, 0.03, 0.12);
            bool inVerticalSafeBand = c.NormalizedY is >= 0.07 and <= TaskbarGuardY;

            bool leftMargin = inVerticalSafeBand && c.NormalizedX >= OuterBezelGuardX && c.NormalizedX <= edgeZone;
            bool rightMargin = inVerticalSafeBand && c.NormalizedX >= (1.0 - edgeZone) && c.NormalizedX <= (1.0 - OuterBezelGuardX);

            if (leftMargin && ActionResolver(TouchscreenTrigger.ScreenLeftEdgePull) != ActionType.None)
            {
                _edgePullCandidate = true;
                _edgePullIsLeft = true;
                _edgeStartX = c.NormalizedX;
                _edgeStartY = c.NormalizedY;
                _edgeLastY = c.NormalizedY;
            }
            else if (rightMargin && ActionResolver(TouchscreenTrigger.ScreenRightEdgePull) != ActionType.None)
            {
                _edgePullCandidate = true;
                _edgePullIsLeft = false;
                _edgeStartX = c.NormalizedX;
                _edgeStartY = c.NormalizedY;
                _edgeLastY = c.NormalizedY;
            }

            _topSlideCandidate =
                c.NormalizedY <= TopScreenSlideMaxY &&
                c.NormalizedX is >= TopScreenSlideMinX and <= TopScreenSlideMaxX &&
                ActionResolver(TouchscreenTrigger.ScreenTopEdgeSlide) != ActionType.None;

            _rightVolSlideCandidate =
                inVerticalSafeBand &&
                c.NormalizedX >= 0.955 && c.NormalizedX <= (1.0 - OuterBezelGuardX) &&
                ActionResolver(TouchscreenTrigger.ScreenRightMarginVerticalSlide) != ActionType.None;
        }

        if (count > _peakFingers)
        {
            _peakFingers = count;
            if (count is 2 or 3 && !_sessionConsumed)
            {
                _sessionStartUtc = timestampUtc;
                _anchorX = cx;
                _anchorY = cy;
                _lastX = cx;
                _lastY = cy;
                _maxDisplacement = 0;
                _contactStarts.Clear();
                for (int i = 0; i < count; i++)
                {
                    _contactStarts[contacts[i].ContactId] = (contacts[i].NormalizedX, contacts[i].NormalizedY);
                }

                if (count == 2)
                {
                    _twoInitialSpan = TouchMath.Distance(
                        contacts[0].NormalizedX, contacts[0].NormalizedY,
                        contacts[1].NormalizedX, contacts[1].NormalizedY);
                    if (_twoInitialSpan > MaxTwoFingerInitialSpan)
                    {
                        _pinchRejected = true; // Likely palm resting on bezel + distant finger tap
                    }
                }
            }
        }

        _activeFingers = count;
    }

    private void ProcessOneFingerSteady(DateTime timestampUtc, TouchContact c, AppSettings settings)
    {
        if (_peakFingers != 1 || _sessionConsumed)
            return;

        double dxStep = c.NormalizedX - _lastX;
        double dyStep = c.NormalizedY - _lastY;
        _lastX = c.NormalizedX;
        _lastY = c.NormalizedY;

        double dxTotal = c.NormalizedX - _anchorX;
        double dyTotal = c.NormalizedY - _anchorY;
        double dist = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (dist > _maxDisplacement) _maxDisplacement = dist;

        if (_isScrubbing)
        {
            double delta = _activeScrubTrigger == TouchscreenTrigger.ScreenTopEdgeSlide ? dxStep : -dyStep;
            if (Math.Abs(delta) > 0.0008)
            {
                ScrubDelta?.Invoke(_activeScrubTrigger, delta * settings.ScrubSensitivity);
            }
            return;
        }

        // 1. Evaluate Top-Edge Horizontal Brightness Slide
        if (_topSlideCandidate)
        {
            if (c.NormalizedY > TopScreenSlideMaxY + 0.04)
            {
                _topSlideCandidate = false;
            }
            else if (Math.Abs(dxTotal) >= 0.035 && Math.Abs(dxTotal) > Math.Abs(dyTotal) * 1.6)
            {
                _isScrubbing = true;
                _activeScrubTrigger = TouchscreenTrigger.ScreenTopEdgeSlide;
                _edgePullCandidate = false;
                ScrubDelta?.Invoke(_activeScrubTrigger, dxTotal * settings.ScrubSensitivity);
                return;
            }
        }

        // 2. Evaluate Right-Margin Vertical Volume Slide (if enabled)
        if (_rightVolSlideCandidate && !_edgePullEngaged)
        {
            if (c.NormalizedX < 0.92)
            {
                _rightVolSlideCandidate = false;
            }
            else if (Math.Abs(dyTotal) >= 0.040 && Math.Abs(dyTotal) > Math.Abs(dxTotal) * 1.7)
            {
                _isScrubbing = true;
                _activeScrubTrigger = TouchscreenTrigger.ScreenRightMarginVerticalSlide;
                _edgePullCandidate = false;
                ScrubDelta?.Invoke(_activeScrubTrigger, -dyTotal * settings.ScrubSensitivity);
                return;
            }
        }

        // 3. Evaluate Predictive Left/Right Screen-Margin Pull
        if (!_edgePullCandidate)
            return;

        _edgeLastY = c.NormalizedY;
        double inwardDx = _edgePullIsLeft ? (c.NormalizedX - _edgeStartX) : (_edgeStartX - c.NormalizedX);
        double absDy = Math.Abs(c.NormalizedY - _edgeStartY);

        if (!_edgePullEngaged)
        {
            // Disqualify immediately if user scrolls vertically (e.g. scrollbar or page scroll near margin)
            if (absDy > EdgeVerticalDisqualifyDy && inwardDx < EdgeMinEngageDx)
            {
                _edgePullCandidate = false;
                return;
            }

            if (inwardDx >= EdgeMinEngageDx && inwardDx > absDy * EdgeHorizontalDominance)
            {
                _edgePullEngaged = true;
            }
            else
            {
                return;
            }
        }

        var trigger = _edgePullIsLeft ? TouchscreenTrigger.ScreenLeftEdgePull : TouchscreenTrigger.ScreenRightEdgePull;
        var action = ActionResolver(trigger);
        if (action == ActionType.None)
        {
            _edgePullCandidate = false;
            _edgePullEngaged = false;
            return;
        }

        double threshold = Math.Clamp(settings.TouchscreenEdgePullThreshold, 0.035, 0.14);
        double progress = Math.Clamp(inwardDx / threshold, 0.0, 1.45);

        // Smart Browser Overscroll Guard: yield if user dragged deep across a Chromium page (>18.5%)
        if (settings.SmartBrowserEdgeGuard &&
            action is ActionType.NavigateBack or ActionType.NavigateForward &&
            inwardDx >= BrowserNativeOverscrollYieldDx &&
            IsChromiumBrowserActive())
        {
            if (!_edgeYieldedToBrowser)
            {
                _edgeYieldedToBrowser = true;
                _edgePullArmed = false;
                PredictiveEdgeChanged?.Invoke(new PredictiveEdgeState(false, _edgePullIsLeft, c.NormalizedY, 0, false, action));
                LogDiag(timestampUtc, false, "Touchscreen", $"{trigger} yielded to browser native overscroll");
            }
            return;
        }

        if (_edgeYieldedToBrowser && inwardDx < BrowserNativeOverscrollYieldDx * 0.85)
        {
            _edgeYieldedToBrowser = false;
        }

        if (!_edgeYieldedToBrowser)
        {
            if (!_edgePullArmed && progress >= 1.0)
            {
                _edgePullArmed = true;
            }
            else if (_edgePullArmed && progress < EdgeDisarmRatio)
            {
                _edgePullArmed = false;
            }

            if (settings.ShowPredictiveEdgeIndicator)
            {
                PredictiveEdgeChanged?.Invoke(new PredictiveEdgeState(
                    IsVisible: progress > 0.08,
                    IsLeftEdge: _edgePullIsLeft,
                    NormalizedY: c.NormalizedY,
                    Progress: progress,
                    IsArmed: _edgePullArmed,
                    Action: action));
            }
        }
    }

    private void ProcessTwoFingerSteady(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        double cx,
        double cy,
        AppSettings settings)
    {
        if (_peakFingers != 2 || _sessionConsumed)
            return;

        double span = TouchMath.Distance(
            contacts[0].NormalizedX, contacts[0].NormalizedY,
            contacts[1].NormalizedX, contacts[1].NormalizedY);
        double spanDelta = Math.Abs(span - _twoInitialSpan);
        if (spanDelta > PinchRejectSpanDelta)
        {
            if (!_pinchRejected)
            {
                _pinchRejected = true;
                LogDiag(timestampUtc, false, "Touchscreen", $"2-finger pinch/zoom rejected (spanDelta={spanDelta:F3})");
            }
            return;
        }

        if (_pinchRejected)
            return;

        double dxTotal = cx - _anchorX;
        double dyTotal = cy - _anchorY;
        double dist = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (dist > _maxDisplacement) _maxDisplacement = dist;

        if (dist >= settings.TouchscreenSwipeThreshold * 0.55)
        {
            _multiFingerCoherent = AreAllContactsMovingParallel(contacts, dxTotal, dyTotal, settings.TouchscreenSwipeThreshold * 0.20);
        }

        double stepDist = TouchMath.Distance(cx, cy, _lastX, _lastY);
        _lastX = cx;
        _lastY = cy;

        // 2-Finger Stationary Hold -> Radial Wheel or bound action right under fingers on screen
        double holdMs = Math.Max(230, settings.RadialHoldDurationMs);
        if (_maxDisplacement <= 0.022 &&
            spanDelta <= 0.016 &&
            stepDist <= 0.008 &&
            (timestampUtc - _sessionStartUtc).TotalMilliseconds >= holdMs)
        {
            var action = ActionResolver(TouchscreenTrigger.ScreenTwoFingerHold);
            if (action != ActionType.None &&
                (timestampUtc - _lastTriggerUtc).TotalMilliseconds >= settings.GestureCooldownMs)
            {
                _sessionConsumed = true;
                _lastTriggerUtc = timestampUtc;
                if (action == ActionType.OpenRadialWheel)
                {
                    _radialWheelActive = true;
                    _radialWheelLifting = false;
                    _radialHoldFingerCount = 2;
                    _anchorX = cx;
                    _anchorY = cy;
                    LogDiag(timestampUtc, true, "Touchscreen", "2-Finger Hold -> Radial Wheel");
                    RadialWheelOpened?.Invoke(cx, cy);
                }
                else
                {
                    LogDiag(timestampUtc, true, "Touchscreen", $"2-Finger Hold -> {action}");
                    GestureTriggered?.Invoke(TouchscreenTrigger.ScreenTwoFingerHold, cx, cy);
                }
            }
        }
    }

    private void ProcessThreeFingerSteady(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        double cx,
        double cy,
        AppSettings settings)
    {
        if (_peakFingers != 3 || _sessionConsumed)
            return;

        double dxTotal = cx - _anchorX;
        double dyTotal = cy - _anchorY;
        double dist = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (dist > _maxDisplacement) _maxDisplacement = dist;

        if (dist >= settings.TouchscreenSwipeThreshold * 0.55)
        {
            _multiFingerCoherent = AreAllContactsMovingParallel(contacts, dxTotal, dyTotal, settings.TouchscreenSwipeThreshold * 0.20);
        }

        double stepDist = TouchMath.Distance(cx, cy, _lastX, _lastY);
        _lastX = cx;
        _lastY = cy;

        double holdMs = Math.Max(230, settings.RadialHoldDurationMs);
        if (_maxDisplacement <= 0.025 &&
            stepDist <= 0.008 &&
            (timestampUtc - _sessionStartUtc).TotalMilliseconds >= holdMs)
        {
            var action = ActionResolver(TouchscreenTrigger.ScreenThreeFingerHold);
            if (action != ActionType.None &&
                (timestampUtc - _lastTriggerUtc).TotalMilliseconds >= settings.GestureCooldownMs)
            {
                _sessionConsumed = true;
                _lastTriggerUtc = timestampUtc;
                if (action == ActionType.OpenRadialWheel)
                {
                    _radialWheelActive = true;
                    _radialWheelLifting = false;
                    _radialHoldFingerCount = 3;
                    _anchorX = cx;
                    _anchorY = cy;
                    LogDiag(timestampUtc, true, "Touchscreen", "3-Finger Hold -> Radial Wheel");
                    RadialWheelOpened?.Invoke(cx, cy);
                }
                else
                {
                    LogDiag(timestampUtc, true, "Touchscreen", $"3-Finger Hold -> {action}");
                    GestureTriggered?.Invoke(TouchscreenTrigger.ScreenThreeFingerHold, cx, cy);
                }
            }
        }
    }

    private void HandleAllFingersLifted(DateTime liftUtc, AppSettings settings)
    {
        if (_radialWheelActive)
        {
            RadialWheelReleased?.Invoke();
            ResetSession();
            return;
        }

        if (_edgePullEngaged)
        {
            PredictiveEdgeChanged?.Invoke(new PredictiveEdgeState(false, _edgePullIsLeft, _edgeLastY, 0, false, ActionType.None));
            if (_edgePullArmed && !_edgeYieldedToBrowser && !_sessionConsumed)
            {
                var trigger = _edgePullIsLeft
                    ? TouchscreenTrigger.ScreenLeftEdgePull
                    : TouchscreenTrigger.ScreenRightEdgePull;
                TryFire(liftUtc, trigger, _edgePullIsLeft ? 0.03 : 0.97, _edgeLastY, settings);
            }
            ResetSession();
            return;
        }

        if (!_sessionConsumed && !_isScrubbing)
        {
            double durationMs = (liftUtc - _sessionStartUtc).TotalMilliseconds;

            if (_peakFingers == 2 && !_pinchRejected && _multiFingerCoherent && durationMs <= MaxSwipeDurationMs)
            {
                TryEvaluateMultiFingerSwipeOnLift(liftUtc, fingers: 2, settings);
            }
            else if (_peakFingers == 3)
            {
                if (durationMs <= settings.TapMaxDurationMs + 45 && _maxDisplacement <= 0.032)
                {
                    TryFire(liftUtc, TouchscreenTrigger.ScreenThreeFingerTap, _anchorX, _anchorY, settings);
                }
                else if (durationMs <= MaxSwipeDurationMs)
                {
                    TryEvaluateMultiFingerSwipeOnLift(liftUtc, fingers: 3, settings);
                }
            }
        }

        ResetSession();
    }

    private void TryEvaluateMultiFingerSwipeOnLift(DateTime liftUtc, int fingers, AppSettings settings)
    {
        double dx = _lastX - _anchorX;
        double dy = _lastY - _anchorY;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double threshold = Math.Clamp(settings.TouchscreenSwipeThreshold, 0.04, 0.20);
        if (dist < threshold)
            return;

        double absX = Math.Abs(dx);
        double absY = Math.Abs(dy);
        double major = Math.Max(absX, absY);
        double minor = Math.Min(absX, absY);
        if (major < minor * SwipeDirectionalDominance)
        {
            LogDiag(liftUtc, false, "Touchscreen", $"{fingers}-finger diagonal swipe rejected");
            return;
        }

        bool horizontal = absX >= absY;
        TouchscreenTrigger? trigger = (fingers, horizontal, dx >= 0, dy >= 0) switch
        {
            (2, true, true, _) => TouchscreenTrigger.ScreenTwoFingerSwipeRight,
            (2, true, false, _) => TouchscreenTrigger.ScreenTwoFingerSwipeLeft,
            (2, false, _, true) => TouchscreenTrigger.ScreenTwoFingerSwipeDown,
            (2, false, _, false) => TouchscreenTrigger.ScreenTwoFingerSwipeUp,
            (3, true, true, _) => TouchscreenTrigger.ScreenThreeFingerSwipeRight,
            (3, true, false, _) => TouchscreenTrigger.ScreenThreeFingerSwipeLeft,
            _ => null
        };

        if (trigger is TouchscreenTrigger ts)
        {
            TryFire(liftUtc, ts, _lastX, _lastY, settings);
        }
    }

    private void TryFire(DateTime timestampUtc, TouchscreenTrigger trigger, double normX, double normY, AppSettings settings)
    {
        var action = ActionResolver(trigger);
        if (action == ActionType.None)
            return;

        if ((timestampUtc - _lastTriggerUtc).TotalMilliseconds < settings.GestureCooldownMs)
            return;

        _lastTriggerUtc = timestampUtc;
        _sessionConsumed = true;
        LogDiag(timestampUtc, true, "Touchscreen", $"{trigger} → {action}");
        GestureTriggered?.Invoke(trigger, normX, normY);
    }

    private void CancelActiveOverlays()
    {
        if (_radialWheelActive)
        {
            RadialWheelReleased?.Invoke();
        }
        if (_edgePullEngaged)
        {
            PredictiveEdgeChanged?.Invoke(new PredictiveEdgeState(false, _edgePullIsLeft, _edgeLastY, 0, false, ActionType.None));
        }
    }

    public void Reset()
    {
        CancelActiveOverlays();
        ResetSession();
    }

    private void ResetSession()
    {
        _activeFingers = 0;
        _peakFingers = 0;
        _maxDisplacement = 0;
        _sessionConsumed = false;
        _edgePullCandidate = false;
        _edgePullEngaged = false;
        _edgePullArmed = false;
        _edgeYieldedToBrowser = false;
        _topSlideCandidate = false;
        _rightVolSlideCandidate = false;
        _isScrubbing = false;
        _twoInitialSpan = 0;
        _pinchRejected = false;
        _multiFingerCoherent = false;
        _radialWheelActive = false;
        _radialWheelLifting = false;
        _radialHoldFingerCount = 0;
        _contactStarts.Clear();
    }

    private bool AreAllContactsMovingParallel(IReadOnlyList<TouchContact> contacts, double dxTotal, double dyTotal, double minEachProj)
    {
        double len = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (len < 0.001) return false;
        double ux = dxTotal / len;
        double uy = dyTotal / len;

        int matched = 0;
        for (int i = 0; i < contacts.Count; i++)
        {
            if (_contactStarts.TryGetValue(contacts[i].ContactId, out var start))
            {
                double fx = contacts[i].NormalizedX - start.X;
                double fy = contacts[i].NormalizedY - start.Y;
                if (fx * ux + fy * uy < minEachProj)
                    return false;
                matched++;
            }
        }
        return matched >= 2;
    }

    private void LogDiag(DateTime timestampUtc, bool accepted, string category, string message) =>
        DiagnosticLogged?.Invoke(new GestureDiagnosticEvent(timestampUtc, accepted, category, message));
}
