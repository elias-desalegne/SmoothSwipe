using Microsoft.Win32;
using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

public enum WindowsGestureMode
{
    Disabled = 0,
    NativeWindowsAction = 1,
    CustomShortcut = 2
}

public readonly record struct WindowsGestureState(
    WindowsGestureMode Mode,
    int RawValue,
    uint CustomVk = 0,
    uint CustomModifiers = 0,
    string CustomHotkey = "");

/// <summary>
/// Reads HKCU\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad so SmoothSwipe
/// knows which gestures Windows natively handles vs. which are configured as custom shortcuts
/// (e.g., Ctrl+[, Ctrl+], Ctrl+,, Ctrl+., Ctrl+Alt+T), preventing double-firing or conflicts.
/// </summary>
public sealed class PrecisionTouchpadConfig
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad";
    private const int CustomShortcutCode = 65535; // 0xFFFF

    private readonly Dictionary<GestureTrigger, WindowsGestureState> _states;

    private PrecisionTouchpadConfig(Dictionary<GestureTrigger, WindowsGestureState> states)
    {
        _states = states;
    }

    public WindowsGestureState GetState(GestureTrigger trigger) =>
        _states.TryGetValue(trigger, out var state)
            ? state
            : new WindowsGestureState(WindowsGestureMode.Disabled, 0);

    public bool IsNativeWindowsAction(GestureTrigger trigger) =>
        GetState(trigger).Mode == WindowsGestureMode.NativeWindowsAction;

    public bool TryGetCustomShortcut(GestureTrigger trigger, out string hotkey)
    {
        var state = GetState(trigger);
        if (state.Mode == WindowsGestureMode.CustomShortcut && !string.IsNullOrEmpty(state.CustomHotkey))
        {
            hotkey = state.CustomHotkey;
            return true;
        }
        hotkey = string.Empty;
        return false;
    }

    public static PrecisionTouchpadConfig LoadFromRegistry()
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
            if (key is not null)
            {
                foreach (string name in key.GetValueNames())
                {
                    dict[name] = key.GetValue(name);
                }
            }
        }
        catch
        {
            // Fall back to empty map if registry is inaccessible
        }

        return Parse(dict);
    }

    public static PrecisionTouchpadConfig Parse(IReadOnlyDictionary<string, object?> values)
    {
        var states = new Dictionary<GestureTrigger, WindowsGestureState>();

        int threeSlide = GetInt(values, "ThreeFingerSlideEnabled", 1);
        int fourSlide = GetInt(values, "FourFingerSlideEnabled", 1);

        // 3-Finger Swipes
        states[GestureTrigger.ThreeFingerSwipeUp] = ResolveSlide(values, threeSlide, "ThreeFingerUp", "ThreeFingerUpKeyParams");
        states[GestureTrigger.ThreeFingerSwipeDown] = ResolveSlide(values, threeSlide, "ThreeFingerDown", "ThreeFingerDownKeyParams");
        states[GestureTrigger.ThreeFingerSwipeLeft] = ResolveSlide(values, threeSlide, "ThreeFingerLeft", "ThreeFingerLeftKeyParams");
        states[GestureTrigger.ThreeFingerSwipeRight] = ResolveSlide(values, threeSlide, "ThreeFingerRight", "ThreeFingerRightKeyParams");

        // 4-Finger Swipes
        states[GestureTrigger.FourFingerSwipeUp] = ResolveSlide(values, fourSlide, "FourFingerUp", "FourFingerUpKeyParams");
        states[GestureTrigger.FourFingerSwipeDown] = ResolveSlide(values, fourSlide, "FourFingerDown", "FourFingerDownKeyParams");
        states[GestureTrigger.FourFingerSwipeLeft] = ResolveSlide(values, fourSlide, "FourFingerLeft", "FourFingerLeftKeyParams");
        states[GestureTrigger.FourFingerSwipeRight] = ResolveSlide(values, fourSlide, "FourFingerRight", "FourFingerRightKeyParams");

        // 3-Finger Tap (Windows defaults to 1 = Search if absent)
        int threeTap = GetInt(values, "ThreeFingerTapEnabled", 1);
        states[GestureTrigger.ThreeFingerTap] = ResolveTap(values, threeTap, "CustomThreeFingerTapKeyParams");

        // 4-Finger Tap (Windows defaults to 1 = Notification Center if absent)
        int fourTap = GetInt(values, "FourFingerTapEnabled", 1);
        states[GestureTrigger.FourFingerTap] = ResolveTap(values, fourTap, "CustomFourFingerTapKeyParams");

        return new PrecisionTouchpadConfig(states);
    }

    private static WindowsGestureState ResolveSlide(
        IReadOnlyDictionary<string, object?> values,
        int groupSlideEnabled,
        string dirKey,
        string keyParamsName)
    {
        if (groupSlideEnabled == 0)
            return new WindowsGestureState(WindowsGestureMode.Disabled, 0);

        if (groupSlideEnabled != CustomShortcutCode)
            return new WindowsGestureState(WindowsGestureMode.NativeWindowsAction, groupSlideEnabled);

        int raw = GetInt(values, dirKey, 0);
        if (raw == 0)
            return new WindowsGestureState(WindowsGestureMode.Disabled, 0);

        if (raw == CustomShortcutCode)
        {
            uint keyParams = GetUInt(values, keyParamsName, 0);
            var (vk, mods, text) = DecodeKeyParams(keyParams);
            return new WindowsGestureState(WindowsGestureMode.CustomShortcut, raw, vk, mods, text);
        }

        return new WindowsGestureState(WindowsGestureMode.NativeWindowsAction, raw);
    }

    private static WindowsGestureState ResolveTap(
        IReadOnlyDictionary<string, object?> values,
        int tapEnabled,
        string keyParamsName)
    {
        if (tapEnabled == 0)
            return new WindowsGestureState(WindowsGestureMode.Disabled, 0);

        if (tapEnabled == CustomShortcutCode)
        {
            uint keyParams = GetUInt(values, keyParamsName, 0);
            var (vk, mods, text) = DecodeKeyParams(keyParams);
            return new WindowsGestureState(WindowsGestureMode.CustomShortcut, tapEnabled, vk, mods, text);
        }

        return new WindowsGestureState(WindowsGestureMode.NativeWindowsAction, tapEnabled);
    }

    /// <summary>
    /// Decodes Windows PrecisionTouchPad *KeyParams DWORD:
    /// High 16 bits = Virtual Key code (e.g. 0xDB = '[', 0x54 = 'T'),
    /// Low 16 bits = PTP modifier flags (0x01 = Ctrl, 0x02 = Win, 0x04 = Shift, 0x10 = Alt).
    /// </summary>
    public static (uint Vk, uint Modifiers, string HotkeyText) DecodeKeyParams(uint keyParams)
    {
        if (keyParams == 0) return (0, 0, string.Empty);

        uint vk = (keyParams >> 16) & 0xFFFF;
        uint rawMods = keyParams & 0xFFFF;

        uint mods = 0;
        var parts = new List<string>(4);

        if ((rawMods & 0x0001) != 0)
        {
            mods |= Native.Win32Interop.MOD_CONTROL;
            parts.Add("Ctrl");
        }
        if ((rawMods & 0x0010) != 0)
        {
            mods |= Native.Win32Interop.MOD_ALT;
            parts.Add("Alt");
        }
        if ((rawMods & 0x0004) != 0)
        {
            mods |= Native.Win32Interop.MOD_SHIFT;
            parts.Add("Shift");
        }
        if ((rawMods & 0x0002) != 0 || (rawMods & 0x0008) != 0)
        {
            mods |= Native.Win32Interop.MOD_WIN;
            parts.Add("Win");
        }

        string keyName = FormatVirtualKey(vk);
        if (string.IsNullOrEmpty(keyName))
            return (vk, mods, string.Empty);

        parts.Add(keyName);
        return (vk, mods, string.Join('+', parts));
    }

    private static string FormatVirtualKey(uint vk)
    {
        if (vk is >= 'A' and <= 'Z') return ((char)vk).ToString();
        if (vk is >= '0' and <= '9') return ((char)vk).ToString();
        return vk switch
        {
            0xDB => "[",
            0xDD => "]",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0xBA => ";",
            0xDE => "'",
            0xBD => "-",
            0xBB => "=",
            0xDC => "\\",
            0xC0 => "`",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x20 => "Space",
            0x09 => "Tab",
            0x0D => "Enter",
            0x1B => "Esc",
            >= 0x70 and <= 0x7B => $"F{vk - 0x6F}",
            _ => string.Empty
        };
    }

    private static int GetInt(IReadOnlyDictionary<string, object?> values, string key, int fallback)
    {
        if (!values.TryGetValue(key, out var val) || val is null) return fallback;
        return val switch
        {
            int i => i,
            uint u => unchecked((int)u),
            long l => unchecked((int)l),
            _ => int.TryParse(val.ToString(), out int parsed) ? parsed : fallback
        };
    }

    private static uint GetUInt(IReadOnlyDictionary<string, object?> values, string key, uint fallback)
    {
        if (!values.TryGetValue(key, out var val) || val is null) return fallback;
        return val switch
        {
            int i => unchecked((uint)i),
            uint u => u,
            long l => unchecked((uint)l),
            _ => uint.TryParse(val.ToString(), out uint parsed) ? parsed : fallback
        };
    }
}
