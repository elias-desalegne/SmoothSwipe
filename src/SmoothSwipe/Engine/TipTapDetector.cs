using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// Tracks resting-finger TipTap gestures (2 resting + 3rd finger tap left/right,
/// 1 resting + 2nd finger tap, and 2-finger double-tap).
/// </summary>
internal sealed class TipTapDetector
{
    public const double MinRestMs = 45.0;
    public const double OneFingerMinRestMs = 38.0;
    public const double MinSeparation = 0.03;
    public const double DoubleTapWindowMs = 360.0;

    private DateTime _lastTwoFingerTapUtc = DateTime.MinValue;
    private bool _twoRestActive;
    private bool _hadTwoFingerScroll;
    private bool _hadTipTapInSession;
    private uint _restId0;
    private uint _restId1;
    private DateTime _restStartUtc;
    private double _restAnchorX;
    private double _restAnchorY;
    private double _twoLastX;
    private double _twoLastY;
    private double _twoLastStepDist;
    private double _restMaxMove;

    private bool _tipTapCandidate;
    private uint _tipTapFingerId;
    private DateTime _tipTapStartUtc;
    private double _tipTapStartX;
    private double _tipTapStartY;
    private bool _tipTapIsLeft;

    private bool _oneFingerTipTapCandidate;
    private DateTime _oneFingerTipTapStartUtc;

    public bool TwoRestActive => _twoRestActive;
    public bool HadTwoFingerScroll => _hadTwoFingerScroll;
    public bool HadTipTapInSession => _hadTipTapInSession;
    public bool TipTapCandidate => _tipTapCandidate;
    public bool OneFingerTipTapCandidate => _oneFingerTipTapCandidate;
    public DateTime RestStartUtc => _restStartUtc;
    public double RestMaxMove => _restMaxMove;
    public double TwoLastStepDist => _twoLastStepDist;

    public void BeginTwoFingerRest(IReadOnlyList<TouchContact> contacts, double cx, double cy, DateTime timestampUtc)
    {
        _twoRestActive = true;
        _restId0 = contacts[0].ContactId;
        _restId1 = contacts[1].ContactId;
        _restStartUtc = timestampUtc;
        _restAnchorX = cx;
        _restAnchorY = cy;
        _twoLastX = cx;
        _twoLastY = cy;
        _twoLastStepDist = 0;
        _restMaxMove = 0;
    }

    public void ClearTwoFingerRest() => _twoRestActive = false;

    public void UpdateTwoFingerSteady(IReadOnlyList<TouchContact> contacts, double cx, double cy, AppSettings settings)
    {
        if (!_twoRestActive)
            return;

        if (!TouchMath.ContainsBothContacts(contacts, _restId0, _restId1))
        {
            _twoRestActive = false;
            return;
        }

        double move = TouchMath.Distance(cx, cy, _restAnchorX, _restAnchorY);
        if (move > _restMaxMove) _restMaxMove = move;
        _twoLastStepDist = TouchMath.Distance(cx, cy, _twoLastX, _twoLastY);
        _twoLastX = cx;
        _twoLastY = cy;

        if (_restMaxMove > settings.TapMaxMovement * 2.2)
        {
            _twoRestActive = false;
            _hadTwoFingerScroll = true;
        }
    }

    public bool TryCheckTwoFingerDoubleTap(DateTime liftUtc, AppSettings settings)
    {
        if (_hadTwoFingerScroll)
            return false;

        double durationMs = (liftUtc - _restStartUtc).TotalMilliseconds;
        if (durationMs <= settings.TapMaxDurationMs && _restMaxMove <= settings.TapMaxMovement)
        {
            if (_lastTwoFingerTapUtc != DateTime.MinValue &&
                (liftUtc - _lastTwoFingerTapUtc).TotalMilliseconds <= DoubleTapWindowMs)
            {
                _lastTwoFingerTapUtc = DateTime.MinValue;
                return true;
            }

            _lastTwoFingerTapUtc = liftUtc;
            return false;
        }

        _lastTwoFingerTapUtc = DateTime.MinValue;
        return false;
    }

    public void EvaluateOneFingerRestTransition(
        IReadOnlyList<TouchContact> contacts,
        uint oneFingerRestId,
        DateTime oneFingerStartUtc,
        double oneFingerMaxMove,
        bool oneFingerTopEdge,
        DateTime timestampUtc,
        AppSettings settings)
    {
        _oneFingerTipTapCandidate = false;
        if (oneFingerTopEdge ||
            (timestampUtc - oneFingerStartUtc).TotalMilliseconds < OneFingerMinRestMs ||
            oneFingerMaxMove > settings.TapMaxMovement * 1.8)
        {
            return;
        }

        var restContact = TouchMath.FindContact(contacts, oneFingerRestId);
        if (restContact is null)
            return;

        var other = contacts[0].ContactId == oneFingerRestId ? contacts[1] : contacts[0];
        double sep = TouchMath.Distance(
            other.NormalizedX, other.NormalizedY,
            restContact.Value.NormalizedX, restContact.Value.NormalizedY);

        if (sep >= MinSeparation)
        {
            _oneFingerTipTapCandidate = true;
            _oneFingerTipTapStartUtc = timestampUtc;
        }
    }

    public void ClearOneFingerTipTapCandidate() => _oneFingerTipTapCandidate = false;

    public void TryBeginTipTapCandidateCancel() => _tipTapCandidate = false;

    public bool TryCompleteOneFingerTipTap(
        IReadOnlyList<TouchContact> contacts,
        uint oneFingerRestId,
        double oneFingerAnchorX,
        double oneFingerAnchorY,
        double cx,
        double cy,
        DateTime timestampUtc,
        AppSettings settings)
    {
        _oneFingerTipTapCandidate = false;
        double tapDurMs = (timestampUtc - _oneFingerTipTapStartUtc).TotalMilliseconds;
        double maxTapMs = Math.Max(settings.TapMaxDurationMs, 280);
        double restDrift = TouchMath.Distance(cx, cy, oneFingerAnchorX, oneFingerAnchorY);

        return tapDurMs <= maxTapMs &&
               restDrift <= settings.TapMaxMovement * 1.8 &&
               contacts[0].ContactId == oneFingerRestId;
    }

    public void TryBeginTipTapCandidate(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        AppSettings settings,
        Action<DateTime, bool, string, string> logDiag)
    {
        _tipTapCandidate = false;
        double restDurationMs = (timestampUtc - _restStartUtc).TotalMilliseconds;
        if (restDurationMs < MinRestMs || _restMaxMove > settings.TapMaxMovement * 2.0)
        {
            if (restDurationMs < MinRestMs)
                logDiag(timestampUtc, false, "TipTap", $"Rest too short ({restDurationMs:F0}ms < {MinRestMs:F0}ms)");
            return;
        }

        TouchContact? newContact = null;
        double restSumX = 0;
        int restCount = 0;

        if (TouchMath.ContainsBothContacts(contacts, _restId0, _restId1))
        {
            for (int i = 0; i < contacts.Count; i++)
            {
                var c = contacts[i];
                if (c.ContactId == _restId0 || c.ContactId == _restId1)
                {
                    restSumX += c.NormalizedX;
                    restCount++;
                }
                else
                {
                    newContact = c;
                }
            }
        }
        else if (contacts.Count == 3)
        {
            int farthestIdx = 0;
            double maxDist = -1;
            for (int i = 0; i < 3; i++)
            {
                double d = Math.Pow(contacts[i].NormalizedX - _restAnchorX, 2) +
                           Math.Pow(contacts[i].NormalizedY - _restAnchorY, 2);
                if (d > maxDist)
                {
                    maxDist = d;
                    farthestIdx = i;
                }
            }

            newContact = contacts[farthestIdx];
            for (int i = 0; i < 3; i++)
            {
                if (i != farthestIdx)
                {
                    restSumX += contacts[i].NormalizedX;
                    restCount++;
                }
            }
        }

        if (restCount != 2 || newContact is null)
            return;

        double restCentroidX = restSumX / 2.0;
        if (Math.Abs(newContact.Value.NormalizedX - restCentroidX) < MinSeparation)
        {
            logDiag(timestampUtc, false, "TipTap", "Tapping finger too close to resting fingers");
            return;
        }

        _tipTapCandidate = true;
        _tipTapFingerId = newContact.Value.ContactId;
        _tipTapStartUtc = timestampUtc;
        _tipTapStartX = newContact.Value.NormalizedX;
        _tipTapStartY = newContact.Value.NormalizedY;
        _tipTapIsLeft = newContact.Value.NormalizedX < restCentroidX;
    }

    public void ValidateThreeFingerTipTapCandidate(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        AppSettings settings,
        Action<DateTime, bool, string, string> logDiag)
    {
        if (!_tipTapCandidate)
            return;

        double maxTipTapMs = Math.Max(settings.TapMaxDurationMs, 300);
        if ((timestampUtc - _tipTapStartUtc).TotalMilliseconds > maxTipTapMs)
        {
            _tipTapCandidate = false;
            return;
        }

        var tapContact = TouchMath.FindContact(contacts, _tipTapFingerId);
        if (tapContact is not null)
        {
            double tapMove = TouchMath.Distance(
                tapContact.Value.NormalizedX, tapContact.Value.NormalizedY,
                _tipTapStartX, _tipTapStartY);
            if (tapMove > settings.TapMaxMovement * 2.2)
            {
                _tipTapCandidate = false;
                logDiag(timestampUtc, false, "TipTap", $"Tapping finger dragged ({tapMove:F3})");
            }
        }

        if (_tipTapCandidate)
        {
            var r0 = TouchMath.FindContact(contacts, _restId0);
            var r1 = TouchMath.FindContact(contacts, _restId1);
            if (r0 is not null && r1 is not null)
            {
                double rcx = (r0.Value.NormalizedX + r1.Value.NormalizedX) * 0.5;
                double rcy = (r0.Value.NormalizedY + r1.Value.NormalizedY) * 0.5;
                double restMove = TouchMath.Distance(rcx, rcy, _restAnchorX, _restAnchorY);
                if (restMove > settings.TapMaxMovement * 2.0)
                {
                    _tipTapCandidate = false;
                    logDiag(timestampUtc, false, "TipTap", $"Resting fingers moved ({restMove:F3})");
                }
            }
        }
    }

    public GestureTrigger? TryCompleteTipTap(
        DateTime timestampUtc,
        IReadOnlyList<TouchContact> contacts,
        AppSettings settings,
        double cx,
        double cy,
        Action<DateTime, bool, string, string> logDiag)
    {
        _tipTapCandidate = false;

        double tapDurationMs = (timestampUtc - _tipTapStartUtc).TotalMilliseconds;
        double maxTipTapMs = Math.Max(settings.TapMaxDurationMs, 300);
        if (tapDurationMs > maxTipTapMs)
        {
            logDiag(timestampUtc, false, "TipTap", $"Tap duration {tapDurationMs:F0}ms > {maxTipTapMs:F0}ms");
            return null;
        }

        double restDrift = TouchMath.Distance(cx, cy, _restAnchorX, _restAnchorY);
        if (restDrift > settings.TapMaxMovement * 2.2)
        {
            logDiag(timestampUtc, false, "TipTap", $"Rest drift {restDrift:F3} > {settings.TapMaxMovement * 2.2:F3}");
            return null;
        }

        var trigger = _tipTapIsLeft ? GestureTrigger.TipTapLeft : GestureTrigger.TipTapRight;
        _hadTipTapInSession = true;

        // Keep 2 resting fingers ready for immediate subsequent TipTaps without lifting
        _twoRestActive = true;
        _restId0 = contacts[0].ContactId;
        _restId1 = contacts[1].ContactId;
        _restAnchorX = cx;
        _restAnchorY = cy;
        _restMaxMove = 0;
        _restStartUtc = timestampUtc.AddMilliseconds(-MinRestMs);
        return trigger;
    }

    public void ResetSession()
    {
        _twoRestActive = false;
        _hadTwoFingerScroll = false;
        _hadTipTapInSession = false;
        _tipTapCandidate = false;
        _oneFingerTipTapCandidate = false;
    }
}
