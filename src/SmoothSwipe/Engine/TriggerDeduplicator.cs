using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// Eliminates Hybrid Mode double-firing (Native Precision Touchpad Raw HID + Windows Touchpad
/// Advanced Gesture hotkeys) as well as rapid animation-colliding bounce triggers.
/// </summary>
public sealed class TriggerDeduplicator
{
    public const string SourceTouchpad = "Touchpad";
    public const string SourceTouchscreen = "Touchscreen";
    public const string SourceHotkey = "Hotkey";

    private const double CrossSourceActionWindowMs = 650.0;
    private const double PostLiftActionEchoWindowMs = 650.0;
    private const double PostLiftSessionEchoWindowMs = 400.0;
    private const double SameSourceWindowActionDebounceMs = 200.0;
    private const double StaleTouchSessionTimeoutMs = 1500.0;

    private bool _multiFingerActive;
    private bool _firedInCurrentTouchSession;
    private bool _lastSessionHadTrigger;
    private DateTime _lastTouchFrameUtc = DateTime.MinValue;
    private DateTime _lastMultiFingerLiftUtc = DateTime.MinValue;

    private DateTime _lastTouchpadTriggerUtc = DateTime.MinValue;
    private GestureTrigger? _lastTouchpadTrigger;
    private ActionType _lastTouchpadAction;

    private DateTime _lastHotkeyTriggerUtc = DateTime.MinValue;
    private GestureTrigger? _lastHotkeyTrigger;
    private ActionType _lastHotkeyAction;

    private readonly Dictionary<ActionType, (DateTime Utc, string Source)> _lastByAction = new();

    public void OnTouchFrame(int contactCount, DateTime timestampUtc)
    {
        if (_multiFingerActive && _lastTouchFrameUtc != DateTime.MinValue &&
            (timestampUtc - _lastTouchFrameUtc).TotalMilliseconds > StaleTouchSessionTimeoutMs)
        {
            _multiFingerActive = false;
            _firedInCurrentTouchSession = false;
            _lastSessionHadTrigger = false;
        }
        _lastTouchFrameUtc = timestampUtc;

        if (contactCount >= 3)
        {
            if (!_multiFingerActive)
            {
                bool isBriefFlutter = (timestampUtc - _lastMultiFingerLiftUtc).TotalMilliseconds < 80.0;
                _multiFingerActive = true;
                if (!isBriefFlutter)
                {
                    _firedInCurrentTouchSession = false;
                }
            }
        }
        else if (_multiFingerActive)
        {
            _multiFingerActive = false;
            _lastMultiFingerLiftUtc = timestampUtc;
            _lastSessionHadTrigger = _firedInCurrentTouchSession;
        }
    }

    public void Reset()
    {
        _multiFingerActive = false;
        _firedInCurrentTouchSession = false;
        _lastSessionHadTrigger = false;
        _lastTouchFrameUtc = DateTime.MinValue;
        _lastMultiFingerLiftUtc = DateTime.MinValue;
    }

    /// <summary>
    /// Returns true if the trigger should be executed, or false if it is a duplicate/echo.
    /// Pass <paramref name="trigger"/> as null for standalone direct hotkeys (e.g. PinToTopHotkey)
    /// that are not bound to any touchpad gesture trigger.
    /// </summary>
    public bool ShouldAllow(GestureTrigger? trigger, ActionType action, string source, DateTime nowUtc)
    {
        // Recover cleanly if a missed lift packet (palm rejection, sleep/resume) left _multiFingerActive stuck
        if (_multiFingerActive && _lastTouchFrameUtc != DateTime.MinValue &&
            (nowUtc - _lastTouchFrameUtc).TotalMilliseconds > StaleTouchSessionTimeoutMs)
        {
            _multiFingerActive = false;
            _firedInCurrentTouchSession = false;
            _lastSessionHadTrigger = false;
        }

        if (source == SourceHotkey)
        {
            // 1. Suppress Windows Touchpad Advanced Gesture hotkey echo while fingers are still down
            //    or right after lifting from a multi-finger gesture that already fired via Raw HID.
            bool sameAsLastTouchpad = _lastTouchpadAction == action ||
                                      (trigger.HasValue && _lastTouchpadTrigger == trigger);
            if (sameAsLastTouchpad)
            {
                if (_multiFingerActive && _firedInCurrentTouchSession)
                    return false;

                if (_lastSessionHadTrigger && (nowUtc - _lastMultiFingerLiftUtc).TotalMilliseconds < PostLiftActionEchoWindowMs)
                    return false;

                if ((nowUtc - _lastTouchpadTriggerUtc).TotalMilliseconds < CrossSourceActionWindowMs)
                    return false;
            }

            // 2. Suppress cross-mapped Windows Touchpad hotkey echoes from the same physical touch session
            //    (e.g., Windows Advanced Gesture mapped to a different action than our HID binding).
            //    Standalone direct hotkeys (trigger == null) are physical keyboard shortcuts and only
            //    suppressed if they match the exact same action above.
            if (trigger.HasValue)
            {
                if (_multiFingerActive && _firedInCurrentTouchSession)
                    return false;

                if (_lastSessionHadTrigger && (nowUtc - _lastMultiFingerLiftUtc).TotalMilliseconds < PostLiftSessionEchoWindowMs)
                    return false;
            }
        }
        else if (source == SourceTouchpad)
        {
            // If Windows Touchpad hotkey already fired during this exact multi-finger touch session
            // (including cross-mapped gestures where Windows's threshold was smaller than ours),
            // suppress the trailing HID trigger so one physical gesture never executes two actions.
            if (_multiFingerActive && _firedInCurrentTouchSession)
                return false;

            // If Windows Touchpad hotkey arrived slightly before our HID recognizer (e.g. ultra-fast tap),
            // suppress the trailing HID duplicate for the same action/trigger.
            bool sameAsLastHotkey = _lastHotkeyAction == action ||
                                    (trigger.HasValue && _lastHotkeyTrigger == trigger);
            if (sameAsLastHotkey && (nowUtc - _lastHotkeyTriggerUtc).TotalMilliseconds < CrossSourceActionWindowMs)
                return false;
        }

        // 3. Same-source debounce for window-transition actions so DWM animations never collide
        if (IsWindowTransitionAction(action) &&
            _lastByAction.TryGetValue(action, out var prev) &&
            prev.Source == source &&
            (nowUtc - prev.Utc).TotalMilliseconds < SameSourceWindowActionDebounceMs)
        {
            return false;
        }

        // Record accepted trigger
        _lastByAction[action] = (nowUtc, source);
        if (source == SourceTouchpad)
        {
            _lastTouchpadTriggerUtc = nowUtc;
            _lastTouchpadTrigger = trigger;
            _lastTouchpadAction = action;
            _firedInCurrentTouchSession = true;
            if (!_multiFingerActive)
            {
                // Tap fires right as fingers lift (count == 0)
                _lastSessionHadTrigger = true;
                _lastMultiFingerLiftUtc = nowUtc;
            }
        }
        else if (source == SourceHotkey)
        {
            _lastHotkeyTriggerUtc = nowUtc;
            _lastHotkeyTrigger = trigger;
            _lastHotkeyAction = action;
            if (_multiFingerActive)
            {
                _firedInCurrentTouchSession = true;
            }
        }

        return true;
    }

    private static bool IsWindowTransitionAction(ActionType action) => action is
        ActionType.MinimizeWindow or
        ActionType.RestoreLastWindow or
        ActionType.MaximizeOrRestoreWindow or
        ActionType.ToggleGhostMode or
        ActionType.TogglePinToTop;
}
