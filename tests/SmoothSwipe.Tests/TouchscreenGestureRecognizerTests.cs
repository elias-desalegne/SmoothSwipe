using System.IO;
using System.Text.RegularExpressions;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.Services;
using SmoothSwipe.UI.ViewModels;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class TouchscreenGestureRecognizerTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static ActionType DefaultResolver(AppSettings settings, TouchscreenTrigger trigger)
    {
        var b = settings.TouchscreenBindings.FirstOrDefault(x => x.Trigger == trigger);
        return (b is not null && b.Enabled) ? b.Action : ActionType.None;
    }

    [Fact]
    public void LeftMarginPull_EmitsPredictiveProgressAndFiresBackOnLift()
    {
        var settings = new AppSettings { TouchscreenEdgePullThreshold = 0.056 };
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        var states = new List<PredictiveEdgeState>();
        var fired = new List<TouchscreenTrigger>();
        rec.PredictiveEdgeChanged += states.Add;
        rec.GestureTriggered += (trig, _, _) => fired.Add(trig);

        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.025, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(25), [new TouchContact(1, 0.050, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(50), [new TouchContact(1, 0.090, 0.51, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(75), []));

        Assert.Contains(states, s => s.IsVisible && s.IsLeftEdge && !s.IsArmed);
        Assert.Contains(states, s => s.IsVisible && s.IsLeftEdge && s.IsArmed && s.Action == ActionType.NavigateBack);
        Assert.False(states[^1].IsVisible);
        Assert.Equal([TouchscreenTrigger.ScreenLeftEdgePull], fired);
    }

    [Fact]
    public void PredictiveEdgePull_SlidingBackTowardEdgeBeforeLift_CancelsCleanly()
    {
        var settings = new AppSettings { TouchscreenEdgePullThreshold = 0.060 };
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        var fired = new List<TouchscreenTrigger>();
        rec.GestureTriggered += (trig, _, _) => fired.Add(trig);

        // Start in left margin, pull past arming threshold (dx = 0.075), then retract back (dx = 0.020) and lift
        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.020, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(30), [new TouchContact(1, 0.095, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(70), [new TouchContact(1, 0.040, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(95), []));

        Assert.Empty(fired);
    }

    [Fact]
    public void PhysicalEdgeTouch_TriggersCleanly_WhileVerticalScrollbarIsProtected()
    {
        var settings = new AppSettings { TouchscreenEdgePullThreshold = 0.048 };
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        var fired = new List<TouchscreenTrigger>();
        rec.GestureTriggered += (trig, _, _) => fired.Add(trig);

        // 1. Touch right at physical left screen edge (X = 0.002) -> catches and fires Back cleanly
        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.002, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(30), [new TouchContact(1, 0.070, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(60), []));

        Assert.Equal([TouchscreenTrigger.ScreenLeftEdgePull], fired);
        fired.Clear();

        // 2. Right margin vertical scrollbar drag first, then slight inward drift -> ignored
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(400), [new TouchContact(2, 0.975, 0.30, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(430), [new TouchContact(2, 0.974, 0.40, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(470), [new TouchContact(2, 0.910, 0.46, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(500), []));

        Assert.Empty(fired);
    }

    [Fact]
    public void SmartBrowserEdgeGuard_YieldsOnDeepDragInChromium_ToPreventDoubleBack()
    {
        var settings = new AppSettings { SmartBrowserEdgeGuard = true, TouchscreenEdgePullThreshold = 0.056 };
        var rec = new TouchscreenGestureRecognizer(
            () => settings,
            t => DefaultResolver(settings, t),
            isChromiumBrowserActive: () => true);

        var fired = new List<TouchscreenTrigger>();
        rec.GestureTriggered += (trig, _, _) => fired.Add(trig);

        // Deep cross-page drag > 18.5% -> yields to Chrome's native overscroll
        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.020, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(25), [new TouchContact(1, 0.090, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(65), [new TouchContact(1, 0.240, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(90), []));

        Assert.Empty(fired);

        // Crisp margin pull (~7%) in Chrome -> handled cleanly by SmoothSwipe!
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(500), [new TouchContact(2, 0.020, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(540), [new TouchContact(2, 0.090, 0.50, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(570), []));

        Assert.Equal([TouchscreenTrigger.ScreenLeftEdgePull], fired);
    }

    [Fact]
    public void TwoFingerParallelSwipeRight_WithUnevenLiftOff_FiresBack()
    {
        var settings = new AppSettings { TouchscreenSwipeThreshold = 0.068 };
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        var fired = new List<TouchscreenTrigger>();
        rec.GestureTriggered += (trig, _, _) => fired.Add(trig);

        rec.ProcessFrame(new TouchFrame(T0, [
            new TouchContact(1, 0.40, 0.45, true),
            new TouchContact(2, 0.40, 0.53, true)
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(40), [
            new TouchContact(1, 0.50, 0.45, true),
            new TouchContact(2, 0.50, 0.53, true)
        ]));
        // Uneven lift: finger 2 lifts 10ms before finger 1
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(55), [
            new TouchContact(1, 0.51, 0.45, true)
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(65), []));

        Assert.Equal([TouchscreenTrigger.ScreenTwoFingerSwipeRight], fired);
    }

    [Fact]
    public void TwoFingerPinchZoom_AndSingleStationaryFinger_NeverMisfireSwipe()
    {
        var settings = new AppSettings { TouchscreenSwipeThreshold = 0.060 };
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        var fired = new List<TouchscreenTrigger>();
        rec.GestureTriggered += (trig, _, _) => fired.Add(trig);

        // 1. Pinch-spread zoom while drifting right (span grows by 0.12 -> real pinch zoom!)
        rec.ProcessFrame(new TouchFrame(T0, [
            new TouchContact(1, 0.45, 0.48, true),
            new TouchContact(2, 0.45, 0.52, true)
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(40), [
            new TouchContact(1, 0.54, 0.42, true),
            new TouchContact(2, 0.54, 0.58, true) // span grew by 0.12 -> pinch zoom!
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(70), []));

        // 2. Stationary thumb + 1 moving finger
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(500), [
            new TouchContact(3, 0.30, 0.50, true),
            new TouchContact(4, 0.40, 0.40, true)
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(550), [
            new TouchContact(3, 0.30, 0.50, true),
            new TouchContact(4, 0.40, 0.60, true) // span stayed 0.1414, centroid moved down by 0.10, but finger 3 didn't move!
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(580), []));

        Assert.Empty(fired);
    }

    [Fact]
    public void TwoFingerScreenHold_OpensRadialWheelAtTouchPointAndStreamsVector()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 280 };
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        (double x, double y)? openedAt = null;
        (double dx, double dy)? movedVec = null;
        bool released = false;

        rec.RadialWheelOpened += (x, y) => openedAt = (x, y);
        rec.RadialWheelMoved += (dx, dy) => movedVec = (dx, dy);
        rec.RadialWheelReleased += () => released = true;

        rec.ProcessFrame(new TouchFrame(T0, [
            new TouchContact(1, 0.68, 0.40, true),
            new TouchContact(2, 0.72, 0.44, true)
        ]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(300), [
            new TouchContact(1, 0.68, 0.40, true),
            new TouchContact(2, 0.72, 0.44, true)
        ]));
        Assert.NotNull(openedAt);
        Assert.Equal(0.70, openedAt!.Value.x, 3);
        Assert.Equal(0.42, openedAt!.Value.y, 3);

        // Slide 2 fingers upward to select Top slice
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(360), [
            new TouchContact(1, 0.68, 0.32, true),
            new TouchContact(2, 0.72, 0.36, true)
        ]));
        Assert.NotNull(movedVec);
        Assert.True(movedVec!.Value.dy < -0.05);

        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(400), []));
        Assert.True(released);
    }

    [Fact]
    public void TopEdgeBrightnessSlide_WorksInSafeZone_AndIgnoresCaptionCloseButtons()
    {
        var settings = new AppSettings();
        var rec = new TouchscreenGestureRecognizer(() => settings, t => DefaultResolver(settings, t));

        var deltas = new List<double>();
        rec.ScrubDelta += (_, d) => deltas.Add(d);

        // Far top-right caption Close button area (X = 0.96) -> ignored
        rec.ProcessFrame(new TouchFrame(T0, [new TouchContact(1, 0.96, 0.02, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(30), [new TouchContact(1, 0.88, 0.02, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(60), []));
        Assert.Empty(deltas);

        // Safe top border (X = 0.30 -> 0.40) -> engages smooth brightness scrub
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(200), [new TouchContact(2, 0.30, 0.02, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(240), [new TouchContact(2, 0.38, 0.02, true)]));
        rec.ProcessFrame(new TouchFrame(T0.AddMilliseconds(280), []));
        Assert.NotEmpty(deltas);
        Assert.True(deltas[0] > 0);
    }

    [Fact]
    public void ErgonomicBothEdgesBackMode_ConfiguresBothMarginsToNavigateBack()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SmoothSwipeTsTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new SettingsService(Path.Combine(tempDir, "settings.json"));
            using var coordinator = new GestureCoordinator(svc);
            var vm = new SettingsViewModel(svc, coordinator);

            vm.IsErgonomicEdgeMode = true;
            vm.SaveSettings();

            Assert.Equal(TouchscreenEdgeMode.ErgonomicBothEdgesBack, svc.Current.TouchscreenEdgeMode);
            var left = svc.Current.TouchscreenBindings.First(b => b.Trigger == TouchscreenTrigger.ScreenLeftEdgePull);
            var right = svc.Current.TouchscreenBindings.First(b => b.Trigger == TouchscreenTrigger.ScreenRightEdgePull);
            Assert.Equal(ActionType.NavigateBack, left.Action);
            Assert.Equal(ActionType.NavigateBack, right.Action);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void DesignSystemKit_FluentDarkPrimitives_ContainNoRawHexColourLiteralsExceptHitTestAlpha()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string kitPath = Path.Combine(repoRoot, "src", "SmoothSwipe", "UI", "Theme", "FluentDark.xaml");
        Assert.True(File.Exists(kitPath), $"Expected kit file at {kitPath}");

        string xaml = File.ReadAllText(kitPath);
        var matches = Regex.Matches(xaml, @"#[0-9A-Fa-f]{6,8}\b")
            .Select(m => m.Value)
            .Where(hex => !string.Equals(hex, "#01000000", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Empty(matches);
    }

    [Fact]
    public void AllWpfWindowsAndDesignTokens_InstantiateCleanlyOnStaThread()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    var app = new System.Windows.Application
                    {
                        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                    };
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/SmoothSwipe;component/UI/Theme/DesignTokens.xaml")
                    });
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/SmoothSwipe;component/UI/Theme/FluentDark.xaml")
                    });
                }

                string tempDir = Path.Combine(Path.GetTempPath(), "SmoothSwipeSta_" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(tempDir);
                try
                {
                    var svc = new SettingsService(Path.Combine(tempDir, "settings.json"));
                    using var coord = new GestureCoordinator(svc);

                    var settingsWin = new SmoothSwipe.UI.SettingsWindow(svc, coord, _ => { });
                    settingsWin.Measure(new System.Windows.Size(1000, 700));
                    settingsWin.Arrange(new System.Windows.Rect(0, 0, 1000, 700));
                    settingsWin.PrepareForExit();
                    settingsWin.Close();

                    var edgeWin = new SmoothSwipe.UI.PredictiveEdgeOverlayWindow();
                    edgeWin.Measure(new System.Windows.Size(156, 64));
                    edgeWin.Close();

                    var radialWin = new SmoothSwipe.UI.RadialWheelWindow();
                    radialWin.Measure(new System.Windows.Size(310, 310));
                    radialWin.Close();

                    var osdWin = new SmoothSwipe.UI.OsdWindow();
                    osdWin.Measure(new System.Windows.Size(310, 80));
                    osdWin.Close();
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(staException);
    }
}
