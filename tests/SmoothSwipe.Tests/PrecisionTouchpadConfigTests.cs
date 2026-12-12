using System.IO;
using SmoothSwipe.Engine;
using SmoothSwipe.Models;
using SmoothSwipe.Services;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class PrecisionTouchpadConfigTests
{
    [Fact]
    public void Parse_LiveWindows11RegistryLayout_DecodesCustomShortcutsAndNativeGestures()
    {
        var values = new Dictionary<string, object?>
        {
            ["ThreeFingerSlideEnabled"] = 65535,
            ["ThreeFingerUp"] = 65535,
            ["ThreeFingerUpKeyParams"] = 14483457,   // Ctrl+]
            ["ThreeFingerDown"] = 65535,
            ["ThreeFingerDownKeyParams"] = 14352385, // Ctrl+[
            ["ThreeFingerLeft"] = 1,                 // Native Switch Apps
            ["ThreeFingerRight"] = 1,                // Native Switch Apps
            ["FourFingerSlideEnabled"] = 65535,
            ["FourFingerUp"] = 2,                    // Native Task View
            ["FourFingerDown"] = 3,                  // Native Show Desktop
            ["FourFingerLeft"] = 65535,
            ["FourFingerLeftKeyParams"] = 12451841,  // Ctrl+.
            ["FourFingerRight"] = 65535,
            ["FourFingerRightKeyParams"] = 12320769, // Ctrl+,
            ["FourFingerTapEnabled"] = 65535,
            ["CustomFourFingerTapKeyParams"] = 5505041 // Ctrl+Alt+T
        };

        var cfg = PrecisionTouchpadConfig.Parse(values);

        Assert.True(cfg.TryGetCustomShortcut(GestureTrigger.ThreeFingerSwipeUp, out string upKey));
        Assert.Equal("Ctrl+]", upKey);

        Assert.True(cfg.TryGetCustomShortcut(GestureTrigger.ThreeFingerSwipeDown, out string downKey));
        Assert.Equal("Ctrl+[", downKey);

        Assert.True(cfg.TryGetCustomShortcut(GestureTrigger.FourFingerSwipeLeft, out string fourLeftKey));
        Assert.Equal("Ctrl+.", fourLeftKey);

        Assert.True(cfg.TryGetCustomShortcut(GestureTrigger.FourFingerSwipeRight, out string fourRightKey));
        Assert.Equal("Ctrl+,", fourRightKey);

        Assert.True(cfg.TryGetCustomShortcut(GestureTrigger.FourFingerTap, out string fourTapKey));
        Assert.Equal("Ctrl+Alt+T", fourTapKey);

        Assert.True(cfg.IsNativeWindowsAction(GestureTrigger.ThreeFingerSwipeLeft));
        Assert.True(cfg.IsNativeWindowsAction(GestureTrigger.ThreeFingerSwipeRight));
        Assert.True(cfg.IsNativeWindowsAction(GestureTrigger.FourFingerSwipeUp));
        Assert.True(cfg.IsNativeWindowsAction(GestureTrigger.FourFingerSwipeDown));
        Assert.True(cfg.IsNativeWindowsAction(GestureTrigger.ThreeFingerTap)); // absent -> Windows default Search
    }

    [Fact]
    public void Parse_DisabledThreeFingerTap_IsNotTreatedAsNativeWindowsAction()
    {
        var values = new Dictionary<string, object?>
        {
            ["ThreeFingerTapEnabled"] = 0,
            ["ThreeFingerSlideEnabled"] = 0
        };

        var cfg = PrecisionTouchpadConfig.Parse(values);

        Assert.False(cfg.IsNativeWindowsAction(GestureTrigger.ThreeFingerTap));
        Assert.Equal(WindowsGestureMode.Disabled, cfg.GetState(GestureTrigger.ThreeFingerTap).Mode);
        Assert.False(cfg.IsNativeWindowsAction(GestureTrigger.ThreeFingerSwipeDown));
    }

    [Fact]
    public void IsScrubBlockedByWindowsConfig_YieldsWhenWindowsOwnsDirectionalSwipeNatively()
    {
        var nativeConfig = PrecisionTouchpadConfig.Parse(new Dictionary<string, object?>
        {
            ["ThreeFingerSlideEnabled"] = 1, // Native Switch Apps / Task View / Show Desktop
            ["FourFingerSlideEnabled"] = 65535,
            ["FourFingerUp"] = 2,            // Native Task View
            ["FourFingerDown"] = 3,          // Native Show Desktop
            ["FourFingerLeft"] = 65535,
            ["FourFingerRight"] = 65535
        });

        Assert.True(GestureCoordinator.IsScrubBlockedByWindowsConfig(GestureTrigger.FourFingerVerticalScrub, nativeConfig));
        Assert.True(GestureCoordinator.IsScrubBlockedByWindowsConfig(GestureTrigger.ThreeFingerHorizontalScrub, nativeConfig));

        var customConfig = PrecisionTouchpadConfig.Parse(new Dictionary<string, object?>
        {
            ["ThreeFingerSlideEnabled"] = 0,
            ["FourFingerSlideEnabled"] = 0
        });

        Assert.False(GestureCoordinator.IsScrubBlockedByWindowsConfig(GestureTrigger.FourFingerVerticalScrub, customConfig));
        Assert.False(GestureCoordinator.IsScrubBlockedByWindowsConfig(GestureTrigger.ThreeFingerHorizontalScrub, customConfig));
    }

    [Fact]
    public void SettingsService_MigratesLegacyGhostModeDefaults_AndPreservesCustomValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SmoothSwipeTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string legacyPath = Path.Combine(tempDir, "legacy.json");
            File.WriteAllText(legacyPath, """
                {
                  "GhostModeOpacityPercent": 28,
                  "GhostModeSmoothFade": true
                }
                """);

            var svcLegacy = new SettingsService(legacyPath);
            Assert.Equal(24, svcLegacy.Current.GhostModeOpacityPercent);
            Assert.False(svcLegacy.Current.GhostModeSmoothFade);
            Assert.Equal(AppSettings.LatestSettingsVersion, svcLegacy.Current.SettingsVersion);

            string customPath = Path.Combine(tempDir, "custom.json");
            File.WriteAllText(customPath, """
                {
                  "GhostModeOpacityPercent": 45,
                  "GhostModeSmoothFade": true
                }
                """);

            var svcCustom = new SettingsService(customPath);
            Assert.Equal(45, svcCustom.Current.GhostModeOpacityPercent);
            Assert.True(svcCustom.Current.GhostModeSmoothFade);
            Assert.Equal(AppSettings.LatestSettingsVersion, svcCustom.Current.SettingsVersion);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
