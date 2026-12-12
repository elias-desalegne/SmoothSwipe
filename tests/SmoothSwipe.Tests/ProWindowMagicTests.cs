using System.IO;
using SmoothSwipe.Actions;
using SmoothSwipe.Models;
using SmoothSwipe.Services;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class ProWindowMagicTests
{
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const nint SC_MAXIMIZE = 0xF030;

    private sealed class MockWindow
    {
        public nint Hwnd { get; init; }
        public string Title { get; set; } = "App";
        public string ClassName { get; set; } = "Chrome_WidgetWin_1";
        public bool Visible { get; set; } = true;
        public bool Iconic { get; set; }
        public bool Zoomed { get; set; }
        public long Style { get; set; } = WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
        public long ExStyle { get; set; }
        public byte Alpha { get; set; } = 255;
        public bool HasAlpha { get; set; }
        public ScreenRect Rect { get; set; } = new(100, 100, 1100, 740);
    }

    private sealed class MockSpotlightOverlay : ISpotlightOverlay
    {
        public nint Handle => 9999;
        public bool IsShown { get; private set; }
        public bool IsClosed { get; private set; }
        public nint LastTargetHwnd { get; private set; }
        public double LastOpacity { get; private set; }

        public void ShowBehind(nint targetHwnd, double dimOpacity)
        {
            IsShown = true;
            LastTargetHwnd = targetHwnd;
            LastOpacity = dimOpacity;
        }

        public void HideOverlay() => IsShown = false;

        public void CloseOverlay()
        {
            IsShown = false;
            IsClosed = true;
        }
    }

    private sealed class MockPlatform : IWindowPlatform
    {
        public List<MockWindow> Windows { get; } = [];
        public List<ScreenRect> Monitors { get; } = [new(0, 0, 1920, 1040)];
        public nint ForegroundHwnd { get; set; }
        public string ForegroundProcessName { get; set; } = "chrome";
        public DateTime UtcNow { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public List<(nint Hwnd, nint Command)> SysCommands { get; } = [];
        public List<(nint Hwnd, nint InsertAfter, int X, int Y, int W, int H, uint Flags)> SetWindowPosCalls { get; } = [];
        public List<bool> TabSwitches { get; } = [];

        private MockWindow? Find(nint hwnd) => Windows.FirstOrDefault(w => w.Hwnd == hwnd);

        public IReadOnlyList<nint> EnumerateTopLevelWindows() => Windows.Select(w => w.Hwnd).ToList();
        public nint GetForegroundWindow() => ForegroundHwnd;
        public bool IsWindow(nint hwnd) => Find(hwnd) is not null;
        public bool IsWindowVisible(nint hwnd) => Find(hwnd)?.Visible ?? false;
        public bool IsWindowCloaked(nint hwnd) => false;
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
        public string GetForegroundProcessName() => ForegroundProcessName;
        public bool PostSysCommand(nint hwnd, nint command)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            SysCommands.Add((hwnd, command));
            if (command == SC_MAXIMIZE) w.Zoomed = true;
            return true;
        }
        public bool PostClose(nint hwnd) => true;
        public bool SetTopMost(nint hwnd, bool topMost) => true;
        public bool ShowWindow(nint hwnd, int nCmdShow)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            bool wasVisible = w.Visible;
            if (nCmdShow == 0) w.Visible = false;
            else if (nCmdShow is 4 or 5) w.Visible = true;
            else if (nCmdShow == 9) { w.Visible = true; w.Zoomed = false; w.Iconic = false; }
            return wasVisible;
        }
        public bool GetWindowRect(nint hwnd, out ScreenRect rect)
        {
            var w = Find(hwnd);
            if (w is null) { rect = default; return false; }
            rect = w.Rect;
            return true;
        }
        public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags)
        {
            SetWindowPosCalls.Add((hwnd, insertAfter, x, y, width, height, flags));
            var w = Find(hwnd);
            if (w is not null && (flags & 0x0002) == 0 && (flags & 0x0001) == 0)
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
        public bool ForceForegroundWindow(nint hwnd) { ForegroundHwnd = hwnd; return true; }
        public void SendNavigationKey(bool forward, bool useBrowserKey) { }
        public List<(bool Previous, bool UsePageKeys)> TabSwitchCalls { get; } = [];
        public void SendTabSwitch(bool previous) => TabSwitches.Add(previous);
        public void SendTabSwitch(bool previous, bool usePageKeys)
        {
            TabSwitches.Add(previous);
            TabSwitchCalls.Add((previous, usePageKeys));
        }
    }

    [Fact]
    public void WindowShelf_ShelfPeekRetractUnshelfAndExitCleanup_RestoresOriginalBoundsAndMaximizedState()
    {
        var platform = new MockPlatform();
        var origRect = new ScreenRect(200, 120, 1200, 820);
        var win = new MockWindow { Hwnd = 101, Title = "VS Code", Rect = origRect, Zoomed = true };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var svc = new WindowActionService(() => new AppSettings(), platform, enableWinEventHooks: false);
        ShelvedWindowState? shelvedEvent = null;
        nint unshelvedHwnd = 0;
        svc.ShelfService.WindowShelved += s => shelvedEvent = s;
        svc.ShelfService.WindowUnshelved += h => unshelvedHwnd = h;

        // 1. Shelf left
        var fb = svc.Execute(ActionType.ShelfWindowLeft);
        Assert.NotNull(fb);
        Assert.Equal("Shelved Left", fb.Value.Title);
        Assert.False(win.Visible);
        Assert.NotNull(shelvedEvent);
        Assert.True(svc.ShelfService.IsShelved(win.Hwnd));

        // 2. Peek shows window docked at left edge
        Assert.True(svc.ShelfService.PeekWindow(win.Hwnd));
        Assert.True(win.Visible);
        Assert.Equal(0, win.Rect.Left);

        // 3. Retract hides window again
        Assert.True(svc.ShelfService.RetractPeek(win.Hwnd));
        Assert.False(win.Visible);

        // 4. Dispose (app exit) cleanly restores all shelved windows to original bounds + maximized state!
        svc.Dispose();
        Assert.True(win.Visible);
        Assert.Equal(origRect, win.Rect);
        Assert.True(win.Zoomed);
        Assert.Equal(win.Hwnd, unshelvedHwnd);
    }

    [Fact]
    public void FocusSpotlight_TracksActiveWindowBehindZOrder_PausesOnDesktop_AndClosesOnDispose()
    {
        var platform = new MockPlatform();
        var winA = new MockWindow { Hwnd = 201, Title = "Word" };
        var winB = new MockWindow { Hwnd = 202, Title = "Browser" };
        var desktop = new MockWindow { Hwnd = 203, Title = "Program Manager", ClassName = "Progman" };
        platform.Windows.AddRange([winA, winB, desktop]);
        platform.ForegroundHwnd = winA.Hwnd;

        var overlay = new MockSpotlightOverlay();
        var svc = new WindowActionService(() => new AppSettings { FocusSpotlightDimPercent = 65 }, platform, () => overlay, enableWinEventHooks: false);

        // Toggle ON -> overlay positioned directly behind winA
        var fbOn = svc.Execute(ActionType.ToggleFocusSpotlight);
        Assert.NotNull(fbOn);
        Assert.Equal("Focus Spotlight On", fbOn.Value.Title);
        Assert.True(svc.SpotlightService.IsActive);
        Assert.True(overlay.IsShown);
        Assert.Equal(winA.Hwnd, overlay.LastTargetHwnd);
        Assert.Equal(0.65, overlay.LastOpacity, 2);
        Assert.Contains(platform.SetWindowPosCalls, c => c.Hwnd == overlay.Handle && c.InsertAfter == winA.Hwnd);

        // Switch active window to winB -> overlay follows directly behind winB
        platform.ForegroundHwnd = winB.Hwnd;
        svc.SpotlightService.OnForegroundWindowChanged(winB.Hwnd);
        Assert.Equal(winB.Hwnd, overlay.LastTargetHwnd);
        Assert.Contains(platform.SetWindowPosCalls, c => c.Hwnd == overlay.Handle && c.InsertAfter == winB.Hwnd);

        // Switch to Desktop -> overlay hides gracefully
        svc.SpotlightService.OnForegroundWindowChanged(desktop.Hwnd);
        Assert.False(overlay.IsShown);

        // Switch back to winA, then destroy winA -> follows winB
        platform.ForegroundHwnd = winA.Hwnd;
        svc.SpotlightService.OnForegroundWindowChanged(winA.Hwnd);
        Assert.True(overlay.IsShown);

        platform.ForegroundHwnd = winB.Hwnd;
        svc.SpotlightService.OnWindowDestroyed(winA.Hwnd);
        Assert.Equal(winB.Hwnd, overlay.LastTargetHwnd);

        // Dispose cleans up overlay
        svc.Dispose();
        Assert.True(overlay.IsClosed);
        Assert.False(svc.SpotlightService.IsActive);
    }

    [Fact]
    public void FocusSpotlight_SwitchingFromTopMostToNormalWindow_DemotesOverlayWithHwndNoTopMost()
    {
        const int WS_EX_TOPMOST = 0x00000008;
        nint HWND_NOTOPMOST = new(-2);

        var platform = new MockPlatform();
        var pinnedWin = new MockWindow { Hwnd = 211, Title = "Pinned Notes", ExStyle = WS_EX_TOPMOST };
        var normalWin = new MockWindow { Hwnd = 212, Title = "Browser", ExStyle = 0 };
        platform.Windows.AddRange([pinnedWin, normalWin]);
        platform.ForegroundHwnd = pinnedWin.Hwnd;

        var overlay = new MockSpotlightOverlay();
        using var svc = new WindowActionService(() => new AppSettings(), platform, () => overlay, enableWinEventHooks: false);

        svc.Execute(ActionType.ToggleFocusSpotlight);
        platform.SetWindowPosCalls.Clear();

        // Switch from topmost window to normal window -> must demote overlay via HWND_NOTOPMOST before placing behind normalWin
        platform.ForegroundHwnd = normalWin.Hwnd;
        svc.SpotlightService.OnForegroundWindowChanged(normalWin.Hwnd);

        int demoteIdx = platform.SetWindowPosCalls.FindIndex(c => c.Hwnd == overlay.Handle && c.InsertAfter == HWND_NOTOPMOST);
        int placeIdx = platform.SetWindowPosCalls.FindIndex(c => c.Hwnd == overlay.Handle && c.InsertAfter == normalWin.Hwnd);
        Assert.True(demoteIdx >= 0, "Expected HWND_NOTOPMOST demotion call when targeting a non-topmost window.");
        Assert.True(placeIdx > demoteIdx, "Expected SetWindowPos behind target window AFTER HWND_NOTOPMOST demotion.");
    }

    [Fact]
    public void WindowShelf_UnshelfFirstWindowAndShelfNewWindow_ReusesFreedSlotWithoutCollision()
    {
        var platform = new MockPlatform();
        var winA = new MockWindow { Hwnd = 111, Title = "Win A" };
        var winB = new MockWindow { Hwnd = 112, Title = "Win B" };
        var winC = new MockWindow { Hwnd = 113, Title = "Win C" };
        platform.Windows.AddRange([winA, winB, winC]);

        using var svc = new WindowActionService(() => new AppSettings(), platform, enableWinEventHooks: false);

        var sA = svc.ShelfService.ShelfWindow(winA.Hwnd, ShelfEdge.Left, "Win A");
        var sB = svc.ShelfService.ShelfWindow(winB.Hwnd, ShelfEdge.Left, "Win B");
        Assert.Equal(0, sA!.SlotIndex);
        Assert.Equal(1, sB!.SlotIndex);

        // Unshelf A (frees slot 0), then shelf C -> must take slot 0, NOT collide with B on slot 1!
        svc.ShelfService.UnshelfWindow(winA.Hwnd);
        var sC = svc.ShelfService.ShelfWindow(winC.Hwnd, ShelfEdge.Left, "Win C");
        Assert.Equal(0, sC!.SlotIndex);
        Assert.NotEqual(sB.SlotIndex, sC.SlotIndex);
    }

    [Fact]
    public void SmartSnap_LeftRightCenter_PositionsWindowCleanlyOnMonitorWorkArea()
    {
        var platform = new MockPlatform();
        var win = new MockWindow { Hwnd = 301, Title = "Terminal", Rect = new(100, 100, 900, 700) };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform, enableWinEventHooks: false);

        svc.Execute(ActionType.SnapWindowLeft);
        Assert.Equal(new ScreenRect(0, 0, 960, 1040), win.Rect);

        svc.Execute(ActionType.SnapWindowRight);
        Assert.Equal(new ScreenRect(960, 0, 1920, 1040), win.Rect);

        svc.Execute(ActionType.SnapWindowCenter);
        Assert.Equal(960, win.Rect.CenterX);
        Assert.Equal(520, win.Rect.CenterY);
    }

    [Fact]
    public void ThrowToNextMonitor_PreservesRelativeProportionsAndMaximizedStateAcrossDifferentResolutions()
    {
        var platform = new MockPlatform();
        platform.Monitors.Clear();
        platform.Monitors.Add(new ScreenRect(0, 0, 1920, 1040));       // Display 1: 1080p
        platform.Monitors.Add(new ScreenRect(1920, 0, 4480, 1400));    // Display 2: 1440p (2560x1400)

        // Window occupies right half of Display 1 (relX=0.5, relY=0, relW=0.5, relH=1.0)
        var win = new MockWindow { Hwnd = 401, Title = "IDE", Rect = new(960, 0, 1920, 1040), Zoomed = false };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform, enableWinEventHooks: false);

        var fb = svc.Execute(ActionType.ThrowToNextMonitor);
        Assert.NotNull(fb);
        Assert.Equal("Moved to Display 2", fb.Value.Title);
        // On 2560x1400 Display 2: relX=0.5 -> Left=1920+1280=3200, W=1280, H=1400
        Assert.Equal(new ScreenRect(3200, 0, 4480, 1400), win.Rect);

        // Now maximize on Display 2 and throw back to Display 1 -> must preserve maximized state!
        win.Zoomed = true;
        var fb2 = svc.Execute(ActionType.ThrowToNextMonitor);
        Assert.NotNull(fb2);
        Assert.Equal("Moved to Display 1", fb2.Value.Title);
        Assert.True(win.Zoomed);
        Assert.Contains(platform.SysCommands, c => c.Hwnd == win.Hwnd && c.Command == SC_MAXIMIZE);
    }

    [Fact]
    public void GhostClickThrough_EnablesTransparentAndRecoversEvenAfterFocusMovesToAnotherWindow()
    {
        var platform = new MockPlatform();
        var overlayWin = new MockWindow { Hwnd = 501, Title = "Reference Video" };
        var codeWin = new MockWindow { Hwnd = 502, Title = "VS Code" };
        platform.Windows.AddRange([overlayWin, codeWin]);
        platform.ForegroundHwnd = overlayWin.Hwnd;

        var svc = new WindowActionService(() => new AppSettings { GhostModeOpacityPercent = 30 }, platform, enableWinEventHooks: false);

        // Turn Click-Through ON on overlayWin -> applies WS_EX_LAYERED + WS_EX_TRANSPARENT + ghost alpha
        var fbOn = svc.Execute(ActionType.ToggleGhostClickThrough);
        Assert.NotNull(fbOn);
        Assert.Equal("Click-Through On", fbOn.Value.Title);
        Assert.NotEqual(0, overlayWin.ExStyle & WS_EX_TRANSPARENT);
        Assert.NotEqual(0, overlayWin.ExStyle & WS_EX_LAYERED);

        // User clicks behind overlayWin -> focus moves to codeWin!
        platform.ForegroundHwnd = codeWin.Hwnd;

        // User invokes ToggleGhostClickThrough again -> cleanly un-traps overlayWin!
        var fbOff = svc.Execute(ActionType.ToggleGhostClickThrough);
        Assert.NotNull(fbOff);
        Assert.Equal("Click-Through Off", fbOff.Value.Title);
        Assert.Equal(0, overlayWin.ExStyle & WS_EX_TRANSPARENT);

        // Re-enable on overlayWin, then Dispose -> cleans up both transparent & layered!
        platform.ForegroundHwnd = overlayWin.Hwnd;
        svc.Execute(ActionType.ToggleGhostClickThrough);
        Assert.NotEqual(0, overlayWin.ExStyle & WS_EX_TRANSPARENT);

        svc.Dispose();
        Assert.Equal(0, overlayWin.ExStyle & (WS_EX_TRANSPARENT | WS_EX_LAYERED));
        Assert.Equal(255, overlayWin.Alpha);
    }

    [Fact]
    public void TabSwitching_PreviousAndNextTab_UsesPageKeysForBrowsersAndVsCode()
    {
        var platform = new MockPlatform { ForegroundProcessName = "Code" };
        using var svc = new WindowActionService(() => new AppSettings(), platform, enableWinEventHooks: false);

        svc.Execute(ActionType.PreviousTab);
        svc.Execute(ActionType.NextTab);

        platform.ForegroundProcessName = "msedge";
        svc.Execute(ActionType.NextTab);

        platform.ForegroundProcessName = "WindowsTerminal";
        svc.Execute(ActionType.NextTab);

        platform.ForegroundProcessName = "notepad";
        svc.Execute(ActionType.NextTab);

        Assert.Equal([true, false, false, false, false], platform.TabSwitches);
        Assert.Equal(
            [(true, true), (false, true), (false, true), (false, false), (false, false)],
            platform.TabSwitchCalls);
    }

    [Fact]
    public void SettingsMigration_V2ToV4_PreservesCoreBindingsAndMigratesToTopEdgeSlider()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SmoothSwipeV3Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string path = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(path, """
                {
                  "SettingsVersion": 2,
                  "ShowOsdNotifications": false,
                  "GhostModeOpacityPercent": 24,
                  "GhostModeSmoothFade": false,
                  "Bindings": [
                    { "Trigger": "ThreeFingerSwipeDown", "Action": "MinimizeWindow", "Enabled": true, "Hotkey": "Ctrl+[" },
                    { "Trigger": "ThreeFingerSwipeUp", "Action": "RestoreLastWindow", "Enabled": true, "Hotkey": "Ctrl+]" },
                    { "Trigger": "FourFingerTap", "Action": "ToggleGhostMode", "Enabled": true, "Hotkey": "Ctrl+Alt+T" }
                  ],
                  "AppProfiles": [
                    { "ProcessName": "Photoshop", "DisplayName": "My Custom Photoshop", "DisableAllGestures": true }
                  ]
                }
                """);

            var svc = new SettingsService(path);
            var s = svc.Current;

            Assert.Equal(AppSettings.LatestSettingsVersion, s.SettingsVersion);
            Assert.False(s.ShowOsdNotifications);

            // Existing core bindings preserved untouched
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.ThreeFingerSwipeDown && b.Action == ActionType.MinimizeWindow && b.Hotkey == "Ctrl+[");
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.FourFingerTap && b.Action == ActionType.ToggleGhostMode && b.Hotkey == "Ctrl+Alt+T");

            // New Pro bindings appended and edge sliders migrated to TopEdgeHorizontalSlide
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.TipTapLeft && b.Action == ActionType.PreviousTab && b.Enabled);
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.TipTapRight && b.Action == ActionType.NextTab && b.Enabled);
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.TwoFingerHold && b.Action == ActionType.StartRegionSnip && b.Enabled);
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.ThreeFingerHold && b.Action == ActionType.OpenSnipVault && b.Enabled);
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.TopEdgeHorizontalSlide && b.Action == ActionType.ScrubBrightness && b.Enabled);
            Assert.DoesNotContain(s.Bindings, b => b.Trigger is GestureTrigger.LeftEdgeVerticalSlide or GestureTrigger.RightEdgeVerticalSlide);

            // 8 Radial Wheel actions populated
            Assert.Equal(8, s.RadialWheelActions.Count);
            Assert.Equal("Ctrl+Alt+Space", s.RadialWheelHotkey);

            // User's custom Photoshop profile preserved AND built-in smart profiles appended
            Assert.Contains(s.AppProfiles, p => p.ProcessName == "Photoshop" && p.DisplayName == "My Custom Photoshop");
            Assert.Contains(s.AppProfiles, p => p.ProcessName == "chrome" && p.Overrides[GestureTrigger.TipTapLeft] == ActionType.PreviousTab);
            Assert.Contains(s.AppProfiles, p => p.ProcessName == "Code" && p.Overrides[GestureTrigger.TipTapRight] == ActionType.NextTab);
            Assert.Contains(s.AppProfiles, p => p.ProcessName == "explorer");
            Assert.Contains(s.AppProfiles, p => p.ProcessName == "Spotify");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SettingsMigration_V3ToV4_ReplacesLegacyEdgeSlidesWithTopEdgeBrightness()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SmoothSwipeV4Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string path = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(path, """
                {
                  "SettingsVersion": 3,
                  "EnableEdgeSliders": true,
                  "Bindings": [
                    { "Trigger": "LeftEdgeVerticalSlide", "Action": "ScrubBrightness", "Enabled": false, "Hotkey": "" },
                    { "Trigger": "RightEdgeVerticalSlide", "Action": "ScrubVolume", "Enabled": false, "Hotkey": "" },
                    { "Trigger": "TipTapLeft", "Action": "PreviousTab", "Enabled": true, "Hotkey": "" }
                  ]
                }
                """);

            var svc = new SettingsService(path);
            var s = svc.Current;

            Assert.Equal(AppSettings.LatestSettingsVersion, s.SettingsVersion);
            Assert.DoesNotContain(s.Bindings, b => b.Trigger is GestureTrigger.LeftEdgeVerticalSlide or GestureTrigger.RightEdgeVerticalSlide);
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.TopEdgeHorizontalSlide && b.Action == ActionType.ScrubBrightness && b.Enabled);
            Assert.Contains(s.Bindings, b => b.Trigger == GestureTrigger.TipTapLeft && b.Action == ActionType.PreviousTab && b.Enabled);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
