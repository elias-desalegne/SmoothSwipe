using System.IO;
using System.Text.Json;
using SmoothSwipe.Models;

namespace SmoothSwipe.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }
    public event Action<AppSettings>? SettingsChanged;

    public SettingsService() : this(GetDefaultSettingsPath())
    {
    }

    public SettingsService(string settingsPath)
    {
        _settingsPath = settingsPath;
        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
        Current = Load();
    }

    private static string GetDefaultSettingsPath()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SmoothSwipe");
        return Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    // Ensure defaults if list was empty/null
                    loaded.Bindings ??= AppSettings.CreateDefaultBindings();
                    loaded.TouchscreenBindings ??= AppSettings.CreateDefaultTouchscreenBindings();
                    loaded.AppProfiles ??= AppSettings.CreateDefaultProfiles();
                    if (loaded.RadialWheelActions is null || loaded.RadialWheelActions.Count != 8)
                    {
                        loaded.RadialWheelActions = AppSettings.CreateDefaultRadialActions();
                    }

                    if (MigrateLegacyDefaultsIfNeeded(loaded))
                    {
                        Save(loaded);
                        return Current;
                    }

                    Current = loaded;
                    return Current;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        Current = new AppSettings();
        Save(Current);
        return Current;
    }

    public void Save(AppSettings settings)
    {
        if (settings.SettingsVersion < AppSettings.LatestSettingsVersion)
        {
            settings.SettingsVersion = AppSettings.LatestSettingsVersion;
        }
        Current = settings;
        try
        {
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            string tempPath = _settingsPath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        catch
        {
            // Ignore IO errors gracefully
        }

        SettingsChanged?.Invoke(Current);
    }

    public void ResetToDefaults()
    {
        Save(new AppSettings());
    }

    private static bool MigrateLegacyDefaultsIfNeeded(AppSettings loaded)
    {
        bool changed = false;

        // Migrate v1 conflicting tap defaults where 3-Finger Tap had Ghost Mode (Ctrl+Alt+T)
        // and 4-Finger Tap had Pin to Top (Ctrl+Alt+P), which collided with Windows 11 Search on 3-Finger Tap.
        var threeTap = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.ThreeFingerTap);
        var fourTap = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerTap);
        if (threeTap is not null &&
            threeTap.Action == ActionType.ToggleGhostMode &&
            string.Equals(threeTap.Hotkey, "Ctrl+Alt+T", StringComparison.OrdinalIgnoreCase) &&
            fourTap is not null &&
            fourTap.Action == ActionType.TogglePinToTop)
        {
            threeTap.Action = ActionType.None;
            threeTap.Enabled = false;
            threeTap.Hotkey = string.Empty;

            fourTap.Action = ActionType.ToggleGhostMode;
            fourTap.Enabled = true;
            fourTap.Hotkey = "Ctrl+Alt+T";

            loaded.ShowOsdNotifications = false;
            loaded.EnableContinuousScrubbing = false;
            changed = true;
        }

        // Migrate legacy 3-finger vs 4-finger horizontal navigation bindings so 3-Finger Left/Right
        // does not collide with Windows 11 Switch Apps, and 4-Finger Left/Right handles Back/Forward (Ctrl+. / Ctrl+,).
        var threeLeft = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.ThreeFingerSwipeLeft);
        var threeRight = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.ThreeFingerSwipeRight);
        var fourLeft = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerSwipeLeft);
        var fourRight = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerSwipeRight);

        if (threeLeft is not null &&
            threeLeft.Enabled &&
            threeLeft.Action == ActionType.NavigateBack &&
            string.Equals(threeLeft.Hotkey, "Ctrl+,", StringComparison.OrdinalIgnoreCase) &&
            threeRight is not null &&
            threeRight.Enabled &&
            threeRight.Action == ActionType.NavigateForward &&
            string.Equals(threeRight.Hotkey, "Ctrl+.", StringComparison.OrdinalIgnoreCase))
        {
            threeLeft.Enabled = false;
            threeLeft.Hotkey = string.Empty;

            threeRight.Enabled = false;
            threeRight.Hotkey = string.Empty;

            if (fourLeft is not null)
            {
                fourLeft.Action = ActionType.NavigateForward;
                fourLeft.Enabled = true;
                fourLeft.Hotkey = "Ctrl+.";
            }

            if (fourRight is not null)
            {
                fourRight.Action = ActionType.NavigateBack;
                fourRight.Enabled = true;
                fourRight.Hotkey = "Ctrl+,";
            }

            changed = true;
        }

        // Remove legacy VS Code profile override that forced 3-Finger Left/Right to NavigateBack/Forward
        int removedCodeProfiles = loaded.AppProfiles.RemoveAll(p =>
            string.Equals(p.ProcessName, "Code", StringComparison.OrdinalIgnoreCase) &&
            !p.DisableAllGestures &&
            p.Overrides.Count == 2 &&
            p.Overrides.TryGetValue(GestureTrigger.ThreeFingerSwipeLeft, out var lAct) && lAct == ActionType.NavigateBack &&
            p.Overrides.TryGetValue(GestureTrigger.ThreeFingerSwipeRight, out var rAct) && rAct == ActionType.NavigateForward);
        if (removedCodeProfiles > 0)
        {
            changed = true;
        }

        // Migrate v1 Ghost Mode defaults (28% + smooth fade) to instant 24% (60/255)
        if (loaded.SettingsVersion < 2)
        {
            if (loaded.GhostModeOpacityPercent == 28 && loaded.GhostModeSmoothFade)
            {
                loaded.GhostModeOpacityPercent = 24;
                loaded.GhostModeSmoothFade = false;
            }
            loaded.SettingsVersion = 2;
            changed = true;
        }

        // Migrate v2 -> v3 (SmoothSwipe Pro): cleanly append new Pro gesture bindings,
        // built-in smart app profiles, and Radial Wheel defaults without overwriting existing user bindings.
        if (loaded.SettingsVersion < 3)
        {
            var existingTriggers = new HashSet<GestureTrigger>(loaded.Bindings.Select(b => b.Trigger));
            foreach (var defaultBinding in AppSettings.CreateDefaultBindings())
            {
                if (!existingTriggers.Contains(defaultBinding.Trigger))
                {
                    loaded.Bindings.Add(defaultBinding);
                }
            }

            var existingProfiles = new HashSet<string>(
                loaded.AppProfiles.Select(p => p.ProcessName),
                StringComparer.OrdinalIgnoreCase);
            foreach (var defaultProfile in AppSettings.CreateDefaultProfiles())
            {
                if (!existingProfiles.Contains(defaultProfile.ProcessName))
                {
                    loaded.AppProfiles.Add(defaultProfile);
                }
            }

            if (loaded.RadialWheelActions is null || loaded.RadialWheelActions.Count != 8)
            {
                loaded.RadialWheelActions = AppSettings.CreateDefaultRadialActions();
            }

            if (string.IsNullOrWhiteSpace(loaded.RadialWheelHotkey))
            {
                loaded.RadialWheelHotkey = "Ctrl+Alt+Space";
            }

            loaded.SettingsVersion = 3;
            changed = true;
        }

        // Migrate v3 -> v4: replace legacy left/right vertical edge slides with top-edge horizontal brightness slider
        if (loaded.SettingsVersion < 4)
        {
            int removedEdge = loaded.Bindings.RemoveAll(b =>
                b.Trigger is GestureTrigger.LeftEdgeVerticalSlide or GestureTrigger.RightEdgeVerticalSlide);
            if (removedEdge > 0)
            {
                changed = true;
            }

            if (!loaded.Bindings.Any(b => b.Trigger == GestureTrigger.TopEdgeHorizontalSlide))
            {
                loaded.Bindings.Add(new GestureBinding
                {
                    Trigger = GestureTrigger.TopEdgeHorizontalSlide,
                    Action = ActionType.ScrubBrightness,
                    Enabled = true,
                    Hotkey = string.Empty
                });
            }

            loaded.SettingsVersion = 4;
            changed = true;
        }

        // Migrate v4 -> v5: replace Radial Wheel default with Snip Vault on 4-Finger Hold,
        // add 2-Finger Double-Tap (Reload Page) and 3-Finger Hold (Region Snip).
        if (loaded.SettingsVersion < 5)
        {
            var fourHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerHold);
            if (fourHold is not null && fourHold.Action == ActionType.OpenRadialWheel)
            {
                fourHold.Action = ActionType.OpenSnipVault;
            }

            if (!loaded.Bindings.Any(b => b.Trigger == GestureTrigger.TwoFingerDoubleTap))
            {
                loaded.Bindings.Add(new GestureBinding
                {
                    Trigger = GestureTrigger.TwoFingerDoubleTap,
                    Action = ActionType.ReloadPage,
                    Enabled = true,
                    Hotkey = string.Empty
                });
            }

            if (!loaded.Bindings.Any(b => b.Trigger == GestureTrigger.ThreeFingerHold))
            {
                loaded.Bindings.Add(new GestureBinding
                {
                    Trigger = GestureTrigger.ThreeFingerHold,
                    Action = ActionType.StartRegionSnip,
                    Enabled = true,
                    Hotkey = "Ctrl+Alt+X"
                });
            }

            var topRight = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.TopRightCornerTap);
            if (topRight is not null && topRight.Action == ActionType.MuteToggle && string.IsNullOrWhiteSpace(topRight.Hotkey))
            {
                topRight.Action = ActionType.CaptureFullScreen;
                topRight.Hotkey = "Ctrl+Alt+F";
            }

            loaded.SettingsVersion = 5;
            changed = true;
        }

        // Migrate v5 -> v6: move ReloadPage from TwoFingerDoubleTap (which triggered Windows right-click)
        // to zero-conflict OneFingerRestTipTap (rest 1 finger + tap 2nd finger).
        if (loaded.SettingsVersion < 6)
        {
            var twoDouble = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.TwoFingerDoubleTap);
            if (twoDouble is not null && twoDouble.Action == ActionType.ReloadPage)
            {
                twoDouble.Action = ActionType.None;
                twoDouble.Enabled = false;
            }

            if (!loaded.Bindings.Any(b => b.Trigger == GestureTrigger.OneFingerRestTipTap))
            {
                loaded.Bindings.Add(new GestureBinding
                {
                    Trigger = GestureTrigger.OneFingerRestTipTap,
                    Action = ActionType.ReloadPage,
                    Enabled = true,
                    Hotkey = string.Empty
                });
            }

            loaded.SettingsVersion = 6;
            changed = true;
        }

        // Migrate v6 -> v7: 3-Finger Hold opens Snip Vault, 4-Finger Hold starts seamless live Region Snip
        if (loaded.SettingsVersion < 7)
        {
            var threeHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.ThreeFingerHold);
            if (threeHold is not null && threeHold.Action == ActionType.StartRegionSnip)
            {
                threeHold.Action = ActionType.OpenSnipVault;
                threeHold.Hotkey = string.Empty;
            }

            var fourHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerHold);
            if (fourHold is not null && fourHold.Action == ActionType.OpenSnipVault)
            {
                fourHold.Action = ActionType.StartRegionSnip;
                fourHold.Hotkey = "Ctrl+Alt+X";
            }

            loaded.SettingsVersion = 7;
            changed = true;
        }

        // Migrate v7 -> v8: move live Region Snip from 4-Finger Hold to effortless 2-Finger Hold
        if (loaded.SettingsVersion < 8)
        {
            var fourHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.FourFingerHold);
            if (fourHold is not null && fourHold.Action == ActionType.StartRegionSnip)
            {
                fourHold.Action = ActionType.None;
                fourHold.Enabled = false;
                fourHold.Hotkey = string.Empty;
            }

            if (!loaded.Bindings.Any(b => b.Trigger == GestureTrigger.TwoFingerHold))
            {
                loaded.Bindings.Add(new GestureBinding
                {
                    Trigger = GestureTrigger.TwoFingerHold,
                    Action = ActionType.StartRegionSnip,
                    Enabled = true,
                    Hotkey = "Ctrl+Alt+X"
                });
            }

            loaded.SettingsVersion = 8;
            changed = true;
        }

        // Migrate v8 -> v9: move live Region Snip from TwoFingerHold to OneFingerDoubleTapHold
        if (loaded.SettingsVersion < 9)
        {
            var twoHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.TwoFingerHold);
            if (twoHold is not null && twoHold.Action == ActionType.StartRegionSnip)
            {
                twoHold.Action = ActionType.None;
                twoHold.Enabled = false;
                twoHold.Hotkey = string.Empty;
            }

            if (!loaded.Bindings.Any(b => b.Trigger == GestureTrigger.OneFingerDoubleTapHold))
            {
                loaded.Bindings.Add(new GestureBinding
                {
                    Trigger = GestureTrigger.OneFingerDoubleTapHold,
                    Action = ActionType.StartRegionSnip,
                    Enabled = true,
                    Hotkey = "Ctrl+Alt+X"
                });
            }

            loaded.SettingsVersion = 9;
            changed = true;
        }

        // Migrate v9 -> v10: move live Region Snip from OneFingerDoubleTapHold (clashed with 1-finger text/drag selection)
        // to clean TwoFingerHold.
        if (loaded.SettingsVersion < 10)
        {
            var oneDoubleHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.OneFingerDoubleTapHold);
            if (oneDoubleHold is not null && oneDoubleHold.Action == ActionType.StartRegionSnip)
            {
                oneDoubleHold.Action = ActionType.None;
                oneDoubleHold.Enabled = false;
                oneDoubleHold.Hotkey = string.Empty;
            }

            var twoHold = loaded.Bindings.FirstOrDefault(b => b.Trigger == GestureTrigger.TwoFingerHold);
            if (twoHold is not null)
            {
                twoHold.Action = ActionType.StartRegionSnip;
                twoHold.Enabled = true;
                if (string.IsNullOrWhiteSpace(twoHold.Hotkey)) twoHold.Hotkey = "Ctrl+Alt+X";
            }

            loaded.SettingsVersion = 10;
            changed = true;
        }

        // Migrate v10 -> v11: populate full Touchscreen Gesture Engine bindings & smart defaults
        if (loaded.SettingsVersion < 11)
        {
            loaded.TouchscreenBindings ??= [];
            var existingTs = new HashSet<TouchscreenTrigger>(loaded.TouchscreenBindings.Select(b => b.Trigger));
            foreach (var defTs in AppSettings.CreateDefaultTouchscreenBindings())
            {
                if (!existingTs.Contains(defTs.Trigger))
                {
                    loaded.TouchscreenBindings.Add(defTs);
                }
            }

            foreach (var p in loaded.AppProfiles)
            {
                p.TouchscreenOverrides ??= new();
            }

            loaded.SettingsVersion = 11;
            changed = true;
        }

        // Migrate v11 -> v12: old default (Spatial Recede) looked like a faded screenshot; new default glides into the taskbar
        if (loaded.SettingsVersion < 12)
        {
            if (loaded.WindowMinimizeStyle == WindowMinimizeAnimationStyle.SpatialRecede)
            {
                loaded.WindowMinimizeStyle = WindowMinimizeAnimationStyle.DockGlide;
            }

            loaded.SettingsVersion = 12;
            changed = true;
        }

        return changed;
    }
}
