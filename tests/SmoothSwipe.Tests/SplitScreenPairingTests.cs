using SmoothSwipe.Actions;
using SmoothSwipe.Models;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class SplitScreenPairingTests
{
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const nint SC_MINIMIZE = 0xF020;
    private const nint SC_RESTORE = 0xF120;
    private const nint SC_MAXIMIZE = 0xF030;

    private sealed class FakeWindow
    {
        public nint Hwnd { get; init; }
        public string Title { get; set; } = "App";
        public string ClassName { get; set; } = "Chrome_WidgetWin_1";
        public bool Visible { get; set; } = true;
        public bool Cloaked { get; set; }
        public bool Iconic { get; set; }
        public bool Zoomed { get; set; }
        public long Style { get; set; } = WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
        public long ExStyle { get; set; }
        public byte Alpha { get; set; } = 255;
        public bool HasAlpha { get; set; }
        public ScreenRect Rect { get; set; }
    }

    private sealed class FakeSpotlightOverlay : ISpotlightOverlay
    {
        public nint Handle => 9999;
        public bool IsShown { get; private set; }
        public nint LastTarget { get; private set; }
        public double LastOpacity { get; private set; }

        public void ShowBehind(nint targetHwnd, double dimOpacity)
        {
            IsShown = true;
            LastTarget = targetHwnd;
            LastOpacity = dimOpacity;
        }

        public void HideOverlay() => IsShown = false;
        public void CloseOverlay() => IsShown = false;
    }

    private sealed class FakePlatform : IWindowPlatform
    {
        public List<FakeWindow> Windows { get; } = [];
        public List<ScreenRect> Monitors { get; } = [new(0, 0, 1920, 1040)];
        public nint ForegroundHwnd { get; set; }
        public DateTime UtcNow { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public List<(nint Hwnd, nint InsertAfter, int X, int Y, int W, int H, uint Flags)> SetWindowPosCalls { get; } = [];

        private FakeWindow? Find(nint hwnd) => Windows.FirstOrDefault(w => w.Hwnd == hwnd);

        public IReadOnlyList<nint> EnumerateTopLevelWindows() => Windows.Select(w => w.Hwnd).ToList();
        public nint GetForegroundWindow() => ForegroundHwnd;
        public bool IsWindow(nint hwnd) => Find(hwnd) is not null;
        public bool IsWindowVisible(nint hwnd) => Find(hwnd)?.Visible ?? false;
        public bool IsWindowCloaked(nint hwnd) => Find(hwnd)?.Cloaked ?? false;
        public bool IsIconic(nint hwnd) => Find(hwnd)?.Iconic ?? false;
        public bool IsZoomed(nint hwnd) => Find(hwnd)?.Zoomed ?? false;
        public long GetWindowStyle(nint hwnd) => Find(hwnd)?.Style ?? 0;
        public long GetWindowExStyle(nint hwnd) => Find(hwnd)?.ExStyle ?? 0;
        public bool SetWindowExStyle(nint hwnd, long newExStyle)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            w.ExStyle = newExStyle;
            return true;
        }
        public bool TryGetLayeredAlpha(nint hwnd, out byte alpha)
        {
            var w = Find(hwnd);
            if (w is not null && w.HasAlpha)
            {
                alpha = w.Alpha;
                return true;
            }
            alpha = 255;
            return false;
        }
        public bool SetLayeredAlpha(nint hwnd, byte alpha)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            w.Alpha = alpha;
            w.HasAlpha = true;
            return true;
        }
        public nint GetOwnerWindow(nint hwnd) => 0;
        public nint GetRootOwnerWindow(nint hwnd) => hwnd;
        public string GetWindowClassName(nint hwnd) => Find(hwnd)?.ClassName ?? string.Empty;
        public string GetWindowTitle(nint hwnd) => Find(hwnd)?.Title ?? string.Empty;
        public string GetForegroundProcessName() => "chrome";
        public bool PostSysCommand(nint hwnd, nint command)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            if (command == SC_MINIMIZE)
            {
                w.Iconic = true;
                w.Zoomed = false;
                if (ForegroundHwnd == hwnd) ForegroundHwnd = 0;
            }
            else if (command == SC_RESTORE)
            {
                w.Iconic = false;
                w.Zoomed = false;
                ForegroundHwnd = hwnd;
            }
            else if (command == SC_MAXIMIZE)
            {
                w.Iconic = false;
                w.Zoomed = true;
            }
            return true;
        }
        public bool PostClose(nint hwnd) => Windows.RemoveAll(w => w.Hwnd == hwnd) > 0;
        public bool SetTopMost(nint hwnd, bool topMost)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            if (topMost) w.ExStyle |= WS_EX_TOPMOST;
            else w.ExStyle &= ~WS_EX_TOPMOST;
            return true;
        }
        public bool ShowWindow(nint hwnd, int nCmdShow)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            bool wasVisible = w.Visible;
            if (nCmdShow == 0) w.Visible = false;
            else if (nCmdShow is 5 or 9)
            {
                w.Visible = true;
                w.Iconic = false;
                if (nCmdShow == 9) w.Zoomed = false;
            }
            return wasVisible;
        }
        public bool GetWindowRect(nint hwnd, out ScreenRect rect)
        {
            var w = Find(hwnd);
            if (w is null)
            {
                rect = default;
                return false;
            }
            rect = w.Rect;
            return true;
        }
        public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags)
        {
            SetWindowPosCalls.Add((hwnd, insertAfter, x, y, width, height, flags));
            var w = Find(hwnd);
            if (w is null) return false;
            if ((flags & 0x0002) == 0 && (flags & 0x0001) == 0) // neither NOMOVE nor NOSIZE
            {
                w.Rect = new ScreenRect(x, y, x + width, y + height);
            }
            return true;
        }
        public bool TryGetMonitorWorkArea(nint hwnd, out ScreenRect workArea)
        {
            var w = Find(hwnd);
            if (w is not null)
            {
                foreach (var m in Monitors)
                {
                    if (m.Contains(w.Rect.CenterX, w.Rect.CenterY))
                    {
                        workArea = m;
                        return true;
                    }
                }
            }
            workArea = Monitors[0];
            return true;
        }
        public IReadOnlyList<ScreenRect> GetAllMonitorWorkAreas() => Monitors;
        public void AllowSetForegroundWindow() { }
        public bool ForceForegroundWindow(nint hwnd)
        {
            if (Find(hwnd) is null) return false;
            ForegroundHwnd = hwnd;
            return true;
        }
        public void SendNavigationKey(bool forward, bool useBrowserKey) { }
        public void SendTabSwitch(bool previous) { }
    }

    private static (FakePlatform platform, FakeWindow left, FakeWindow right) CreateSideBySidePair()
    {
        var platform = new FakePlatform();
        // Include realistic Win11 DWM invisible resize borders (-7..967 and 953..1927)
        var left = new FakeWindow { Hwnd = 101, Title = "Chrome", Rect = new ScreenRect(-7, 0, 967, 1047) };
        var right = new FakeWindow { Hwnd = 102, Title = "VS Code", Rect = new ScreenRect(953, 0, 1927, 1047) };
        platform.Windows.Add(left);
        platform.Windows.Add(right);
        platform.ForegroundHwnd = left.Hwnd;
        return (platform, left, right);
    }

    [Fact]
    public void Detector_PairsSideBySideWindowsWithDwmBorderOverlap_AndIgnoresBuriedWindow()
    {
        var (platform, left, right) = CreateSideBySidePair();
        var buriedRight = new FakeWindow { Hwnd = 103, Title = "Buried", Rect = new ScreenRect(953, 0, 1927, 1047) };
        platform.Windows.Add(buriedRight);

        var group = SplitScreenGroupDetector.DetectGroup(left.Hwnd, platform, h => platform.IsWindowVisible(h) && !platform.IsIconic(h));

        Assert.Equal([left.Hwnd, right.Hwnd], group);
        Assert.DoesNotContain(buriedRight.Hwnd, group);
    }

    [Fact]
    public void Detector_PairsTopBottomSplitAndThreeUpSnapLayout()
    {
        var platform = new FakePlatform();
        var left = new FakeWindow { Hwnd = 201, Title = "Browser", Rect = new ScreenRect(0, 0, 960, 1040) };
        var topRight = new FakeWindow { Hwnd = 202, Title = "Terminal", Rect = new ScreenRect(960, 0, 1920, 520) };
        var bottomRight = new FakeWindow { Hwnd = 203, Title = "Notes", Rect = new ScreenRect(960, 520, 1920, 1040) };
        platform.Windows.AddRange([left, topRight, bottomRight]);

        var group = SplitScreenGroupDetector.DetectGroup(left.Hwnd, platform, _ => true);

        Assert.Equal(3, group.Count);
        Assert.Contains(left.Hwnd, group);
        Assert.Contains(topRight.Hwnd, group);
        Assert.Contains(bottomRight.Hwnd, group);
    }

    [Fact]
    public void Detector_DoesNotPairOverlappingFloatingOrSmallWindows()
    {
        var platform = new FakePlatform();
        var a = new FakeWindow { Hwnd = 301, Title = "WinA", Rect = new ScreenRect(100, 100, 1000, 800) };
        var b = new FakeWindow { Hwnd = 302, Title = "WinB", Rect = new ScreenRect(300, 150, 1200, 850) };
        platform.Windows.AddRange([a, b]);

        var overlappingGroup = SplitScreenGroupDetector.DetectGroup(a.Hwnd, platform, _ => true);
        Assert.Equal([a.Hwnd], overlappingGroup);

        platform.Windows.Clear();
        var smallA = new FakeWindow { Hwnd = 303, Title = "SmallA", Rect = new ScreenRect(200, 200, 500, 500) };
        var smallB = new FakeWindow { Hwnd = 304, Title = "SmallB", Rect = new ScreenRect(500, 200, 800, 500) };
        platform.Windows.AddRange([smallA, smallB]);

        var smallGroup = SplitScreenGroupDetector.DetectGroup(smallA.Hwnd, platform, _ => true);
        Assert.Equal([smallA.Hwnd], smallGroup);
    }

    [Fact]
    public void MinimizeAndRestore_TreatsSplitScreenPairAsOne()
    {
        var (platform, left, right) = CreateSideBySidePair();
        var behind = new FakeWindow { Hwnd = 104, Title = "Explorer", Rect = new ScreenRect(100, 100, 1200, 900) };
        platform.Windows.Add(behind);

        using var svc = new WindowActionService(() => new AppSettings { PairSplitScreenWindows = true }, platform, enableWinEventHooks: false);

        var minFb = svc.Execute(ActionType.MinimizeWindow);
        Assert.NotNull(minFb);
        Assert.Equal("Minimized Pair", minFb.Value.Title);
        Assert.True(left.Iconic);
        Assert.True(right.Iconic);
        Assert.False(behind.Iconic);

        platform.UtcNow = platform.UtcNow.AddSeconds(1);
        var restoreFb = svc.Execute(ActionType.RestoreLastWindow);
        Assert.NotNull(restoreFb);
        Assert.Equal("Restored Pair", restoreFb.Value.Title);
        Assert.False(left.Iconic);
        Assert.False(right.Iconic);
    }

    [Fact]
    public void GhostMode_OpacityScrub_ClickThrough_And_Pin_AffectBothPairedWindows()
    {
        var (platform, left, right) = CreateSideBySidePair();
        var settings = new AppSettings { PairSplitScreenWindows = true, GhostModeOpacityPercent = 30, GhostModeSmoothFade = false };
        using var svc = new WindowActionService(() => settings, platform, enableWinEventHooks: false);

        // Ghost Mode ON
        var ghostOn = svc.Execute(ActionType.ToggleGhostMode);
        Assert.NotNull(ghostOn);
        Assert.NotEqual(0, left.ExStyle & WS_EX_LAYERED);
        Assert.NotEqual(0, right.ExStyle & WS_EX_LAYERED);
        Assert.Equal(left.Alpha, right.Alpha);

        // Opacity Scrub
        var scrubFb = svc.ExecuteScrub(ActionType.ScrubWindowOpacity, 0.25);
        Assert.NotNull(scrubFb);
        Assert.Equal(left.Alpha, right.Alpha);

        // Click-Through ON -> simulate losing foreground -> Click-Through OFF restores both
        var ctOn = svc.Execute(ActionType.ToggleGhostClickThrough);
        Assert.Equal("Click-Through On", ctOn?.Title);
        Assert.NotEqual(0, left.ExStyle & WS_EX_TRANSPARENT);
        Assert.NotEqual(0, right.ExStyle & WS_EX_TRANSPARENT);

        platform.ForegroundHwnd = 0;
        var ctOff = svc.Execute(ActionType.ToggleGhostClickThrough);
        Assert.Equal("Click-Through Off", ctOff?.Title);
        Assert.Equal(0, left.ExStyle & WS_EX_TRANSPARENT);
        Assert.Equal(0, right.ExStyle & WS_EX_TRANSPARENT);

        platform.ForegroundHwnd = left.Hwnd;
        // Ghost Mode OFF
        var ghostOff = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Equal("Ghost Mode Off", ghostOff?.Title);
        Assert.Equal(0, left.ExStyle & WS_EX_LAYERED);
        Assert.Equal(0, right.ExStyle & WS_EX_LAYERED);

        // Pin to Top ON/OFF
        var pinOn = svc.Execute(ActionType.TogglePinToTop);
        Assert.Equal("Always on Top", pinOn?.Title);
        Assert.NotEqual(0, left.ExStyle & WS_EX_TOPMOST);
        Assert.NotEqual(0, right.ExStyle & WS_EX_TOPMOST);

        var pinOff = svc.Execute(ActionType.TogglePinToTop);
        Assert.Equal("Unpinned (Normal)", pinOff?.Title);
        Assert.Equal(0, left.ExStyle & WS_EX_TOPMOST);
        Assert.Equal(0, right.ExStyle & WS_EX_TOPMOST);
    }

    [Fact]
    public void ThrowToNextMonitor_MovesBothPairedWindowsPreservingSplitLayout()
    {
        var platform = new FakePlatform();
        platform.Monitors.Add(new ScreenRect(1920, 0, 3840, 1040));
        var left = new FakeWindow { Hwnd = 401, Title = "LeftApp", Rect = new ScreenRect(0, 0, 960, 1040) };
        var right = new FakeWindow { Hwnd = 402, Title = "RightApp", Rect = new ScreenRect(960, 0, 1920, 1040) };
        platform.Windows.AddRange([left, right]);
        platform.ForegroundHwnd = left.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings { PairSplitScreenWindows = true }, platform, enableWinEventHooks: false);
        var fb = svc.Execute(ActionType.ThrowToNextMonitor);

        Assert.NotNull(fb);
        Assert.Equal(new ScreenRect(1920, 0, 2880, 1040), left.Rect);
        Assert.Equal(new ScreenRect(2880, 0, 3840, 1040), right.Rect);
    }

    [Fact]
    public void ShelfAndUnshelf_TreatsSplitScreenPairAsOne()
    {
        var (platform, left, right) = CreateSideBySidePair();
        using var svc = new WindowActionService(() => new AppSettings { PairSplitScreenWindows = true }, platform, enableWinEventHooks: false);

        var shelfFb = svc.Execute(ActionType.ShelfWindowLeft);
        Assert.Equal("Shelved Pair Left", shelfFb?.Title);
        Assert.False(left.Visible);
        Assert.False(right.Visible);
        Assert.True(svc.ShelfService.IsShelved(left.Hwnd));
        Assert.True(svc.ShelfService.IsShelved(right.Hwnd));
        Assert.Single(svc.ShelfService.ShelvedWindows);

        Assert.True(svc.ShelfService.UnshelfWindow(left.Hwnd));
        Assert.True(left.Visible);
        Assert.True(right.Visible);
        Assert.Equal(new ScreenRect(-7, 0, 967, 1047), left.Rect);
        Assert.Equal(new ScreenRect(953, 0, 1927, 1047), right.Rect);
    }

    [Fact]
    public void FocusSpotlight_PlacesOverlayBehindBothPairedWindows()
    {
        var (platform, left, right) = CreateSideBySidePair();
        var overlay = new FakeSpotlightOverlay();
        using var svc = new WindowActionService(
            () => new AppSettings { PairSplitScreenWindows = true },
            platform,
            () => overlay,
            enableWinEventHooks: false);

        var fb = svc.Execute(ActionType.ToggleFocusSpotlight);
        Assert.Equal("Focus Spotlight On", fb?.Title);
        Assert.True(overlay.IsShown);

        // Partner window (right) is positioned after left, and overlay is placed behind right
        Assert.Contains(platform.SetWindowPosCalls, c => c.Hwnd == right.Hwnd && c.InsertAfter == left.Hwnd);
        Assert.Contains(platform.SetWindowPosCalls, c => c.Hwnd == overlay.Handle && c.InsertAfter == right.Hwnd);
    }

    [Fact]
    public void WhenPairSplitScreenWindowsDisabled_OnlyAffectsForegroundWindow()
    {
        var (platform, left, right) = CreateSideBySidePair();
        using var svc = new WindowActionService(() => new AppSettings { PairSplitScreenWindows = false }, platform, enableWinEventHooks: false);

        var minFb = svc.Execute(ActionType.MinimizeWindow);
        Assert.Equal("Minimized", minFb?.Title);
        Assert.True(left.Iconic);
        Assert.False(right.Iconic);
    }
}
