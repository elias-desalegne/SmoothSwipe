using SmoothSwipe.Native;

namespace SmoothSwipe.Actions;

public interface ISpotlightOverlay
{
    nint Handle { get; }
    void ShowBehind(nint targetHwnd, double dimOpacity);
    void HideOverlay();
    void CloseOverlay();
}

/// <summary>
/// Manages Focus Spotlight (Cinema Dimming): places a click-through dark overlay directly
/// behind the active foreground window using SetWindowPos Z-ordering, tracks active window
/// switches/closes, and cleans up cleanly on exit.
/// </summary>
public sealed class FocusSpotlightService : IDisposable
{
    private static readonly HashSet<string> NonSpotlightClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WorkerW",
        "Progman",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame"
    };

    private readonly IWindowPlatform _platform;
    private readonly Func<ISpotlightOverlay>? _overlayFactory;
    private readonly bool _enableWinEventHooks;
    private readonly Func<nint, IReadOnlyList<nint>>? _groupResolver;

    private ISpotlightOverlay? _overlay;
    private Win32Interop.WinEventDelegate? _fgEventDelegate;
    private Win32Interop.WinEventDelegate? _destroyEventDelegate;
    private nint _fgHook;
    private nint _destroyHook;
    private double _dimOpacity = 0.60;
    private IReadOnlyList<nint> _currentGroup = [];

    public bool IsActive { get; private set; }
    public nint CurrentTargetHwnd { get; private set; }

    public FocusSpotlightService(
        IWindowPlatform platform,
        Func<ISpotlightOverlay>? overlayFactory = null,
        bool enableWinEventHooks = true,
        Func<nint, IReadOnlyList<nint>>? groupResolver = null)
    {
        _platform = platform;
        _overlayFactory = overlayFactory;
        _enableWinEventHooks = enableWinEventHooks;
        _groupResolver = groupResolver;
    }

    public bool Toggle(double dimOpacity)
    {
        _dimOpacity = Math.Clamp(dimOpacity, 0.15, 0.90);

        if (IsActive)
        {
            Disable();
            return false;
        }

        nint fg = _platform.GetForegroundWindow();
        if (!IsSpotlightableWindow(fg))
            return false;

        _overlay ??= _overlayFactory?.Invoke();
        IsActive = true;
        CurrentTargetHwnd = fg;

        ApplyOverlayBehind(fg);
        InstallHooks();
        return true;
    }

    public void UpdateDimOpacity(double dimOpacity)
    {
        _dimOpacity = Math.Clamp(dimOpacity, 0.15, 0.90);
        if (IsActive && CurrentTargetHwnd != 0 && _platform.IsWindow(CurrentTargetHwnd))
        {
            ApplyOverlayBehind(CurrentTargetHwnd);
        }
    }

    public void OnForegroundWindowChanged(nint newForegroundHwnd)
    {
        if (!IsActive) return;

        if (_overlay is not null && newForegroundHwnd == _overlay.Handle)
            return;

        if (!IsSpotlightableWindow(newForegroundHwnd))
        {
            CurrentTargetHwnd = 0;
            _overlay?.HideOverlay();
            return;
        }

        CurrentTargetHwnd = newForegroundHwnd;
        ApplyOverlayBehind(newForegroundHwnd);
    }

    public void OnWindowDestroyed(nint hwnd)
    {
        if (!IsActive) return;
        if (hwnd != CurrentTargetHwnd && !_currentGroup.Contains(hwnd)) return;

        nint nextFg = _platform.GetForegroundWindow();
        OnForegroundWindowChanged(nextFg);
    }

    public void Disable()
    {
        IsActive = false;
        CurrentTargetHwnd = 0;
        _currentGroup = [];
        UninstallHooks();
        _overlay?.HideOverlay();
    }

    private void ApplyOverlayBehind(nint targetHwnd)
    {
        if (_overlay is null) return;

        _currentGroup = _groupResolver?.Invoke(targetHwnd) ?? [targetHwnd];
        if (_currentGroup.Count == 0)
        {
            _currentGroup = [targetHwnd];
        }

        _overlay.ShowBehind(targetHwnd, _dimOpacity);
        nint overlayHwnd = _overlay.Handle;
        if (overlayHwnd != 0 && targetHwnd != 0)
        {
            // If the overlay was previously placed behind a WS_EX_TOPMOST window, Win32 promoted
            // the overlay to topmost. Switching to a non-topmost target requires demoting via
            // HWND_NOTOPMOST first, otherwise SetWindowPos(overlay, target) leaves the overlay ON TOP!
            bool anyTopMost = _currentGroup.Any(h => (_platform.GetWindowExStyle(h) & Win32Interop.WS_EX_TOPMOST) != 0);
            if (!anyTopMost)
            {
                _platform.SetWindowPos(
                    overlayHwnd,
                    Win32Interop.HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
            }

            // Keep every paired window above the overlay in Z-order so split-screen partners
            // stay illuminated together while everything behind the pair is dimmed.
            nint anchor = targetHwnd;
            for (int i = 1; i < _currentGroup.Count; i++)
            {
                nint partner = _currentGroup[i];
                if (partner == 0 || partner == anchor || !_platform.IsWindow(partner)) continue;
                _platform.SetWindowPos(
                    partner,
                    anchor,
                    0, 0, 0, 0,
                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
                anchor = partner;
            }

            _platform.SetWindowPos(
                overlayHwnd,
                anchor,
                0, 0, 0, 0,
                Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
        }
    }

    private bool IsSpotlightableWindow(nint hwnd)
    {
        if (hwnd == 0 || !_platform.IsWindow(hwnd)) return false;
        if (!_platform.IsWindowVisible(hwnd) || _platform.IsIconic(hwnd)) return false;
        if (_overlay is not null && hwnd == _overlay.Handle) return false;

        string cls = _platform.GetWindowClassName(hwnd);
        if (NonSpotlightClasses.Contains(cls)) return false;

        string title = _platform.GetWindowTitle(hwnd);
        if (title is "SmoothSwipe OSD" or "SmoothSwipe Spotlight" or "SmoothSwipe Radial Wheel" or "SmoothSwipe Shelf Tab")
            return false;

        return true;
    }

    private void InstallHooks()
    {
        if (!_enableWinEventHooks || _fgHook != 0) return;

        _fgEventDelegate = (_, _, hwnd, _, _, _, _) => OnForegroundWindowChanged(hwnd);
        _destroyEventDelegate = (_, _, hwnd, idObject, _, _, _) =>
        {
            if (idObject == 0) // OBJID_WINDOW
            {
                OnWindowDestroyed(hwnd);
            }
        };

        _fgHook = Win32Interop.SetWinEventHook(
            Win32Interop.EVENT_SYSTEM_FOREGROUND,
            Win32Interop.EVENT_SYSTEM_FOREGROUND,
            0,
            _fgEventDelegate,
            0, 0,
            Win32Interop.WINEVENT_OUTOFCONTEXT);

        _destroyHook = Win32Interop.SetWinEventHook(
            Win32Interop.EVENT_OBJECT_DESTROY,
            Win32Interop.EVENT_OBJECT_DESTROY,
            0,
            _destroyEventDelegate,
            0, 0,
            Win32Interop.WINEVENT_OUTOFCONTEXT);
    }

    private void UninstallHooks()
    {
        if (_fgHook != 0)
        {
            _ = Win32Interop.UnhookWinEvent(_fgHook);
            _fgHook = 0;
        }
        if (_destroyHook != 0)
        {
            _ = Win32Interop.UnhookWinEvent(_destroyHook);
            _destroyHook = 0;
        }
        _fgEventDelegate = null;
        _destroyEventDelegate = null;
    }

    public void Dispose()
    {
        IsActive = false;
        CurrentTargetHwnd = 0;
        UninstallHooks();
        _overlay?.CloseOverlay();
        _overlay = null;
    }
}
