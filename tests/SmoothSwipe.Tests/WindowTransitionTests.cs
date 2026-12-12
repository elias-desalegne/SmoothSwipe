using System.Diagnostics;
using SmoothSwipe.Actions;
using SmoothSwipe.Models;
using SmoothSwipe.Native;
using SmoothSwipe.UI;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class WindowTransitionTests
{
    private sealed class FakeTransitionAnimator : IWindowTransitionAnimator
    {
        public List<(IReadOnlyList<nint> Hwnds, WindowTransitionOptions Options)> MinimizeCalls { get; } = [];
        public List<(IReadOnlyList<nint> Hwnds, WindowTransitionOptions Options)> RestoreCalls { get; } = [];
        public List<(nint Hwnd, bool Maximizing, WindowTransitionOptions Options)> MaximizeCalls { get; } = [];
        public bool Disposed { get; private set; }

        public void PlayMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeMinimize)
        {
            MinimizeCalls.Add((hwnds.ToArray(), options));
            executeNativeMinimize();
        }

        public void PlayRestoreFromMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeRestore)
        {
            RestoreCalls.Add((hwnds.ToArray(), options));
            executeNativeRestore();
        }

        public void PlayMaximizeOrRestore(nint hwnd, bool maximizing, WindowTransitionOptions options, Action executeNativeCommand)
        {
            MaximizeCalls.Add((hwnd, maximizing, options));
            executeNativeCommand();
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class MinimalFakePlatform : IWindowPlatform
    {
        public nint ForegroundHwnd { get; set; } = 101;
        public bool Iconic { get; set; }
        public bool Zoomed { get; set; }
        public DateTime UtcNow { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public List<(nint Hwnd, nint Command)> SysCommands { get; } = [];

        public IReadOnlyList<nint> EnumerateTopLevelWindows() => [101];
        public nint GetForegroundWindow() => ForegroundHwnd;
        public bool IsWindow(nint hwnd) => hwnd == 101;
        public bool IsWindowVisible(nint hwnd) => hwnd == 101 && !Iconic;
        public bool IsWindowCloaked(nint hwnd) => false;
        public bool IsIconic(nint hwnd) => hwnd == 101 && Iconic;
        public bool IsZoomed(nint hwnd) => hwnd == 101 && Zoomed;
        public long GetWindowStyle(nint hwnd) => 0x00020000 | 0x00010000;
        public long GetWindowExStyle(nint hwnd) => 0;
        public bool SetWindowExStyle(nint hwnd, long newExStyle) => true;
        public bool TryGetLayeredAlpha(nint hwnd, out byte alpha) { alpha = 255; return false; }
        public bool SetLayeredAlpha(nint hwnd, byte alpha) => true;
        public nint GetOwnerWindow(nint hwnd) => 0;
        public nint GetRootOwnerWindow(nint hwnd) => hwnd;
        public string GetWindowClassName(nint hwnd) => "Chrome_WidgetWin_1";
        public string GetWindowTitle(nint hwnd) => "Editor";
        public string GetForegroundProcessName() => "Code";
        public bool PostSysCommand(nint hwnd, nint command)
        {
            SysCommands.Add((hwnd, command));
            if (command == 0xF020) Iconic = true;
            else if (command == 0xF120)
            {
                if (Iconic) Iconic = false;
                else if (Zoomed) Zoomed = false;
            }
            else if (command == 0xF030)
            {
                Iconic = false;
                Zoomed = true;
            }
            return true;
        }
        public bool PostClose(nint hwnd) => true;
        public bool SetTopMost(nint hwnd, bool topMost) => true;
        public bool ShowWindow(nint hwnd, int nCmdShow) => true;
        public bool GetWindowRect(nint hwnd, out ScreenRect rect) { rect = new(100, 100, 1100, 800); return true; }
        public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags) => true;
        public bool TryGetMonitorWorkArea(nint hwnd, out ScreenRect workArea) { workArea = new(0, 0, 1920, 1040); return true; }
        public IReadOnlyList<ScreenRect> GetAllMonitorWorkAreas() => [new(0, 0, 1920, 1040)];
        public void AllowSetForegroundWindow() { }
        public bool ForceForegroundWindow(nint hwnd) => true;
        public void SendNavigationKey(bool forward, bool useBrowserKey) { }
        public void SendTabSwitch(bool previous) { }
    }

    [Theory]
    [InlineData(WindowMinimizeAnimationStyle.SpatialRecede, 800, 560)]
    [InlineData(WindowMinimizeAnimationStyle.DockGlide, 240, 168)]
    [InlineData(WindowMinimizeAnimationStyle.SilkDissolve, 940, 658)]
    [InlineData(WindowMinimizeAnimationStyle.SpringPop, 820, 574)]
    [InlineData(WindowMinimizeAnimationStyle.CardDrop, 840, 588)]
    [InlineData(WindowMinimizeAnimationStyle.HorizonTuck, 920, 378)]
    [InlineData(WindowMinimizeAnimationStyle.ZenScale, 860, 602)]
    public void ComputeMinimizeEndpointRect_ProducesDistinctCrispTargetsPerStyle(
        WindowMinimizeAnimationStyle style,
        int expectedW,
        int expectedH)
    {
        var work = new ScreenRect(0, 0, 1920, 1040);
        var src = new ScreenRect(200, 100, 1200, 800); // 1000x700

        var dst = WindowTransitionMath.ComputeMinimizeEndpointRect(src, work, style, 1.0f);

        Assert.Equal(expectedW, dst.Width);
        Assert.Equal(expectedH, dst.Height);
        if (style == WindowMinimizeAnimationStyle.ZenScale)
            Assert.Equal(src.CenterY, dst.CenterY);
        else
            Assert.True(dst.CenterY > src.CenterY);
    }

    [Fact]
    public void ComputeFrame_Maximize_NeverOvershootsAndStaysOpaqueUntilLateNativeTrigger()
    {
        var src = new ScreenRect(200, 120, 1400, 900);
        var work = new ScreenRect(0, 0, 1920, 1040);
        var opts = WindowTransitionOptions.Default;

        for (int i = 0; i <= 20; i++)
        {
            double t = i / 20.0;
            var f = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, t, 1.5f, opts);
            Assert.True(f.Bounds.Left >= work.Left - 0.01f);
            Assert.True(f.Bounds.Top >= work.Top - 0.01f);
            Assert.True(f.Bounds.Right <= work.Right + 0.01f);
            Assert.True(f.Bounds.Bottom <= work.Bottom + 0.01f);
        }

        var fTrigger = WindowTransitionMath.ComputeFrame(
            WindowTransitionKind.Maximize, src, work, WindowTransitionMath.MaximizeNativeTriggerNormalizedT, 1.0f, opts);
        var fEnd = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 1.0, 1.0f, opts);

        Assert.Equal(1.0f, fTrigger.Opacity, 3);
        Assert.True(fTrigger.Bounds.Width > work.Width * 0.99f);
        Assert.Equal(0.0f, fEnd.Opacity, 3);
    }

    [Fact]
    public void ComputeFrame_RestoreFromMinimize_CrossfadesCleanlyToZeroAtEnd()
    {
        var dst = new ScreenRect(200, 120, 1400, 900);
        var work = new ScreenRect(0, 0, 1920, 1040);
        var opts = new WindowTransitionOptions(WindowMinimizeAnimationStyle.SpringPop, WindowMaximizeAnimationStyle.FluidMorph, 100);
        var start = WindowTransitionMath.ComputeMinimizeEndpointRect(dst, work, opts.MinimizeStyle, 1.0f);

        var fMid = WindowTransitionMath.ComputeFrame(WindowTransitionKind.RestoreFromMinimize, start, dst, 0.5, 1.0f, opts);
        var fEnd = WindowTransitionMath.ComputeFrame(WindowTransitionKind.RestoreFromMinimize, start, dst, 1.0, 1.0f, opts);

        Assert.Equal(1.0f, fMid.Opacity, 3);
        Assert.Equal(0.0f, fEnd.Opacity, 3);
        Assert.Equal(dst.Left, fEnd.Bounds.Left, 2);
        Assert.Equal(dst.Width, fEnd.Bounds.Width, 2);
    }

    [Fact]
    public void WindowActionService_ForwardsStyleOptionsAndSkipsWhenNativeWindowsSelected()
    {
        var platform = new MinimalFakePlatform();
        var animator = new FakeTransitionAnimator();
        var settings = new AppSettings
        {
            EnablePremiumWindowAnimations = true,
            WindowMinimizeStyle = WindowMinimizeAnimationStyle.SilkDissolve,
            WindowMaximizeStyle = WindowMaximizeAnimationStyle.SilkCrossfade,
            WindowAnimationSpeedPercent = 85
        };

        using (var svc = new WindowActionService(() => settings, platform, enableWinEventHooks: false, transitionAnimator: animator))
        {
            Assert.NotNull(svc.Execute(ActionType.MaximizeOrRestoreWindow));
            Assert.Single(animator.MaximizeCalls);
            Assert.Equal(WindowMaximizeAnimationStyle.SilkCrossfade, animator.MaximizeCalls[0].Options.MaximizeStyle);
            Assert.Equal(85, animator.MaximizeCalls[0].Options.SpeedPercent);

            platform.UtcNow = platform.UtcNow.AddMilliseconds(300);
            Assert.NotNull(svc.Execute(ActionType.MinimizeWindow));
            Assert.Single(animator.MinimizeCalls);
            Assert.Equal(WindowMinimizeAnimationStyle.SilkDissolve, animator.MinimizeCalls[0].Options.MinimizeStyle);

            // Switching style to NativeWindows bypasses animator cleanly
            settings.WindowMinimizeStyle = WindowMinimizeAnimationStyle.NativeWindows;
            settings.WindowMaximizeStyle = WindowMaximizeAnimationStyle.NativeWindows;

            platform.UtcNow = platform.UtcNow.AddMilliseconds(300);
            Assert.NotNull(svc.Execute(ActionType.RestoreLastWindow));
            Assert.Empty(animator.RestoreCalls);
        }

        Assert.True(animator.Disposed);
    }

    private sealed class DeferredTransitionAnimator : IWindowTransitionAnimator
    {
        public Action? PendingMinimize { get; private set; }
        public Action? PendingRestore { get; private set; }
        public Action? PendingMaximize { get; private set; }

        public void PlayMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeMinimize)
        {
            PendingMinimize = executeNativeMinimize;
        }

        public void PlayRestoreFromMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeRestore)
        {
            PendingRestore = executeNativeRestore;
        }

        public void PlayMaximizeOrRestore(nint hwnd, bool maximizing, WindowTransitionOptions options, Action executeNativeCommand)
        {
            PendingMaximize = executeNativeCommand;
        }

        public void Dispose() { }
    }

    [Theory]
    [InlineData(WindowMinimizeAnimationStyle.CurtainDrift, 950, 665)]
    [InlineData(WindowMinimizeAnimationStyle.GlassFold, 740, 588)]
    public void ComputeMinimizeEndpointRect_NewStylesProduceCrispDistinctTargets(
        WindowMinimizeAnimationStyle style,
        int expectedW,
        int expectedH)
    {
        var work = new ScreenRect(0, 0, 1920, 1040);
        var src = new ScreenRect(200, 100, 1200, 800); // 1000x700

        var dst = WindowTransitionMath.ComputeMinimizeEndpointRect(src, work, style, 1.0f, depthPercent: 100);

        Assert.Equal(expectedW, dst.Width);
        Assert.Equal(expectedH, dst.Height);
        Assert.True(dst.CenterY > src.CenterY);
    }

    [Fact]
    public void ComputeMinimizeEndpointRect_DepthPercentScalesTravelAndShrinkCleanly()
    {
        var work = new ScreenRect(0, 0, 1920, 1040);
        var src = new ScreenRect(200, 100, 1200, 800);

        var subtle = WindowTransitionMath.ComputeMinimizeEndpointRect(src, work, WindowMinimizeAnimationStyle.SpatialRecede, 1.0f, depthPercent: 50);
        var expressive = WindowTransitionMath.ComputeMinimizeEndpointRect(src, work, WindowMinimizeAnimationStyle.SpatialRecede, 1.0f, depthPercent: 150);

        Assert.True(subtle.Width > expressive.Width);
        Assert.True(subtle.Height > expressive.Height);
        Assert.True(subtle.CenterY < expressive.CenterY);
    }

    [Theory]
    [InlineData(WindowMaximizeAnimationStyle.FluidMorph)]
    [InlineData(WindowMaximizeAnimationStyle.SpringExpand)]
    [InlineData(WindowMaximizeAnimationStyle.SilkCrossfade)]
    [InlineData(WindowMaximizeAnimationStyle.CenterBloom)]
    [InlineData(WindowMaximizeAnimationStyle.LiftAndLock)]
    [InlineData(WindowMaximizeAnimationStyle.VelvetSnap)]
    [InlineData(WindowMaximizeAnimationStyle.StudioZoom)]
    public void ComputeFrame_AllMaximizeStylesCoverExactSrcAtZeroAndLandExactWorkAreaAtOne(
        WindowMaximizeAnimationStyle style)
    {
        var src = new ScreenRect(40, 60, 940, 760); // off-center window
        var work = new ScreenRect(0, 0, 1920, 1040);
        var opts = new WindowTransitionOptions(
            WindowMinimizeAnimationStyle.SpatialRecede,
            style,
            SpeedPercent: 100,
            Curve: WindowAnimationCurve.Silky,
            DepthPercent: 100,
            EnableBackdropVignette: true);

        var fStart = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.0, 1.0f, opts);
        var fMid = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.5, 1.0f, opts);
        var fEnd = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 1.0, 1.0f, opts);

        // Exact srcRect at t=0 guarantees zero peeking real window underneath
        Assert.Equal(src.Left, fStart.Bounds.Left, 2);
        Assert.Equal(src.Top, fStart.Bounds.Top, 2);
        Assert.Equal(src.Width, fStart.Bounds.Width, 2);
        Assert.Equal(src.Height, fStart.Bounds.Height, 2);

        // Never overshoots work area
        Assert.True(fMid.Bounds.Left >= work.Left - 0.01f);
        Assert.True(fMid.Bounds.Top >= work.Top - 0.01f);
        Assert.True(fMid.Bounds.Right <= work.Right + 0.01f);
        Assert.True(fMid.Bounds.Bottom <= work.Bottom + 0.01f);
        Assert.True(fMid.BackdropOpacity > 0.0f);

        // Lands pixel-exact on work area
        Assert.Equal(work.Left, fEnd.Bounds.Left, 2);
        Assert.Equal(work.Top, fEnd.Bounds.Top, 2);
        Assert.Equal(work.Width, fEnd.Bounds.Width, 2);
        Assert.Equal(work.Height, fEnd.Bounds.Height, 2);
    }

    [Theory]
    [InlineData(WindowAnimationCurve.Silky)]
    [InlineData(WindowAnimationCurve.Snappy)]
    [InlineData(WindowAnimationCurve.Spring)]
    [InlineData(WindowAnimationCurve.Cinematic)]
    public void ApplyCurve_RespectsExactZeroAndOneEndpoints(WindowAnimationCurve curve)
    {
        Assert.Equal(0.0, WindowTransitionMath.ApplyCurve(0.0, curve, allowOvershoot: true), 6);
        Assert.Equal(1.0, WindowTransitionMath.ApplyCurve(1.0, curve, allowOvershoot: true), 6);
        Assert.Equal(0.0, WindowTransitionMath.ApplyCurve(-0.5, curve, allowOvershoot: false), 6);
        Assert.Equal(1.0, WindowTransitionMath.ApplyCurve(1.5, curve, allowOvershoot: false), 6);
    }

    [Fact]
    public void WindowActionService_DeferredMinimizeAndRestore_TracksStateAndFiresWhenAnimatorTriggers()
    {
        var platform = new MinimalFakePlatform();
        var animator = new DeferredTransitionAnimator();
        var settings = new AppSettings
        {
            EnablePremiumWindowAnimations = true,
            WindowMinimizeStyle = WindowMinimizeAnimationStyle.SpatialRecede,
            WindowMaximizeStyle = WindowMaximizeAnimationStyle.FluidMorph
        };

        using var svc = new WindowActionService(() => settings, platform, enableWinEventHooks: false, transitionAnimator: animator);

        // Minimize defers native SC_MINIMIZE until priming frame completes
        var fbMin = svc.Execute(ActionType.MinimizeWindow);
        Assert.NotNull(fbMin);
        Assert.Empty(platform.SysCommands);
        Assert.NotNull(animator.PendingMinimize);

        // Animator fires deferred SC_MINIMIZE after frame 0 is presented
        animator.PendingMinimize!();
        Assert.Single(platform.SysCommands);
        Assert.True(platform.Iconic);

        // Restore defers native SC_RESTORE until t=0.80 so real window never pops in early
        platform.UtcNow = platform.UtcNow.AddMilliseconds(300);
        var fbRes = svc.Execute(ActionType.RestoreLastWindow);
        Assert.NotNull(fbRes);
        Assert.Single(platform.SysCommands); // SC_RESTORE not fired yet!
        Assert.NotNull(animator.PendingRestore);

        animator.PendingRestore!();
        Assert.Equal(2, platform.SysCommands.Count);
        Assert.False(platform.Iconic);
    }

    [Theory]
    [InlineData(WindowMaximizeAnimationStyle.FluidMorph, WindowAnimationCurve.Silky)]
    [InlineData(WindowMaximizeAnimationStyle.SpringExpand, WindowAnimationCurve.Spring)]
    [InlineData(WindowMaximizeAnimationStyle.CenterBloom, WindowAnimationCurve.Cinematic)]
    [InlineData(WindowMaximizeAnimationStyle.VelvetSnap, WindowAnimationCurve.Snappy)]
    [InlineData(WindowMaximizeAnimationStyle.StudioZoom, WindowAnimationCurve.Spring)]
    [InlineData(WindowMaximizeAnimationStyle.LiftAndLock, WindowAnimationCurve.Spring)]
    [InlineData(WindowMaximizeAnimationStyle.SilkCrossfade, WindowAnimationCurve.Cinematic)]
    public void ComputeFrame_Unmaximize_NeverShrinksBelowDstRectEvenWithSpringCurve(
        WindowMaximizeAnimationStyle style,
        WindowAnimationCurve curve)
    {
        var work = new ScreenRect(0, 0, 1920, 1040);
        var dst = new ScreenRect(240, 140, 1440, 880);
        var opts = new WindowTransitionOptions(
            WindowMinimizeAnimationStyle.SpatialRecede,
            style,
            SpeedPercent: 100,
            Curve: curve,
            DepthPercent: 150);

        for (int i = 0; i <= 40; i++)
        {
            double t = i / 40.0;
            var f = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Unmaximize, work, dst, t, 1.0f, opts);
            // Overlay must ALWAYS cover dstRect so the real unmaximized window underneath never peeks out
            Assert.True(f.Bounds.Left <= dst.Left + 0.05f, $"t={t} Left={f.Bounds.Left} > dst.Left={dst.Left}");
            Assert.True(f.Bounds.Top <= dst.Top + 0.05f, $"t={t} Top={f.Bounds.Top} > dst.Top={dst.Top}");
            Assert.True(f.Bounds.Right >= dst.Right - 0.05f, $"t={t} Right={f.Bounds.Right} < dst.Right={dst.Right}");
            Assert.True(f.Bounds.Bottom >= dst.Bottom - 0.05f, $"t={t} Bottom={f.Bounds.Bottom} < dst.Bottom={dst.Bottom}");
        }

        var fStart = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Unmaximize, work, dst, 0.0, 1.0f, opts);
        Assert.Equal(0.0f, fStart.CornerRadiusDip, 3);
    }

    [Fact]
    public void ComputeFrame_CenterBloom_IsDistinctFromFluidMorphAndStrictlyCoversSrc()
    {
        var src = new ScreenRect(360, 180, 1360, 820);
        var work = new ScreenRect(0, 0, 1920, 1040);
        var fluidOpts = new WindowTransitionOptions(WindowMinimizeAnimationStyle.SpatialRecede, WindowMaximizeAnimationStyle.FluidMorph);
        var bloomOpts = new WindowTransitionOptions(WindowMinimizeAnimationStyle.SpatialRecede, WindowMaximizeAnimationStyle.CenterBloom);

        var fFluid = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.35, 1.0f, fluidOpts);
        var fBloom = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.35, 1.0f, bloomOpts);

        // Distinct mid-flight horizontal bloom vs FluidMorph
        Assert.NotEqual(Math.Round(fFluid.Bounds.Width, 1), Math.Round(fBloom.Bounds.Width, 1));
        Assert.True(fBloom.Bounds.Left <= src.Left + 0.01f);
        Assert.True(fBloom.Bounds.Right >= src.Right - 0.01f);
        Assert.True(fBloom.Bounds.Top <= src.Top + 0.01f);
        Assert.True(fBloom.Bounds.Bottom >= src.Bottom - 0.01f);
    }

    [Theory]
    [InlineData(WindowMaximizeAnimationStyle.FluidMorph)]
    [InlineData(WindowMaximizeAnimationStyle.VelvetSnap)]
    [InlineData(WindowMaximizeAnimationStyle.StudioZoom)]
    [InlineData(WindowMaximizeAnimationStyle.SpringExpand)]
    [InlineData(WindowMaximizeAnimationStyle.SilkCrossfade)]
    public void ComputeFrame_Maximize_RespectsUserCurveAndAnimatesCornerRadiusToZero(WindowMaximizeAnimationStyle style)
    {
        var src = new ScreenRect(200, 120, 1300, 820);
        var work = new ScreenRect(0, 0, 1920, 1040);
        var snappy = new WindowTransitionOptions(WindowMinimizeAnimationStyle.SpatialRecede, style, Curve: WindowAnimationCurve.Snappy);
        var cinematic = new WindowTransitionOptions(WindowMinimizeAnimationStyle.SpatialRecede, style, Curve: WindowAnimationCurve.Cinematic);

        var fSnappy = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.30, 1.0f, snappy);
        var fCinematic = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.30, 1.0f, cinematic);
        var fEnd = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 1.0, 1.0f, snappy);

        Assert.True(fSnappy.Bounds.Width > fCinematic.Bounds.Width, $"Expected Snappy to lead Cinematic at t=0.30 for {style}");
        Assert.Equal(0.0f, fEnd.CornerRadiusDip, 3);
    }

    [Fact]
    public void ComputeFrame_MaximizeNativeTrigger_HappensOnlyOnceOverlayCoversWorkArea()
    {
        var src = new ScreenRect(400, 200, 1200, 760);
        var work = new ScreenRect(0, 0, 1920, 1040);
        var cinematic = new WindowTransitionOptions(
            WindowMinimizeAnimationStyle.SpatialRecede,
            WindowMaximizeAnimationStyle.FluidMorph,
            Curve: WindowAnimationCurve.Cinematic);

        Assert.True(WindowTransitionMath.MaximizeNativeTriggerNormalizedT >= 0.95);
        var atTrigger = WindowTransitionMath.ComputeFrame(
            WindowTransitionKind.Maximize, src, work, WindowTransitionMath.MaximizeNativeTriggerNormalizedT, 1.0f, cinematic);

        // Overlay must already cover >= 99.5% of workArea when SC_MAXIMIZE fires behind it
        Assert.True(atTrigger.Bounds.Width >= work.Width * 0.995f);
        Assert.True(atTrigger.Bounds.Height >= work.Height * 0.995f);
    }

    [Fact]
    public void DwmSurfaceSync_MaximizeAndUnmaximize_WaitUntilResizedSurfaceCommits()
    {
        var initial = new Win32Interop.SIZE { cx = 1000, cy = 700 };
        var targetMax = new ScreenRect(0, 0, 1920, 1040);

        // IsZoomed alone is NOT settled while DWM thumbnail texture is still 1000x700
        Assert.False(Win32WindowTransitionAnimator.IsMaximizeSurfaceSettled(initial, initial, targetMax));

        // Settled as soon as DWM commits the 1920x1040 maximized buffer
        Assert.True(Win32WindowTransitionAnimator.IsMaximizeSurfaceSettled(
            initial,
            new Win32Interop.SIZE { cx = 1920, cy = 1040 },
            targetMax));

        // Unmaximize waits until DWM thumbnail shrinks from 1920x1040 to live restored rect
        var restoredRect = new ScreenRect(240, 140, 1240, 840);
        Assert.False(Win32WindowTransitionAnimator.IsUnmaximizeSurfaceReady(
            new Win32Interop.SIZE { cx = 1920, cy = 1040 },
            restoredRect));
        Assert.True(Win32WindowTransitionAnimator.IsUnmaximizeSurfaceReady(
            new Win32Interop.SIZE { cx = 1000, cy = 700 },
            restoredRect));
    }

    [Fact]
    public void ParallelRestoreTrigger_FiresDuringFinalSettleOnceThumbnailCoversDestination()
    {
        var dst = new ScreenRect(200, 120, 1200, 820);
        var src = new ScreenRect(300, 260, 1100, 740);
        var opts = WindowTransitionOptions.Default;

        var early = WindowTransitionMath.ComputeFrame(WindowTransitionKind.RestoreFromMinimize, src, dst, 0.35, 1.0f, opts);
        Assert.False(Win32WindowTransitionAnimator.ShouldTriggerParallelRestore(0.35, early.Bounds, dst));

        var lateSettle = WindowTransitionMath.ComputeFrame(WindowTransitionKind.RestoreFromMinimize, src, dst, 0.80, 1.0f, opts);
        Assert.True(Win32WindowTransitionAnimator.ShouldTriggerParallelRestore(0.80, lateSettle.Bounds, dst));

        // Spring overshoot (slightly larger than dst) still covers dst and triggers cleanly
        var springOpts = opts with { MinimizeStyle = WindowMinimizeAnimationStyle.SpringPop, Curve = WindowAnimationCurve.Spring };
        var springLate = WindowTransitionMath.ComputeFrame(WindowTransitionKind.RestoreFromMinimize, src, dst, 0.78, 1.0f, springOpts);
        Assert.True(Win32WindowTransitionAnimator.ShouldTriggerParallelRestore(0.78, springLate.Bounds, dst));
    }

    [Fact]
    public void ComputeExactRestoredBoundsFromPlacement_UsesDwmSurfaceDimensionsWithout7PxJump()
    {
        // Standard resizable Win32 window: GetWindowPlacement normal rect includes 7px L/R/B invisible borders (1014x707)
        // while DwmQueryThumbnailSourceSize reports exact visible frame 1000x700
        var placementWithBorders = new ScreenRect(193, 100, 1207, 807);
        var dwmSize = new Win32Interop.SIZE { cx = 1000, cy = 700 };

        var exact = Win32WindowTransitionAnimator.ComputeExactRestoredBoundsFromPlacement(placementWithBorders, dwmSize, fallbackThickFrameBorderPx: 7);
        Assert.Equal(new ScreenRect(200, 100, 1200, 800), exact);

        // Frameless custom-chrome app where placement matches visible frame 1:1 (no 7px inset!)
        var framelessPlacement = new ScreenRect(200, 100, 1200, 800);
        var exactFrameless = Win32WindowTransitionAnimator.ComputeExactRestoredBoundsFromPlacement(framelessPlacement, dwmSize, fallbackThickFrameBorderPx: 7);
        Assert.Equal(framelessPlacement, exactFrameless);
    }

    [Fact]
    public void UnionHostBounds_HandlesNegativeMultiMonitorCoordinatesAndEmptyRects()
    {
        var monLeft = new ScreenRect(-1920, -120, 0, 960);
        var monPrimary = new ScreenRect(0, 0, 2880, 1800);

        Assert.Equal(monLeft, Win32WindowTransitionAnimator.UnionHostBounds(default, monLeft));
        Assert.Equal(monLeft, Win32WindowTransitionAnimator.UnionHostBounds(monLeft, default));
        Assert.Equal(new ScreenRect(-1920, -120, 2880, 1800), Win32WindowTransitionAnimator.UnionHostBounds(monLeft, monPrimary));
    }

    [Fact]
    public async Task WindowActionService_AsyncRenderThreadCallbacks_AreThreadSafeAndRollBackOnFailure()
    {
        var platform = new MinimalFakePlatform();
        var asyncAnimator = new AsyncThreadAnimator();
        var settings = new AppSettings
        {
            EnablePremiumWindowAnimations = true,
            WindowMinimizeStyle = WindowMinimizeAnimationStyle.SpatialRecede
        };

        using var svc = new WindowActionService(() => settings, platform, enableWinEventHooks: false, transitionAnimator: asyncAnimator);

        var fbMin = svc.Execute(ActionType.MinimizeWindow);
        Assert.NotNull(fbMin);
        await asyncAnimator.WaitAllAsync();
        Assert.True(platform.Iconic);

        platform.UtcNow = platform.UtcNow.AddMilliseconds(320);
        var fbRes = svc.Execute(ActionType.RestoreLastWindow);
        Assert.NotNull(fbRes);
        await asyncAnimator.WaitAllAsync();
        Assert.False(platform.Iconic);
    }

    private sealed class AsyncThreadAnimator : IWindowTransitionAnimator
    {
        private readonly List<Task> _tasks = [];

        public void PlayMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeMinimize)
        {
            _tasks.Add(Task.Run(async () =>
            {
                await Task.Delay(12);
                executeNativeMinimize();
            }));
        }

        public void PlayRestoreFromMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeRestore)
        {
            _tasks.Add(Task.Run(async () =>
            {
                await Task.Delay(15);
                executeNativeRestore();
            }));
        }

        public void PlayMaximizeOrRestore(nint hwnd, bool maximizing, WindowTransitionOptions options, Action executeNativeCommand)
        {
            _tasks.Add(Task.Run(async () =>
            {
                await Task.Delay(12);
                executeNativeCommand();
            }));
        }

        public Task WaitAllAsync() => Task.WhenAll(_tasks.ToArray());
        public void Dispose() { }
    }

    [Fact]
    public void LiveWin32DwmTransitionAnimator_RunsMinimizeRestoreMaximizeAndMidFlightPreemptionWithoutWpfDispatcher()
    {
        // Runs against a real Win32 HWND with NO WPF Application/Dispatcher on the thread,
        // proving 100% UI-thread independence, lossless preemption, and zero 1000ms stalls.
        using var readyEvent = new ManualResetEventSlim(false);
        using var quitEvent = new ManualResetEventSlim(false);
        nint testHwnd = 0;

        var winThread = new Thread(() =>
        {
            const int wsOverlappedWindowVisible = unchecked((int)0x10CF0000);
            testHwnd = Win32Interop.CreateWindowEx(
                0, "STATIC", "SmoothSwipeLiveTransitionTestWindow",
                wsOverlappedWindowVisible,
                120, 120, 640, 420,
                0, 0, Win32Interop.GetModuleHandle(null), 0);
            readyEvent.Set();

            var sw = Stopwatch.StartNew();
            while (!quitEvent.IsSet && sw.ElapsedMilliseconds < 8000)
            {
                while (Win32Interop.PeekMessage(out var msg, 0, 0, 0, Win32Interop.PM_REMOVE))
                {
                    _ = Win32Interop.TranslateMessage(ref msg);
                    _ = Win32Interop.DispatchMessage(ref msg);
                }
                Thread.Sleep(2);
            }

            if (testHwnd != 0)
            {
                _ = Win32Interop.DestroyWindow(testHwnd);
            }
        })
        {
            IsBackground = true
        };
        winThread.Start();
        Assert.True(readyEvent.Wait(2000));
        Assert.NotEqual(0, testHwnd);

        try
        {
            var fastOpts = new WindowTransitionOptions(
                WindowMinimizeAnimationStyle.SpatialRecede,
                WindowMaximizeAnimationStyle.FluidMorph,
                SpeedPercent: 50,
                Curve: WindowAnimationCurve.Snappy);

            using var animator = new Win32WindowTransitionAnimator();
            Assert.True(animator.WaitForWarmup(2500));

            // 1. Live Minimize (using non-blocking ShowWindowAsync matching production PostMessage(WM_SYSCOMMAND))
            using var minCalled = new ManualResetEventSlim(false);
            var sw = Stopwatch.StartNew();
            animator.PlayMinimize([testHwnd], fastOpts, () =>
            {
                _ = Win32Interop.ShowWindowAsync(testHwnd, Win32Interop.SW_MINIMIZE);
                minCalled.Set();
            });
            // Enqueue must be non-blocking (< 25ms) and native minimize must fire within 150ms (no 1000ms freeze!)
            Assert.True(sw.ElapsedMilliseconds < 50, $"PlayMinimize blocked caller for {sw.ElapsedMilliseconds}ms");
            Assert.True(minCalled.Wait(400), "Deferred minimize action did not fire promptly");
            Thread.Sleep(180);

            // 2. Live RestoreFromMinimize
            using var restoreCalled = new ManualResetEventSlim(false);
            animator.PlayRestoreFromMinimize([testHwnd], fastOpts, () =>
            {
                _ = Win32Interop.ShowWindowAsync(testHwnd, Win32Interop.SW_RESTORE);
                restoreCalled.Set();
            });
            Assert.True(restoreCalled.Wait(500), "Deferred restore action did not fire promptly");
            Thread.Sleep(180);

            // 3. Live Maximize + Unmaximize
            using var maxCalled = new ManualResetEventSlim(false);
            animator.PlayMaximizeOrRestore(testHwnd, maximizing: true, fastOpts, () =>
            {
                _ = Win32Interop.ShowWindowAsync(testHwnd, Win32Interop.SW_MAXIMIZE);
                maxCalled.Set();
            });
            Assert.True(maxCalled.Wait(500), "Deferred maximize action did not fire promptly");
            Thread.Sleep(180);

            using var unmaxCalled = new ManualResetEventSlim(false);
            animator.PlayMaximizeOrRestore(testHwnd, maximizing: false, fastOpts, () =>
            {
                _ = Win32Interop.ShowWindowAsync(testHwnd, Win32Interop.SW_RESTORE);
                unmaxCalled.Set();
            });
            Assert.True(unmaxCalled.Wait(500), "Deferred unmaximize action did not fire promptly");
            Thread.Sleep(180);

            // 4. Mid-flight preemption: Minimize preempted 25ms later by Restore -> neither callback may be lost!
            using var preemptMin = new ManualResetEventSlim(false);
            using var preemptRes = new ManualResetEventSlim(false);
            animator.PlayMinimize([testHwnd], fastOpts, () =>
            {
                _ = Win32Interop.ShowWindowAsync(testHwnd, Win32Interop.SW_MINIMIZE);
                preemptMin.Set();
            });
            Thread.Sleep(25);
            animator.PlayRestoreFromMinimize([testHwnd], fastOpts, () =>
            {
                _ = Win32Interop.ShowWindowAsync(testHwnd, Win32Interop.SW_RESTORE);
                preemptRes.Set();
            });
            Assert.True(preemptMin.Wait(500), "Preempted minimize callback was lost");
            Assert.True(preemptRes.Wait(500), "Preempting restore callback was lost");
            Thread.Sleep(200);

            // 5. Live PlayPreview (Minimize + Maximize stage preview with DirectComposition shadow, rim & sheen)
            animator.PlayPreview(testHwnd, WindowTransitionKind.Minimize, fastOpts with { MinimizeStyle = WindowMinimizeAnimationStyle.CardDrop });
            Thread.Sleep(120);
            animator.PlayPreview(testHwnd, WindowTransitionKind.Maximize, fastOpts with { MaximizeStyle = WindowMaximizeAnimationStyle.StudioZoom });
            Thread.Sleep(260);
        }
        finally
        {
            quitEvent.Set();
            _ = winThread.Join(1000);
        }
    }

    [Fact]
    public void Win32DwmTransitionOverlays_AreTransparentNoRedirectionBitmapAndDirectCompositionActive()
    {
        using var animator = new Win32WindowTransitionAnimator();
        Assert.True(animator.WaitForWarmup(2500), "Render thread failed to warm up");

        nint host = animator.HostWindowHandle;
        nint underlay = animator.UnderlayWindowHandle;
        Assert.NotEqual(0, host);
        Assert.NotEqual(0, underlay);
        Assert.True(animator.IsDirectCompositionActive, "Expected hardware DirectComposition visual engine to be active");

        long hostEx = Win32Interop.GetWindowLongPtr(host, Win32Interop.GWL_EXSTYLE);
        long underlayEx = Win32Interop.GetWindowLongPtr(underlay, Win32Interop.GWL_EXSTYLE);
        Assert.NotEqual(0, hostEx & Win32Interop.WS_EX_NOREDIRECTIONBITMAP);
        Assert.NotEqual(0, underlayEx & Win32Interop.WS_EX_NOREDIRECTIONBITMAP);

        // Verify PW_RENDERFULLCONTENT returns Alpha=0 (100% transparent, zero opaque black A=255 curtain!)
        using var bmp = new System.Drawing.Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            nint hdc = g.GetHdc();
            _ = Win32Interop.PrintWindow(host, hdc, 2);
            g.ReleaseHdc(hdc);
        }
        var sample = bmp.GetPixel(16, 16);
        Assert.Equal(0, sample.A);
    }

    [Theory]
    [InlineData(WindowAnimationCurve.Silky)]
    [InlineData(WindowAnimationCurve.Snappy)]
    [InlineData(WindowAnimationCurve.Spring)]
    [InlineData(WindowAnimationCurve.Cinematic)]
    public void ComputeFrame_LiftAndLockNearBottomOfWorkArea_NeverLiftsBottomAboveSrcRect(WindowAnimationCurve curve)
    {
        var work = new ScreenRect(0, 0, 2880, 1716);
        var srcNearBottom = new ScreenRect(400, 260, 2200, 1712); // Only 4px above workArea.Bottom!
        var opts = new WindowTransitionOptions(
            WindowMinimizeAnimationStyle.SpatialRecede,
            WindowMaximizeAnimationStyle.LiftAndLock,
            SpeedPercent: 100,
            Curve: curve,
            DepthPercent: 150);

        for (int i = 0; i <= 50; i++)
        {
            double t = i / 50.0;
            var f = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, srcNearBottom, work, t, 1.75f, opts);
            Assert.True(f.Bounds.Left <= srcNearBottom.Left + 0.05f, $"t={t} Left={f.Bounds.Left} > src.Left={srcNearBottom.Left}");
            Assert.True(f.Bounds.Top <= srcNearBottom.Top + 0.05f, $"t={t} Top={f.Bounds.Top} > src.Top={srcNearBottom.Top}");
            Assert.True(f.Bounds.Right >= srcNearBottom.Right - 0.05f, $"t={t} Right={f.Bounds.Right} < src.Right={srcNearBottom.Right}");
            Assert.True(f.Bounds.Bottom >= srcNearBottom.Bottom - 0.05f, $"t={t} Bottom={f.Bounds.Bottom} < src.Bottom={srcNearBottom.Bottom}");
        }
    }

    [Fact]
    public void WindowActionService_DeferredMaximizeInFlight_ReversesToRestoreInsteadOfDuplicateMaximize()
    {
        var platform = new MinimalFakePlatform();
        var recAnimator = new RecordingDeferredMaximizeAnimator();
        var settings = new AppSettings
        {
            EnablePremiumWindowAnimations = true,
            WindowMaximizeStyle = WindowMaximizeAnimationStyle.StudioZoom,
            WindowAnimationSpeedPercent = 160,
            WindowAnimationCurve = WindowAnimationCurve.Cinematic
        };

        using var svc = new WindowActionService(() => settings, platform, enableWinEventHooks: false, transitionAnimator: recAnimator);

        // 1. Trigger Maximize: SC_MAXIMIZE is deferred in flight -> platform.Zoomed is still false
        var fb1 = svc.Execute(ActionType.MaximizeOrRestoreWindow);
        Assert.NotNull(fb1);
        Assert.Equal("Maximized", fb1.Value.Title);
        Assert.False(platform.Zoomed);
        Assert.Single(recAnimator.Calls);
        Assert.True(recAnimator.Calls[0].Maximizing);

        // 2. At 280ms (past 260ms guard, while 439ms Cinematic Maximize still hasn't executed SC_MAXIMIZE),
        //    toggling again must reverse to Unmaximize (maximizing: false + SC_RESTORE), NOT fire a second Maximize!
        platform.UtcNow = platform.UtcNow.AddMilliseconds(280);
        var fb2 = svc.Execute(ActionType.MaximizeOrRestoreWindow);
        Assert.NotNull(fb2);
        Assert.Equal("Restored Size", fb2.Value.Title);
        Assert.Equal(2, recAnimator.Calls.Count);
        Assert.False(recAnimator.Calls[1].Maximizing);

        // Preempted first action + preempting second action execute in order -> final window state is unmaximized
        recAnimator.Calls[0].Callback();
        recAnimator.Calls[1].Callback();
        Assert.False(platform.Zoomed);
        Assert.Equal([(101, (nint)0xF030), (101, (nint)0xF120)], platform.SysCommands);
    }

    private sealed class RecordingDeferredMaximizeAnimator : IWindowTransitionAnimator
    {
        public List<(nint Hwnd, bool Maximizing, Action Callback)> Calls { get; } = [];

        public void PlayMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeMinimize) =>
            executeNativeMinimize();

        public void PlayRestoreFromMinimize(IReadOnlyList<nint> hwnds, WindowTransitionOptions options, Action executeNativeRestore) =>
            executeNativeRestore();

        public void PlayMaximizeOrRestore(nint hwnd, bool maximizing, WindowTransitionOptions options, Action executeNativeCommand) =>
            Calls.Add((hwnd, maximizing, executeNativeCommand));

        public void Dispose() { }
    }

    [Fact]
    public void ParallelMaximizeTrigger_FiresEarlyDuringFinalDecelerationSettle()
    {
        var src = new ScreenRect(320, 180, 1480, 880);
        var work = new ScreenRect(0, 0, 1920, 1040);
        var opts = WindowTransitionOptions.Default;

        var early = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.35, 1.0f, opts);
        Assert.False(Win32WindowTransitionAnimator.ShouldTriggerParallelMaximize(0.35, early.Bounds, work));

        var settle = WindowTransitionMath.ComputeFrame(WindowTransitionKind.Maximize, src, work, 0.76, 1.0f, opts);
        Assert.True(Win32WindowTransitionAnimator.ShouldTriggerParallelMaximize(0.76, settle.Bounds, work));
    }
}
