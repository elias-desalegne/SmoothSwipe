using System.Collections.Concurrent;
using System.Diagnostics;
using System.Media;
using System.Runtime.InteropServices;
using SmoothSwipe.Models;
using SmoothSwipe.Native;
using SmoothSwipe.UI;

namespace SmoothSwipe.Actions;

public readonly record struct ActionFeedback(
    string Icon,
    string Title,
    string Subtitle,
    double? ProgressPercent = null);

/// <summary>
/// Executes all SmoothSwipe window management, Ghost Mode, Pin, navigation,
/// virtual desktop, and continuous scrubbing actions using native Win32 APIs.
/// </summary>
public sealed class WindowActionService : IDisposable
{
    private const double MinimizeTransitionGuardMs = 260;
    private const double RestoreTransitionGuardMs = 260;
    private const double MaximizeTransitionGuardMs = 260;
    private const double PendingMinimizeGraceMs = 450;
    private const double PendingZoomGraceMs = 650;

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "Windows.UI.Core.CoreWindow",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Xaml_WindowedPopupClass",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd"
    };

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "arc",
        "zen",
        "waterfox",
        "floorp",
        "librewolf",
        "thorium",
        "iexplore",
        "chromium"
    };

    private static readonly HashSet<string> TabPageNavProcesses = new(BrowserProcesses, StringComparer.OrdinalIgnoreCase)
    {
        "Code",
        "Cursor",
        "Windsurf",
        "Antigravity",
        "notepad++"
    };

    private readonly record struct GhostState(byte TargetAlpha, bool HadLayeredBefore, bool IsGhosted);

    private readonly object _stateLock = new();
    private readonly List<List<nint>> _minimizedStack = [];
    private readonly ConcurrentDictionary<nint, GhostState> _ghostedWindows = new();
    private readonly ConcurrentDictionary<nint, CancellationTokenSource> _alphaAnimations = new();
    private readonly List<nint> _clickThroughWindows = [];
    private readonly Dictionary<nint, List<nint>> _clickThroughGroupMap = new();
    private readonly HashSet<nint> _pinnedWindows = [];
    private readonly CoreAudioVolume _audioVolume = new();
    private readonly DisplayBrightness _displayBrightness = new();
    private readonly Func<AppSettings> _settingsProvider;
    private readonly IWindowPlatform _platform;
    private readonly IWindowTransitionAnimator? _transitionAnimator;

    public WindowShelfService ShelfService { get; }
    public FocusSpotlightService SpotlightService { get; }

    private DateTime _lastMinimizeUtc = DateTime.MinValue;
    private IReadOnlyList<nint> _lastMinimizedGroup = [];
    private DateTime _lastRestoreUtc = DateTime.MinValue;
    private DateTime _lastMaximizeUtc = DateTime.MinValue;
    private nint _pendingZoomHwnd;
    private bool _pendingZoomTarget;
    private bool _pendingZoomExecuted = true;
    private int _actionGeneration;

    public WindowActionService(
        Func<AppSettings> settingsProvider,
        IWindowPlatform? platform = null,
        Func<ISpotlightOverlay>? spotlightOverlayFactory = null,
        bool enableWinEventHooks = true,
        IWindowTransitionAnimator? transitionAnimator = null)
    {
        _settingsProvider = settingsProvider;
        _platform = platform ?? new Win32WindowPlatform();
        _transitionAnimator = transitionAnimator ?? (platform is null ? new Win32WindowTransitionAnimator() : null);
        ShelfService = new WindowShelfService(_platform);
        SpotlightService = new FocusSpotlightService(
            _platform,
            spotlightOverlayFactory,
            enableWinEventHooks,
            GetSpotlightGroup);
    }

    public ActionFeedback? Execute(ActionType action)
    {
        return action switch
        {
            ActionType.MinimizeWindow => MinimizeTopWindow(),
            ActionType.RestoreLastWindow => RestoreLastWindow(),
            ActionType.ToggleGhostMode => ToggleGhostMode(),
            ActionType.ToggleGhostClickThrough => ToggleGhostClickThrough(),
            ActionType.TogglePinToTop => TogglePinToTop(),
            ActionType.NavigateBack => Navigate(forward: false),
            ActionType.NavigateForward => Navigate(forward: true),
            ActionType.PreviousTab => SwitchTab(previous: true),
            ActionType.NextTab => SwitchTab(previous: false),
            ActionType.ReloadPage => ReloadActivePage(),
            ActionType.SnapWindowLeft => SnapWindow(left: true),
            ActionType.SnapWindowRight => SnapWindow(left: false),
            ActionType.SnapWindowCenter => SnapWindowCenter(),
            ActionType.ThrowToNextMonitor => ThrowToNextMonitor(),
            ActionType.MaximizeOrRestoreWindow => MaximizeOrRestore(),
            ActionType.CloseWindow => CloseActiveWindow(),
            ActionType.VirtualDesktopLeft => SwitchVirtualDesktop(right: false),
            ActionType.VirtualDesktopRight => SwitchVirtualDesktop(right: true),
            ActionType.MediaPlayPause => MediaPlayPause(),
            ActionType.MuteToggle => ToggleMute(),
            ActionType.ShelfWindowLeft => ShelfActiveWindow(ShelfEdge.Left),
            ActionType.ShelfWindowRight => ShelfActiveWindow(ShelfEdge.Right),
            ActionType.ToggleFocusSpotlight => ToggleFocusSpotlight(),
            _ => null
        };
    }

    public ActionFeedback? ExecuteScrub(ActionType action, double normalizedDelta)
    {
        return action switch
        {
            ActionType.ScrubVolume => ScrubVolume(normalizedDelta),
            ActionType.ScrubBrightness => ScrubBrightness(normalizedDelta),
            ActionType.ScrubWindowOpacity => ScrubWindowOpacity(normalizedDelta),
            _ => null
        };
    }

    private ActionFeedback? MinimizeTopWindow()
    {
        DateTime now = _platform.UtcNow;
        if ((now - _lastMinimizeUtc).TotalMilliseconds < MinimizeTransitionGuardMs)
            return null;

        nint target = FindBestMinimizeTarget(now);
        if (target == 0) return null;

        IReadOnlyList<nint> group = GetActionGroup(target, requireMinimizeBox: true);
        nint nextWindow = FindNextWindowBehind(group, now);
        _platform.AllowSetForegroundWindow();

        // Minimize secondary windows first and primary window last so Windows does not
        // briefly activate a partner window mid-minimize, keeping the DWM animation smooth.
        var settings = _settingsProvider();
        var options = BuildTransitionOptions(settings);
        bool usedCustomTransition = _transitionAnimator is not null &&
                                    settings.EnablePremiumWindowAnimations &&
                                    settings.WindowMinimizeStyle != WindowMinimizeAnimationStyle.NativeWindows;

        int gen = Interlocked.Increment(ref _actionGeneration);
        var uiContext = SynchronizationContext.Current;
        var minimized = new List<nint>(group.Count);
        bool nativeExecuted = false;
        bool stackPushed = false;

        void ExecuteMinimize()
        {
            var localMinimized = new List<nint>(group.Count);
            for (int i = group.Count - 1; i >= 0; i--)
            {
                nint w = group[i];
                if (_platform.PostSysCommand(w, Win32Interop.SC_MINIMIZE))
                {
                    localMinimized.Add(w);
                }
            }

            List<nint>? orderedForFocus = null;
            lock (_stateLock)
            {
                nativeExecuted = true;
                minimized.Clear();
                minimized.AddRange(localMinimized);

                if (minimized.Count == 0)
                {
                    if (stackPushed)
                    {
                        var groupSet = group.ToHashSet();
                        foreach (var existing in _minimizedStack)
                        {
                            existing.RemoveAll(h => groupSet.Contains(h));
                        }
                        _minimizedStack.RemoveAll(g => g.Count == 0);
                        if (_lastMinimizedGroup.Any(h => groupSet.Contains(h)))
                        {
                            _lastMinimizedGroup = [];
                        }
                    }
                    return;
                }

                if (nextWindow != 0)
                {
                    orderedForFocus = minimized.ToList();
                    orderedForFocus.Reverse();
                }
            }

            if (orderedForFocus is not null)
            {
                int initialFocusDelayMs = usedCustomTransition
                    ? Math.Clamp((int)Math.Round(WindowTransitionMath.GetDurationMs(WindowTransitionKind.Minimize, options)), 110, 320)
                    : 210;
                ScheduleFocusToNextWindow(orderedForFocus, nextWindow, gen, uiContext, initialFocusDelayMs);
            }
        }

        if (usedCustomTransition)
        {
            _transitionAnimator!.PlayMinimize(group, options, ExecuteMinimize);
        }
        else
        {
            ExecuteMinimize();
        }

        List<nint> tracked;
        lock (_stateLock)
        {
            if (nativeExecuted && minimized.Count == 0)
                return null;

            if (nativeExecuted)
            {
                tracked = minimized.ToList();
                tracked.Reverse();
            }
            else
            {
                tracked = group.ToList();
            }

            _lastMinimizeUtc = now;
            _lastMinimizedGroup = tracked;

            var minimizedSet = tracked.ToHashSet();
            foreach (var existing in _minimizedStack)
            {
                existing.RemoveAll(h => minimizedSet.Contains(h));
            }
            _minimizedStack.RemoveAll(g => g.Count == 0);
            _minimizedStack.Add(tracked);
            stackPushed = true;
        }

        string title = FormatGroupTitle(tracked);
        string label = tracked.Count > 1 ? "Minimized Pair" : "Minimized";
        return new ActionFeedback("\uE921", label, title);
    }

    private ActionFeedback? RestoreLastWindow()
    {
        DateTime now = _platform.UtcNow;
        List<nint> toRestore = [];
        lock (_stateLock)
        {
            if ((now - _lastRestoreUtc).TotalMilliseconds < RestoreTransitionGuardMs)
                return null;

            // Prune dead handles
            foreach (var g in _minimizedStack)
            {
                g.RemoveAll(h => !_platform.IsWindow(h));
            }
            _minimizedStack.RemoveAll(g => g.Count == 0);

            while (_minimizedStack.Count > 0)
            {
                var candidateGroup = _minimizedStack[^1];

                // If we just posted SC_MINIMIZE to this window/group and the app hasn't flipped IsIconic yet,
                // do NOT discard it and restore an unrelated older window mid-animation.
                if (candidateGroup.Any(h => _lastMinimizedGroup.Contains(h) &&
                    (now - _lastMinimizeUtc).TotalMilliseconds < PendingMinimizeGraceMs &&
                    !_platform.IsIconic(h)))
                {
                    return null;
                }

                _minimizedStack.RemoveAt(_minimizedStack.Count - 1);
                var iconicInGroup = candidateGroup
                    .Where(h => _platform.IsWindow(h) && _platform.IsIconic(h))
                    .ToList();
                if (iconicInGroup.Count > 0)
                {
                    toRestore = iconicInGroup;
                    break;
                }
            }
        }

        if (toRestore.Count == 0)
        {
            nint fallback = FindTopCandidateWindow(minimizedOnly: true, nowUtc: now);
            if (fallback != 0)
            {
                toRestore.Add(fallback);
            }
        }

        if (toRestore.Count == 0)
        {
            if (_settingsProvider().PlaySubtleSoundOnEmptyRestore)
            {
                SystemSounds.Asterisk.Play();
            }
            return new ActionFeedback("\uE7BA", "Nothing to Restore", "No minimized windows found");
        }

        // Grant foreground activation permission BEFORE SC_RESTORE so the target app can smoothly
        // activate itself natively during Windows 11's DWM restore animation.
        _platform.AllowSetForegroundWindow();

        // Restore secondary windows first and primary window last so the primary stays on top.
        var settings = _settingsProvider();
        var options = BuildTransitionOptions(settings);
        bool usedCustomTransition = _transitionAnimator is not null &&
                                    settings.EnablePremiumWindowAnimations &&
                                    settings.WindowMinimizeStyle != WindowMinimizeAnimationStyle.NativeWindows;

        int gen = Interlocked.Increment(ref _actionGeneration);
        var uiContext = SynchronizationContext.Current;
        var restored = new List<nint>(toRestore.Count);
        bool nativeExecuted = false;

        void ExecuteRestore()
        {
            _platform.AllowSetForegroundWindow();
            var localRestored = new List<nint>(toRestore.Count);
            for (int i = toRestore.Count - 1; i >= 0; i--)
            {
                nint w = toRestore[i];
                if (_platform.PostSysCommand(w, Win32Interop.SC_RESTORE))
                {
                    localRestored.Add(w);
                }
            }

            List<nint>? orderedForFocus = null;
            lock (_stateLock)
            {
                nativeExecuted = true;
                restored.Clear();
                restored.AddRange(localRestored);
                if (restored.Count > 0)
                {
                    orderedForFocus = restored.ToList();
                    orderedForFocus.Reverse();
                }
            }

            if (orderedForFocus is not null)
            {
                ScheduleFocusRestore(orderedForFocus, gen, uiContext);
            }
        }

        if (usedCustomTransition)
        {
            _transitionAnimator!.PlayRestoreFromMinimize(toRestore, options, ExecuteRestore);
        }
        else
        {
            ExecuteRestore();
        }

        List<nint> tracked;
        lock (_stateLock)
        {
            if (nativeExecuted && restored.Count == 0)
                return null;

            if (nativeExecuted)
            {
                tracked = restored.ToList();
                tracked.Reverse();
            }
            else
            {
                tracked = toRestore.ToList();
            }

            _lastRestoreUtc = now;
            if (tracked.Any(h => _lastMinimizedGroup.Contains(h)))
            {
                _lastMinimizedGroup = [];
            }
        }

        string title = FormatGroupTitle(tracked);
        string label = tracked.Count > 1 ? "Restored Pair" : "Restored";
        return new ActionFeedback("\uE923", label, title);
    }

    private nint FindNextWindowBehind(IReadOnlyList<nint> excludedTargets, DateTime nowUtc)
    {
        var excluded = excludedTargets.ToHashSet();
        foreach (nint hwnd in _platform.EnumerateTopLevelWindows())
        {
            if (excluded.Contains(hwnd)) continue;
            if (!IsPendingMinimize(hwnd, nowUtc) &&
                IsValidTargetWindow(hwnd, requireNonMinimized: true, requireMinimizeBox: false))
            {
                return hwnd;
            }
        }
        return 0;
    }

    private void ScheduleFocusToNextWindow(IReadOnlyList<nint> minimizedTargets, nint nextWindow, int generation, SynchronizationContext? uiContext, int initialDelayMs = 210)
    {
        // CRITICAL: Never marshal cross-process Win32 ForceForegroundWindow back onto WPF's UI Dispatcher!
        // AttachThreadInput / SetForegroundWindow sends synchronous WM_ACTIVATE messages that can block up
        // to ~1000ms when the target app is busy minimizing, which previously froze WPF's UI & animations.
        // Only marshal when running against an in-memory unit-test fake platform.
        bool marshalToContext = uiContext is not null && _platform is not Win32WindowPlatform;
        void RunFocusStep(Action action)
        {
            if (marshalToContext)
                uiContext!.Post(_ => action(), null);
            else
                action();
        }

        _ = Task.Run(async () =>
        {
            int[] delaysMs = [Math.Clamp(initialDelayMs, 85, 360), 85, 120];
            foreach (int delay in delaysMs)
            {
                await Task.Delay(delay);
                if (Volatile.Read(ref _actionGeneration) != generation)
                    return;

                bool completed = false;
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                RunFocusStep(() =>
                {
                    try
                    {
                        if (Volatile.Read(ref _actionGeneration) != generation ||
                            !_platform.IsWindow(nextWindow) ||
                            _platform.IsIconic(nextWindow) ||
                            !_platform.IsWindowVisible(nextWindow))
                        {
                            completed = true;
                            return;
                        }

                        // Wait until all minimized windows have actually minimized/hidden before shifting focus
                        if (minimizedTargets.Any(m => !_platform.IsIconic(m) && _platform.IsWindowVisible(m)))
                            return;

                        nint fg = _platform.GetForegroundWindow();
                        if (fg == 0 || minimizedTargets.Contains(fg) || !IsValidTargetWindow(fg, requireNonMinimized: true))
                        {
                            _platform.AllowSetForegroundWindow();
                            _platform.ForceForegroundWindow(nextWindow);
                        }
                        completed = true;
                    }
                    finally
                    {
                        done.TrySetResult(true);
                    }
                });

                await done.Task;
                if (completed) return;
            }
        });
    }

    private void ScheduleFocusRestore(IReadOnlyList<nint> restoredGroup, int generation, SynchronizationContext? uiContext)
    {
        if (restoredGroup.Count == 0) return;
        nint primary = restoredGroup[0];

        bool marshalToContext = uiContext is not null && _platform is not Win32WindowPlatform;
        void RunFocusStep(Action action)
        {
            if (marshalToContext)
            {
                uiContext!.Post(_ => action(), null);
            }
            else
            {
                action();
            }
        }

        _ = Task.Run(async () =>
        {
            int[] retryDelaysMs = [55, 85, 130];
            bool fallbackShowSent = false;

            foreach (int delayMs in retryDelaysMs)
            {
                await Task.Delay(delayMs);
                if (Volatile.Read(ref _actionGeneration) != generation)
                    return;

                bool allRestored = false;
                var stepDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                RunFocusStep(() =>
                {
                    try
                    {
                        if (Volatile.Read(ref _actionGeneration) != generation)
                        {
                            allRestored = true;
                            return;
                        }

                        bool anyStillIconic = false;
                        foreach (nint w in restoredGroup)
                        {
                            if (!_platform.IsWindow(w)) continue;
                            if (_platform.IsIconic(w))
                            {
                                anyStillIconic = true;
                                if (!fallbackShowSent)
                                {
                                    // Fallback for apps (UWP / WinUI 3 / Terminal) that ignore background SC_RESTORE
                                    _ = _platform.ShowWindow(w, Win32Interop.SW_RESTORE);
                                }
                            }
                        }
                        fallbackShowSent = true;

                        if (!anyStillIconic)
                        {
                            if (_platform.IsWindow(primary) && !_platform.IsIconic(primary) && _platform.GetForegroundWindow() != primary)
                            {
                                _platform.AllowSetForegroundWindow();
                                _platform.ForceForegroundWindow(primary);
                            }

                            // Keep paired windows stacked directly behind primary so none stay buried
                            nint anchor = primary;
                            for (int i = 1; i < restoredGroup.Count; i++)
                            {
                                nint partner = restoredGroup[i];
                                if (partner == 0 || partner == anchor || !_platform.IsWindow(partner) || _platform.IsIconic(partner))
                                    continue;
                                _ = _platform.SetWindowPos(
                                    partner,
                                    anchor,
                                    0, 0, 0, 0,
                                    Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
                                anchor = partner;
                            }

                            allRestored = true;
                        }
                    }
                    finally
                    {
                        stepDone.TrySetResult(true);
                    }
                });

                await stepDone.Task;
                if (allRestored)
                    return;
            }
        });
    }

    private ActionFeedback? ToggleGhostMode()
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        var settings = _settingsProvider();
        IReadOnlyList<nint> group = GetActionGroup(hwnd);

        byte targetAlpha = (byte)Math.Clamp((int)Math.Round(settings.GhostModeOpacityPercent * 2.55), 25, 235);
        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool isCurrentlyLayered = (exStyle & Win32Interop.WS_EX_LAYERED) != 0;
        byte currentAlpha = 255;
        if (isCurrentlyLayered && _platform.TryGetLayeredAlpha(hwnd, out byte alpha))
        {
            currentAlpha = alpha;
        }

        bool isTracked = _ghostedWindows.TryGetValue(hwnd, out var prevState);
        bool turningOn = isTracked ? !prevState.IsGhosted : currentAlpha >= 245;

        bool primaryOk = ApplyGhostModeToWindow(hwnd, turningOn, targetAlpha, settings);
        if (!primaryOk && turningOn) return null;

        for (int i = 1; i < group.Count; i++)
        {
            _ = ApplyGhostModeToWindow(group[i], turningOn, targetAlpha, settings);
        }

        string title = FormatGroupTitle(group);
        return turningOn
            ? new ActionFeedback("\uED1A", $"Ghost Mode ({settings.GhostModeOpacityPercent}%)", title, settings.GhostModeOpacityPercent)
            : new ActionFeedback("\uE7B3", "Ghost Mode Off", title, 100);
    }

    private bool ApplyGhostModeToWindow(nint hwnd, bool turningOn, byte targetAlpha, AppSettings settings)
    {
        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool isCurrentlyLayered = (exStyle & Win32Interop.WS_EX_LAYERED) != 0;

        byte currentAlpha = 255;
        if (isCurrentlyLayered && _platform.TryGetLayeredAlpha(hwnd, out byte alpha))
        {
            currentAlpha = alpha;
        }

        bool isTracked = _ghostedWindows.TryGetValue(hwnd, out var prevState);
        bool hadLayeredBefore = isTracked ? prevState.HadLayeredBefore : isCurrentlyLayered;

        CancelAlphaAnimation(hwnd);

        if (turningOn)
        {
            long newExStyle = exStyle | Win32Interop.WS_EX_LAYERED;
            if (settings.GhostModeClickThrough)
            {
                newExStyle |= Win32Interop.WS_EX_TRANSPARENT;
            }

            bool exStyleChanged = newExStyle != exStyle;
            if (exStyleChanged && !_platform.SetWindowExStyle(hwnd, newExStyle))
                return false;

            // Synchronously seed alpha to 255 before fading when newly adding WS_EX_LAYERED
            // so DWM never flashes a blank/black frame before the animation begins.
            if (!isCurrentlyLayered && settings.GhostModeSmoothFade)
            {
                if (!_platform.SetLayeredAlpha(hwnd, 255))
                {
                    if (exStyleChanged) _ = _platform.SetWindowExStyle(hwnd, exStyle);
                    return false;
                }
            }

            if (settings.GhostModeSmoothFade)
            {
                _ghostedWindows[hwnd] = new GhostState(targetAlpha, HadLayeredBefore: hadLayeredBefore, IsGhosted: true);
                AnimateWindowAlpha(hwnd, currentAlpha, targetAlpha, removeLayeredAtEnd: false, removeStateAtEnd: false);
            }
            else
            {
                if (!_platform.SetLayeredAlpha(hwnd, targetAlpha))
                {
                    if (exStyleChanged) _ = _platform.SetWindowExStyle(hwnd, exStyle);
                    return false;
                }
                _ghostedWindows[hwnd] = new GhostState(targetAlpha, HadLayeredBefore: hadLayeredBefore, IsGhosted: true);
            }

            return true;
        }
        else
        {
            // Never strip WS_EX_LAYERED from a window that was already layered before SmoothSwipe touched it
            // (or from an untracked window whose layered style belongs to another app).
            bool shouldRemoveLayered = isTracked && !prevState.HadLayeredBefore;

            long withoutClickThrough = exStyle & ~Win32Interop.WS_EX_TRANSPARENT;
            if (withoutClickThrough != exStyle)
            {
                _ = _platform.SetWindowExStyle(hwnd, withoutClickThrough);
            }
            _clickThroughWindows.Remove(hwnd);
            _clickThroughGroupMap.Remove(hwnd);

            if (settings.GhostModeSmoothFade)
            {
                // Keep HadLayeredBefore tracked with IsGhosted=false while fading out so a rapid
                // re-toggle mid-fade still turns Ghost Mode ON and remembers original layered state.
                _ghostedWindows[hwnd] = new GhostState(255, HadLayeredBefore: hadLayeredBefore, IsGhosted: false);
                AnimateWindowAlpha(hwnd, currentAlpha, 255, removeLayeredAtEnd: shouldRemoveLayered, removeStateAtEnd: true);
            }
            else
            {
                _ghostedWindows.TryRemove(hwnd, out _);
                _ = _platform.SetLayeredAlpha(hwnd, 255);
                if (shouldRemoveLayered)
                {
                    _ = _platform.SetWindowExStyle(hwnd, withoutClickThrough & ~Win32Interop.WS_EX_LAYERED);
                }
            }

            return true;
        }
    }

    private ActionFeedback? ScrubWindowOpacity(double normalizedDelta)
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        IReadOnlyList<nint> group = GetActionGroup(hwnd);

        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool isCurrentlyLayered = (exStyle & Win32Interop.WS_EX_LAYERED) != 0;
        byte currentAlpha = 255;
        if (isCurrentlyLayered && _platform.TryGetLayeredAlpha(hwnd, out byte alpha))
        {
            currentAlpha = alpha;
        }

        double currentPct = currentAlpha / 2.55;
        double nextPct = Math.Clamp(currentPct + normalizedDelta * 120.0, 15.0, 100.0);
        byte nextAlpha = (byte)Math.Clamp((int)Math.Round(nextPct * 2.55), 38, 255);

        if (!ApplyWindowOpacity(hwnd, nextAlpha))
            return null;

        for (int i = 1; i < group.Count; i++)
        {
            _ = ApplyWindowOpacity(group[i], nextAlpha);
        }

        string title = FormatGroupTitle(group);
        int pctRounded = (int)Math.Round(nextPct);
        return new ActionFeedback("\uED1A", $"Opacity {pctRounded}%", title, pctRounded);
    }

    private bool ApplyWindowOpacity(nint hwnd, byte nextAlpha)
    {
        CancelAlphaAnimation(hwnd);

        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool isCurrentlyLayered = (exStyle & Win32Interop.WS_EX_LAYERED) != 0;
        if (!isCurrentlyLayered)
        {
            if (!_platform.SetWindowExStyle(hwnd, exStyle | Win32Interop.WS_EX_LAYERED))
                return false;
            _ = _platform.SetLayeredAlpha(hwnd, 255);
        }

        if (!_platform.SetLayeredAlpha(hwnd, nextAlpha))
            return false;

        bool hadLayeredBefore = _ghostedWindows.TryGetValue(hwnd, out var prev)
            ? prev.HadLayeredBefore
            : isCurrentlyLayered;

        if (nextAlpha >= 254)
        {
            _ghostedWindows.TryRemove(hwnd, out _);
            if (!hadLayeredBefore)
            {
                long curEx = _platform.GetWindowExStyle(hwnd);
                _ = _platform.SetWindowExStyle(hwnd, curEx & ~Win32Interop.WS_EX_LAYERED);
            }
        }
        else
        {
            _ghostedWindows[hwnd] = new GhostState(nextAlpha, hadLayeredBefore, IsGhosted: true);
        }

        return true;
    }

    private ActionFeedback? TogglePinToTop()
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        IReadOnlyList<nint> group = GetActionGroup(hwnd);
        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool isTopMost = (exStyle & Win32Interop.WS_EX_TOPMOST) != 0;
        bool targetPin = !isTopMost;

        if (!_platform.SetTopMost(hwnd, targetPin))
            return null;

        foreach (nint w in group)
        {
            if (w != hwnd && !_platform.SetTopMost(w, targetPin))
                continue;

            if (targetPin)
            {
                _pinnedWindows.Add(w);
            }
            else
            {
                _pinnedWindows.Remove(w);
            }
        }

        string title = FormatGroupTitle(group);
        return isTopMost
            ? new ActionFeedback("\uE77A", "Unpinned (Normal)", title)
            : new ActionFeedback("\uE840", "Always on Top", title);
    }

    private ActionFeedback Navigate(bool forward)
    {
        string proc = _platform.GetForegroundProcessName();
        bool useBrowserKey = !string.IsNullOrWhiteSpace(proc) && BrowserProcesses.Contains(proc);
        _platform.SendNavigationKey(forward, useBrowserKey);
        return forward
            ? new ActionFeedback("\uE72A", "Forward", proc)
            : new ActionFeedback("\uE72B", "Back", proc);
    }

    private ActionFeedback SwitchTab(bool previous)
    {
        string proc = _platform.GetForegroundProcessName();
        bool usePageKeys = !string.IsNullOrWhiteSpace(proc) && TabPageNavProcesses.Contains(proc);
        _platform.SendTabSwitch(previous, usePageKeys);
        return previous
            ? new ActionFeedback("\uE72B", "Previous Tab", proc)
            : new ActionFeedback("\uE72A", "Next Tab", proc);
    }

    private ActionFeedback? ToggleGhostClickThrough()
    {
        _clickThroughWindows.RemoveAll(h => !_platform.IsWindow(h));

        nint fg = _platform.GetForegroundWindow();
        bool fgValid = IsValidTargetWindow(fg, requireNonMinimized: true);

        // 1. If foreground window is already click-through, disable click-through on it (and its pair).
        if (fgValid && _clickThroughWindows.Contains(fg))
        {
            return DisableClickThroughGroup(fg);
        }

        // 2. If foreground window is currently ghosted (translucent) and not click-through, enable click-through on its group.
        if (fgValid && _ghostedWindows.TryGetValue(fg, out var gs) && gs.IsGhosted)
        {
            return EnableClickThroughGroup(GetActionGroup(fg), alreadyGhosted: true);
        }

        // 3. If another window is currently click-through (user clicked behind it so it lost focus),
        //    toggling restores clickability on the most recent click-through window (and its pair) so none are trapped.
        if (_clickThroughWindows.Count > 0)
        {
            nint lastCt = _clickThroughWindows[^1];
            return DisableClickThroughGroup(lastCt);
        }

        // 4. Otherwise, ghost + enable click-through on the active foreground window (and its pair).
        if (!fgValid) return null;
        return EnableClickThroughGroup(GetActionGroup(fg), alreadyGhosted: false);
    }

    private ActionFeedback? EnableClickThroughGroup(IReadOnlyList<nint> group, bool alreadyGhosted)
    {
        if (group.Count == 0) return null;

        var enabled = new List<nint>(group.Count);
        foreach (nint w in group)
        {
            bool wGhosted = alreadyGhosted && _ghostedWindows.TryGetValue(w, out var gs) && gs.IsGhosted;
            if (EnableClickThroughWindow(w, wGhosted))
            {
                enabled.Add(w);
            }
        }
        if (enabled.Count == 0) return null;

        if (enabled.Count > 1)
        {
            foreach (nint w in enabled)
            {
                _clickThroughGroupMap[w] = enabled;
            }
        }

        string title = FormatGroupTitle(enabled);
        return new ActionFeedback("\uED1A", "Click-Through On", title);
    }

    private bool EnableClickThroughWindow(nint hwnd, bool alreadyGhosted)
    {
        var settings = _settingsProvider();
        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool hadLayeredBefore = _ghostedWindows.TryGetValue(hwnd, out var prev)
            ? prev.HadLayeredBefore
            : (exStyle & Win32Interop.WS_EX_LAYERED) != 0;

        long newEx = exStyle | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_TRANSPARENT;
        if (!_platform.SetWindowExStyle(hwnd, newEx))
            return false;

        if (!alreadyGhosted)
        {
            byte targetAlpha = (byte)Math.Clamp((int)Math.Round(settings.GhostModeOpacityPercent * 2.55), 25, 235);
            if (!_platform.SetLayeredAlpha(hwnd, targetAlpha))
            {
                _ = _platform.SetWindowExStyle(hwnd, exStyle);
                return false;
            }
            _ghostedWindows[hwnd] = new GhostState(targetAlpha, HadLayeredBefore: hadLayeredBefore, IsGhosted: true);
        }

        _clickThroughWindows.Remove(hwnd);
        _clickThroughWindows.Add(hwnd);
        return true;
    }

    private ActionFeedback? DisableClickThroughGroup(nint hwnd)
    {
        List<nint> targets = _clickThroughGroupMap.TryGetValue(hwnd, out var mapped)
            ? mapped.ToList()
            : [hwnd];

        var disabled = new List<nint>(targets.Count);
        foreach (nint w in targets)
        {
            _clickThroughWindows.Remove(w);
            _clickThroughGroupMap.Remove(w);
            if (!_platform.IsWindow(w)) continue;

            long exStyle = _platform.GetWindowExStyle(w);
            long withoutCt = exStyle & ~Win32Interop.WS_EX_TRANSPARENT;
            if (withoutCt != exStyle)
            {
                _ = _platform.SetWindowExStyle(w, withoutCt);
            }
            disabled.Add(w);
        }

        if (disabled.Count == 0) return null;
        string title = FormatGroupTitle(disabled);
        return new ActionFeedback("\uE7B3", "Click-Through Off", title);
    }

    private ActionFeedback ReloadActivePage()
    {
        Win32Interop.SendKeyCombo(Win32Interop.VK_CONTROL, 0x52); // Ctrl+R
        return new ActionFeedback("\uE72C", "Reloaded", _platform.GetForegroundProcessName());
    }

    private ActionFeedback? SnapWindow(bool left)
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        if (_platform.IsZoomed(hwnd))
        {
            _platform.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
        }

        if (!_platform.TryGetMonitorWorkArea(hwnd, out var work)) return null;

        int halfW = work.Width / 2;
        int x = left ? work.Left : work.Left + halfW;

        _platform.SetWindowPos(hwnd, 0, x, work.Top, halfW, work.Height, Win32Interop.SWP_SHOWWINDOW);
        string title = ShortenTitle(_platform.GetWindowTitle(hwnd));
        return new ActionFeedback(left ? "\uE76B" : "\uE76C", left ? "Snapped Left" : "Snapped Right", title);
    }

    private ActionFeedback? SnapWindowCenter()
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        bool wasZoomed = _platform.IsZoomed(hwnd);
        if (wasZoomed)
        {
            _platform.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
        }

        if (!_platform.TryGetMonitorWorkArea(hwnd, out var work)) return null;

        int targetW = (int)Math.Round(work.Width * 0.72);
        int targetH = (int)Math.Round(work.Height * 0.82);

        if (!wasZoomed && _platform.GetWindowRect(hwnd, out var cur) && cur.Width > 0 && cur.Height > 0)
        {
            targetW = Math.Clamp(cur.Width, (int)(work.Width * 0.45), (int)(work.Width * 0.85));
            targetH = Math.Clamp(cur.Height, (int)(work.Height * 0.45), (int)(work.Height * 0.90));
        }

        int x = work.Left + (work.Width - targetW) / 2;
        int y = work.Top + (work.Height - targetH) / 2;

        _platform.SetWindowPos(hwnd, 0, x, y, targetW, targetH, Win32Interop.SWP_SHOWWINDOW);
        string title = ShortenTitle(_platform.GetWindowTitle(hwnd));
        return new ActionFeedback("\uE73F", "Centered", title);
    }

    private ActionFeedback? ThrowToNextMonitor()
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        var monitors = _platform.GetAllMonitorWorkAreas();
        if (monitors.Count < 2) return null;

        if (!_platform.GetWindowRect(hwnd, out var rect)) return null;

        IReadOnlyList<nint> group = GetActionGroup(hwnd);
        int srcIdx = FindMonitorIndex(monitors, rect);
        var src = monitors[srcIdx];
        var dst = monitors[(srcIdx + 1) % monitors.Count];

        foreach (nint w in group)
        {
            if (!_platform.GetWindowRect(w, out var wRect)) continue;
            MoveWindowBetweenMonitors(w, wRect, src, dst);
        }

        string title = FormatGroupTitle(group);
        return new ActionFeedback("\uE7F4", $"Moved to Display {(srcIdx + 1) % monitors.Count + 1}", title);
    }

    private void MoveWindowBetweenMonitors(nint hwnd, ScreenRect rect, ScreenRect src, ScreenRect dst)
    {
        bool wasZoomed = _platform.IsZoomed(hwnd);
        if (wasZoomed)
        {
            _platform.ShowWindow(hwnd, Win32Interop.SW_RESTORE);
            int restoredW = Math.Clamp((int)Math.Round(dst.Width * 0.7), 400, Math.Max(400, dst.Width - 60));
            int restoredH = Math.Clamp((int)Math.Round(dst.Height * 0.7), 300, Math.Max(300, dst.Height - 60));
            int rx = dst.Left + (dst.Width - restoredW) / 2;
            int ry = dst.Top + (dst.Height - restoredH) / 2;
            _platform.SetWindowPos(hwnd, 0, rx, ry, restoredW, restoredH, Win32Interop.SWP_SHOWWINDOW);
            _platform.PostSysCommand(hwnd, Win32Interop.SC_MAXIMIZE);
            return;
        }

        double srcW = Math.Max(1, src.Width);
        double srcH = Math.Max(1, src.Height);
        double relX = (rect.Left - src.Left) / srcW;
        double relY = (rect.Top - src.Top) / srcH;
        double relW = rect.Width / srcW;
        double relH = rect.Height / srcH;

        int newW = Math.Clamp((int)Math.Round(relW * dst.Width), Math.Min(320, dst.Width), dst.Width);
        int newH = Math.Clamp((int)Math.Round(relH * dst.Height), Math.Min(240, dst.Height), dst.Height);
        int newX = Math.Clamp(dst.Left + (int)Math.Round(relX * dst.Width), dst.Left, dst.Right - newW);
        int newY = Math.Clamp(dst.Top + (int)Math.Round(relY * dst.Height), dst.Top, dst.Bottom - newH);

        _platform.SetWindowPos(hwnd, 0, newX, newY, newW, newH, Win32Interop.SWP_SHOWWINDOW);
    }

    private static int FindMonitorIndex(IReadOnlyList<ScreenRect> monitors, ScreenRect winRect)
    {
        int cx = winRect.CenterX;
        int cy = winRect.CenterY;
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].Contains(cx, cy))
                return i;
        }

        // Nearest monitor center fallback
        int bestIdx = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < monitors.Count; i++)
        {
            double dx = cx - monitors[i].CenterX;
            double dy = cy - monitors[i].CenterY;
            double d = dx * dx + dy * dy;
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private ActionFeedback? ShelfActiveWindow(ShelfEdge edge)
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        IReadOnlyList<nint> group = GetActionGroup(hwnd);
        string title = FormatGroupTitle(group);
        var state = ShelfService.ShelfWindowGroup(group, edge, title);
        if (state is null)
        {
            return new ActionFeedback("\uE8A7", "Unshelved", title);
        }

        string edgeLabel = edge == ShelfEdge.Left
            ? (group.Count > 1 ? "Shelved Pair Left" : "Shelved Left")
            : (group.Count > 1 ? "Shelved Pair Right" : "Shelved Right");
        return new ActionFeedback(edge == ShelfEdge.Left ? "\uE76B" : "\uE76C", edgeLabel, title);
    }

    private ActionFeedback? ToggleFocusSpotlight()
    {
        double dim = Math.Clamp(_settingsProvider().FocusSpotlightDimPercent / 100.0, 0.20, 0.85);
        bool active = SpotlightService.Toggle(dim);
        return active
            ? new ActionFeedback("\uE706", "Focus Spotlight On", "Background dimmed")
            : new ActionFeedback("\uE708", "Focus Spotlight Off", "Normal view restored");
    }

    private ActionFeedback? MaximizeOrRestore()
    {
        DateTime now = _platform.UtcNow;
        lock (_stateLock)
        {
            if ((now - _lastMaximizeUtc).TotalMilliseconds < MaximizeTransitionGuardMs)
                return null;
        }

        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        bool liveZoomed = _platform.IsZoomed(hwnd);
        bool isMax;
        lock (_stateLock)
        {
            if (_pendingZoomHwnd == hwnd &&
                !_pendingZoomExecuted &&
                (now - _lastMaximizeUtc).TotalMilliseconds < PendingZoomGraceMs)
            {
                isMax = _pendingZoomTarget;
            }
            else
            {
                isMax = liveZoomed;
            }
        }

        if (!isMax)
        {
            long style = _platform.GetWindowStyle(hwnd);
            if ((style & Win32Interop.WS_MAXIMIZEBOX) == 0)
                return null;
        }

        bool targetZoom = !isMax;
        nint sysCmd = isMax ? Win32Interop.SC_RESTORE : Win32Interop.SC_MAXIMIZE;
        var settings = _settingsProvider();
        var options = BuildTransitionOptions(settings);
        if (_transitionAnimator is not null &&
            settings.EnablePremiumWindowAnimations &&
            settings.WindowMaximizeStyle != WindowMaximizeAnimationStyle.NativeWindows)
        {
            bool commandExecuted = false;
            bool commandSucceeded = true;
            lock (_stateLock)
            {
                _pendingZoomHwnd = hwnd;
                _pendingZoomTarget = targetZoom;
                _pendingZoomExecuted = false;
                _lastMaximizeUtc = now;
            }

            _transitionAnimator.PlayMaximizeOrRestore(hwnd, maximizing: targetZoom, options, () =>
            {
                bool ok = _platform.PostSysCommand(hwnd, sysCmd);
                lock (_stateLock)
                {
                    commandExecuted = true;
                    commandSucceeded = ok;
                    if (_pendingZoomHwnd == hwnd && _pendingZoomTarget == targetZoom)
                    {
                        _pendingZoomExecuted = true;
                        if (!ok)
                        {
                            _pendingZoomHwnd = 0;
                        }
                    }
                }
            });

            lock (_stateLock)
            {
                if (commandExecuted && !commandSucceeded)
                {
                    _lastMaximizeUtc = DateTime.MinValue;
                    return null;
                }
            }
        }
        else
        {
            // WM_SYSCOMMAND triggers Windows 11's native DWM smooth maximize/restore animation without blocking.
            if (!_platform.PostSysCommand(hwnd, sysCmd))
                return null;

            lock (_stateLock)
            {
                _pendingZoomHwnd = hwnd;
                _pendingZoomTarget = targetZoom;
                _pendingZoomExecuted = true;
                _lastMaximizeUtc = now;
            }
        }

        Interlocked.Increment(ref _actionGeneration);

        string title = ShortenTitle(_platform.GetWindowTitle(hwnd));
        return new ActionFeedback(isMax ? "\uE923" : "\uE922", isMax ? "Restored Size" : "Maximized", title);
    }

    private ActionFeedback? CloseActiveWindow()
    {
        nint hwnd = _platform.GetForegroundWindow();
        if (!IsValidTargetWindow(hwnd, requireNonMinimized: true)) return null;

        string title = ShortenTitle(_platform.GetWindowTitle(hwnd));
        _platform.PostClose(hwnd);
        return new ActionFeedback("\uE8BB", "Closed", title);
    }

    private ActionFeedback SwitchVirtualDesktop(bool right)
    {
        Win32Interop.SendKeyCombo(
            Win32Interop.VK_LWIN,
            Win32Interop.VK_CONTROL,
            right ? Win32Interop.VK_RIGHT : Win32Interop.VK_LEFT);

        return new ActionFeedback(
            right ? "\uE72A" : "\uE72B",
            right ? "Next Desktop" : "Previous Desktop",
            "Virtual Desktop");
    }

    private ActionFeedback MediaPlayPause()
    {
        Win32Interop.SendKeyCombo(Win32Interop.VK_MEDIA_PLAY_PAUSE);
        return new ActionFeedback("\uE768", "Play / Pause", "Media Control");
    }

    private ActionFeedback? ToggleMute()
    {
        bool? muted = _audioVolume.ToggleMute();
        if (muted is null) return null;
        return muted.Value
            ? new ActionFeedback("\uE74F", "Muted", "System Audio")
            : new ActionFeedback("\uE995", "Unmuted", "System Audio");
    }

    private ActionFeedback? ScrubVolume(double normalizedDelta)
    {
        int newVol = _audioVolume.AdjustVolumePercent(normalizedDelta * 115.0);
        if (newVol < 0) return null;

        string icon = newVol == 0 ? "\uE74F" : newVol < 35 ? "\uE993" : newVol < 70 ? "\uE994" : "\uE995";
        return new ActionFeedback(icon, $"Volume {newVol}%", "System Audio", newVol);
    }

    private ActionFeedback? ScrubBrightness(double normalizedDelta)
    {
        int newBright = _displayBrightness.AdjustBrightnessPercent(normalizedDelta * 130.0);
        if (newBright < 0) return null;

        return new ActionFeedback("\uE706", $"Brightness {newBright}%", "Display", newBright);
    }

    private nint FindBestMinimizeTarget(DateTime nowUtc)
    {
        // Prefer the active foreground window (or its root owner if a child dialog is focused),
        // so non-maximized active windows are minimized cleanly instead of unrelated topmost overlays.
        nint fg = _platform.GetForegroundWindow();
        if (fg != 0)
        {
            nint fgCandidate = fg;
            long fgEx = _platform.GetWindowExStyle(fg);
            if (_platform.GetOwnerWindow(fg) != 0 && (fgEx & Win32Interop.WS_EX_APPWINDOW) == 0)
            {
                nint root = _platform.GetRootOwnerWindow(fg);
                if (root != 0) fgCandidate = root;
            }

            if (!IsPendingMinimize(fgCandidate, nowUtc) &&
                IsValidTargetWindow(fgCandidate, requireNonMinimized: true, requireMinimizeBox: true))
            {
                return fgCandidate;
            }
        }

        // Fall back to top Z-order window (e.g. when Desktop/Taskbar is focused and user swipes down again).
        return FindTopCandidateWindow(minimizedOnly: false, nowUtc: nowUtc, requireMinimizeBox: true);
    }

    private bool IsPendingMinimize(nint hwnd, DateTime nowUtc)
    {
        if (hwnd == 0) return false;
        lock (_stateLock)
        {
            return _lastMinimizedGroup.Contains(hwnd) &&
                   (nowUtc - _lastMinimizeUtc).TotalMilliseconds < PendingMinimizeGraceMs;
        }
    }

    private IReadOnlyList<nint> GetActionGroup(nint anchorHwnd, bool requireMinimizeBox = false)
    {
        if (!_settingsProvider().PairSplitScreenWindows)
            return [anchorHwnd];

        return SplitScreenGroupDetector.DetectGroup(
            anchorHwnd,
            _platform,
            h => IsValidTargetWindow(h, requireNonMinimized: true, requireMinimizeBox: requireMinimizeBox));
    }

    private IReadOnlyList<nint> GetSpotlightGroup(nint anchorHwnd)
    {
        if (!_settingsProvider().PairSplitScreenWindows)
            return [anchorHwnd];

        return SplitScreenGroupDetector.DetectGroup(
            anchorHwnd,
            _platform,
            h => IsValidTargetWindow(h, requireNonMinimized: true));
    }

    private string FormatGroupTitle(IReadOnlyList<nint> group)
    {
        if (group.Count == 0) return "Active Window";
        if (group.Count == 1) return ShortenTitle(_platform.GetWindowTitle(group[0]));

        string first = ShortenPart(_platform.GetWindowTitle(group[0]), 16);
        string second = ShortenPart(_platform.GetWindowTitle(group[1]), 16);
        string combined = group.Count > 2
            ? $"{first} + {second} (+{group.Count - 2})"
            : $"{first} + {second}";
        return ShortenTitle(combined);
    }

    private static string ShortenPart(string title, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(title)) return "App";
        return title.Length > maxLen ? title[..(maxLen - 1)] + "…" : title;
    }

    private nint FindTopCandidateWindow(bool minimizedOnly, DateTime nowUtc, bool requireMinimizeBox = false)
    {
        foreach (nint hwnd in _platform.EnumerateTopLevelWindows())
        {
            if (minimizedOnly)
            {
                if (IsValidTargetWindow(hwnd, requireNonMinimized: false, requireMinimizeBox: false) && _platform.IsIconic(hwnd))
                {
                    return hwnd;
                }
            }
            else
            {
                if (!IsPendingMinimize(hwnd, nowUtc) &&
                    IsValidTargetWindow(hwnd, requireNonMinimized: true, requireMinimizeBox: requireMinimizeBox))
                {
                    return hwnd;
                }
            }
        }

        return 0;
    }

    private bool IsValidTargetWindow(nint hwnd, bool requireNonMinimized, bool requireMinimizeBox = false)
    {
        if (hwnd == 0 || !_platform.IsWindow(hwnd)) return false;
        if (!_platform.IsWindowVisible(hwnd)) return false;
        if (requireNonMinimized && _platform.IsIconic(hwnd)) return false;

        long exStyle = _platform.GetWindowExStyle(hwnd);
        bool isAppWindow = (exStyle & Win32Interop.WS_EX_APPWINDOW) != 0;
        if ((exStyle & Win32Interop.WS_EX_TOOLWINDOW) != 0 && !isAppWindow) return false;
        if ((exStyle & Win32Interop.WS_EX_NOACTIVATE) != 0) return false;

        // Skip owned floating popups/dialogs unless explicitly marked WS_EX_APPWINDOW
        if (_platform.GetOwnerWindow(hwnd) != 0 && !isAppWindow) return false;

        if (requireMinimizeBox && !isAppWindow)
        {
            long style = _platform.GetWindowStyle(hwnd);
            if ((style & Win32Interop.WS_MINIMIZEBOX) == 0) return false;
        }

        string cls = _platform.GetWindowClassName(hwnd);
        if (ExcludedClasses.Contains(cls))
            return false;

        if (_platform.IsWindowCloaked(hwnd)) return false;

        string title = _platform.GetWindowTitle(hwnd);
        if (string.IsNullOrWhiteSpace(title)) return false;
        if (title is "SmoothSwipe OSD" or "SmoothSwipe Spotlight" or "SmoothSwipe Radial Wheel" or "SmoothSwipe Shelf Tab" or "SmoothSwipe Window Transition")
            return false;

        return true;
    }

    private void CancelAlphaAnimation(nint hwnd)
    {
        if (_alphaAnimations.TryRemove(hwnd, out var existing))
        {
            try { existing.Cancel(); } catch { }
            existing.Dispose();
        }
    }

    private void AnimateWindowAlpha(nint hwnd, byte from, byte to, bool removeLayeredAtEnd, bool removeStateAtEnd)
    {
        var cts = new CancellationTokenSource();
        _ = _alphaAnimations.AddOrUpdate(hwnd, cts, (_, prev) =>
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
            return cts;
        });

        CancellationToken ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                const double durationMs = 140.0;
                var sw = Stopwatch.StartNew();
                while (!ct.IsCancellationRequested)
                {
                    if (!_platform.IsWindow(hwnd)) return;

                    double t = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
                    double eased = 1.0 - Math.Pow(1.0 - t, 3);
                    byte val = (byte)Math.Clamp((int)Math.Round(from + (to - from) * eased), 20, 255);
                    _ = _platform.SetLayeredAlpha(hwnd, val);

                    if (t >= 1.0) break;
                    await Task.Delay(14, ct);
                }

                if (!ct.IsCancellationRequested)
                {
                    if (removeLayeredAtEnd && _platform.IsWindow(hwnd))
                    {
                        long ex = _platform.GetWindowExStyle(hwnd);
                        _ = _platform.SetWindowExStyle(hwnd, ex & ~Win32Interop.WS_EX_LAYERED);
                    }
                    if (removeStateAtEnd)
                    {
                        _ghostedWindows.TryRemove(hwnd, out _);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer toggle on the same window — exit cleanly without flickering.
            }
            finally
            {
                _alphaAnimations.TryRemove(new KeyValuePair<nint, CancellationTokenSource>(hwnd, cts));
                cts.Dispose();
            }
        });
    }

    public void PreviewWindowAnimation(nint hwnd, WindowTransitionKind kind, WindowTransitionOptions options)
    {
        if (hwnd == 0 || _transitionAnimator is null) return;
        _transitionAnimator.PlayPreview(hwnd, kind, options);
    }

    private static WindowTransitionOptions BuildTransitionOptions(AppSettings s) => new(
        s.WindowMinimizeStyle,
        s.WindowMaximizeStyle,
        s.WindowAnimationSpeedPercent,
        s.WindowAnimationCornerRadiusPx,
        s.WindowAnimationGlassSheen,
        s.WindowAnimationShadow,
        s.WindowAnimationCurve,
        s.WindowAnimationDepthPercent,
        s.WindowAnimationBackdropVignette);

    private static string ShortenTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Active Window";
        return title.Length > 34 ? title[..33] + "…" : title;
    }

    public void RestoreAllGhostedWindows()
    {
        foreach (nint hwnd in _alphaAnimations.Keys.ToList())
        {
            CancelAlphaAnimation(hwnd);
        }

        foreach (var (hwnd, state) in _ghostedWindows.ToList())
        {
            if (_platform.IsWindow(hwnd))
            {
                long ex = _platform.GetWindowExStyle(hwnd);
                _ = _platform.SetLayeredAlpha(hwnd, 255);
                long restoredEx = ex & ~Win32Interop.WS_EX_TRANSPARENT;
                if (!state.HadLayeredBefore)
                {
                    restoredEx &= ~Win32Interop.WS_EX_LAYERED;
                }
                _ = _platform.SetWindowExStyle(hwnd, restoredEx);
            }
        }
        _ghostedWindows.Clear();

        foreach (nint hwnd in _clickThroughWindows.ToList())
        {
            if (_platform.IsWindow(hwnd))
            {
                long ex = _platform.GetWindowExStyle(hwnd);
                if ((ex & Win32Interop.WS_EX_TRANSPARENT) != 0)
                {
                    _ = _platform.SetWindowExStyle(hwnd, ex & ~Win32Interop.WS_EX_TRANSPARENT);
                }
            }
        }
        _clickThroughWindows.Clear();
        _clickThroughGroupMap.Clear();
    }

    public void RestoreAllPinnedWindows()
    {
        foreach (nint hwnd in _pinnedWindows.ToList())
        {
            if (_platform.IsWindow(hwnd))
            {
                _platform.SetTopMost(hwnd, false);
            }
        }
        _pinnedWindows.Clear();
    }

    public void Dispose()
    {
        _transitionAnimator?.Dispose();
        SpotlightService.Dispose();
        ShelfService.Dispose();
        RestoreAllGhostedWindows();
        RestoreAllPinnedWindows();
        _audioVolume.Dispose();
        _displayBrightness.Dispose();
    }
}
