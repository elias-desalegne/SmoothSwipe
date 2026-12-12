using System.IO;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.UI;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class ProSuperGestureTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static TouchFrame Frame(DateTime t, params (uint id, double x, double y)[] pts)
    {
        var contacts = pts.Select(p => new TouchContact(p.id, p.x, p.y, true)).ToList();
        return new TouchFrame(t, contacts);
    }

    [Fact]
    public void TipTapLeft_TwoRestingFingersPlusLeftThirdTap_FiresTipTapLeftAndNotThreeFingerTap()
    {
        var settings = new AppSettings { TapMaxDurationMs = 210, TapMaxMovement = 0.035, GestureCooldownMs = 200 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 2 fingers rest stationary at x=0.50 and x=0.60 (centroid = 0.55)
        recognizer.ProcessFrame(Frame(T0, (1, 0.50, 0.50), (2, 0.60, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.50, 0.50), (2, 0.60, 0.50)));
        // 3rd finger taps to the LEFT at x=0.35
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(70), (1, 0.50, 0.50), (2, 0.60, 0.50), (3, 0.35, 0.50)));
        // 3rd finger lifts back to 2 resting fingers
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(120), (1, 0.50, 0.50), (2, 0.60, 0.50)));
        // Eventually user lifts resting fingers
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(160)));

        Assert.Single(fired);
        Assert.Equal(GestureTrigger.TipTapLeft, fired[0]);
    }

    [Fact]
    public void TipTapRight_RapidDoubleTapWithoutLiftingRestingFingers_FiresTwice()
    {
        var settings = new AppSettings { TapMaxDurationMs = 210, TapMaxMovement = 0.035, GestureCooldownMs = 150 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // Rest 2 fingers at x=0.40, 0.50 (centroid 0.45)
        recognizer.ProcessFrame(Frame(T0, (1, 0.40, 0.50), (2, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.40, 0.50), (2, 0.50, 0.50)));

        // First TipTap Right (x=0.68)
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(70), (1, 0.40, 0.50), (2, 0.50, 0.50), (3, 0.68, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(120), (1, 0.40, 0.50), (2, 0.50, 0.50)));

        // Second TipTap Right 180ms later without lifting fingers 1 & 2
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(280), (1, 0.40, 0.50), (2, 0.50, 0.50), (4, 0.70, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(330), (1, 0.40, 0.50), (2, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(380)));

        Assert.Equal(2, fired.Count);
        Assert.Equal(GestureTrigger.TipTapRight, fired[0]);
        Assert.Equal(GestureTrigger.TipTapRight, fired[1]);
    }

    [Fact]
    public void TipTap_WhenTwoFingersWereScrolling_DoesNotMisfire()
    {
        var settings = new AppSettings { TapMaxDurationMs = 210, TapMaxMovement = 0.035, GestureCooldownMs = 150 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 2 fingers scroll downward by 0.20 (exceeds TapMaxMovement)
        recognizer.ProcessFrame(Frame(T0, (1, 0.45, 0.30), (2, 0.55, 0.30)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.45, 0.50), (2, 0.55, 0.50)));
        // 3rd finger accidentally touches and lifts
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(80), (1, 0.45, 0.50), (2, 0.55, 0.50), (3, 0.70, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(120), (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(160)));

        Assert.Empty(fired);
    }

    [Fact]
    public void TopEdgeSlider_RightAndLeft_StreamsPositiveAndNegativeScrubDeltas()
    {
        var settings = new AppSettings { EnableEdgeSliders = true, ScrubSensitivity = 1.0 };
        var recognizer = new GestureRecognizer(
            () => settings,
            t => t == GestureTrigger.TopEdgeHorizontalSlide);
        var deltas = new List<(GestureTrigger Trigger, double Delta)>();
        recognizer.ScrubDelta += (t, d) => deltas.Add((t, d));

        // Top edge (y=0.06) slide RIGHT (x increases -> positive delta)
        recognizer.ProcessFrame(Frame(T0, (1, 0.30, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(20), (1, 0.38, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(40), (1, 0.45, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60)));

        // Top edge (y=0.08) slide LEFT (x decreases -> negative delta)
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(100), (2, 0.70, 0.08)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(120), (2, 0.62, 0.08)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(140), (2, 0.55, 0.08)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(160)));

        Assert.True(deltas.Count >= 4);
        Assert.All(deltas, x => Assert.Equal(GestureTrigger.TopEdgeHorizontalSlide, x.Trigger));
        Assert.True(deltas.Take(2).All(x => x.Delta > 0));
        Assert.True(deltas.Skip(2).All(x => x.Delta < 0));
    }

    [Fact]
    public void TopEdgeSlider_CenterLeftRightOrDisabledSetting_DoesNotFire()
    {
        var settings = new AppSettings { EnableEdgeSliders = true, ScrubSensitivity = 1.0 };
        var recognizer = new GestureRecognizer(() => settings, _ => true);
        var deltas = new List<(GestureTrigger, double)>();
        recognizer.ScrubDelta += (t, d) => deltas.Add((t, d));

        // Center of trackpad (y=0.50)
        recognizer.ProcessFrame(Frame(T0, (1, 0.30, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(20), (1, 0.60, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(40)));
        Assert.Empty(deltas);

        // Legacy left/right vertical edge slides must NOT fire anymore
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (2, 0.04, 0.70)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(80), (2, 0.04, 0.45)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(100)));
        Assert.Empty(deltas);

        // Disabled setting on top edge
        settings.EnableEdgeSliders = false;
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(120), (3, 0.30, 0.05)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(140), (3, 0.55, 0.05)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(160)));
        Assert.Empty(deltas);

        // Drifting down out of top edge band before engaging must NOT fire
        settings.EnableEdgeSliders = true;
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(180), (4, 0.30, 0.10)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(200), (4, 0.32, 0.30)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(220), (4, 0.50, 0.30)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(240)));
        Assert.Empty(deltas);
    }

    [Fact]
    public void CornerTaps_TopLeftAndTopRight_FireOnlyWhenEnabledAndStationary()
    {
        var settings = new AppSettings { EnableCornerTaps = false, GestureCooldownMs = 150 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // Off by default -> no misfire
        recognizer.ProcessFrame(Frame(T0, (1, 0.05, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60)));
        Assert.Empty(fired);

        // Enable corner taps -> Top-Left fires
        settings.EnableCornerTaps = true;
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(100), (1, 0.05, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(160)));
        Assert.Single(fired);
        Assert.Equal(GestureTrigger.TopLeftCornerTap, fired[0]);

        // Top-Right fires after cooldown
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(350), (2, 0.94, 0.05)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(410)));
        Assert.Equal(2, fired.Count);
        Assert.Equal(GestureTrigger.TopRightCornerTap, fired[1]);

        // Dragging out of corner does NOT fire
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(700), (3, 0.05, 0.05)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(740), (3, 0.14, 0.14)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(770)));
        Assert.Equal(2, fired.Count);
    }

    [Fact]
    public void FourFingerHold_OpensRadialWheelStreamsVectorAndReleasesWithoutTapMisfire()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350, TapMaxMovement = 0.035 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var discrete = new List<GestureTrigger>();
        int openedCount = 0;
        int releasedCount = 0;
        var vectors = new List<(double Dx, double Dy)>();

        recognizer.GestureTriggered += discrete.Add;
        recognizer.RadialWheelOpened += () => openedCount++;
        recognizer.RadialWheelMoved += (dx, dy) => vectors.Add((dx, dy));
        recognizer.RadialWheelReleased += () => releasedCount++;

        // 4 fingers land and hold still for 360ms
        recognizer.ProcessFrame(Frame(T0, (1, 0.40, 0.50), (2, 0.47, 0.50), (3, 0.53, 0.50), (4, 0.60, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(200), (1, 0.40, 0.50), (2, 0.47, 0.50), (3, 0.53, 0.50), (4, 0.60, 0.50)));
        Assert.Equal(0, openedCount);

        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(360), (1, 0.40, 0.50), (2, 0.47, 0.50), (3, 0.53, 0.50), (4, 0.60, 0.50)));
        Assert.Equal(1, openedCount);

        // Move fingers right toward slice 2
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(420), (1, 0.50, 0.50), (2, 0.57, 0.50), (3, 0.63, 0.50), (4, 0.70, 0.50)));
        Assert.Single(vectors);
        Assert.True(vectors[0].Dx > 0.08);

        // Lift fingers -> commits radial wheel, does NOT fire FourFingerTap or swipe
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(480)));
        Assert.Equal(1, releasedCount);
        Assert.Empty(discrete);
    }

    [Fact]
    public void FourFingerHold_UnevenFingerLiftOff_FreezesSelectedVectorAndDoesNotCorruptSlice()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350, TapMaxMovement = 0.035 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var vectors = new List<(double Dx, double Dy)>();
        int released = 0;

        recognizer.RadialWheelMoved += (dx, dy) => vectors.Add((dx, dy));
        recognizer.RadialWheelReleased += () => released++;

        // Hold 4 fingers at centroid x=0.50
        recognizer.ProcessFrame(Frame(T0, (1, 0.35, 0.50), (2, 0.45, 0.50), (3, 0.55, 0.50), (4, 0.65, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(360), (1, 0.35, 0.50), (2, 0.45, 0.50), (3, 0.55, 0.50), (4, 0.65, 0.50)));

        // Move right -> centroid x=0.60 (dx = +0.10 -> Slice 2 Right)
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(410), (1, 0.45, 0.50), (2, 0.55, 0.50), (3, 0.65, 0.50), (4, 0.75, 0.50)));
        Assert.Single(vectors);
        Assert.Equal(2, RadialWheelWindow.ComputeSliceIndex(vectors[^1].Dx, vectors[^1].Dy, 0.032));

        // Uneven lift-off: 3 right fingers lift first, leaving leftmost finger at x=0.45 (dx=-0.05!)
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(430), (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(445), (1, 0.45, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(460)));

        // Vector must NOT have been corrupted by partial lift-off frames
        Assert.Single(vectors);
        Assert.Equal(1, released);
    }

    [Fact]
    public void CornerTaps_EnabledWithDefaultBindings_ActuallyFiresThroughBindingGate()
    {
        var settings = new AppSettings { EnableCornerTaps = true, GestureCooldownMs = 150 };
        bool IsBound(GestureTrigger t) =>
            settings.Bindings.Any(b => b.Trigger == t && b.Enabled && b.Action != ActionType.None);

        var recognizer = new GestureRecognizer(() => settings, _ => false, IsBound);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(Frame(T0, (1, 0.05, 0.05)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(250), (2, 0.95, 0.05)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(310)));

        Assert.Equal([GestureTrigger.TopLeftCornerTap, GestureTrigger.TopRightCornerTap], fired);
    }

    [Theory]
    [InlineData(0.0, 0.0, -1)]     // Center deadzone
    [InlineData(0.0, -1.0, 0)]     // Top
    [InlineData(1.0, -1.0, 1)]     // Top-Right
    [InlineData(1.0, 0.0, 2)]      // Right
    [InlineData(1.0, 1.0, 3)]      // Bottom-Right
    [InlineData(0.0, 1.0, 4)]      // Bottom
    [InlineData(-1.0, 1.0, 5)]     // Bottom-Left
    [InlineData(-1.0, 0.0, 6)]     // Left
    [InlineData(-1.0, -1.0, 7)]    // Top-Left
    public void RadialWheel_ComputeSliceIndex_MapsAllEightDirectionsAndDeadzone(double dx, double dy, int expectedSlice)
    {
        int actual = RadialWheelWindow.ComputeSliceIndex(dx, dy, deadzone: 0.2);
        Assert.Equal(expectedSlice, actual);
    }

    [Fact]
    public void TwoFingerDoubleTap_TriggersReload_WhileSingleTapDoesNot()
    {
        var settings = new AppSettings();
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // First 2-finger tap
        recognizer.ProcessFrame(Frame(T0, (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60)));
        Assert.Empty(fired);

        // Second 2-finger tap within 360ms
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(180), (3, 0.45, 0.50), (4, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(230)));

        Assert.Single(fired, GestureTrigger.TwoFingerDoubleTap);
    }

    [Fact]
    public void ThreeFingerHold_TriggersOnce_WithoutFiringTapOnLift()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        recognizer.ProcessFrame(Frame(T0, (1, 0.40, 0.50), (2, 0.50, 0.50), (3, 0.60, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(370), (1, 0.40, 0.50), (2, 0.50, 0.50), (3, 0.60, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(420)));

        Assert.Single(fired, GestureTrigger.ThreeFingerHold);
    }

    [Fact]
    public void SnipVaultService_CapturesPersistsAndDeletesCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SmoothSwipeVaultTest_{Guid.NewGuid():N}");
        try
        {
            var vault = new SmoothSwipe.Services.SnipVaultService(
                tempDir,
                (_, _, w, h) => new System.Drawing.Bitmap(w, h));
            var entry = vault.CaptureRegion(0, 0, 20, 20, isFullScreen: false);
            Assert.NotNull(entry);
            Assert.True(File.Exists(entry.FilePath));
            Assert.Single(vault.GetEntries());

            // Reload from disk to verify persistence across restarts
            var reloaded = new SmoothSwipe.Services.SnipVaultService(tempDir);
            Assert.Single(reloaded.GetEntries());

            reloaded.DeleteEntry(entry);
            Assert.Empty(reloaded.GetEntries());
            Assert.False(File.Exists(entry.FilePath));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsService_MigratesV4ToV5_AddsReloadSnipAndSnipVault()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"SmoothSwipeSettingsV4_{Guid.NewGuid():N}.json");
        try
        {
            var v4 = new AppSettings { SettingsVersion = 4 };
            // Simulate v4 FourFingerHold = OpenRadialWheel
            var fh = v4.Bindings.First(b => b.Trigger == GestureTrigger.FourFingerHold);
            fh.Action = ActionType.OpenRadialWheel;

            var svc = new SmoothSwipe.Services.SettingsService(tempPath);
            svc.Save(v4);

            // Force version back to 4 in JSON and reload
            string raw = File.ReadAllText(tempPath).Replace($"\"SettingsVersion\": {AppSettings.LatestSettingsVersion}", "\"SettingsVersion\": 4");
            File.WriteAllText(tempPath, raw);

            var reloaded = new SmoothSwipe.Services.SettingsService(tempPath).Current;
            Assert.Equal(AppSettings.LatestSettingsVersion, reloaded.SettingsVersion);
            Assert.Equal(ActionType.StartRegionSnip, reloaded.Bindings.First(b => b.Trigger == GestureTrigger.TwoFingerHold).Action);
            Assert.Equal(ActionType.ReloadPage, reloaded.Bindings.First(b => b.Trigger == GestureTrigger.OneFingerRestTipTap).Action);
            Assert.Equal(ActionType.OpenSnipVault, reloaded.Bindings.First(b => b.Trigger == GestureTrigger.ThreeFingerHold).Action);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void OneFingerRestTipTap_TriggersReload_WithoutFiringOnNormalTwoFingerTap()
    {
        var settings = new AppSettings();
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // Normal 2-finger tap (both land together and lift together) must NOT fire OneFingerRestTipTap
        recognizer.ProcessFrame(Frame(T0, (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(50)));
        Assert.Empty(fired);

        // Rest finger 1 for 40ms, tap finger 2, lift finger 2 while finger 1 stays down
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(300), (3, 0.45, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(340), (3, 0.45, 0.50), (4, 0.58, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(400), (3, 0.45, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(450)));

        Assert.Single(fired, GestureTrigger.OneFingerRestTipTap);
    }

    [Fact]
    public void TwoFingerHold_TriggersLiveSnip_AndDoesNotFireDuringTwoFingerScroll()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 2-finger scroll -> must NOT fire TwoFingerHold
        recognizer.ProcessFrame(Frame(T0, (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(80), (1, 0.45, 0.65), (2, 0.55, 0.65)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(400), (1, 0.45, 0.65), (2, 0.55, 0.65)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(450)));
        Assert.Empty(fired);

        // Stationary 2-finger hold >= 350ms -> fires TwoFingerHold
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(800), (3, 0.45, 0.50), (4, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(1170), (3, 0.45, 0.50), (4, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(1220)));
        Assert.Single(fired, GestureTrigger.TwoFingerHold);
    }

    [Fact]
    public void OneFingerDoubleTapHold_TriggersLiveSnipAndReleaseOnLift()
    {
        var settings = new AppSettings();
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        int released = 0;
        recognizer.GestureTriggered += fired.Add;
        recognizer.LiveSnipReleased += () => released++;

        // First quick 1-finger tap
        recognizer.ProcessFrame(Frame(T0, (1, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60)));

        // Second tap lands within 340ms and holds stationary >= 210ms
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(180), (2, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(410), (2, 0.50, 0.50)));
        Assert.Single(fired, GestureTrigger.OneFingerDoubleTapHold);
        Assert.Equal(0, released);

        // Slide finger to size region, then lift -> LiveSnipReleased fires
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(480), (2, 0.70, 0.70)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(520)));
        Assert.Equal(1, released);
    }

    [Fact]
    public void ThreeFingerHold_WithStaggeredTwoThenThreeLanding_StillFiresInsteadOfBeingBlockedByTipTap()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350, TapMaxDurationMs = 210 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 2 fingers land 60ms before 3rd finger (which arms _tipTapCandidate)
        recognizer.ProcessFrame(Frame(T0, (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.45, 0.50), (2, 0.55, 0.50), (3, 0.65, 0.50)));
        // All 3 fingers stay held past TapMaxDurationMs (300ms) and RadialHoldDurationMs (350ms)
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(430), (1, 0.45, 0.50), (2, 0.55, 0.50), (3, 0.65, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(480)));

        Assert.Single(fired, GestureTrigger.ThreeFingerHold);
    }

    [Fact]
    public void TipTap_FollowedByRestingTwoFingers_DoesNotTriggerTwoFingerHold()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350, TapMaxDurationMs = 210, GestureCooldownMs = 150 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // Rest 2 fingers, perform TipTapRight, then keep 2 fingers resting for 600ms
        recognizer.ProcessFrame(Frame(T0, (1, 0.40, 0.50), (2, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.40, 0.50), (2, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(70), (1, 0.40, 0.50), (2, 0.50, 0.50), (3, 0.68, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(120), (1, 0.40, 0.50), (2, 0.50, 0.50)));
        // User pauses with 2 fingers still down for 600ms (past 350ms TwoFingerHold threshold)
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(720), (1, 0.40, 0.50), (2, 0.50, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(760)));

        Assert.Single(fired, GestureTrigger.TipTapRight);
    }

    [Fact]
    public void CursorMove_FollowedByBriefTwoFingerPause_DoesNotPrematurelyFireTwoFingerHold()
    {
        var settings = new AppSettings { RadialHoldDurationMs = 350 };
        var recognizer = new GestureRecognizer(() => settings, _ => false);
        var fired = new List<GestureTrigger>();
        recognizer.GestureTriggered += fired.Add;

        // 1-finger cursor movement (> 0.04), then 2nd finger drops and pauses 380ms (< 350+130ms)
        recognizer.ProcessFrame(Frame(T0, (1, 0.30, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.45, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(70), (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(450), (1, 0.45, 0.50), (2, 0.55, 0.50)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(490)));

        Assert.Empty(fired);
    }

    [Fact]
    public void TwoFingerScrollBurst_FollowedImmediatelyByTopEdgeTouch_DoesNotEngageTopEdgeSlider()
    {
        var settings = new AppSettings { EnableEdgeSliders = true, ScrubSensitivity = 1.0 };
        var recognizer = new GestureRecognizer(() => settings, t => t == GestureTrigger.TopEdgeHorizontalSlide);
        var deltas = new List<(GestureTrigger, double)>();
        recognizer.ScrubDelta += (t, d) => deltas.Add((t, d));

        // 2-finger scroll, lift, then 100ms later touch near top edge
        recognizer.ProcessFrame(Frame(T0, (1, 0.45, 0.40), (2, 0.55, 0.40)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(60), (1, 0.45, 0.60), (2, 0.55, 0.60)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(80)));

        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(180), (3, 0.30, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(220), (3, 0.42, 0.06)));
        recognizer.ProcessFrame(Frame(T0.AddMilliseconds(260)));

        Assert.Empty(deltas);
    }
}
