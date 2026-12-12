using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SmoothSwipe.Actions;
using SmoothSwipe.Models;
using SmoothSwipe.Native;

namespace SmoothSwipe.UI;

/// <summary>
/// Pure-Win32 + DirectComposition dedicated-thread 120Hz/240Hz DWM hardware transition engine.
///
/// Architectural guarantees:
/// 1. True per-pixel transparency (zero black curtain): uses WS_EX_NOREDIRECTIONBITMAP host overlays
///    backed by an IDCompositionDesktopDevice visual tree (zero GDI redirection bitmap, zero Windows 11
///    DwmExtendFrameIntoClientArea(-1) opaque black sheet, zero WPF MediaContext S_PRESENT_OCCLUDED freezes).
/// 2. Per-Monitor V2 physical-pixel accuracy: enforces DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 on the
///    render thread so DWMWA_EXTENDED_FRAME_BOUNDS, DwmQueryThumbnailSourceSize, GetMonitorInfo, SetWindowPos,
///    DwmUpdateThumbnailProperties, and DirectComposition clips share one exact 1:1 physical pixel space.
/// 3. Live GPU window textures + hardware Studio Glass chrome: combines DwmRegisterThumbnail (~0.05ms/frame,
///    zero WDA_EXCLUDEFROMCAPTURE desktop recomposition stall, works on iconic windows) with pre-baked GPU
///    DirectComposition SDF elevation shadows, rounded-clipped 1px specular glass rims, diagonal sweeping
///    studio glass sheen, cinema depth vignette, and a preview stage recess mask.
/// 4. Eager background warm-up & scoped 1ms multimedia timer pacing: pre-creates overlays, GPU surfaces,
///    and JIT paths before the first gesture and avoids 15.6ms timer-coalescing frame stalls.
/// </summary>
public sealed class Win32WindowTransitionAnimator : IWindowTransitionAnimator
{
    private const string OverlayClassName = "SmoothSwipeDwmTransitionHost_v3";
    private const string OverlayWindowTitle = "SmoothSwipe Window Transition";

    private const int MaxCachedBounds = 32;
    private const double MaxWaitHideMs = 60.0;
    private const double MaxWaitUnmaximizeMs = 125.0;
    private const double MaxWaitSettleMs = 80.0;
    private const double CrossfadeDurationMs = 20.0;
    private const double UnmaximizeCrossfadeMs = 24.0;
    private const double PreviewHoldDelayMs = 75.0;
    private const double InterruptionContinuityWindowMs = 110.0;
    private const double CompositorBoostLingerMs = 380.0;

    private const double ParallelRestoreMinNormalizedT = 0.62;
    private const double ParallelRestoreFallbackNormalizedT = 0.84;
    private const float ParallelRestoreEdgeMarginPx = 4.0f;

    private const double ParallelMaximizeMinNormalizedT = 0.72;
    private const double ParallelMaximizeFallbackNormalizedT = 0.90;
    private const float ParallelMaximizeEdgeMarginPx = 6.0f;

    // Static pinned delegate so GC never collects the native Win32 WndProc callback
    private static readonly Win32Interop.WndProcDelegate PinnedWndProc = OverlayWndProc;
    private static readonly object ClassRegistrationLock = new();
    private static bool _windowClassRegistered;

    private readonly record struct CachedBoundsEntry(ScreenRect Bounds, DateTime CapturedUtc);
    private readonly record struct LiveLayerSnapshot(TransitionRectF Bounds, float Opacity, long TimestampTicks);

    private readonly record struct RenderedLayerVisual(
        TransitionRectF Bounds,
        float FinalOpacity,
        float CornerRadiusDip,
        float TiltDegrees,
        float ShadowOpacity,
        float RimOpacity,
        float SheenOpacity,
        float SheenProgress);

    private readonly record struct StageMaskVisual(
        ScreenRect BoundsPx,
        float CornerRadiusPx,
        float Opacity);

    private sealed class LayerSpec
    {
        public required nint Hwnd { get; init; }
        public required WindowTransitionKind Kind { get; set; }
        public required ScreenRect SrcRect { get; set; }
        public required ScreenRect DstRect { get; set; }
        public nint ThumbnailId { get; set; }
        public Win32Interop.SIZE InitialThumbSize { get; set; }
        public float InitialOpacity { get; set; } = 1.0f;
        public bool WasInterruptedMidFlight { get; init; }
        public bool SuppressSpringOvershoot { get; init; }
    }

    private sealed class TransitionRequest
    {
        public required int Generation { get; init; }
        public required long EnqueuedTicks { get; init; }
        public required WindowTransitionKind PrimaryKind { get; init; }
        public required IReadOnlyList<nint> TargetHwnds { get; init; }
        public required IReadOnlyList<nint> SuppressedDwmHwnds { get; init; }
        public required WindowTransitionOptions Options { get; init; }
        public Action? DeferredNativeAction { get; init; }
        public int DeferredActionExecuted;
        public bool IsPreview { get; init; }
    }

    private readonly ConcurrentDictionary<nint, CachedBoundsEntry> _boundsCache = new();
    private readonly ConcurrentDictionary<nint, LiveLayerSnapshot> _liveSnapshots = new();
    private readonly ConcurrentQueue<TransitionRequest> _requestQueue = new();
    private readonly ManualResetEventSlim _warmupDone = new(false);
    private readonly object _threadLock = new();
    private AutoResetEvent? _wakeEvent = new(false);
    private Thread? _renderThread;
    private int _latestGeneration;
    private volatile bool _disposed;

    // Render-thread-exclusive Win32 & DirectComposition handles
    private readonly CompositorClockPacer _framePacer = new();
    private nint _wakeRawHandle;
    private nint _hostHwnd;
    private nint _underlayHwnd;
    private DCompVisualEngine? _dcomp;
    private bool _usingFallbackBlurHost;
    private ScreenRect _currentHostBounds;
    private bool _hostVisible;
    private bool _underlayVisible;
    private byte _lastFallbackUnderlayAlpha;

    internal nint HostWindowHandle => Volatile.Read(ref _hostHwnd);
    internal nint UnderlayWindowHandle => Volatile.Read(ref _underlayHwnd);
    internal bool IsDirectCompositionActive => _dcomp is { IsFaulted: false };

    public Win32WindowTransitionAnimator()
        : this(eagerWarmup: true)
    {
    }

    internal Win32WindowTransitionAnimator(bool eagerWarmup)
    {
        if (eagerWarmup)
        {
            EnsureRenderThreadStarted();
        }
    }

    internal bool WaitForWarmup(int timeoutMs = 2500)
    {
        EnsureRenderThreadStarted();
        return _warmupDone.Wait(timeoutMs);
    }

    private void EnsureRenderThreadStarted()
    {
        lock (_threadLock)
        {
            if (_disposed || _wakeEvent is null || _renderThread is not null)
                return;

            _renderThread = new Thread(RenderThreadMain)
            {
                IsBackground = true,
                Priority = ThreadPriority.Highest,
                Name = "SmoothSwipe.DwmTransitionEngine"
            };
            _renderThread.Start();
        }
    }

    public void PlayMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeMinimize)
    {
        if (_disposed || hwnds.Count == 0 || options.MinimizeStyle == WindowMinimizeAnimationStyle.NativeWindows)
        {
            executeNativeMinimize();
            return;
        }

        if (!HasAnyControllableWindow(hwnds))
        {
            executeNativeMinimize();
            return;
        }

        var hwndsCopy = hwnds.ToArray();
        EnqueueRequest(new TransitionRequest
        {
            Generation = Interlocked.Increment(ref _latestGeneration),
            EnqueuedTicks = Stopwatch.GetTimestamp(),
            PrimaryKind = WindowTransitionKind.Minimize,
            TargetHwnds = hwndsCopy,
            SuppressedDwmHwnds = hwndsCopy,
            Options = options,
            DeferredNativeAction = executeNativeMinimize
        });
    }

    public void PlayRestoreFromMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeRestore)
    {
        if (_disposed || hwnds.Count == 0 || options.MinimizeStyle == WindowMinimizeAnimationStyle.NativeWindows)
        {
            executeNativeRestore();
            return;
        }

        if (!HasAnyControllableWindow(hwnds))
        {
            executeNativeRestore();
            return;
        }

        var hwndsCopy = hwnds.ToArray();
        EnqueueRequest(new TransitionRequest
        {
            Generation = Interlocked.Increment(ref _latestGeneration),
            EnqueuedTicks = Stopwatch.GetTimestamp(),
            PrimaryKind = WindowTransitionKind.RestoreFromMinimize,
            TargetHwnds = hwndsCopy,
            SuppressedDwmHwnds = hwndsCopy,
            Options = options,
            DeferredNativeAction = executeNativeRestore
        });
    }

    public void PlayMaximizeOrRestore(nint hwnd, bool maximizing, WindowTransitionOptions options, Action executeNativeCommand)
    {
        if (_disposed ||
            hwnd == 0 ||
            options.MaximizeStyle == WindowMaximizeAnimationStyle.NativeWindows ||
            !Win32Interop.IsWindow(hwnd) ||
            Win32Interop.IsWindowBlockedByUipi(hwnd))
        {
            executeNativeCommand();
            return;
        }

        nint[] targets = [hwnd];
        EnqueueRequest(new TransitionRequest
        {
            Generation = Interlocked.Increment(ref _latestGeneration),
            EnqueuedTicks = Stopwatch.GetTimestamp(),
            PrimaryKind = maximizing ? WindowTransitionKind.Maximize : WindowTransitionKind.Unmaximize,
            TargetHwnds = targets,
            SuppressedDwmHwnds = targets,
            Options = options,
            DeferredNativeAction = executeNativeCommand
        });
    }

    public void PlayPreview(nint hwnd, WindowTransitionKind kind, WindowTransitionOptions options)
    {
        if (_disposed || hwnd == 0 || !Win32Interop.IsWindow(hwnd))
            return;
        if (kind is WindowTransitionKind.Minimize or WindowTransitionKind.RestoreFromMinimize &&
            options.MinimizeStyle == WindowMinimizeAnimationStyle.NativeWindows)
            return;
        if (kind is WindowTransitionKind.Maximize or WindowTransitionKind.Unmaximize &&
            options.MaximizeStyle == WindowMaximizeAnimationStyle.NativeWindows)
            return;

        EnqueueRequest(new TransitionRequest
        {
            Generation = Interlocked.Increment(ref _latestGeneration),
            EnqueuedTicks = Stopwatch.GetTimestamp(),
            PrimaryKind = kind,
            TargetHwnds = [hwnd],
            SuppressedDwmHwnds = [],
            Options = options,
            IsPreview = true
        });
    }

    private static bool HasAnyControllableWindow(IReadOnlyList<nint> hwnds)
    {
        for (int i = 0; i < hwnds.Count; i++)
        {
            nint h = hwnds[i];
            if (h != 0 && Win32Interop.IsWindow(h) && !Win32Interop.IsWindowBlockedByUipi(h))
                return true;
        }
        return false;
    }

    private void EnqueueRequest(TransitionRequest request)
    {
        lock (_threadLock)
        {
            if (_disposed || _wakeEvent is null)
            {
                ExecuteDeferredNativeIfNeeded(request);
                return;
            }

            if (_renderThread is null)
            {
                _renderThread = new Thread(RenderThreadMain)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.Highest,
                    Name = "SmoothSwipe.DwmTransitionEngine"
                };
                _renderThread.Start();
            }

            _requestQueue.Enqueue(request);
            _wakeEvent.Set();
        }
    }

    private void RenderThreadMain()
    {
        // Enforce Per-Monitor V2 physical-pixel coordinate space regardless of host process manifest
        _ = Win32Interop.SetThreadDpiAwarenessContext(Win32Interop.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        Microsoft.Win32.SafeHandles.SafeWaitHandle? pinnedWakeHandle = null;
        bool wakeHandleRefAdded = false;
        lock (_threadLock)
        {
            pinnedWakeHandle = _wakeEvent?.SafeWaitHandle;
            if (pinnedWakeHandle is { IsClosed: false, IsInvalid: false })
            {
                pinnedWakeHandle.DangerousAddRef(ref wakeHandleRefAdded);
                if (wakeHandleRefAdded)
                {
                    _wakeRawHandle = pinnedWakeHandle.DangerousGetHandle();
                }
            }
        }

        long lastTransitionEndTicks = 0;

        try
        {
            WarmUpEngineOnRenderThread();
            _warmupDone.Set();

            while (!_disposed)
            {
                AutoResetEvent? wake;
                lock (_threadLock)
                {
                    wake = _wakeEvent;
                }
                if (wake is null) break;

                if (_requestQueue.IsEmpty)
                {
                    if (_framePacer.IsBoosted &&
                        lastTransitionEndTicks != 0 &&
                        (Stopwatch.GetTimestamp() - lastTransitionEndTicks) * 1000.0 / Stopwatch.Frequency >= CompositorBoostLingerMs)
                    {
                        _framePacer.SetBoost(false);
                    }

                    try
                    {
                        wake.WaitOne(_framePacer.IsBoosted ? 100 : 250);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                }

                DrainThreadMessages();
                if (_disposed) break;

                // Drain queued requests; finalize superseded intermediate requests so no native command is ever lost
                TransitionRequest? activeReq = null;
                while (_requestQueue.TryDequeue(out var next))
                {
                    if (activeReq is not null)
                    {
                        FinalizeAbortedRequest(activeReq);
                    }
                    activeReq = next;
                }

                if (activeReq is null)
                    continue;

                if (_disposed || IsSuperseded(activeReq))
                {
                    FinalizeAbortedRequest(activeReq);
                    continue;
                }

                _framePacer.SetBoost(true);
                _framePacer.ResetFrameAnchor();
                _ = Win32Interop.timeBeginPeriod(1);
                try
                {
                    RunTransitionOnRenderThread(activeReq);
                }
                finally
                {
                    _ = Win32Interop.timeEndPeriod(1);
                    lastTransitionEndTicks = Stopwatch.GetTimestamp();
                }
            }
        }
        finally
        {
            _warmupDone.Set();
            _wakeRawHandle = 0;
            if (wakeHandleRefAdded && pinnedWakeHandle is not null)
            {
                pinnedWakeHandle.DangerousRelease();
            }
            _framePacer.Dispose();

            while (_requestQueue.TryDequeue(out var pending))
            {
                FinalizeAbortedRequest(pending);
            }
            DestroyNativeOverlays();
        }
    }

    private void WarmUpEngineOnRenderThread()
    {
        if (_disposed) return;
        if (EnsureNativeOverlays())
        {
            // Pre-size hidden overlays to primary monitor bounds so the very first gesture never incurs a 1x1 -> full-screen resize
            var primaryBounds = GetMonitorBounds(0, new ScreenRect(0, 0, 1920, 1080));
            const uint preSizeFlags =
                Win32Interop.SWP_NOACTIVATE |
                Win32Interop.SWP_NOZORDER |
                Win32Interop.SWP_NOOWNERZORDER |
                Win32Interop.SWP_NOREDRAW |
                Win32Interop.SWP_NOCOPYBITS;
            if (_underlayHwnd != 0)
            {
                _ = Win32Interop.SetWindowPos(_underlayHwnd, 0, primaryBounds.Left, primaryBounds.Top, primaryBounds.Width, primaryBounds.Height, preSizeFlags);
            }
            if (_hostHwnd != 0)
            {
                _ = Win32Interop.SetWindowPos(_hostHwnd, 0, primaryBounds.Left, primaryBounds.Top, primaryBounds.Width, primaryBounds.Height, preSizeFlags);
            }
            _currentHostBounds = primaryBounds;
        }

        // Pre-JIT kinematics, pacer, and helper paths so Frame 1 never incurs a 40-140ms JIT compilation pause
        var dummySrc = new ScreenRect(200, 120, 1200, 820);
        var dummyWork = new ScreenRect(0, 0, 1920, 1040);
        var opts = WindowTransitionOptions.Default;
        _ = WindowTransitionMath.GetDurationMs(WindowTransitionKind.Minimize, opts);
        _ = WindowTransitionMath.ComputeMinimizeEndpointRect(dummySrc, dummyWork, opts.MinimizeStyle, 1.5f, 100);
        var fMin = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Minimize, dummySrc, dummyWork, 0.5, 1.5f, opts);
        var fRes = WindowTransitionMath.ComputeFrame(WindowTransitionKind.RestoreFromMinimize, dummySrc, dummyWork, 0.8, 1.5f, opts);
        var fMax = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, dummySrc, dummyWork, 0.8, 1.5f, opts);
        _ = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Unmaximize, dummyWork, dummySrc, 0.5, 1.5f, opts);
        _ = ShouldTriggerParallelRestore(0.8, fRes.Bounds, dummyWork);
        _ = ShouldTriggerParallelMaximize(0.8, fMax.Bounds, dummyWork);
        _ = IsMaximizeSurfaceSettled(new Win32Interop.SIZE { cx = 1000, cy = 700 }, new Win32Interop.SIZE { cx = 1920, cy = 1040 }, dummyWork);
        _ = IsUnmaximizeSurfaceReady(new Win32Interop.SIZE { cx = 1000, cy = 700 }, dummySrc);
        _ = CompositorClockPacer.IsHardwareCompositorClockSupported;
        _framePacer.ResetFrameAnchor();
        _ = fMin.Bounds.Width;
        DrainThreadMessages();
    }

    private bool IsSuperseded(TransitionRequest req) =>
        _disposed || Volatile.Read(ref _latestGeneration) != req.Generation || !_requestQueue.IsEmpty;

    private static void ExecuteDeferredNativeIfNeeded(TransitionRequest req)
    {
        if (req.DeferredNativeAction is not null &&
            Interlocked.CompareExchange(ref req.DeferredActionExecuted, 1, 0) == 0)
        {
            try
            {
                req.DeferredNativeAction();
            }
            catch
            {
                // Ignore target window teardown races
            }
        }
    }

    private static void FinalizeAbortedRequest(TransitionRequest req)
    {
        ExecuteDeferredNativeIfNeeded(req);
        if (req.SuppressedDwmHwnds.Count > 0)
        {
            SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, false);
        }
    }

    private readonly List<RenderedLayerVisual> _reusableVisualList = new(4);

    private void RunTransitionOnRenderThread(TransitionRequest req)
    {
        if (!EnsureNativeOverlays())
        {
            FinalizeAbortedRequest(req);
            return;
        }

        if (req.IsPreview)
        {
            RunPreviewSequence(req);
            return;
        }

        long startTicks = Stopwatch.GetTimestamp();
        long firstFrameTicks = 0;
        long lastFrameTicks = 0;
        int frameCount = 0;
        int slowFrames = 0;
        double maxGapMs = 0;

        void RecordFrameTick()
        {
            long now = Stopwatch.GetTimestamp();
            if (firstFrameTicks == 0) firstFrameTicks = now;
            if (lastFrameTicks != 0)
            {
                double gap = (now - lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
                if (gap > maxGapMs) maxGapMs = gap;
                if (gap > 20.0) slowFrames++;
            }
            lastFrameTicks = now;
            frameCount++;
        }

        var layers = BuildLayersAndRegisterThumbnails(req, out var hostBoundsPx, out float dpiScale);
        if (layers.Count == 0)
        {
            HideOverlays();
            FinalizeAbortedRequest(req);
            return;
        }

        bool useUnderlay = req.Options.EnableShadow ||
                           (req.Options.EnableBackdropVignette &&
                            req.PrimaryKind is WindowTransitionKind.Maximize or WindowTransitionKind.Unmaximize);
        ShowOverlaysAtBounds(hostBoundsPx, useUnderlay);

        bool completedCleanly = false;
        try
        {
            switch (req.PrimaryKind)
            {
                case WindowTransitionKind.Minimize:
                    completedCleanly = RunMinimizeLoop(req, layers, hostBoundsPx, dpiScale, RecordFrameTick);
                    break;

                case WindowTransitionKind.RestoreFromMinimize:
                    completedCleanly = RunRestoreLoop(req, layers, hostBoundsPx, dpiScale, RecordFrameTick);
                    break;

                case WindowTransitionKind.Maximize:
                    completedCleanly = RunMaximizeLoop(req, layers[0], hostBoundsPx, dpiScale, RecordFrameTick);
                    break;

                case WindowTransitionKind.Unmaximize:
                    completedCleanly = RunUnmaximizeLoop(req, layers[0], hostBoundsPx, dpiScale, RecordFrameTick);
                    break;
            }
        }
        finally
        {
            UnregisterAllThumbnails(layers);
            _dcomp?.ClearActiveVisuals();

            if (completedCleanly)
            {
                foreach (var layer in layers)
                {
                    _liveSnapshots.TryRemove(layer.Hwnd, out _);
                }
            }

            // Keep overlays stationed when an immediate mid-flight reversal is already queued
            if (_requestQueue.IsEmpty)
            {
                HideOverlays();
            }

            ExecuteDeferredNativeIfNeeded(req);
            if (req.SuppressedDwmHwnds.Count > 0)
            {
                SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, false);
            }

            if (frameCount > 0)
            {
                double freqMs = Stopwatch.Frequency / 1000.0;
                double reqToStart = (startTicks - req.EnqueuedTicks) / freqMs;
                double startToFirst = (firstFrameTicks - startTicks) / freqMs;
                double totalMotion = (lastFrameTicks - firstFrameTicks) / freqMs;
                double avgGap = frameCount > 1 ? totalMotion / (frameCount - 1) : 0;
                double durationMs = WindowTransitionMath.GetDurationMs(req.PrimaryKind, req.Options);
                LogTransitionAsync(
                    $"{DateTime.Now:HH:mm:ss.fff} {req.PrimaryKind} preview=False " +
                    $"capture=0.0ms request->start={reqToStart:F1}ms start->firstFrame={startToFirst:F1}ms " +
                    $"frames={frameCount} avgGap={avgGap:F1}ms maxGap={maxGapMs:F1}ms slow(>20ms)={slowFrames} " +
                    $"duration={durationMs:F0}ms dcomp={IsDirectCompositionActive}");
            }
        }
    }

    private List<LayerSpec> BuildLayersAndRegisterThumbnails(
        TransitionRequest req,
        out ScreenRect hostBoundsPx,
        out float monitorDpiScale)
    {
        var specs = new List<LayerSpec>(req.TargetHwnds.Count);
        ScreenRect unionBounds = default;
        float primaryDpi = 1.0f;
        bool hasPrimaryDpi = false;

        // Iterate back-to-front so primary window (index 0) is registered last and stacked on top in DWM
        for (int i = req.TargetHwnds.Count - 1; i >= 0; i--)
        {
            nint hwnd = req.TargetHwnds[i];
            if (hwnd == 0 || !Win32Interop.IsWindow(hwnd))
                continue;

            // Skip individual UIPI-blocked windows in mixed split-screen pairs so we never wait on an uncontrollable HWND
            if (!req.IsPreview && Win32Interop.IsWindowBlockedByUipi(hwnd))
                continue;

            int hr = Win32Interop.DwmRegisterThumbnail(_hostHwnd, hwnd, out nint thumbId);
            if (hr != 0 || thumbId == 0)
                continue;

            _ = Win32Interop.DwmQueryThumbnailSourceSize(thumbId, out var thumbSize);
            if (thumbSize.cx < 16 || thumbSize.cy < 16)
            {
                _ = Win32Interop.DwmUnregisterThumbnail(thumbId);
                continue;
            }

            bool hasMidFlight = TryConsumeMidFlightBounds(hwnd, out var midBounds, out float midOpacity);

            ScreenRect srcRect;
            ScreenRect dstRect;
            float dpi;
            bool suppressOvershoot = false;

            switch (req.PrimaryKind)
            {
                case WindowTransitionKind.Minimize:
                {
                    if (!TryGetVisibleFrameBounds(hwnd, out var liveRect) || liveRect.Width < 16 || liveRect.Height < 16)
                    {
                        _ = Win32Interop.DwmUnregisterThumbnail(thumbId);
                        continue;
                    }

                    if (!hasMidFlight && !Win32Interop.IsZoomed(hwnd))
                    {
                        CacheWindowBounds(hwnd, liveRect);
                    }

                    dpi = Win32Interop.GetMonitorDpiScaleAtPoint(liveRect.CenterX, liveRect.CenterY);
                    var workArea = GetMonitorWorkArea(hwnd, liveRect);
                    srcRect = hasMidFlight ? RoundToScreenRect(midBounds) : liveRect;
                    dstRect = WindowTransitionMath.ComputeMinimizeEndpointRect(
                        liveRect, workArea, req.Options.MinimizeStyle, dpi, req.Options.DepthPercent);
                    break;
                }

                case WindowTransitionKind.RestoreFromMinimize:
                {
                    ScreenRect? cached = _boundsCache.TryGetValue(hwnd, out var entry) ? entry.Bounds : null;
                    dstRect = ResolveRestoredBounds(hwnd, cached, thumbSize, out bool restoresToMaximized);
                    dpi = Win32Interop.GetMonitorDpiScaleAtPoint(dstRect.CenterX, dstRect.CenterY);
                    var workArea = GetMonitorWorkArea(hwnd, dstRect);
                    suppressOvershoot = restoresToMaximized ||
                                        (dstRect.Width >= workArea.Width - 12 && dstRect.Height >= workArea.Height - 12);
                    srcRect = hasMidFlight
                        ? RoundToScreenRect(midBounds)
                        : WindowTransitionMath.ComputeMinimizeEndpointRect(
                            dstRect, workArea, req.Options.MinimizeStyle, dpi, req.Options.DepthPercent);
                    break;
                }

                case WindowTransitionKind.Maximize:
                {
                    if (!TryGetVisibleFrameBounds(hwnd, out var liveRect) || liveRect.Width < 16 || liveRect.Height < 16)
                    {
                        _ = Win32Interop.DwmUnregisterThumbnail(thumbId);
                        continue;
                    }

                    if (!hasMidFlight)
                    {
                        CacheWindowBounds(hwnd, liveRect);
                    }

                    dpi = Win32Interop.GetMonitorDpiScaleAtPoint(liveRect.CenterX, liveRect.CenterY);
                    srcRect = hasMidFlight ? RoundToScreenRect(midBounds) : liveRect;
                    dstRect = GetMonitorWorkArea(hwnd, liveRect);
                    break;
                }

                case WindowTransitionKind.Unmaximize:
                default:
                {
                    if (!TryGetVisibleFrameBounds(hwnd, out var liveRect) || liveRect.Width < 16 || liveRect.Height < 16)
                    {
                        _ = Win32Interop.DwmUnregisterThumbnail(thumbId);
                        continue;
                    }

                    dpi = Win32Interop.GetMonitorDpiScaleAtPoint(liveRect.CenterX, liveRect.CenterY);
                    var workArea = GetMonitorWorkArea(hwnd, liveRect);
                    ScreenRect? cached = _boundsCache.TryGetValue(hwnd, out var entry) ? entry.Bounds : null;
                    var estDst = ResolveRestoredBounds(hwnd, cached, default, out _);
                    if (estDst.Width >= liveRect.Width - 8 && estDst.Height >= liveRect.Height - 8)
                    {
                        estDst = WindowTransitionMath.ComputeInsetRect(workArea, 0.74);
                    }

                    srcRect = hasMidFlight ? RoundToScreenRect(midBounds) : liveRect;
                    dstRect = estDst;
                    break;
                }
            }

            if (!hasPrimaryDpi || i == 0)
            {
                primaryDpi = dpi;
                hasPrimaryDpi = true;
            }

            var monSrc = GetMonitorBounds(hwnd, srcRect);
            var monDst = GetMonitorBounds(hwnd, dstRect);
            unionBounds = UnionHostBounds(unionBounds, UnionHostBounds(monSrc, monDst));
            unionBounds = UnionHostBounds(unionBounds, UnionHostBounds(srcRect, dstRect));

            specs.Add(new LayerSpec
            {
                Hwnd = hwnd,
                Kind = req.PrimaryKind,
                SrcRect = srcRect,
                DstRect = dstRect,
                ThumbnailId = thumbId,
                InitialThumbSize = thumbSize,
                InitialOpacity = hasMidFlight ? Math.Clamp(midOpacity, 0.25f, 1.0f) : 1.0f,
                WasInterruptedMidFlight = hasMidFlight,
                SuppressSpringOvershoot = suppressOvershoot
            });
        }

        // Order specs front-to-back (primary index 0 last in specs loop -> keep specs order matching DWM registration)
        hostBoundsPx = unionBounds.Width > 0 && unionBounds.Height > 0
            ? unionBounds
            : new ScreenRect(0, 0, 1920, 1080);
        monitorDpiScale = hasPrimaryDpi ? primaryDpi : 1.0f;
        return specs;
    }

    private bool RunMinimizeLoop(
        TransitionRequest req,
        List<LayerSpec> layers,
        ScreenRect hostBoundsPx,
        float dpiScale,
        Action onFrame)
    {
        // 1. Prime exact 1:1 Frame 0 (suppressing chrome pop on stationary frame 0) and wait 1 compositor tick BEFORE SC_MINIMIZE
        PresentLayers(
            layers, hostBoundsPx, dpiScale, req.Options,
            normalizedT: 0.0, opacityMultiplier: 1.0f, forceOpaque: true,
            suppressDecorativeChrome: true);
        onFrame();
        long lastStaticFrameTicks = Stopwatch.GetTimestamp();
        WaitNextVsync(req);
        if (IsSuperseded(req)) return false;

        // 2. Suppress stock OS DWM minimize transition and post SC_MINIMIZE
        SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, true);
        ExecuteDeferredNativeIfNeeded(req);

        // 3. Hold exact 1:1 overlay at SrcRect until target windows hide/iconicize so a shrinking clone
        //    NEVER slides over a still-visible stationary window!
        var hideClock = Stopwatch.StartNew();
        while (!IsSuperseded(req) && !AreAllLayersHiddenOrIconic(layers))
        {
            if (hideClock.Elapsed.TotalMilliseconds >= MaxWaitHideMs)
            {
                // Target app ignored/blocked SC_MINIMIZE (e.g. modal save prompt): exit cleanly while still
                // aligned 1:1 with SrcRect so there is zero double-window ghost and zero mid-air cut!
                return true;
            }

            PresentLayers(
                layers, hostBoundsPx, dpiScale, req.Options,
                normalizedT: 0.0, opacityMultiplier: 1.0f, forceOpaque: true,
                suppressDecorativeChrome: true);
            onFrame();
            lastStaticFrameTicks = Stopwatch.GetTimestamp();
            WaitNextVsync(req);
        }
        if (IsSuperseded(req)) return false;

        // 4. Target window is now hidden: advance immediately from the elapsed vblank interval (zero duplicate t=0 lag frame)
        double durationMs = WindowTransitionMath.GetDurationMs(WindowTransitionKind.Minimize, req.Options);
        double leadInMs = Math.Clamp((Stopwatch.GetTimestamp() - lastStaticFrameTicks) * 1000.0 / Stopwatch.Frequency, 0.0, 16.0);
        var animClock = Stopwatch.StartNew();
        while (!IsSuperseded(req))
        {
            double t = Math.Clamp((animClock.Elapsed.TotalMilliseconds + leadInMs) / durationMs, 0.0, 1.0);
            PresentLayers(layers, hostBoundsPx, dpiScale, req.Options, t, opacityMultiplier: 1.0f, forceOpaque: false);
            onFrame();

            if (t >= 1.0)
                return true;

            WaitNextVsync(req);
        }

        return false;
    }

    private bool RunRestoreLoop(
        TransitionRequest req,
        List<LayerSpec> layers,
        ScreenRect hostBoundsPx,
        float dpiScale,
        Action onFrame)
    {
        double durationMs = WindowTransitionMath.GetDurationMs(WindowTransitionKind.RestoreFromMinimize, req.Options);
        PresentLayers(layers, hostBoundsPx, dpiScale, req.Options, normalizedT: 0.0, opacityMultiplier: 1.0f, forceOpaque: true);
        onFrame();
        var animClock = Stopwatch.StartNew();
        WaitNextVsync(req);
        if (IsSuperseded(req)) return false;

        while (!IsSuperseded(req))
        {
            double t = Math.Clamp(animClock.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);

            if (Volatile.Read(ref req.DeferredActionExecuted) == 0 &&
                ShouldTriggerParallelRestoreAll(t, layers, dpiScale, req.Options))
            {
                SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, true);
                ExecuteDeferredNativeIfNeeded(req);
            }

            bool anyVisibleUnderneath = false;
            if (Volatile.Read(ref req.DeferredActionExecuted) != 0)
            {
                for (int i = 0; i < layers.Count; i++)
                {
                    var layer = layers[i];
                    if (Win32Interop.IsWindow(layer.Hwnd) &&
                        !Win32Interop.IsIconic(layer.Hwnd) &&
                        Win32Interop.IsWindowVisible(layer.Hwnd))
                    {
                        anyVisibleUnderneath = true;
                        if (TryGetVisibleFrameBounds(layer.Hwnd, out var liveBounds) &&
                            liveBounds.Width > 80 && liveBounds.Height > 80)
                        {
                            layer.DstRect = liveBounds;
                        }
                    }
                }
            }

            PresentLayers(
                layers, hostBoundsPx, dpiScale, req.Options, t,
                opacityMultiplier: 1.0f, forceOpaque: true,
                coverDestinationIfRealVisible: anyVisibleUnderneath);
            onFrame();

            if (t >= 1.0)
                break;

            WaitNextVsync(req);
        }
        if (IsSuperseded(req)) return false;

        if (Volatile.Read(ref req.DeferredActionExecuted) == 0)
        {
            SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, true);
            ExecuteDeferredNativeIfNeeded(req);
        }

        // Wait until the real restored window is visible & non-iconic behind the opaque thumbnail
        var settleClock = Stopwatch.StartNew();
        int extraSettleFrames = 1;
        while (!IsSuperseded(req))
        {
            bool allRestored = AreAllLayersRestoredAndVisible(layers);
            if (allRestored)
            {
                foreach (var layer in layers)
                {
                    if (TryGetVisibleFrameBounds(layer.Hwnd, out var liveBounds) &&
                        liveBounds.Width > 80 && liveBounds.Height > 80)
                    {
                        layer.DstRect = liveBounds;
                    }
                }

                if (extraSettleFrames <= 0)
                    break;
                extraSettleFrames--;
            }
            else if (settleClock.Elapsed.TotalMilliseconds >= MaxWaitSettleMs)
            {
                break;
            }

            PresentLayers(
                layers, hostBoundsPx, dpiScale, req.Options,
                normalizedT: 1.0, opacityMultiplier: 1.0f, forceOpaque: true,
                suppressDecorativeChrome: true);
            onFrame();
            WaitNextVsync(req);
        }
        if (IsSuperseded(req)) return false;

        return RunCrossfadeOut(req, layers, hostBoundsPx, dpiScale, CrossfadeDurationMs, updateBackdrop: false, onFrame);
    }

    private bool RunMaximizeLoop(
        TransitionRequest req,
        LayerSpec layer,
        ScreenRect hostBoundsPx,
        float dpiScale,
        Action onFrame)
    {
        List<LayerSpec> single = [layer];
        bool useBackdrop = req.Options.EnableBackdropVignette;
        double durationMs = WindowTransitionMath.GetDurationMs(WindowTransitionKind.Maximize, req.Options);

        PresentLayers(
            single, hostBoundsPx, dpiScale, req.Options,
            normalizedT: 0.0, opacityMultiplier: 1.0f, forceOpaque: true,
            updateBackdrop: useBackdrop, suppressDecorativeChrome: true);
        onFrame();
        var animClock = Stopwatch.StartNew();
        WaitNextVsync(req);
        if (IsSuperseded(req)) return false;

        while (!IsSuperseded(req))
        {
            double t = Math.Clamp(animClock.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);

            if (Volatile.Read(ref req.DeferredActionExecuted) == 0)
            {
                var st = WindowTransitionMath.ComputeFrame(
                    WindowTransitionKind.Maximize,
                    layer.SrcRect,
                    layer.DstRect,
                    t,
                    dpiScale,
                    req.Options);

                if (ShouldTriggerParallelMaximize(t, st.Bounds, layer.DstRect))
                {
                    SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, true);
                    ExecuteDeferredNativeIfNeeded(req);
                }
            }

            bool zoomedNow = false;
            if (Volatile.Read(ref req.DeferredActionExecuted) != 0 &&
                Win32Interop.IsWindow(layer.Hwnd) &&
                Win32Interop.IsZoomed(layer.Hwnd))
            {
                zoomedNow = true;
                if (TryGetVisibleFrameBounds(layer.Hwnd, out var actualMaxRect) &&
                    actualMaxRect.Width > 80 && actualMaxRect.Height > 80)
                {
                    layer.DstRect = actualMaxRect;
                }
            }

            PresentLayers(
                single, hostBoundsPx, dpiScale, req.Options, t,
                opacityMultiplier: 1.0f, forceOpaque: true,
                updateBackdrop: useBackdrop,
                coverDestinationIfRealVisible: zoomedNow);
            onFrame();

            if (t >= 1.0)
                break;

            WaitNextVsync(req);
        }
        if (IsSuperseded(req)) return false;

        if (Volatile.Read(ref req.DeferredActionExecuted) == 0)
        {
            SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, true);
            ExecuteDeferredNativeIfNeeded(req);
        }

        // Wait for BOTH IsZoomed AND DwmQueryThumbnailSourceSize committing the maximized GPU buffer
        var settleClock = Stopwatch.StartNew();
        int extraFrames = 1;
        while (!IsSuperseded(req))
        {
            bool zoomed = !Win32Interop.IsWindow(layer.Hwnd) || Win32Interop.IsZoomed(layer.Hwnd);
            bool surfaceCommitted = false;
            if (zoomed)
            {
                if (TryGetVisibleFrameBounds(layer.Hwnd, out var actualMaxRect) &&
                    actualMaxRect.Width > 80 && actualMaxRect.Height > 80)
                {
                    layer.DstRect = actualMaxRect;
                }

                if (Win32Interop.DwmQueryThumbnailSourceSize(layer.ThumbnailId, out var liveSize) == 0)
                {
                    surfaceCommitted = IsMaximizeSurfaceSettled(layer.InitialThumbSize, liveSize, layer.DstRect);
                }
            }

            if (zoomed && surfaceCommitted)
            {
                if (extraFrames <= 0)
                    break;
                extraFrames--;
            }
            else if (settleClock.Elapsed.TotalMilliseconds >= MaxWaitSettleMs)
            {
                break;
            }

            PresentLayers(
                single, hostBoundsPx, dpiScale, req.Options,
                normalizedT: 1.0, opacityMultiplier: 1.0f, forceOpaque: true,
                updateBackdrop: useBackdrop, suppressDecorativeChrome: true);
            onFrame();
            WaitNextVsync(req);
        }
        if (IsSuperseded(req)) return false;

        return RunCrossfadeOut(req, single, hostBoundsPx, dpiScale, CrossfadeDurationMs, useBackdrop, onFrame);
    }

    private bool RunUnmaximizeLoop(
        TransitionRequest req,
        LayerSpec layer,
        ScreenRect hostBoundsPx,
        float dpiScale,
        Action onFrame)
    {
        List<LayerSpec> single = [layer];
        bool useBackdrop = req.Options.EnableBackdropVignette;

        // 1. Present exact maximized Frame 0 and wait 1 compositor tick BEFORE sending SC_RESTORE
        PresentLayers(
            single, hostBoundsPx, dpiScale, req.Options,
            normalizedT: 0.0, opacityMultiplier: 1.0f, forceOpaque: true,
            updateBackdrop: useBackdrop, suppressDecorativeChrome: true);
        onFrame();
        long lastStaticFrameTicks = Stopwatch.GetTimestamp();
        WaitNextVsync(req);
        if (IsSuperseded(req)) return false;

        // 2. Suppress stock DWM unmaximize transition and trigger SC_RESTORE behind opaque full-screen thumbnail
        SetDwmTransitionsDisabled(req.SuppressedDwmHwnds, true);
        ExecuteDeferredNativeIfNeeded(req);

        // 3. Wait until target window finishes unmaximizing AND commits its restored GPU surface to DWM
        var waitClock = Stopwatch.StartNew();
        while (!IsSuperseded(req) && waitClock.Elapsed.TotalMilliseconds < MaxWaitUnmaximizeMs)
        {
            if (!Win32Interop.IsWindow(layer.Hwnd))
                return true;

            if (!Win32Interop.IsZoomed(layer.Hwnd) &&
                TryGetVisibleFrameBounds(layer.Hwnd, out var liveRect) &&
                liveRect.Width > 80 && liveRect.Height > 80 &&
                (Math.Abs(liveRect.Width - layer.SrcRect.Width) > 12 ||
                 Math.Abs(liveRect.Height - layer.SrcRect.Height) > 12))
            {
                layer.DstRect = liveRect;
                CacheWindowBounds(layer.Hwnd, liveRect);

                bool thumbSynced = Win32Interop.DwmQueryThumbnailSourceSize(layer.ThumbnailId, out var liveThumbSz) == 0 &&
                                   IsUnmaximizeSurfaceReady(liveThumbSz, liveRect);
                if (thumbSynced || waitClock.Elapsed.TotalMilliseconds >= 60.0)
                {
                    break;
                }
            }

            PresentLayers(
                single, hostBoundsPx, dpiScale, req.Options,
                normalizedT: 0.0, opacityMultiplier: 1.0f, forceOpaque: true,
                updateBackdrop: useBackdrop, suppressDecorativeChrome: true);
            onFrame();
            lastStaticFrameTicks = Stopwatch.GetTimestamp();
            WaitNextVsync(req);
        }
        if (IsSuperseded(req)) return false;

        // If the app ignored SC_RESTORE (still maximized), exit cleanly without shrinking a fake clone
        if (Win32Interop.IsWindow(layer.Hwnd) && Win32Interop.IsZoomed(layer.Hwnd))
        {
            return true;
        }

        // 4. Animate 120Hz/240Hz contraction onto exact live DstRect without a duplicate t=0 lag frame
        double durationMs = WindowTransitionMath.GetDurationMs(WindowTransitionKind.Unmaximize, req.Options);
        double leadInMs = Math.Clamp((Stopwatch.GetTimestamp() - lastStaticFrameTicks) * 1000.0 / Stopwatch.Frequency, 0.0, 16.0);
        var animClock = Stopwatch.StartNew();
        while (!IsSuperseded(req))
        {
            double t = Math.Clamp((animClock.Elapsed.TotalMilliseconds + leadInMs) / durationMs, 0.0, 1.0);
            PresentLayers(single, hostBoundsPx, dpiScale, req.Options, t, opacityMultiplier: 1.0f, forceOpaque: true, updateBackdrop: useBackdrop);
            onFrame();

            WaitNextVsync(req);
            if (t >= 1.0)
                break;
        }
        if (IsSuperseded(req)) return false;

        return RunCrossfadeOut(req, single, hostBoundsPx, dpiScale, UnmaximizeCrossfadeMs, useBackdrop, onFrame);
    }

    private void RunPreviewSequence(TransitionRequest req)
    {
        nint hwnd = req.TargetHwnds[0];
        if (!Win32Interop.IsWindow(hwnd) || !TryGetVisibleFrameBounds(hwnd, out var baseRect) || baseRect.Width < 16 || baseRect.Height < 16)
            return;

        int hr = Win32Interop.DwmRegisterThumbnail(_hostHwnd, hwnd, out nint thumbId);
        if (hr != 0 || thumbId == 0)
            return;

        float dpi = Win32Interop.GetMonitorDpiScaleAtPoint(baseRect.CenterX, baseRect.CenterY);
        var workArea = GetMonitorWorkArea(hwnd, baseRect);
        var hostBounds = UnionHostBounds(GetMonitorBounds(hwnd, baseRect), baseRect);
        bool baseIsMaximized = baseRect.Width >= workArea.Width - 16 && baseRect.Height >= workArea.Height - 16;
        float stageRadiusPx = baseIsMaximized ? 0.0f : 8.0f * dpi;

        WindowTransitionKind firstKind;
        WindowTransitionKind? secondKind;
        ScreenRect firstSrc;
        ScreenRect firstDst;

        if (req.PrimaryKind is WindowTransitionKind.Minimize or WindowTransitionKind.RestoreFromMinimize)
        {
            var minRect = WindowTransitionMath.ComputeMinimizeEndpointRect(
                baseRect, workArea, req.Options.MinimizeStyle, dpi, req.Options.DepthPercent);

            if (req.PrimaryKind == WindowTransitionKind.Minimize)
            {
                firstKind = WindowTransitionKind.Minimize;
                firstSrc = baseRect;
                firstDst = minRect;
                secondKind = WindowTransitionKind.RestoreFromMinimize;
            }
            else
            {
                firstKind = WindowTransitionKind.RestoreFromMinimize;
                firstSrc = minRect;
                firstDst = baseRect;
                secondKind = null;
            }
        }
        else
        {
            if (baseIsMaximized)
            {
                var inset = WindowTransitionMath.ComputeInsetRect(workArea, 0.74);
                firstKind = WindowTransitionKind.Unmaximize;
                firstSrc = baseRect;
                firstDst = inset;
                secondKind = WindowTransitionKind.Maximize;
            }
            else
            {
                firstKind = WindowTransitionKind.Maximize;
                firstSrc = baseRect;
                firstDst = workArea;
                secondKind = WindowTransitionKind.Unmaximize;
            }
        }

        var layer = new LayerSpec
        {
            Hwnd = hwnd,
            Kind = firstKind,
            SrcRect = firstSrc,
            DstRect = firstDst,
            ThumbnailId = thumbId,
            SuppressSpringOvershoot = baseIsMaximized
        };
        List<LayerSpec> single = [layer];

        ShowOverlaysAtBounds(hostBounds, useUnderlay: true);

        try
        {
            const float previewAmbientVignette = 0.12f;
            var fullStageMask = new StageMaskVisual(baseRect, stageRadiusPx, 0.96f);

            double d1 = WindowTransitionMath.GetDurationMs(firstKind, req.Options);
            var clock = Stopwatch.StartNew();
            while (!IsSuperseded(req))
            {
                double t = Math.Clamp(clock.Elapsed.TotalMilliseconds / d1, 0.0, 1.0);
                bool holdOpaque = firstKind is WindowTransitionKind.Maximize or WindowTransitionKind.Unmaximize;
                float vignette = secondKind is not null
                    ? previewAmbientVignette * (float)WindowTransitionMath.SmoothStep(t)
                    : previewAmbientVignette * (float)Math.Sin(Math.PI * t);

                PresentLayers(
                    single, hostBounds, dpi, req.Options, t,
                    opacityMultiplier: 1.0f,
                    forceOpaque: holdOpaque,
                    updateBackdrop: false,
                    explicitBackdropOpacity: vignette,
                    stageMask: fullStageMask);

                if (t >= 1.0) break;
                WaitNextVsync(req);
            }
            if (IsSuperseded(req) || secondKind is null) return;

            clock.Restart();
            while (!IsSuperseded(req) && clock.Elapsed.TotalMilliseconds < PreviewHoldDelayMs)
            {
                WaitNextVsync(req);
            }
            if (IsSuperseded(req) || !Win32Interop.IsWindow(hwnd)) return;

            layer.Kind = secondKind.Value;
            layer.SrcRect = firstDst;
            layer.DstRect = firstSrc;
            double d2 = WindowTransitionMath.GetDurationMs(secondKind.Value, req.Options);
            clock.Restart();
            while (!IsSuperseded(req))
            {
                double t = Math.Clamp(clock.Elapsed.TotalMilliseconds / d2, 0.0, 1.0);
                bool holdOpaque = secondKind.Value is WindowTransitionKind.Maximize or WindowTransitionKind.Unmaximize or WindowTransitionKind.RestoreFromMinimize;
                float vignette = previewAmbientVignette * (float)(1.0 - WindowTransitionMath.SmoothStep(t));

                PresentLayers(
                    single, hostBounds, dpi, req.Options, t,
                    opacityMultiplier: 1.0f,
                    forceOpaque: holdOpaque,
                    updateBackdrop: false,
                    explicitBackdropOpacity: vignette,
                    stageMask: fullStageMask);

                if (t >= 1.0) break;
                WaitNextVsync(req);
            }

            // Smooth crossfade back onto the live interactive SettingsWindow (fading stage mask + thumbnail together)
            if (!IsSuperseded(req))
            {
                WaitNextVsync(req);
                var fadeClock = Stopwatch.StartNew();
                while (!IsSuperseded(req))
                {
                    double fadeT = Math.Clamp((fadeClock.Elapsed.TotalMilliseconds + 8.0) / UnmaximizeCrossfadeMs, 0.0, 1.0);
                    float alpha = (float)(1.0 - WindowTransitionMath.SmoothStep(fadeT));
                    var fadingStage = new StageMaskVisual(baseRect, stageRadiusPx, 0.96f * alpha);

                    PresentLayers(
                        single, hostBounds, dpi, req.Options,
                        normalizedT: 1.0,
                        opacityMultiplier: alpha,
                        forceOpaque: true,
                        updateBackdrop: false,
                        explicitBackdropOpacity: 0.0f,
                        stageMask: fadingStage,
                        suppressDecorativeChrome: true);

                    if (fadeT >= 1.0) break;
                    WaitNextVsync(req);
                }
            }
        }
        finally
        {
            UnregisterAllThumbnails(single);
            _dcomp?.ClearActiveVisuals();
            _liveSnapshots.TryRemove(hwnd, out _);
            if (_requestQueue.IsEmpty)
            {
                HideOverlays();
            }
        }
    }

    private bool RunCrossfadeOut(
        TransitionRequest req,
        List<LayerSpec> layers,
        ScreenRect hostBoundsPx,
        float dpiScale,
        double fadeDurationMs,
        bool updateBackdrop,
        Action onFrame)
    {
        var fadeClock = Stopwatch.StartNew();
        while (!IsSuperseded(req))
        {
            double fadeT = Math.Clamp((fadeClock.Elapsed.TotalMilliseconds + 8.0) / fadeDurationMs, 0.0, 1.0);
            float alpha = (float)(1.0 - WindowTransitionMath.SmoothStep(fadeT));
            PresentLayers(
                layers, hostBoundsPx, dpiScale, req.Options,
                normalizedT: 1.0, opacityMultiplier: alpha, forceOpaque: true,
                updateBackdrop: updateBackdrop, suppressDecorativeChrome: true);
            onFrame();

            if (fadeT >= 1.0)
                return true;

            WaitNextVsync(req);
        }
        return false;
    }

    private void PresentLayers(
        List<LayerSpec> layers,
        ScreenRect hostBoundsPx,
        float dpiScale,
        WindowTransitionOptions options,
        double normalizedT,
        float opacityMultiplier,
        bool forceOpaque,
        bool updateBackdrop = false,
        bool coverDestinationIfRealVisible = false,
        bool suppressDecorativeChrome = false,
        float? explicitBackdropOpacity = null,
        StageMaskVisual? stageMask = null)
    {
        float maxBackdrop = 0.0f;
        long nowTicks = Stopwatch.GetTimestamp();
        _reusableVisualList.Clear();

        for (int i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer.ThumbnailId == 0)
                continue;

            var effectiveOpts = layer.SuppressSpringOvershoot &&
                                (options.Curve == WindowAnimationCurve.Spring ||
                                 options.MinimizeStyle == WindowMinimizeAnimationStyle.SpringPop)
                ? options with
                {
                    Curve = options.Curve == WindowAnimationCurve.Spring ? WindowAnimationCurve.Silky : options.Curve,
                    MinimizeStyle = options.MinimizeStyle == WindowMinimizeAnimationStyle.SpringPop
                        ? WindowMinimizeAnimationStyle.SpatialRecede
                        : options.MinimizeStyle
                }
                : options;

            var st = WindowTransitionMath.ComputeFrame(
                layer.Kind,
                layer.SrcRect,
                layer.DstRect,
                normalizedT,
                dpiScale,
                effectiveOpts);

            TransitionRectF bounds = st.Bounds;
            if (coverDestinationIfRealVisible)
            {
                bounds = new TransitionRectF(
                    Math.Min(bounds.Left, layer.DstRect.Left),
                    Math.Min(bounds.Top, layer.DstRect.Top),
                    Math.Max(bounds.Right, layer.DstRect.Right),
                    Math.Max(bounds.Bottom, layer.DstRect.Bottom));
            }

            float baseOpacity;
            if (forceOpaque)
            {
                if (layer.Kind == WindowTransitionKind.RestoreFromMinimize)
                {
                    float startAlpha = layer.WasInterruptedMidFlight ? layer.InitialOpacity : 0.0f;
                    baseOpacity = normalizedT < 0.16
                        ? startAlpha + (1.0f - startAlpha) * (float)WindowTransitionMath.SmoothStep(normalizedT / 0.16)
                        : 1.0f;
                }
                else
                {
                    baseOpacity = 1.0f;
                }
            }
            else
            {
                baseOpacity = st.Opacity * layer.InitialOpacity;
            }

            float finalOpacity = Math.Clamp(baseOpacity * opacityMultiplier, 0.0f, 1.0f);
            byte opacityByte = (byte)Math.Clamp((int)MathF.Round(finalOpacity * 255.0f), 0, 255);

            int left = (int)MathF.Round(bounds.Left) - hostBoundsPx.Left;
            int top = (int)MathF.Round(bounds.Top) - hostBoundsPx.Top;
            int right = (int)MathF.Round(bounds.Right) - hostBoundsPx.Left;
            int bottom = (int)MathF.Round(bounds.Bottom) - hostBoundsPx.Top;
            if (right <= left) right = left + 1;
            if (bottom <= top) bottom = top + 1;

            var props = new Win32Interop.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = Win32Interop.DWM_TNP_RECTDESTINATION |
                          Win32Interop.DWM_TNP_OPACITY |
                          Win32Interop.DWM_TNP_VISIBLE,
                rcDestination = new Win32Interop.RECT
                {
                    Left = left,
                    Top = top,
                    Right = right,
                    Bottom = bottom
                },
                opacity = opacityByte,
                fVisible = opacityByte > 0
            };

            _ = Win32Interop.DwmUpdateThumbnailProperties(layer.ThumbnailId, ref props);
            _liveSnapshots[layer.Hwnd] = new LiveLayerSnapshot(bounds, finalOpacity, nowTicks);

            if (st.BackdropOpacity > maxBackdrop)
            {
                maxBackdrop = st.BackdropOpacity;
            }

            if (_dcomp is not null && finalOpacity > 0.004f)
            {
                float chromeScale = suppressDecorativeChrome ? 0.0f : finalOpacity;
                _reusableVisualList.Add(new RenderedLayerVisual(
                    bounds,
                    finalOpacity,
                    st.CornerRadiusDip,
                    st.TiltDegrees,
                    st.ShadowOpacity * chromeScale,
                    st.RimOpacity * chromeScale,
                    st.SheenOpacity * chromeScale,
                    st.SheenProgress));
            }
        }

        float backdropOpacity = explicitBackdropOpacity ??
                                (updateBackdrop ? Math.Clamp(maxBackdrop * opacityMultiplier, 0.0f, 0.25f) : 0.0f);

        if (_dcomp is not null)
        {
            _dcomp.UpdateFrame(hostBoundsPx, dpiScale, _reusableVisualList, backdropOpacity, stageMask);
        }
        else if (_usingFallbackBlurHost)
        {
            float fallbackAlpha = stageMask is { Opacity: > 0f } sm
                ? Math.Max(backdropOpacity, sm.Opacity * 0.45f)
                : backdropOpacity;
            byte alphaByte = (byte)Math.Clamp((int)MathF.Round(fallbackAlpha * 255.0f), 0, 140);
            SetFallbackUnderlayAlpha(alphaByte);
        }
    }

    private bool TryConsumeMidFlightBounds(nint hwnd, out TransitionRectF bounds, out float opacity)
    {
        if (_liveSnapshots.TryRemove(hwnd, out var snap))
        {
            double ageMs = (Stopwatch.GetTimestamp() - snap.TimestampTicks) * 1000.0 / Stopwatch.Frequency;
            if (ageMs <= InterruptionContinuityWindowMs && snap.Bounds.Width >= 32 && snap.Bounds.Height >= 32)
            {
                bounds = snap.Bounds;
                opacity = snap.Opacity;
                return true;
            }
        }
        bounds = default;
        opacity = 1.0f;
        return false;
    }

    private static ScreenRect RoundToScreenRect(TransitionRectF r) => new(
        (int)MathF.Round(r.Left),
        (int)MathF.Round(r.Top),
        (int)MathF.Round(r.Right),
        (int)MathF.Round(r.Bottom));

    private static bool AreAllLayersHiddenOrIconic(List<LayerSpec> layers)
    {
        for (int i = 0; i < layers.Count; i++)
        {
            nint h = layers[i].Hwnd;
            if (Win32Interop.IsWindow(h) && !Win32Interop.IsIconic(h) && Win32Interop.IsWindowVisible(h))
                return false;
        }
        return true;
    }

    private static bool AreAllLayersRestoredAndVisible(List<LayerSpec> layers)
    {
        for (int i = 0; i < layers.Count; i++)
        {
            nint h = layers[i].Hwnd;
            if (Win32Interop.IsWindow(h) && (Win32Interop.IsIconic(h) || !Win32Interop.IsWindowVisible(h)))
                return false;
        }
        return true;
    }

    private static bool ShouldTriggerParallelRestoreAll(
        double normalizedT,
        List<LayerSpec> layers,
        float dpiScale,
        WindowTransitionOptions options)
    {
        if (normalizedT >= ParallelRestoreFallbackNormalizedT)
            return true;
        if (normalizedT < ParallelRestoreMinNormalizedT)
            return false;

        for (int i = 0; i < layers.Count; i++)
        {
            var st = WindowTransitionMath.ComputeFrame(
                WindowTransitionKind.RestoreFromMinimize,
                layers[i].SrcRect,
                layers[i].DstRect,
                normalizedT,
                dpiScale,
                options);

            if (!ShouldTriggerParallelRestore(normalizedT, st.Bounds, layers[i].DstRect))
                return false;
        }
        return true;
    }

    internal static bool ShouldTriggerParallelRestore(double normalizedT, TransitionRectF currentBounds, ScreenRect dstRect)
    {
        if (normalizedT >= ParallelRestoreFallbackNormalizedT)
            return true;
        if (normalizedT < ParallelRestoreMinNormalizedT)
            return false;

        return currentBounds.Left <= dstRect.Left + ParallelRestoreEdgeMarginPx &&
               currentBounds.Top <= dstRect.Top + ParallelRestoreEdgeMarginPx &&
               currentBounds.Right >= dstRect.Right - ParallelRestoreEdgeMarginPx &&
               currentBounds.Bottom >= dstRect.Bottom - ParallelRestoreEdgeMarginPx;
    }

    internal static bool ShouldTriggerParallelMaximize(double normalizedT, TransitionRectF currentBounds, ScreenRect dstRect)
    {
        if (normalizedT >= ParallelMaximizeFallbackNormalizedT)
            return true;
        if (normalizedT < ParallelMaximizeMinNormalizedT)
            return false;

        return currentBounds.Left <= dstRect.Left + ParallelMaximizeEdgeMarginPx &&
               currentBounds.Top <= dstRect.Top + ParallelMaximizeEdgeMarginPx &&
               currentBounds.Right >= dstRect.Right - ParallelMaximizeEdgeMarginPx &&
               currentBounds.Bottom >= dstRect.Bottom - ParallelMaximizeEdgeMarginPx;
    }

    internal static bool IsMaximizeSurfaceSettled(
        Win32Interop.SIZE initialThumbSize,
        Win32Interop.SIZE liveThumbSize,
        ScreenRect targetMaxRect)
    {
        if (liveThumbSize.cx <= 0 || liveThumbSize.cy <= 0)
            return false;

        bool matchesTarget = Math.Abs(liveThumbSize.cx - targetMaxRect.Width) <= 24 &&
                             Math.Abs(liveThumbSize.cy - targetMaxRect.Height) <= 24;
        if (matchesTarget)
            return true;

        return Math.Abs(liveThumbSize.cx - initialThumbSize.cx) > 16 ||
               Math.Abs(liveThumbSize.cy - initialThumbSize.cy) > 16;
    }

    internal static bool IsUnmaximizeSurfaceReady(Win32Interop.SIZE liveThumbSize, ScreenRect liveRestoredRect)
    {
        if (liveThumbSize.cx <= 0 || liveThumbSize.cy <= 0)
            return false;

        return Math.Abs(liveThumbSize.cx - liveRestoredRect.Width) <= 24 &&
               Math.Abs(liveThumbSize.cy - liveRestoredRect.Height) <= 24;
    }

    internal static ScreenRect UnionHostBounds(ScreenRect a, ScreenRect b)
    {
        if (a.Width <= 0 || a.Height <= 0) return b;
        if (b.Width <= 0 || b.Height <= 0) return a;
        return new ScreenRect(
            Math.Min(a.Left, b.Left),
            Math.Min(a.Top, b.Top),
            Math.Max(a.Right, b.Right),
            Math.Max(a.Bottom, b.Bottom));
    }

    private void WaitNextVsync(TransitionRequest req)
    {
        DrainThreadMessages();
        _ = _framePacer.WaitNextFrame(_wakeRawHandle, () => IsSuperseded(req), CompositorClockPacer.DefaultMaxWaitMs);
    }

    private static void DrainThreadMessages()
    {
        while (Win32Interop.PeekMessage(out var msg, 0, 0, 0, Win32Interop.PM_REMOVE))
        {
            _ = Win32Interop.TranslateMessage(ref msg);
            _ = Win32Interop.DispatchMessage(ref msg);
        }
    }

    private bool EnsureNativeOverlays()
    {
        if (_hostHwnd != 0 && Win32Interop.IsWindow(_hostHwnd) &&
            _underlayHwnd != 0 && Win32Interop.IsWindow(_underlayHwnd) &&
            (_usingFallbackBlurHost || _dcomp is { IsFaulted: false }))
        {
            return true;
        }

        DestroyNativeOverlays();
        EnsureWindowClassRegistered();

        nint hInst = Win32Interop.GetModuleHandle(null);
        int disableTransitions = 1;
        int noRound = Win32Interop.DWMWCP_DONOTROUND;
        int noBorder = unchecked((int)Win32Interop.DWMWA_COLOR_NONE);

        // Primary path: pure WS_EX_NOREDIRECTIONBITMAP DirectComposition windows (100% transparent Alpha=0, zero GDI bitmap)
        const int noRedirExStyle =
            Win32Interop.WS_EX_NOREDIRECTIONBITMAP |
            Win32Interop.WS_EX_TOPMOST |
            Win32Interop.WS_EX_TOOLWINDOW |
            Win32Interop.WS_EX_NOACTIVATE |
            Win32Interop.WS_EX_TRANSPARENT;

        nint underlay = Win32Interop.CreateWindowEx(
            noRedirExStyle,
            OverlayClassName,
            OverlayWindowTitle,
            Win32Interop.WS_POPUP,
            0, 0, 1, 1,
            0, 0, hInst, 0);

        nint host = Win32Interop.CreateWindowEx(
            noRedirExStyle,
            OverlayClassName,
            OverlayWindowTitle,
            Win32Interop.WS_POPUP,
            0, 0, 1, 1,
            0, 0, hInst, 0);

        if (underlay != 0 && host != 0)
        {
            ConfigureDwmPopupAttributes(underlay, ref disableTransitions, ref noRound, ref noBorder);
            ConfigureDwmPopupAttributes(host, ref disableTransitions, ref noRound, ref noBorder);

            var dcomp = DCompVisualEngine.TryCreate(underlay, host);
            if (dcomp is not null)
            {
                _underlayHwnd = underlay;
                _hostHwnd = host;
                _dcomp = dcomp;
                _usingFallbackBlurHost = false;
                _hostVisible = false;
                _underlayVisible = false;
                _currentHostBounds = default;
                return true;
            }
        }

        if (host != 0) _ = Win32Interop.DestroyWindow(host);
        if (underlay != 0) _ = Win32Interop.DestroyWindow(underlay);

        // Safe fallback if D3D11/DirectComposition is unavailable: empty-region DwmEnableBlurBehindWindow
        // (zero blur, zero Windows 11 DwmExtendFrameIntoClientArea(-1) opaque black sheet!)
        const int fallbackUnderlayEx =
            Win32Interop.WS_EX_LAYERED |
            Win32Interop.WS_EX_TOPMOST |
            Win32Interop.WS_EX_TOOLWINDOW |
            Win32Interop.WS_EX_NOACTIVATE |
            Win32Interop.WS_EX_TRANSPARENT;

        _underlayHwnd = Win32Interop.CreateWindowEx(
            fallbackUnderlayEx,
            OverlayClassName,
            OverlayWindowTitle,
            Win32Interop.WS_POPUP,
            0, 0, 1, 1,
            0, 0, hInst, 0);

        const int fallbackHostEx =
            Win32Interop.WS_EX_TOPMOST |
            Win32Interop.WS_EX_TOOLWINDOW |
            Win32Interop.WS_EX_NOACTIVATE |
            Win32Interop.WS_EX_TRANSPARENT;

        _hostHwnd = Win32Interop.CreateWindowEx(
            fallbackHostEx,
            OverlayClassName,
            OverlayWindowTitle,
            Win32Interop.WS_POPUP,
            0, 0, 1, 1,
            0, 0, hInst, 0);

        if (_hostHwnd == 0 || _underlayHwnd == 0)
        {
            DestroyNativeOverlays();
            return false;
        }

        _ = Win32Interop.SetLayeredWindowAttributes(_underlayHwnd, 0, 0, Win32Interop.LWA_ALPHA);
        ConfigureDwmPopupAttributes(_underlayHwnd, ref disableTransitions, ref noRound, ref noBorder);
        ConfigureDwmPopupAttributes(_hostHwnd, ref disableTransitions, ref noRound, ref noBorder);

        nint emptyRgn = Win32Interop.CreateRectRgn(0, 0, -1, -1);
        var bb = new Win32Interop.DWM_BLURBEHIND
        {
            dwFlags = Win32Interop.DWM_BB_ENABLE | Win32Interop.DWM_BB_BLURREGION,
            fEnable = true,
            hRgnBlur = emptyRgn,
            fTransitionOnMaximized = false
        };
        _ = Win32Interop.DwmEnableBlurBehindWindow(_hostHwnd, ref bb);
        if (emptyRgn != 0) _ = Win32Interop.DeleteObject(emptyRgn);

        _usingFallbackBlurHost = true;
        _hostVisible = false;
        _underlayVisible = false;
        _lastFallbackUnderlayAlpha = 0;
        _currentHostBounds = default;
        return true;
    }

    private static void ConfigureDwmPopupAttributes(nint hwnd, ref int disableTransitions, ref int noRound, ref int noBorder)
    {
        _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_TRANSITIONS_FORCEDISABLED, ref disableTransitions, sizeof(int));
        _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
        _ = Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
    }

    private static void EnsureWindowClassRegistered()
    {
        lock (ClassRegistrationLock)
        {
            if (_windowClassRegistered)
                return;

            var wc = new Win32Interop.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<Win32Interop.WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(PinnedWndProc),
                hInstance = Win32Interop.GetModuleHandle(null),
                hbrBackground = 0, // Never fill an opaque GDI background brush
                lpszClassName = OverlayClassName
            };

            ushort atom = Win32Interop.RegisterClassEx(ref wc);
            if (atom != 0 || Marshal.GetLastWin32Error() == 1410)
            {
                _windowClassRegistered = true;
            }
        }
    }

    private static nint OverlayWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Interop.WM_NCHITTEST)
            return Win32Interop.HTTRANSPARENT;

        if (msg == Win32Interop.WM_ERASEBKGND)
            return 1;

        return Win32Interop.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowOverlaysAtBounds(ScreenRect hostBoundsPx, bool useUnderlay)
    {
        bool boundsChanged = hostBoundsPx != _currentHostBounds;
        _currentHostBounds = hostBoundsPx;
        bool underlayRestacked = false;

        const uint showFlags =
            Win32Interop.SWP_NOACTIVATE |
            Win32Interop.SWP_NOOWNERZORDER |
            Win32Interop.SWP_NOREDRAW |
            Win32Interop.SWP_NOCOPYBITS |
            Win32Interop.SWP_SHOWWINDOW;

        const uint hideFlags =
            Win32Interop.SWP_NOMOVE |
            Win32Interop.SWP_NOSIZE |
            Win32Interop.SWP_NOZORDER |
            Win32Interop.SWP_NOOWNERZORDER |
            Win32Interop.SWP_NOREDRAW |
            Win32Interop.SWP_NOCOPYBITS |
            Win32Interop.SWP_NOACTIVATE |
            Win32Interop.SWP_HIDEWINDOW;

        if (useUnderlay && _underlayHwnd != 0)
        {
            if (_usingFallbackBlurHost)
            {
                SetFallbackUnderlayAlpha(0);
            }

            if (!_underlayVisible || boundsChanged)
            {
                _ = Win32Interop.SetWindowPos(
                    _underlayHwnd,
                    Win32Interop.HWND_TOPMOST,
                    hostBoundsPx.Left,
                    hostBoundsPx.Top,
                    hostBoundsPx.Width,
                    hostBoundsPx.Height,
                    showFlags);
                _underlayVisible = true;
                underlayRestacked = true;
            }
        }
        else if (_underlayVisible && _underlayHwnd != 0)
        {
            _ = Win32Interop.SetWindowPos(_underlayHwnd, 0, 0, 0, 0, 0, hideFlags);
            _underlayVisible = false;
            _lastFallbackUnderlayAlpha = 0;
        }

        // Position _hostHwnd at HWND_TOPMOST AFTER _underlayHwnd so thumbnails + glass sheen sit strictly above shadow & scrim
        if (_hostHwnd != 0 && (!_hostVisible || boundsChanged || underlayRestacked))
        {
            _ = Win32Interop.SetWindowPos(
                _hostHwnd,
                Win32Interop.HWND_TOPMOST,
                hostBoundsPx.Left,
                hostBoundsPx.Top,
                hostBoundsPx.Width,
                hostBoundsPx.Height,
                showFlags);
            _hostVisible = true;
        }
    }

    private void SetFallbackUnderlayAlpha(byte alpha)
    {
        if (!_usingFallbackBlurHost || _underlayHwnd == 0 || alpha == _lastFallbackUnderlayAlpha)
            return;

        _lastFallbackUnderlayAlpha = alpha;
        _ = Win32Interop.SetLayeredWindowAttributes(_underlayHwnd, 0, alpha, Win32Interop.LWA_ALPHA);
    }

    private void HideOverlays()
    {
        _dcomp?.ClearActiveVisuals();

        if (_hostVisible && _hostHwnd != 0)
        {
            _ = Win32Interop.SetWindowPos(
                _hostHwnd,
                0, 0, 0, 0, 0,
                Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER |
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_HIDEWINDOW);
            _hostVisible = false;
        }

        if (_underlayVisible && _underlayHwnd != 0)
        {
            if (_usingFallbackBlurHost)
            {
                SetFallbackUnderlayAlpha(0);
            }
            _ = Win32Interop.SetWindowPos(
                _underlayHwnd,
                0, 0, 0, 0, 0,
                Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER |
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_HIDEWINDOW);
            _underlayVisible = false;
        }
    }

    private void DestroyNativeOverlays()
    {
        _dcomp?.Dispose();
        _dcomp = null;

        if (_hostHwnd != 0)
        {
            _ = Win32Interop.DestroyWindow(_hostHwnd);
            _hostHwnd = 0;
        }
        if (_underlayHwnd != 0)
        {
            _ = Win32Interop.DestroyWindow(_underlayHwnd);
            _underlayHwnd = 0;
        }
        _hostVisible = false;
        _underlayVisible = false;
        _usingFallbackBlurHost = false;
    }

    private static void UnregisterAllThumbnails(List<LayerSpec> layers)
    {
        for (int i = 0; i < layers.Count; i++)
        {
            if (layers[i].ThumbnailId != 0)
            {
                _ = Win32Interop.DwmUnregisterThumbnail(layers[i].ThumbnailId);
                layers[i].ThumbnailId = 0;
            }
        }
    }

    private void CacheWindowBounds(nint hwnd, ScreenRect bounds)
    {
        if (bounds.Width <= 80 || bounds.Height <= 80)
            return;

        _boundsCache[hwnd] = new CachedBoundsEntry(bounds, DateTime.UtcNow);
        if (_boundsCache.Count <= MaxCachedBounds)
            return;

        var oldest = _boundsCache
            .OrderBy(kv => kv.Value.CapturedUtc)
            .Take(_boundsCache.Count - MaxCachedBounds)
            .Select(kv => kv.Key)
            .ToList();
        foreach (nint key in oldest)
        {
            _boundsCache.TryRemove(key, out _);
        }
    }

    private static bool TryGetVisibleFrameBounds(nint hwnd, out ScreenRect rect)
    {
        if (Win32Interop.DwmGetWindowAttribute(
                hwnd,
                Win32Interop.DWMWA_EXTENDED_FRAME_BOUNDS,
                out Win32Interop.RECT dwmRect,
                Marshal.SizeOf<Win32Interop.RECT>()) == 0 &&
            dwmRect.Width > 0 && dwmRect.Height > 0)
        {
            rect = new ScreenRect(dwmRect.Left, dwmRect.Top, dwmRect.Right, dwmRect.Bottom);
            return true;
        }

        if (Win32Interop.GetWindowRect(hwnd, out var r) && r.Width > 0 && r.Height > 0)
        {
            rect = new ScreenRect(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }

        rect = default;
        return false;
    }

    internal static ScreenRect ComputeExactRestoredBoundsFromPlacement(
        ScreenRect workspaceAdjustedNormalRect,
        Win32Interop.SIZE dwmSurfaceSize,
        int fallbackThickFrameBorderPx)
    {
        if (dwmSurfaceSize.cx > 80 &&
            dwmSurfaceSize.cy > 80 &&
            dwmSurfaceSize.cx <= workspaceAdjustedNormalRect.Width &&
            dwmSurfaceSize.cy <= workspaceAdjustedNormalRect.Height)
        {
            int borderX = Math.Max(0, (workspaceAdjustedNormalRect.Width - dwmSurfaceSize.cx) / 2);
            int left = workspaceAdjustedNormalRect.Left + borderX;
            int top = workspaceAdjustedNormalRect.Top;
            return new ScreenRect(left, top, left + dwmSurfaceSize.cx, top + dwmSurfaceSize.cy);
        }

        if (fallbackThickFrameBorderPx > 0 &&
            workspaceAdjustedNormalRect.Width > fallbackThickFrameBorderPx * 2 + 80 &&
            workspaceAdjustedNormalRect.Height > fallbackThickFrameBorderPx + 80)
        {
            return new ScreenRect(
                workspaceAdjustedNormalRect.Left + fallbackThickFrameBorderPx,
                workspaceAdjustedNormalRect.Top,
                workspaceAdjustedNormalRect.Right - fallbackThickFrameBorderPx,
                workspaceAdjustedNormalRect.Bottom - fallbackThickFrameBorderPx);
        }

        return workspaceAdjustedNormalRect;
    }

    private static ScreenRect ResolveRestoredBounds(
        nint hwnd,
        ScreenRect? cachedExactBounds,
        Win32Interop.SIZE dwmSurfaceSize,
        out bool restoresToMaximized)
    {
        restoresToMaximized = false;
        var wp = new Win32Interop.WINDOWPLACEMENT { length = Marshal.SizeOf<Win32Interop.WINDOWPLACEMENT>() };
        if (Win32Interop.GetWindowPlacement(hwnd, ref wp))
        {
            if ((wp.flags & Win32Interop.WPF_RESTORETOMAXIMIZED) != 0)
            {
                restoresToMaximized = true;
                var approx = cachedExactBounds ?? new ScreenRect(
                    wp.rcNormalPosition.Left,
                    wp.rcNormalPosition.Top,
                    wp.rcNormalPosition.Right,
                    wp.rcNormalPosition.Bottom);
                return GetMonitorWorkArea(hwnd, approx);
            }

            if (cachedExactBounds is { Width: > 80, Height: > 80 } exact)
            {
                return exact;
            }

            if (wp.rcNormalPosition.Width > 80 && wp.rcNormalPosition.Height > 80)
            {
                var raw = new ScreenRect(
                    wp.rcNormalPosition.Left,
                    wp.rcNormalPosition.Top,
                    wp.rcNormalPosition.Right,
                    wp.rcNormalPosition.Bottom);

                nint mon = Win32Interop.IsIconic(hwnd)
                    ? Win32Interop.MonitorFromPoint(
                        new Win32Interop.POINT { X = raw.CenterX, Y = raw.CenterY },
                        Win32Interop.MONITOR_DEFAULTTONEAREST)
                    : Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULTTONEAREST);

                var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
                if (Win32Interop.GetMonitorInfo(mon, ref mi))
                {
                    int dx = mi.rcWork.Left - mi.rcMonitor.Left;
                    int dy = mi.rcWork.Top - mi.rcMonitor.Top;
                    raw = new ScreenRect(raw.Left + dx, raw.Top + dy, raw.Right + dx, raw.Bottom + dy);
                }

                int fallbackBorder = 0;
                long style = Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_STYLE);
                if ((style & Win32Interop.WS_THICKFRAME) != 0)
                {
                    float dpiScale = Win32Interop.GetMonitorDpiScaleAtPoint(raw.CenterX, raw.CenterY);
                    uint dpi = (uint)Math.Clamp((int)Math.Round(96.0f * dpiScale), 96, 384);
                    fallbackBorder = Math.Max(0,
                        Win32Interop.GetSystemMetricsForDpi(Win32Interop.SM_CXSIZEFRAME, dpi) +
                        Win32Interop.GetSystemMetricsForDpi(Win32Interop.SM_CXPADDEDBORDER, dpi) - 1);
                }

                return ComputeExactRestoredBoundsFromPlacement(raw, dwmSurfaceSize, fallbackBorder);
            }
        }

        if (cachedExactBounds is { Width: > 80, Height: > 80 } fb)
            return fb;

        var work = GetMonitorWorkArea(hwnd, new ScreenRect(0, 0, 1920, 1040));
        return WindowTransitionMath.ComputeInsetRect(work, 0.74);
    }

    private static nint ResolveMonitor(nint hwnd, ScreenRect hintRect)
    {
        bool preferHint = hintRect.Width > 0 && hintRect.Height > 0 &&
                          (hwnd == 0 || Win32Interop.IsIconic(hwnd));
        if (preferHint)
        {
            nint byHint = Win32Interop.MonitorFromPoint(
                new Win32Interop.POINT { X = hintRect.CenterX, Y = hintRect.CenterY },
                Win32Interop.MONITOR_DEFAULTTONEAREST);
            if (byHint != 0) return byHint;
        }

        nint monitor = hwnd != 0
            ? Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULTTONEAREST)
            : 0;
        if (monitor == 0 && hintRect.Width > 0 && hintRect.Height > 0)
        {
            monitor = Win32Interop.MonitorFromPoint(
                new Win32Interop.POINT { X = hintRect.CenterX, Y = hintRect.CenterY },
                Win32Interop.MONITOR_DEFAULTTONEAREST);
        }
        return monitor;
    }

    private static ScreenRect GetMonitorWorkArea(nint hwnd, ScreenRect hintRect)
    {
        nint monitor = ResolveMonitor(hwnd, hintRect);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (monitor != 0 && Win32Interop.GetMonitorInfo(monitor, ref mi))
        {
            return new ScreenRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
        }
        return new ScreenRect(0, 0, 1920, 1040);
    }

    private static ScreenRect GetMonitorBounds(nint hwnd, ScreenRect hintRect)
    {
        nint monitor = ResolveMonitor(hwnd, hintRect);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (monitor != 0 && Win32Interop.GetMonitorInfo(monitor, ref mi))
        {
            return new ScreenRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
        }
        return new ScreenRect(0, 0, 1920, 1080);
    }

    private static void SetDwmTransitionsDisabled(IReadOnlyList<nint> hwnds, bool disabled)
    {
        int val = disabled ? 1 : 0;
        for (int i = 0; i < hwnds.Count; i++)
        {
            nint hwnd = hwnds[i];
            if (hwnd != 0 && Win32Interop.IsWindow(hwnd))
            {
                _ = Win32Interop.DwmSetWindowAttribute(
                    hwnd,
                    Win32Interop.DWMWA_TRANSITIONS_FORCEDISABLED,
                    ref val,
                    sizeof(int));
            }
        }
    }

    private static void LogTransitionAsync(string line)
    {
        _ = ThreadPool.UnsafeQueueUserWorkItem(static state =>
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "SmoothSwipe");
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "transition.log");
                var fi = new System.IO.FileInfo(path);
                if (fi.Exists && fi.Length > 256 * 1024)
                    fi.Delete();
                System.IO.File.AppendAllText(path, (string)state! + Environment.NewLine);
            }
            catch
            {
                // Ignore diagnostic log I/O errors
            }
        }, line);
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_threadLock)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _latestGeneration);
            _wakeEvent?.Set();
            thread = _renderThread;
            if (thread is null)
            {
                _wakeEvent?.Dispose();
                _wakeEvent = null;
            }
        }

        if (thread is not null && thread.IsAlive)
        {
            _ = thread.Join(500);
        }

        lock (_threadLock)
        {
            if (_renderThread is null || !_renderThread.IsAlive)
            {
                _wakeEvent?.Dispose();
                _wakeEvent = null;
            }
        }

        _warmupDone.Dispose();

        while (_requestQueue.TryDequeue(out var leftover))
        {
            if (leftover.SuppressedDwmHwnds.Count > 0)
            {
                SetDwmTransitionsDisabled(leftover.SuppressedDwmHwnds, false);
            }
        }
    }

    /// <summary>
    /// Zero-allocation DirectComposition GPU chrome engine driving WS_EX_NOREDIRECTIONBITMAP
    /// underlay (cinema backdrop vignette, preview stage recess, SDF dual-Gaussian elevation shadow)
    /// and host overlay (rounded-corner-clipped 1px specular glass rim &amp; diagonal studio glass sheen).
    /// </summary>
    private sealed class DCompVisualEngine : IDisposable
    {
        private const int D3D_DRIVER_TYPE_HARDWARE = 1;
        private const int D3D_DRIVER_TYPE_WARP = 2;
        private const uint D3D11_CREATE_DEVICE_SINGLETHREADED = 0x1;
        private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
        private const uint D3D11_SDK_VERSION = 7;
        private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
        private const uint DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

        private const int ScrimTexSize = 8;
        private const int ShadowTexSize = 384;
        private const float ShadowInnerLeft = 24.0f;
        private const float ShadowInnerTop = 22.0f;
        private const float ShadowInnerWidth = 336.0f;  // 24..360
        private const float ShadowInnerHeight = 332.0f; // 22..354 (leaves 30px bottom elevation margin)
        private const float ShadowInnerRadius = 3.5f;

        private const int RimTexWidth = 256;
        private const int RimTexHeight = 32;
        private const int SheenTexSize = 256;

        private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        private static readonly Guid IidDCompDesktopDevice = new("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
        private static readonly Guid IidD3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D_MATRIX_3X2_F
        {
            public float M11, M12, M21, M22, Dx, Dy;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_BOX
        {
            public uint Left, Top, Front, Right, Bottom, Back;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CommitDelegate(nint device);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateObjectDelegate(nint device, out nint obj);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateSurfaceDelegate(nint device, uint width, uint height, uint pixelFormat, uint alphaMode, out nint surface);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTargetForHwndDelegate(nint device, nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out nint target);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetPointerDelegate(nint self, nint ptr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetFloatDelegate(nint self, float value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetIntDelegate(nint self, int value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetMatrixDelegate(nint matrixTransform, ref D2D_MATRIX_3X2_F matrix);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AddVisualDelegate(nint parentVisual, nint childVisual, [MarshalAs(UnmanagedType.Bool)] bool insertAbove, nint referenceVisual);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int RemoveAllVisualsDelegate(nint visual);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SurfaceBeginDrawDelegate(nint surface, nint updateRect, ref Guid iid, out nint updateObject, out Win32Interop.POINT updateOffset);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SurfaceEndDrawDelegate(nint surface);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UpdateSubresourceDelegate(nint context, nint resource, uint dstSubresource, ref D3D11_BOX dstBox, nint srcData, uint srcRowPitch, uint srcDepthPitch);

        private sealed class LayerVisualSlot
        {
            public nint ShadowVisual;
            public nint ShadowTransform;
            public nint ShadowEffect;

            public nint ChromeRootVisual;
            public nint ChromeClip;

            public nint SheenVisual;
            public nint SheenTransform;
            public nint SheenEffect;

            public nint RimVisual;
            public nint RimTransform;
            public nint RimEffect;

            public bool IsVisible;
        }

        private nint _d3dDevice;
        private nint _d3dContext;
        private nint _dxgiDevice;
        private nint _dcompDevice;

        private nint _underlayTarget;
        private nint _hostTopTarget;
        private nint _underlayRootVisual;
        private nint _hostTopRootVisual;

        // Shared pre-baked GPU surfaces
        private nint _scrimSurface;
        private nint _stageSurface;
        private nint _shadowSurface;
        private nint _rimSurface;
        private nint _sheenSurface;

        // Backdrop scrim & preview stage recess nodes on _underlayRootVisual
        private nint _backdropVisual;
        private nint _backdropTransform;
        private nint _backdropEffect;
        private bool _backdropAttached;

        private nint _stageVisual;
        private nint _stageTransform;
        private nint _stageEffect;
        private nint _stageClip;
        private bool _stageAttached;

        private readonly List<LayerVisualSlot> _slots = new(4);
        private bool _anyActiveVisuals;

        // Cached vtable delegates (resolved once at device creation)
        private readonly CommitDelegate _commit;
        private readonly CreateObjectDelegate _createVisual;
        private readonly CreateSurfaceDelegate _createSurface;
        private readonly CreateObjectDelegate _createMatrixTransform;
        private readonly CreateObjectDelegate _createEffectGroup;
        private readonly CreateObjectDelegate _createRectangleClip;
        private readonly CreateTargetForHwndDelegate _createTargetForHwnd;
        private readonly UpdateSubresourceDelegate _updateSubresource;

        private SetPointerDelegate? _targetSetRoot;
        private SetPointerDelegate? _visSetTransform;
        private SetPointerDelegate? _visSetEffect;
        private SetIntDelegate? _visSetInterpMode;
        private SetIntDelegate? _visSetBorderMode;
        private SetPointerDelegate? _visSetClip;
        private SetPointerDelegate? _visSetContent;
        private AddVisualDelegate? _visAddVisual;
        private SetPointerDelegate? _visRemoveVisual;
        private RemoveAllVisualsDelegate? _visRemoveAll;

        private SetMatrixDelegate? _matSetMatrix;
        private SetFloatDelegate? _effSetOpacity;

        private SetFloatDelegate? _clipSetLeft;
        private SetFloatDelegate? _clipSetTop;
        private SetFloatDelegate? _clipSetRight;
        private SetFloatDelegate? _clipSetBottom;
        private SetFloatDelegate? _clipSetTlX;
        private SetFloatDelegate? _clipSetTlY;
        private SetFloatDelegate? _clipSetTrX;
        private SetFloatDelegate? _clipSetTrY;
        private SetFloatDelegate? _clipSetBlX;
        private SetFloatDelegate? _clipSetBlY;
        private SetFloatDelegate? _clipSetBrX;
        private SetFloatDelegate? _clipSetBrY;

        public bool IsFaulted { get; private set; }

        private DCompVisualEngine(
            nint d3dDevice,
            nint d3dContext,
            nint dxgiDevice,
            nint dcompDevice)
        {
            _d3dDevice = d3dDevice;
            _d3dContext = d3dContext;
            _dxgiDevice = dxgiDevice;
            _dcompDevice = dcompDevice;

            nint devVtbl = Marshal.ReadIntPtr(dcompDevice);
            _commit = GetVtableDelegate<CommitDelegate>(devVtbl, 3);
            _createVisual = GetVtableDelegate<CreateObjectDelegate>(devVtbl, 6);
            _createSurface = GetVtableDelegate<CreateSurfaceDelegate>(devVtbl, 8);
            _createMatrixTransform = GetVtableDelegate<CreateObjectDelegate>(devVtbl, 14);
            _createEffectGroup = GetVtableDelegate<CreateObjectDelegate>(devVtbl, 21);
            _createRectangleClip = GetVtableDelegate<CreateObjectDelegate>(devVtbl, 22);
            _createTargetForHwnd = GetVtableDelegate<CreateTargetForHwndDelegate>(devVtbl, 24);

            nint ctxVtbl = Marshal.ReadIntPtr(d3dContext);
            _updateSubresource = GetVtableDelegate<UpdateSubresourceDelegate>(ctxVtbl, 48);
        }

        private static T GetVtableDelegate<T>(nint vtbl, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtbl, slot * nint.Size));

        public static DCompVisualEngine? TryCreate(nint underlayHwnd, nint hostHwnd)
        {
            const uint flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_SINGLETHREADED;
            int hr = Win32Interop.D3D11CreateDevice(
                0, D3D_DRIVER_TYPE_HARDWARE, 0, flags, 0, 0, D3D11_SDK_VERSION,
                out nint d3dDev, out _, out nint d3dCtx);

            if (hr != 0 || d3dDev == 0)
            {
                hr = Win32Interop.D3D11CreateDevice(
                    0, D3D_DRIVER_TYPE_WARP, 0, flags, 0, 0, D3D11_SDK_VERSION,
                    out d3dDev, out _, out d3dCtx);
            }

            if (hr != 0 || d3dDev == 0 || d3dCtx == 0)
            {
                ReleaseCom(ref d3dCtx);
                ReleaseCom(ref d3dDev);
                return null;
            }

            Guid iidDxgi = IidDxgiDevice;
            if (Marshal.QueryInterface(d3dDev, ref iidDxgi, out nint dxgiDev) != 0 || dxgiDev == 0)
            {
                ReleaseCom(ref d3dCtx);
                ReleaseCom(ref d3dDev);
                return null;
            }

            Guid iidDesktop = IidDCompDesktopDevice;
            if (Win32Interop.DCompositionCreateDevice2(dxgiDev, ref iidDesktop, out nint dcompDev) != 0 || dcompDev == 0)
            {
                ReleaseCom(ref dxgiDev);
                ReleaseCom(ref d3dCtx);
                ReleaseCom(ref d3dDev);
                return null;
            }

            var engine = new DCompVisualEngine(d3dDev, d3dCtx, dxgiDev, dcompDev);
            if (!engine.InitializeTreeAndAssets(underlayHwnd, hostHwnd))
            {
                engine.Dispose();
                return null;
            }

            return engine;
        }

        private bool InitializeTreeAndAssets(nint underlayHwnd, nint hostHwnd)
        {
            if (_createTargetForHwnd(_dcompDevice, underlayHwnd, false, out _underlayTarget) != 0 || _underlayTarget == 0)
                return false;
            if (_createTargetForHwnd(_dcompDevice, hostHwnd, true, out _hostTopTarget) != 0 || _hostTopTarget == 0)
                return false;

            if (_createVisual(_dcompDevice, out _underlayRootVisual) != 0 || _underlayRootVisual == 0)
                return false;
            if (_createVisual(_dcompDevice, out _hostTopRootVisual) != 0 || _hostTopRootVisual == 0)
                return false;

            // Bind per-interface vtable slots once from live COM instances
            nint tgtVtbl = Marshal.ReadIntPtr(_underlayTarget);
            _targetSetRoot = GetVtableDelegate<SetPointerDelegate>(tgtVtbl, 3);

            nint visVtbl = Marshal.ReadIntPtr(_underlayRootVisual);
            _visSetTransform = GetVtableDelegate<SetPointerDelegate>(visVtbl, 7);
            _visSetEffect = GetVtableDelegate<SetPointerDelegate>(visVtbl, 10);
            _visSetInterpMode = GetVtableDelegate<SetIntDelegate>(visVtbl, 11);
            _visSetBorderMode = GetVtableDelegate<SetIntDelegate>(visVtbl, 12);
            _visSetClip = GetVtableDelegate<SetPointerDelegate>(visVtbl, 13);
            _visSetContent = GetVtableDelegate<SetPointerDelegate>(visVtbl, 15);
            _visAddVisual = GetVtableDelegate<AddVisualDelegate>(visVtbl, 16);
            _visRemoveVisual = GetVtableDelegate<SetPointerDelegate>(visVtbl, 17);
            _visRemoveAll = GetVtableDelegate<RemoveAllVisualsDelegate>(visVtbl, 18);

            // Create backdrop & preview stage nodes
            if (!CreateTransformAndEffect(out _backdropTransform, out _backdropEffect) ||
                _createVisual(_dcompDevice, out _backdropVisual) != 0)
                return false;

            if (!CreateTransformAndEffect(out _stageTransform, out _stageEffect) ||
                _createRectangleClip(_dcompDevice, out _stageClip) != 0 ||
                _createVisual(_dcompDevice, out _stageVisual) != 0)
                return false;

            // Bind matrix, effect, and clip vtables
            _matSetMatrix = GetVtableDelegate<SetMatrixDelegate>(Marshal.ReadIntPtr(_backdropTransform), 3);
            _effSetOpacity = GetVtableDelegate<SetFloatDelegate>(Marshal.ReadIntPtr(_backdropEffect), 4);

            nint clipVtbl = Marshal.ReadIntPtr(_stageClip);
            _clipSetLeft = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 4);
            _clipSetTop = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 6);
            _clipSetRight = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 8);
            _clipSetBottom = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 10);
            _clipSetTlX = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 12);
            _clipSetTlY = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 14);
            _clipSetTrX = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 16);
            _clipSetTrY = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 18);
            _clipSetBlX = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 20);
            _clipSetBlY = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 22);
            _clipSetBrX = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 24);
            _clipSetBrY = GetVtableDelegate<SetFloatDelegate>(clipVtbl, 26);

            // Bake procedural Studio Glass & SDF Shadow GPU surfaces once
            _scrimSurface = CreateAndUploadSurface(ScrimTexSize, ScrimTexSize, BuildSolidBgra(ScrimTexSize, ScrimTexSize, r: 8, g: 10, b: 16));
            _stageSurface = CreateAndUploadSurface(ScrimTexSize, ScrimTexSize, BuildSolidBgra(ScrimTexSize, ScrimTexSize, r: 18, g: 22, b: 31));
            _shadowSurface = CreateAndUploadSurface(ShadowTexSize, ShadowTexSize, BuildSdfShadowTexture());
            _rimSurface = CreateAndUploadSurface(RimTexWidth, RimTexHeight, BuildSpecularRimTexture());
            _sheenSurface = CreateAndUploadSurface(SheenTexSize, SheenTexSize, BuildDiagonalSheenTexture());

            if (_scrimSurface == 0 || _stageSurface == 0 || _shadowSurface == 0 || _rimSurface == 0 || _sheenSurface == 0)
                return false;

            _ = _visSetContent!(_backdropVisual, _scrimSurface);
            _ = _visSetTransform!(_backdropVisual, _backdropTransform);
            _ = _visSetEffect!(_backdropVisual, _backdropEffect);

            _ = _visSetContent(_stageVisual, _stageSurface);
            _ = _visSetTransform(_stageVisual, _stageTransform);
            _ = _visSetEffect(_stageVisual, _stageEffect);
            _ = _visSetClip!(_stageVisual, _stageClip);
            _ = _visSetBorderMode!(_stageVisual, 1); // DCOMPOSITION_BORDER_MODE_SOFT (antialiased rounded clip)

            if (_targetSetRoot(_underlayTarget, _underlayRootVisual) != 0)
                return false;
            if (_targetSetRoot(_hostTopTarget, _hostTopRootVisual) != 0)
                return false;

            // Pre-allocate 2 layer slots (covers single window + split-screen pairs with zero runtime allocations)
            _ = EnsureSlotCapacity(2);

            return _commit(_dcompDevice) == 0;
        }

        private bool CreateTransformAndEffect(out nint matrixTransform, out nint effectGroup)
        {
            effectGroup = 0;
            if (_createMatrixTransform(_dcompDevice, out matrixTransform) != 0 || matrixTransform == 0)
                return false;
            if (_createEffectGroup(_dcompDevice, out effectGroup) != 0 || effectGroup == 0)
                return false;
            return true;
        }

        private bool EnsureSlotCapacity(int needed)
        {
            while (_slots.Count < needed)
            {
                var slot = new LayerVisualSlot();
                if (_createVisual(_dcompDevice, out slot.ShadowVisual) != 0 ||
                    !CreateTransformAndEffect(out slot.ShadowTransform, out slot.ShadowEffect) ||
                    _createVisual(_dcompDevice, out slot.ChromeRootVisual) != 0 ||
                    _createRectangleClip(_dcompDevice, out slot.ChromeClip) != 0 ||
                    _createVisual(_dcompDevice, out slot.SheenVisual) != 0 ||
                    !CreateTransformAndEffect(out slot.SheenTransform, out slot.SheenEffect) ||
                    _createVisual(_dcompDevice, out slot.RimVisual) != 0 ||
                    !CreateTransformAndEffect(out slot.RimTransform, out slot.RimEffect))
                {
                    DestroySlot(slot);
                    return false;
                }

                // Linear bilinear filtering (1) + soft antialiased rounded clip borders (1)
                _ = _visSetContent!(slot.ShadowVisual, _shadowSurface);
                _ = _visSetTransform!(slot.ShadowVisual, slot.ShadowTransform);
                _ = _visSetEffect!(slot.ShadowVisual, slot.ShadowEffect);
                _ = _visSetInterpMode!(slot.ShadowVisual, 1);

                _ = _visSetClip!(slot.ChromeRootVisual, slot.ChromeClip);
                _ = _visSetBorderMode!(slot.ChromeRootVisual, 1);

                _ = _visSetContent(slot.SheenVisual, _sheenSurface);
                _ = _visSetTransform(slot.SheenVisual, slot.SheenTransform);
                _ = _visSetEffect(slot.SheenVisual, slot.SheenEffect);
                _ = _visSetInterpMode(slot.SheenVisual, 1);

                _ = _visSetContent(slot.RimVisual, _rimSurface);
                _ = _visSetTransform(slot.RimVisual, slot.RimTransform);
                _ = _visSetEffect(slot.RimVisual, slot.RimEffect);
                _ = _visSetInterpMode(slot.RimVisual, 1);

                // Sheen below 1px specular rim inside rounded-clipped ChromeRootVisual
                _ = _visAddVisual!(slot.ChromeRootVisual, slot.SheenVisual, true, 0);
                _ = _visAddVisual(slot.ChromeRootVisual, slot.RimVisual, true, 0);

                _slots.Add(slot);
            }
            return true;
        }

        public void UpdateFrame(
            ScreenRect hostBoundsPx,
            float dpiScale,
            List<RenderedLayerVisual> layers,
            float backdropOpacity,
            StageMaskVisual? stageMask)
        {
            if (IsFaulted || _dcompDevice == 0)
                return;

            // 1. Backdrop cinema scrim
            bool showBackdrop = backdropOpacity > 0.003f;
            if (showBackdrop)
            {
                var mat = new D2D_MATRIX_3X2_F
                {
                    M11 = Math.Max(1.0f, hostBoundsPx.Width) / ScrimTexSize,
                    M22 = Math.Max(1.0f, hostBoundsPx.Height) / ScrimTexSize
                };
                _ = _matSetMatrix!(_backdropTransform, ref mat);
                _ = _effSetOpacity!(_backdropEffect, Math.Clamp(backdropOpacity, 0.0f, 0.85f));
                if (!_backdropAttached)
                {
                    _ = _visAddVisual!(_underlayRootVisual, _backdropVisual, false, 0);
                    _backdropAttached = true;
                }
            }
            else if (_backdropAttached)
            {
                _ = _visRemoveVisual!(_underlayRootVisual, _backdropVisual);
                _backdropAttached = false;
            }

            // 2. Preview dark Mica stage recess card (masks stationary SettingsWindow cleanly without full-screen blackout)
            bool showStage = stageMask is { Opacity: > 0.004f };
            if (showStage)
            {
                var sm = stageMask!.Value;
                float sLeft = sm.BoundsPx.Left - hostBoundsPx.Left;
                float sTop = sm.BoundsPx.Top - hostBoundsPx.Top;
                float sRight = sm.BoundsPx.Right - hostBoundsPx.Left;
                float sBottom = sm.BoundsPx.Bottom - hostBoundsPx.Top;
                float sw = Math.Max(1.0f, sRight - sLeft);
                float sh = Math.Max(1.0f, sBottom - sTop);

                SetRoundedClip(_stageClip, sLeft, sTop, sRight, sBottom, sm.CornerRadiusPx);
                var mat = new D2D_MATRIX_3X2_F
                {
                    M11 = (sw + 4.0f) / ScrimTexSize,
                    M22 = (sh + 4.0f) / ScrimTexSize,
                    Dx = sLeft - 2.0f,
                    Dy = sTop - 2.0f
                };
                _ = _matSetMatrix!(_stageTransform, ref mat);
                _ = _effSetOpacity!(_stageEffect, Math.Clamp(sm.Opacity, 0.0f, 0.98f));

                if (!_stageAttached)
                {
                    if (_backdropAttached)
                        _ = _visAddVisual!(_underlayRootVisual, _stageVisual, true, _backdropVisual);
                    else
                        _ = _visAddVisual!(_underlayRootVisual, _stageVisual, false, 0);
                    _stageAttached = true;
                }
            }
            else if (_stageAttached)
            {
                _ = _visRemoveVisual!(_underlayRootVisual, _stageVisual);
                _stageAttached = false;
            }

            // 3. Per-window SDF ambient elevation shadow + rounded-clipped specular rim + diagonal glass sheen
            _ = EnsureSlotCapacity(layers.Count);
            int usableCount = Math.Min(layers.Count, _slots.Count);

            for (int i = 0; i < usableCount; i++)
            {
                var lv = layers[i];
                var slot = _slots[i];

                float left = lv.Bounds.Left - hostBoundsPx.Left;
                float top = lv.Bounds.Top - hostBoundsPx.Top;
                float right = lv.Bounds.Right - hostBoundsPx.Left;
                float bottom = lv.Bounds.Bottom - hostBoundsPx.Top;
                float w = Math.Max(1.0f, right - left);
                float h = Math.Max(1.0f, bottom - top);
                float radiusPx = Math.Clamp(lv.CornerRadiusDip * dpiScale, 0.0f, Math.Min(w, h) * 0.45f);

                bool hasAnyLayerChrome = lv.ShadowOpacity > 0.004f || lv.RimOpacity > 0.004f || lv.SheenOpacity > 0.004f;
                if (!hasAnyLayerChrome)
                {
                    if (slot.IsVisible)
                    {
                        _ = _visRemoveVisual!(_underlayRootVisual, slot.ShadowVisual);
                        _ = _visRemoveVisual(_hostTopRootVisual, slot.ChromeRootVisual);
                        slot.IsVisible = false;
                    }
                    continue;
                }

                // Shadow alignment: inner cutout [32..480, 28..472] maps 1:1 onto [left..right, top..bottom]
                float shadowScaleX = w / ShadowInnerWidth;
                float shadowScaleY = h / ShadowInnerHeight;
                float tiltOffsetX = lv.TiltDegrees * 2.4f * dpiScale;
                float tiltOffsetY = MathF.Abs(lv.TiltDegrees) * 1.8f * dpiScale;
                var shadowMat = new D2D_MATRIX_3X2_F
                {
                    M11 = shadowScaleX,
                    M22 = shadowScaleY,
                    Dx = left - ShadowInnerLeft * shadowScaleX + tiltOffsetX,
                    Dy = top - ShadowInnerTop * shadowScaleY + 3.5f * dpiScale + tiltOffsetY
                };
                _ = _matSetMatrix!(slot.ShadowTransform, ref shadowMat);
                _ = _effSetOpacity!(slot.ShadowEffect, Math.Clamp(lv.ShadowOpacity, 0.0f, 1.0f));

                // Rounded window clip for top specular rim & diagonal studio sheen
                SetRoundedClip(slot.ChromeClip, left, top, right, bottom, radiusPx);

                var rimMat = new D2D_MATRIX_3X2_F
                {
                    M11 = w / RimTexWidth,
                    M22 = Math.Max(0.85f, dpiScale * 0.9f),
                    Dx = left,
                    Dy = top
                };
                _ = _matSetMatrix(slot.RimTransform, ref rimMat);
                _ = _effSetOpacity(slot.RimEffect, Math.Clamp(lv.RimOpacity, 0.0f, 1.0f));

                float bandWidth = Math.Max(64.0f, w * 0.92f);
                float sweepX = (left - bandWidth * 0.85f) + (w + bandWidth * 0.70f) * Math.Clamp(lv.SheenProgress, 0.0f, 1.0f);
                var sheenMat = new D2D_MATRIX_3X2_F
                {
                    M11 = bandWidth / SheenTexSize,
                    M22 = h / SheenTexSize,
                    Dx = sweepX,
                    Dy = top
                };
                _ = _matSetMatrix(slot.SheenTransform, ref sheenMat);
                _ = _effSetOpacity(slot.SheenEffect, Math.Clamp(lv.SheenOpacity, 0.0f, 1.0f));

                if (!slot.IsVisible)
                {
                    _ = _visAddVisual!(_underlayRootVisual, slot.ShadowVisual, true, 0);
                    _ = _visAddVisual(_hostTopRootVisual, slot.ChromeRootVisual, true, 0);
                    slot.IsVisible = true;
                }
            }

            for (int i = usableCount; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                if (slot.IsVisible)
                {
                    _ = _visRemoveVisual!(_underlayRootVisual, slot.ShadowVisual);
                    _ = _visRemoveVisual(_hostTopRootVisual, slot.ChromeRootVisual);
                    slot.IsVisible = false;
                }
            }

            _anyActiveVisuals = showBackdrop || showStage || usableCount > 0;
            if (_commit(_dcompDevice) < 0)
            {
                IsFaulted = true;
            }
        }

        public void ClearActiveVisuals()
        {
            if (!_anyActiveVisuals || IsFaulted || _dcompDevice == 0)
                return;

            _ = _visRemoveAll!(_underlayRootVisual);
            _ = _visRemoveAll(_hostTopRootVisual);
            _backdropAttached = false;
            _stageAttached = false;
            for (int i = 0; i < _slots.Count; i++)
            {
                _slots[i].IsVisible = false;
            }
            _anyActiveVisuals = false;
            if (_commit(_dcompDevice) < 0)
            {
                IsFaulted = true;
            }
        }

        private void SetRoundedClip(nint clip, float left, float top, float right, float bottom, float radius)
        {
            _ = _clipSetLeft!(clip, left);
            _ = _clipSetTop!(clip, top);
            _ = _clipSetRight!(clip, right);
            _ = _clipSetBottom!(clip, bottom);
            _ = _clipSetTlX!(clip, radius);
            _ = _clipSetTlY!(clip, radius);
            _ = _clipSetTrX!(clip, radius);
            _ = _clipSetTrY!(clip, radius);
            _ = _clipSetBlX!(clip, radius);
            _ = _clipSetBlY!(clip, radius);
            _ = _clipSetBrX!(clip, radius);
            _ = _clipSetBrY!(clip, radius);
        }

        private nint CreateAndUploadSurface(int width, int height, uint[] premulBgraPixels)
        {
            if (_createSurface(_dcompDevice, (uint)width, (uint)height, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_ALPHA_MODE_PREMULTIPLIED, out nint surf) != 0 || surf == 0)
                return 0;

            nint surfVtbl = Marshal.ReadIntPtr(surf);
            var beginDraw = GetVtableDelegate<SurfaceBeginDrawDelegate>(surfVtbl, 3);
            var endDraw = GetVtableDelegate<SurfaceEndDrawDelegate>(surfVtbl, 4);

            Guid iidTex = IidD3D11Texture2D;
            if (beginDraw(surf, 0, ref iidTex, out nint tex2d, out var offset) != 0 || tex2d == 0)
            {
                ReleaseCom(ref surf);
                return 0;
            }

            GCHandle pin = GCHandle.Alloc(premulBgraPixels, GCHandleType.Pinned);
            try
            {
                var box = new D3D11_BOX
                {
                    Left = (uint)offset.X,
                    Top = (uint)offset.Y,
                    Front = 0,
                    Right = (uint)(offset.X + width),
                    Bottom = (uint)(offset.Y + height),
                    Back = 1
                };
                _updateSubresource(_d3dContext, tex2d, 0, ref box, pin.AddrOfPinnedObject(), (uint)(width * 4), 0);
            }
            finally
            {
                pin.Free();
                ReleaseCom(ref tex2d);
            }

            if (endDraw(surf) != 0)
            {
                ReleaseCom(ref surf);
                return 0;
            }

            return surf;
        }

        private static uint PackPremulBgra(byte r, byte g, byte b, float alpha01)
        {
            float a = Math.Clamp(alpha01, 0.0f, 1.0f);
            uint ab = (uint)Math.Clamp((int)MathF.Round(a * 255.0f), 0, 255);
            uint rb = (uint)Math.Clamp((int)MathF.Round(r * a), 0, (int)ab);
            uint gb = (uint)Math.Clamp((int)MathF.Round(g * a), 0, (int)ab);
            uint bb = (uint)Math.Clamp((int)MathF.Round(b * a), 0, (int)ab);
            return (ab << 24) | (rb << 16) | (gb << 8) | bb;
        }

        private static uint[] BuildSolidBgra(int w, int h, byte r, byte g, byte b)
        {
            uint px = PackPremulBgra(r, g, b, 1.0f);
            uint[] buf = new uint[w * h];
            Array.Fill(buf, px);
            return buf;
        }

        /// <summary>
        /// Builds a 256x256 dual-Gaussian SDF elevation shadow with interior alpha cutout so fading/dissolving
        /// windows never appear darkened from underneath while grounded opaque windows cast a rich ambient halo.
        /// </summary>
        private static uint[] BuildSdfShadowTexture()
        {
            uint[] pixels = new uint[ShadowTexSize * ShadowTexSize];
            float cx = ShadowInnerLeft + ShadowInnerWidth * 0.5f;
            float cy = ShadowInnerTop + ShadowInnerHeight * 0.5f;
            float hx = ShadowInnerWidth * 0.5f - ShadowInnerRadius;
            float hy = ShadowInnerHeight * 0.5f - ShadowInnerRadius;

            for (int y = 0; y < ShadowTexSize; y++)
            {
                // Softly fade to exact 0 at outer texture edges so clamping never shows a hard boundary
                float edgeY = Math.Min(y / 6.0f, (ShadowTexSize - 1 - y) / 6.0f);
                float edgeMaskY = Math.Clamp(edgeY, 0.0f, 1.0f);
                float dy = MathF.Abs((y + 0.5f) - cy) - hy;
                float bottomBias = y > cy ? 1.08f : 0.88f;

                int row = y * ShadowTexSize;
                for (int x = 0; x < ShadowTexSize; x++)
                {
                    float edgeX = Math.Min(x / 6.0f, (ShadowTexSize - 1 - x) / 6.0f);
                    float edgeMask = Math.Min(edgeMaskY, Math.Clamp(edgeX, 0.0f, 1.0f));
                    if (edgeMask <= 0.001f)
                        continue;

                    float dx = MathF.Abs((x + 0.5f) - cx) - hx;
                    float ox = MathF.Max(dx, 0.0f);
                    float oy = MathF.Max(dy, 0.0f);
                    float outsideDist = MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(dx, dy), 0.0f) - ShadowInnerRadius;

                    float alpha;
                    if (outsideDist < 0.0f)
                    {
                        // Interior cutout: taper smoothly to 0 within 1.2 texels inside the window boundary
                        float tIn = Math.Clamp(1.0f + outsideDist / 1.2f, 0.0f, 1.0f);
                        alpha = tIn * tIn * 0.58f;
                    }
                    else
                    {
                        // Contact umbra + wide ambient penumbra
                        float umbra = MathF.Exp(-(outsideDist * outsideDist) / (2.0f * 3.4f * 3.4f));
                        float penumbra = MathF.Exp(-(outsideDist * outsideDist) / (2.0f * 9.8f * 9.8f));
                        alpha = (0.56f * umbra + 0.44f * penumbra) * bottomBias;
                    }

                    alpha = Math.Clamp(alpha * edgeMask, 0.0f, 0.92f);
                    if (alpha > 0.002f)
                    {
                        pixels[row + x] = PackPremulBgra(4, 7, 14, alpha);
                    }
                }
            }
            return pixels;
        }

        private static uint[] BuildSpecularRimTexture()
        {
            uint[] pixels = new uint[RimTexWidth * RimTexHeight];
            for (int y = 0; y < RimTexHeight; y++)
            {
                float vAlpha = y switch
                {
                    0 => 0.94f,
                    1 => 0.44f,
                    _ => 0.16f * MathF.Exp(-(y - 2) / 4.2f)
                };
                if (vAlpha <= 0.003f)
                    continue;

                int row = y * RimTexWidth;
                for (int x = 0; x < RimTexWidth; x++)
                {
                    float u = (x + 0.5f) / RimTexWidth;
                    float dome = 0.58f + 0.42f * MathF.Sin(MathF.PI * u);
                    pixels[row + x] = PackPremulBgra(236, 247, 255, vAlpha * dome);
                }
            }
            return pixels;
        }

        private static uint[] BuildDiagonalSheenTexture()
        {
            uint[] pixels = new uint[SheenTexSize * SheenTexSize];
            for (int y = 0; y < SheenTexSize; y++)
            {
                float v = (y + 0.5f) / SheenTexSize;
                float vFade = 1.0f - 0.35f * v;
                int row = y * SheenTexSize;

                for (int x = 0; x < SheenTexSize; x++)
                {
                    float u = (x + 0.5f) / SheenTexSize;
                    // Diagonal coordinate tilted ~32 degrees across the sweeping quad
                    float diag = (u - 0.5f) + (v - 0.5f) * 0.52f;
                    float norm = Math.Clamp(1.0f - MathF.Abs(diag) / 0.34f, 0.0f, 1.0f);
                    if (norm <= 0.001f)
                        continue;

                    // Raised-cosine studio light band + crisp specular core
                    float softBand = 0.5f - 0.5f * MathF.Cos(MathF.PI * norm);
                    float core = MathF.Pow(softBand, 3.2f);
                    float alpha = (0.48f * softBand + 0.52f * core) * vFade;
                    pixels[row + x] = PackPremulBgra(232, 245, 255, alpha);
                }
            }
            return pixels;
        }

        private void DestroySlot(LayerVisualSlot slot)
        {
            ReleaseCom(ref slot.RimEffect);
            ReleaseCom(ref slot.RimTransform);
            ReleaseCom(ref slot.RimVisual);
            ReleaseCom(ref slot.SheenEffect);
            ReleaseCom(ref slot.SheenTransform);
            ReleaseCom(ref slot.SheenVisual);
            ReleaseCom(ref slot.ChromeClip);
            ReleaseCom(ref slot.ChromeRootVisual);
            ReleaseCom(ref slot.ShadowEffect);
            ReleaseCom(ref slot.ShadowTransform);
            ReleaseCom(ref slot.ShadowVisual);
        }

        private static void ReleaseCom(ref nint ptr)
        {
            if (ptr != 0)
            {
                _ = Marshal.Release(ptr);
                ptr = 0;
            }
        }

        public void Dispose()
        {
            if (_dcompDevice != 0 && _targetSetRoot is not null)
            {
                if (_underlayTarget != 0) _ = _targetSetRoot(_underlayTarget, 0);
                if (_hostTopTarget != 0) _ = _targetSetRoot(_hostTopTarget, 0);
                _ = _commit(_dcompDevice);
            }

            for (int i = 0; i < _slots.Count; i++)
            {
                DestroySlot(_slots[i]);
            }
            _slots.Clear();

            ReleaseCom(ref _stageClip);
            ReleaseCom(ref _stageEffect);
            ReleaseCom(ref _stageTransform);
            ReleaseCom(ref _stageVisual);

            ReleaseCom(ref _backdropEffect);
            ReleaseCom(ref _backdropTransform);
            ReleaseCom(ref _backdropVisual);

            ReleaseCom(ref _sheenSurface);
            ReleaseCom(ref _rimSurface);
            ReleaseCom(ref _shadowSurface);
            ReleaseCom(ref _stageSurface);
            ReleaseCom(ref _scrimSurface);

            ReleaseCom(ref _hostTopRootVisual);
            ReleaseCom(ref _underlayRootVisual);
            ReleaseCom(ref _hostTopTarget);
            ReleaseCom(ref _underlayTarget);

            ReleaseCom(ref _dcompDevice);
            ReleaseCom(ref _dxgiDevice);
            ReleaseCom(ref _d3dContext);
            ReleaseCom(ref _d3dDevice);
        }
    }
}
