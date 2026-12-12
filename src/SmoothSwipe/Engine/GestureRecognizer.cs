using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// High-precision multi-finger gesture recognizer orchestrating:
/// - Resting-thumb rejection
/// - 3/4-finger swipes and taps with single-fire session locking, contact-drop flicker immunity, and directional dominance
/// - Continuous multi-finger scrubbing (volume / window opacity) and top-edge brightness slide
/// - BetterTouchTool-style TipTap Left / Right, 1-Finger Rest + Tap, and 2-Finger Double-Tap
/// - Debounced Top-Left / Top-Right Corner Taps
/// - 2/3/4-finger holds (Live Snip, Snip Vault, and Radial Action Wheel with live vector tracking)
/// </summary>
public sealed class GestureRecognizer
{
    private const double LiftFlickerGraceMs = 55.0;
    private const double LandingSettleMs = 28.0;
    private const double DirectionalDominanceRatio = 1.25;
    private const double StaleSessionTimeoutMs = 500.0;
    private const double TopEdgeZoneHeight = 0.11;
    private const double TopEdgeDriftLimit = 0.20;
    private const double EdgeEngageThreshold = 0.032;
    private const double EdgeDwellMs = 20.0;
    private const double EdgeHorizontalDominance = 1.35;
    private const double CornerZoneX = 0.12;
    private const double CornerZoneY = 0.14;
    private const double CornerTapMinDurationMs = 15.0;
    private const double CornerTapMaxDurationMs = 180.0;
    private const double CornerTapMaxMovement = 0.025;

    private readonly ThumbRejectionFilter _thumbFilter = new();
    private readonly TipTapDetector _tipTap = new();
    private readonly Dictionary<uint, (double X, double Y)> _contactAnchors = new(8);

    private int _peakFingers;
    private int _activeFingers;
    private DateTime _gestureStartUtc;
    private DateTime _lastFrameUtc = DateTime.MinValue;
    private DateTime _lastTriggerUtc = DateTime.MinValue;
    private DateTime _lastLiftUtc = DateTime.MinValue;
    private bool _lastLiftHadFiredDiscrete;
    private bool _lastLiftHadTipTap;
    private bool _lastLiftHadTwoFingerScroll;

    private double _anchorX;
    private double _anchorY;
    private double _lastX;
    private double _lastY;
    private double _maxDisplacement;
    private bool _sessionFiredDiscrete;
    private bool _isScrubbing;
    private GestureTrigger _activeScrubTrigger;

    // 1-finger tracking
    private DateTime _oneFingerStartUtc;
    private double _oneFingerAnchorX;
    private double _oneFingerAnchorY;
    private double _oneFingerLastX;
    private double _oneFingerMaxMove;
    private bool _oneFingerTopEdge;
    private uint _oneFingerRestId;
    private DateTime _lastOneFingerTapUtc = DateTime.MinValue;
    private bool _oneFingerSecondTapPending;
    private bool _hadOneFingerCursorMove;
    private bool _liveSnipHolding;

    // 4-finger Radial Action Wheel hold tracking
    private bool _radialWheelActive;
    private bool _radialWheelLifting;

    public Func<AppSettings> SettingsProvider { get; }
    public Func<GestureTrigger, bool> IsScrubTriggerActive { get; }
    public Func<GestureTrigger, bool> IsTriggerBound { get; }

    public event Action<GestureTrigger>? GestureTriggered;
    public event Action<GestureTrigger, double>? ScrubDelta;
    public event Action? RadialWheelOpened;
    public event Action<double, double>? RadialWheelMoved;
    public event Action? RadialWheelReleased;
    public event Action? LiveSnipReleased;
    public event Action<GestureDiagnosticEvent>? DiagnosticLogged;

    public GestureRecognizer(
        Func<AppSettings> settingsProvider,
        Func<GestureTrigger, bool> isScrubTriggerActive,
        Func<GestureTrigger, bool>? isTriggerBound = null)
    {
        SettingsProvider = settingsProvider;
        IsScrubTriggerActive = isScrubTriggerActive;
        IsTriggerBound = isTriggerBound ?? (_ => true);
    }

    public void ProcessFrame(TouchFrame frame)
    {
        var settings = SettingsProvider();

        // Guard against missed lift packets (e.g., palm rejection or sleep/resume)
        if (frame.Contacts.Count > 0 && _activeFingers > 0 && _lastFrameUtc != DateTime.MinValue &&
            (frame.TimestampUtc - _lastFrameUtc).TotalMilliseconds > StaleSessionTimeoutMs)
        {
            if (_radialWheelActive)
            {
                RadialWheelReleased?.Invoke();
            }
            ResetSession();
        }
        _lastFrameUtc = frame.TimestampUtc;

        var contacts = _thumbFilter.Filter(frame.Contacts, settings);
        int count = contacts.Count;

        if (count == 0)
        {
            HandleAllFingersLifted(frame.TimestampUtc, settings);
            return;
        }

        var (cx, cy) = TouchMath.ComputeCentroid(contacts);

        // Stream live vector while Radial Action Wheel is active; freeze once fingers begin lifting unevenly
        if (_radialWheelActive)
        {
            _activeFingers = count;
            if (count < 4)
            {
                _radialWheelLifting = true;
            }
            else if (!_radialWheelLifting)
            {
                RadialWheelMoved?.Invoke(cx - _anchorX, cy - _anchorY);
            }
            return;
        }

        // Guard against 1-2 frame momentary contact drops mid-swipe
        if (_lastLiftHadFiredDiscrete)
        {
            double sinceLiftMs = (frame.TimestampUtc - _lastLiftUtc).TotalMilliseconds;
            if (sinceLiftMs >= LiftFlickerGraceMs)
            {
                _lastLiftHadFiredDiscrete = false;
            }
            else if (count >= 3 && _activeFingers < 3)
            {
                _sessionFiredDiscrete = true;
            }
        }

        if (count != _activeFingers)
        {
            HandleFingerCountChanged(frame.TimestampUtc, contacts, count, cx, cy, settings);
            return;
        }

        switch (_activeFingers)
        {
            case 1:
                ProcessOneFingerSteady(frame, settings, cx, cy);
                break;
            case 2:
                ProcessTwoFingerSteady(frame, contacts, cx, cy, settings);
                break;
            case 3 or 4:
                ProcessMultiFingerSteady(frame, contacts, cx, cy, settings);
                break;
        }
    }

    private void HandleAllFingersLifted(DateTime liftUtc, AppSettings settings)
    {
        if (_radialWheelActive)
        {
            RadialWheelReleased?.Invoke();
            _lastLiftUtc = liftUtc;
            _lastLiftHadFiredDiscrete = true;
            ResetSession();
            return;
        }

        if (_peakFingers is 3 or 4 && !_sessionFiredDiscrete && !_isScrubbing && !_tipTap.HadTwoFingerScroll)
        {
            double durationMs = (liftUtc - _gestureStartUtc).TotalMilliseconds;
            if (durationMs <= settings.TapMaxDurationMs && _maxDisplacement <= settings.TapMaxMovement)
            {
                var tapTrigger = _peakFingers == 3 ? GestureTrigger.ThreeFingerTap : GestureTrigger.FourFingerTap;
                TryFireDiscrete(liftUtc, tapTrigger, settings);
            }
        }
        else if (_peakFingers == 2 && !_sessionFiredDiscrete && !_isScrubbing)
        {
            if (_tipTap.TryCheckTwoFingerDoubleTap(liftUtc, settings))
            {
                TryFireDiscrete(liftUtc, GestureTrigger.TwoFingerDoubleTap, settings);
            }
        }

        if (_liveSnipHolding)
        {
            _liveSnipHolding = false;
            LiveSnipReleased?.Invoke();
            _lastLiftUtc = liftUtc;
            _lastLiftHadFiredDiscrete = true;
            ResetSession();
            return;
        }

        if (_peakFingers == 1 && !_sessionFiredDiscrete && !_isScrubbing)
        {
            double oneDurMs = (liftUtc - _oneFingerStartUtc).TotalMilliseconds;
            _lastOneFingerTapUtc = (oneDurMs is >= 12.0 and <= 210.0 && _oneFingerMaxMove <= settings.TapMaxMovement && !_oneFingerTopEdge)
                ? liftUtc
                : DateTime.MinValue;

            if (settings.EnableCornerTaps)
            {
                TryFireCornerTap(liftUtc, settings);
            }
        }

        if (_activeFingers > 0 || _peakFingers > 0)
        {
            _lastLiftUtc = liftUtc;
            _lastLiftHadFiredDiscrete = _sessionFiredDiscrete;
            _lastLiftHadTipTap = _tipTap.HadTipTapInSession;
            _lastLiftHadTwoFingerScroll = _tipTap.HadTwoFingerScroll;
        }

        ResetSession();
    }

    private void HandleFingerCountChanged(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        int count,
        double cx,
        double cy,
        AppSettings settings)
    {
        int prevCount = _activeFingers;

        // 1-Finger Rest + Tap completion (2 -> 1)
        if (prevCount == 2 && count == 1 && _tipTap.OneFingerTipTapCandidate && !_sessionFiredDiscrete && !_isScrubbing)
        {
            if (_tipTap.TryCompleteOneFingerTipTap(
                    contacts, _oneFingerRestId, _oneFingerAnchorX, _oneFingerAnchorY, cx, cy, timestampUtc, settings))
            {
                if (TryFireDiscrete(timestampUtc, GestureTrigger.OneFingerRestTipTap, settings))
                {
                    LogDiag(timestampUtc, true, "TipTap", "1-Finger Rest + Tap");
                }
                _peakFingers = 1;
                _activeFingers = 1;
                return;
            }
        }

        // 1-Finger Rest + Tap start (1 -> 2)
        if (prevCount == 1 && count == 2 && !_sessionFiredDiscrete && !_isScrubbing)
        {
            _tipTap.EvaluateOneFingerRestTransition(
                contacts, _oneFingerRestId, _oneFingerStartUtc, _oneFingerMaxMove, _oneFingerTopEdge, timestampUtc, settings);
        }
        else
        {
            _tipTap.ClearOneFingerTipTapCandidate();
        }

        // 2-Finger Rest + 3rd Finger TipTap completion (3 -> 2)
        if (prevCount == 3 && count == 2 && _tipTap.TipTapCandidate && !_sessionFiredDiscrete && !_isScrubbing)
        {
            var trigger = _tipTap.TryCompleteTipTap(timestampUtc, contacts, settings, cx, cy, LogDiag);
            if (trigger is GestureTrigger tt)
            {
                double cooldown = Math.Min(settings.GestureCooldownMs, 150);
                if (IsTriggerBound(tt) && (timestampUtc - _lastTriggerUtc).TotalMilliseconds >= cooldown)
                {
                    _lastTriggerUtc = timestampUtc;
                    LogDiag(timestampUtc, true, "TipTap", $"{tt}");
                    GestureTriggered?.Invoke(tt);
                }
                _peakFingers = 2;
                _activeFingers = 2;
                return;
            }
        }

        // 2-Finger Rest + 3rd Finger TipTap start (2 -> 3)
        if (prevCount == 2 && count == 3 && _tipTap.TwoRestActive && !_sessionFiredDiscrete && !_isScrubbing)
        {
            _tipTap.TryBeginTipTapCandidate(timestampUtc, contacts, settings, LogDiag);
        }
        else
        {
            _tipTap.TryBeginTipTapCandidateCancel();
        }

        if (count == 2 && !_sessionFiredDiscrete && !_isScrubbing)
        {
            _tipTap.BeginTwoFingerRest(contacts, cx, cy, timestampUtc);
        }
        else if (count != 3)
        {
            _tipTap.ClearTwoFingerRest();
        }

        if (count == 1 && prevCount == 0)
        {
            _oneFingerRestId = contacts[0].ContactId;
            _oneFingerStartUtc = timestampUtc;
            _oneFingerAnchorX = cx;
            _oneFingerAnchorY = cy;
            _oneFingerLastX = cx;
            _oneFingerMaxMove = 0;
            _oneFingerTopEdge = cy <= TopEdgeZoneHeight;
            _oneFingerSecondTapPending =
                !_oneFingerTopEdge &&
                _lastOneFingerTapUtc != DateTime.MinValue &&
                (timestampUtc - _lastOneFingerTapUtc).TotalMilliseconds <= TipTapDetector.DoubleTapWindowMs;
            _lastOneFingerTapUtc = DateTime.MinValue;
        }

        if (_isScrubbing && _activeScrubTrigger == GestureTrigger.TopEdgeHorizontalSlide && count != 1)
        {
            _isScrubbing = false;
        }

        if (count > _peakFingers)
        {
            _peakFingers = count;
            if (count is 3 or 4 && !_sessionFiredDiscrete && !_isScrubbing)
            {
                _gestureStartUtc = timestampUtc;
                _anchorX = cx;
                _anchorY = cy;
                _lastX = cx;
                _lastY = cy;
                _maxDisplacement = 0;
                CaptureContactAnchors(contacts);
            }
        }

        _activeFingers = count;
    }

    private void ProcessOneFingerSteady(TouchFrame frame, AppSettings settings, double x, double y)
    {
        if (_peakFingers != 1 || _sessionFiredDiscrete)
            return;

        double dxTotal = x - _oneFingerAnchorX;
        double dyTotal = y - _oneFingerAnchorY;
        double dist = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (dist > _oneFingerMaxMove) _oneFingerMaxMove = dist;
        if (_oneFingerMaxMove > 0.04) _hadOneFingerCursorMove = true;

        double dxStep = x - _oneFingerLastX;
        _oneFingerLastX = x;

        // 1-Finger Double-Tap & Hold -> live region snip
        if (_oneFingerSecondTapPending)
        {
            if (_oneFingerMaxMove > settings.TapMaxMovement * 1.4)
            {
                _oneFingerSecondTapPending = false;
            }
            else if ((frame.TimestampUtc - _oneFingerStartUtc).TotalMilliseconds >= 210.0 &&
                     (frame.TimestampUtc - _lastTriggerUtc).TotalMilliseconds >= settings.GestureCooldownMs &&
                     IsTriggerBound(GestureTrigger.OneFingerDoubleTapHold))
            {
                _oneFingerSecondTapPending = false;
                _liveSnipHolding = true;
                _sessionFiredDiscrete = true;
                _lastTriggerUtc = frame.TimestampUtc;
                GestureTriggered?.Invoke(GestureTrigger.OneFingerDoubleTapHold);
                return;
            }
        }

        if (!settings.EnableEdgeSliders || !_oneFingerTopEdge)
            return;

        if (_isScrubbing && _activeScrubTrigger == GestureTrigger.TopEdgeHorizontalSlide)
        {
            if (y > TopEdgeDriftLimit + 0.06 && Math.Abs(dyTotal) > Math.Abs(dxTotal))
            {
                _isScrubbing = false;
                _oneFingerTopEdge = false;
                return;
            }
            if (Math.Abs(dxStep) > 0.0005)
            {
                ScrubDelta?.Invoke(_activeScrubTrigger, dxStep * settings.ScrubSensitivity);
            }
            return;
        }

        if (_lastLiftHadTwoFingerScroll && (frame.TimestampUtc - _lastLiftUtc).TotalMilliseconds < 250.0)
            return;

        if (y > TopEdgeDriftLimit)
        {
            _oneFingerTopEdge = false;
            return;
        }

        double dwellMs = (frame.TimestampUtc - _oneFingerStartUtc).TotalMilliseconds;
        if ((dwellMs >= EdgeDwellMs || Math.Abs(dxTotal) >= EdgeEngageThreshold * 1.6) &&
            Math.Abs(dxTotal) >= EdgeEngageThreshold &&
            Math.Abs(dxTotal) > Math.Abs(dyTotal) * EdgeHorizontalDominance &&
            IsScrubTriggerActive(GestureTrigger.TopEdgeHorizontalSlide))
        {
            _isScrubbing = true;
            _activeScrubTrigger = GestureTrigger.TopEdgeHorizontalSlide;
            LogDiag(frame.TimestampUtc, true, "Edge", "TopEdgeHorizontalSlide engaged");
            ScrubDelta?.Invoke(GestureTrigger.TopEdgeHorizontalSlide, dxTotal * settings.ScrubSensitivity);
        }
    }

    private void ProcessTwoFingerSteady(TouchFrame frame, IReadOnlyList<TouchContact> contacts, double cx, double cy, AppSettings settings)
    {
        _tipTap.UpdateTwoFingerSteady(contacts, cx, cy, settings);
        if (!_tipTap.TwoRestActive || _tipTap.HadTwoFingerScroll || _tipTap.HadTipTapInSession || _sessionFiredDiscrete)
            return;

        double twoHoldMinMs = Math.Max(220, settings.RadialHoldDurationMs);
        if (_hadOneFingerCursorMove || (_lastLiftHadTipTap && (frame.TimestampUtc - _lastLiftUtc).TotalMilliseconds < 450.0))
        {
            twoHoldMinMs += 130.0;
        }

        if (_peakFingers == 2 &&
            _tipTap.RestMaxMove <= settings.TapMaxMovement &&
            _tipTap.TwoLastStepDist <= 0.008 &&
            (frame.TimestampUtc - _tipTap.RestStartUtc).TotalMilliseconds >= twoHoldMinMs &&
            (frame.TimestampUtc - _lastTriggerUtc).TotalMilliseconds >= settings.GestureCooldownMs &&
            IsTriggerBound(GestureTrigger.TwoFingerHold))
        {
            _liveSnipHolding = true;
            _sessionFiredDiscrete = true;
            _lastTriggerUtc = frame.TimestampUtc;
            LogDiag(frame.TimestampUtc, true, "Hold", "2-Finger Hold");
            GestureTriggered?.Invoke(GestureTrigger.TwoFingerHold);
        }
    }

    private void ProcessMultiFingerSteady(TouchFrame frame, IReadOnlyList<TouchContact> contacts, double cx, double cy, AppSettings settings)
    {
        if (_activeFingers == 3)
        {
            _tipTap.ValidateThreeFingerTipTapCandidate(frame.TimestampUtc, contacts, settings, LogDiag);
        }

        // Ignore centroid shifts during uneven lift-off from a higher peak
        if (_peakFingers > _activeFingers && !_isScrubbing)
            return;

        double dxTotal = cx - _anchorX;
        double dyTotal = cy - _anchorY;
        double dist = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (dist > _maxDisplacement) _maxDisplacement = dist;

        double dxStep = cx - _lastX;
        double dyStep = cy - _lastY;
        double stepDist = Math.Sqrt(dxStep * dxStep + dyStep * dyStep);
        _lastX = cx;
        _lastY = cy;

        if (_isScrubbing)
        {
            double delta = _activeScrubTrigger == GestureTrigger.FourFingerVerticalScrub ? -dyStep : dxStep;
            if (Math.Abs(delta) > 0.0005)
            {
                ScrubDelta?.Invoke(_activeScrubTrigger, delta * settings.ScrubSensitivity);
            }
            return;
        }

        if (_sessionFiredDiscrete)
            return;

        // 3-Finger Hold
        if (_activeFingers == 3 &&
            _peakFingers == 3 &&
            !_tipTap.TipTapCandidate &&
            !_tipTap.HadTipTapInSession &&
            _maxDisplacement <= settings.TapMaxMovement &&
            stepDist <= 0.008 &&
            (frame.TimestampUtc - _gestureStartUtc).TotalMilliseconds >= Math.Max(180, settings.RadialHoldDurationMs) &&
            TryFireDiscrete(frame.TimestampUtc, GestureTrigger.ThreeFingerHold, settings))
        {
            return;
        }

        // 4-Finger Hold -> Radial Action Wheel
        if (_activeFingers == 4 &&
            _peakFingers == 4 &&
            _maxDisplacement <= settings.TapMaxMovement &&
            (frame.TimestampUtc - _gestureStartUtc).TotalMilliseconds >= Math.Max(150, settings.RadialHoldDurationMs) &&
            IsTriggerBound(GestureTrigger.FourFingerHold))
        {
            _radialWheelActive = true;
            _sessionFiredDiscrete = true;
            _lastTriggerUtc = frame.TimestampUtc;
            RadialWheelOpened?.Invoke();
            return;
        }

        // Continuous Scrubbing
        if (settings.EnableContinuousScrubbing)
        {
            double scrubEngage = Math.Max(0.035, settings.SwipeThreshold * 0.45);
            if (_activeFingers == 4 &&
                Math.Abs(dyTotal) >= scrubEngage &&
                Math.Abs(dyTotal) > Math.Abs(dxTotal) * 1.35 &&
                IsScrubTriggerActive(GestureTrigger.FourFingerVerticalScrub))
            {
                _isScrubbing = true;
                _activeScrubTrigger = GestureTrigger.FourFingerVerticalScrub;
                ScrubDelta?.Invoke(_activeScrubTrigger, -dyTotal * settings.ScrubSensitivity);
                return;
            }

            if (_activeFingers == 3 &&
                Math.Abs(dxTotal) >= scrubEngage &&
                Math.Abs(dxTotal) > Math.Abs(dyTotal) * 1.35 &&
                IsScrubTriggerActive(GestureTrigger.ThreeFingerHorizontalScrub))
            {
                _isScrubbing = true;
                _activeScrubTrigger = GestureTrigger.ThreeFingerHorizontalScrub;
                ScrubDelta?.Invoke(_activeScrubTrigger, dxTotal * settings.ScrubSensitivity);
                return;
            }
        }

        // Discrete 4-way swipe
        if (dist >= settings.SwipeThreshold)
        {
            double elapsedMs = (frame.TimestampUtc - _gestureStartUtc).TotalMilliseconds;
            if (elapsedMs < LandingSettleMs && dist < settings.SwipeThreshold * 1.4)
                return;

            double absX = Math.Abs(dxTotal);
            double absY = Math.Abs(dyTotal);
            double major = Math.Max(absX, absY);
            double minor = Math.Min(absX, absY);
            if (major < minor * DirectionalDominanceRatio)
            {
                LogDiag(frame.TimestampUtc, false, "Swipe", $"Diagonal ratio {major / Math.Max(0.001, minor):F2} < {DirectionalDominanceRatio:F2}");
                return;
            }

            if (!TouchMath.HasFingerCoherence(contacts, _contactAnchors, dxTotal, dyTotal, settings.SwipeThreshold))
            {
                LogDiag(frame.TimestampUtc, false, "Swipe", "Rejected: fingers not moving coherently");
                return;
            }

            if ((frame.TimestampUtc - _lastTriggerUtc).TotalMilliseconds < settings.GestureCooldownMs)
                return;

            bool horizontal = absX >= absY;
            GestureTrigger trigger = (_activeFingers, horizontal, dxTotal >= 0, dyTotal >= 0) switch
            {
                (3, true, true, _) => GestureTrigger.ThreeFingerSwipeRight,
                (3, true, false, _) => GestureTrigger.ThreeFingerSwipeLeft,
                (3, false, _, true) => GestureTrigger.ThreeFingerSwipeDown,
                (3, false, _, false) => GestureTrigger.ThreeFingerSwipeUp,
                (4, true, true, _) => GestureTrigger.FourFingerSwipeRight,
                (4, true, false, _) => GestureTrigger.FourFingerSwipeLeft,
                (4, false, _, true) => GestureTrigger.FourFingerSwipeDown,
                _ => GestureTrigger.FourFingerSwipeUp
            };

            if (!IsTriggerBound(trigger))
            {
                _sessionFiredDiscrete = true;
                LogDiag(frame.TimestampUtc, false, "Swipe", $"{trigger} unbound/native");
                return;
            }

            _sessionFiredDiscrete = true;
            _lastTriggerUtc = frame.TimestampUtc;
            LogDiag(frame.TimestampUtc, true, "Swipe", $"{trigger} (dist={dist:F3})");
            GestureTriggered?.Invoke(trigger);
        }
    }

    private void TryFireCornerTap(DateTime liftUtc, AppSettings settings)
    {
        double durationMs = (liftUtc - _oneFingerStartUtc).TotalMilliseconds;
        double maxDur = Math.Min(settings.TapMaxDurationMs, CornerTapMaxDurationMs);
        if (durationMs < CornerTapMinDurationMs || durationMs > maxDur || _oneFingerMaxMove > CornerTapMaxMovement)
            return;

        GestureTrigger? cornerTrigger = null;
        if (_oneFingerAnchorX < CornerZoneX && _oneFingerAnchorY < CornerZoneY)
        {
            cornerTrigger = GestureTrigger.TopLeftCornerTap;
        }
        else if (_oneFingerAnchorX > (1.0 - CornerZoneX) && _oneFingerAnchorY < CornerZoneY)
        {
            cornerTrigger = GestureTrigger.TopRightCornerTap;
        }

        if (cornerTrigger is GestureTrigger trig)
        {
            TryFireDiscrete(liftUtc, trig, settings);
        }
    }

    private bool TryFireDiscrete(DateTime timestampUtc, GestureTrigger trigger, AppSettings settings)
    {
        if (!IsTriggerBound(trigger) || (timestampUtc - _lastTriggerUtc).TotalMilliseconds < settings.GestureCooldownMs)
            return false;

        _lastTriggerUtc = timestampUtc;
        _sessionFiredDiscrete = true;
        GestureTriggered?.Invoke(trigger);
        return true;
    }

    private void CaptureContactAnchors(IReadOnlyList<TouchContact> contacts)
    {
        _contactAnchors.Clear();
        for (int i = 0; i < contacts.Count; i++)
        {
            _contactAnchors[contacts[i].ContactId] = (contacts[i].NormalizedX, contacts[i].NormalizedY);
        }
    }

    private void LogDiag(DateTime timestampUtc, bool accepted, string category, string message) =>
        DiagnosticLogged?.Invoke(new GestureDiagnosticEvent(timestampUtc, accepted, category, message));

    public void Reset()
    {
        if (_radialWheelActive)
        {
            RadialWheelReleased?.Invoke();
        }
        ResetSession();
        _lastLiftUtc = DateTime.MinValue;
        _lastLiftHadFiredDiscrete = false;
    }

    private void ResetSession()
    {
        _peakFingers = 0;
        _activeFingers = 0;
        _maxDisplacement = 0;
        _sessionFiredDiscrete = false;
        _isScrubbing = false;
        _oneFingerTopEdge = false;
        _oneFingerMaxMove = 0;
        _oneFingerSecondTapPending = false;
        _hadOneFingerCursorMove = false;
        _liveSnipHolding = false;
        _radialWheelActive = false;
        _radialWheelLifting = false;
        _contactAnchors.Clear();
        _thumbFilter.Reset();
        _tipTap.ResetSession();
    }
}
