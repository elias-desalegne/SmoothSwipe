using System.Windows.Interop;
using SmoothSwipe.Models;
using SmoothSwipe.Native;

namespace SmoothSwipe.Engine;

/// <summary>
/// Clean native RegisterHotKey manager for Hybrid mode (Windows Touchpad Advanced Gestures or keyboard shortcuts)
/// with zero stuck-modifier side effects.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int MasterPauseId = 9000;
    private const int PinToTopId = 9001;
    private const int RadialWheelId = 9002;
    private readonly Dictionary<int, GestureTrigger> _idToTrigger = new();
    private nint _hwnd;
    private int _nextId = 100;
    private bool _pinToTopRegistered;
    private bool _radialWheelRegistered;

    public bool IsSuspended { get; private set; }

    public event Action<GestureTrigger>? HotkeyTriggerFired;
    public event Action<ActionType>? DirectActionHotkeyFired;
    public event Action? MasterPauseHotkeyFired;

    public void Attach(PrecisionTouchpadListener listener)
    {
        _hwnd = listener.WindowHandle;
        listener.AddMessageHook(WndProc);
    }

    public void SetSuspended(bool suspended, AppSettings settings, PrecisionTouchpadConfig? touchpadConfig = null)
    {
        if (IsSuspended == suspended) return;
        IsSuspended = suspended;

        if (suspended)
        {
            // Release all action hotkeys while paused so Ctrl+[, Ctrl+], Ctrl+,, etc.
            // pass straight through to VS Code and other apps — keep ONLY MasterPauseId active.
            UnregisterActionHotkeys();
        }
        else
        {
            RegisterActionHotkeys(settings, touchpadConfig);
        }
    }

    public void RegisterFromSettings(AppSettings settings, PrecisionTouchpadConfig? touchpadConfig = null)
    {
        UnregisterAll();
        if (_hwnd == 0) return;

        // Always register master pause hotkey if valid
        if (TryParseHotkey(settings.MasterPauseHotkey, out uint pMods, out uint pVk))
        {
            Win32Interop.RegisterHotKey(_hwnd, MasterPauseId, pMods | Win32Interop.MOD_NOREPEAT, pVk);
        }

        if (!IsSuspended)
        {
            RegisterActionHotkeys(settings, touchpadConfig);
        }
    }

    private void RegisterActionHotkeys(AppSettings settings, PrecisionTouchpadConfig? touchpadConfig)
    {
        UnregisterActionHotkeys();
        if (_hwnd == 0 || !settings.EnableGlobalHotkeys) return;

        string pinHotkey = (settings.PinToTopHotkey ?? string.Empty).Trim();
        bool pinHotkeyBoundInList = false;
        var registeredCombos = new HashSet<(uint Mods, uint Vk)>();

        foreach (var binding in settings.Bindings)
        {
            if (!binding.Enabled || binding.Action == ActionType.None)
                continue;

            // Yield to Windows when the gesture is configured as a native Windows action
            if (touchpadConfig is not null && touchpadConfig.IsNativeWindowsAction(binding.Trigger))
                continue;

            string primaryHotkey = binding.Hotkey.Trim();
            string? registryHotkey = null;
            if (touchpadConfig is not null && touchpadConfig.TryGetCustomShortcut(binding.Trigger, out string winShortcut))
            {
                registryHotkey = winShortcut;
            }

            if (string.IsNullOrEmpty(primaryHotkey) && !string.IsNullOrEmpty(registryHotkey))
            {
                primaryHotkey = registryHotkey;
            }

            if (!string.IsNullOrEmpty(pinHotkey) &&
                string.Equals(primaryHotkey, pinHotkey, StringComparison.OrdinalIgnoreCase))
            {
                pinHotkeyBoundInList = true;
            }

            if (!string.IsNullOrEmpty(primaryHotkey) &&
                TryParseHotkey(primaryHotkey, out uint mods, out uint vk) &&
                registeredCombos.Add((mods, vk)))
            {
                int id = _nextId++;
                if (Win32Interop.RegisterHotKey(_hwnd, id, mods | Win32Interop.MOD_NOREPEAT, vk))
                {
                    _idToTrigger[id] = binding.Trigger;
                }
            }

            // If Windows Precision Touchpad has a different custom shortcut configured in registry,
            // also listen to it so SmoothSwipe stays in sync even if the user changed Windows Settings.
            if (!string.IsNullOrEmpty(registryHotkey) &&
                !string.Equals(registryHotkey, primaryHotkey, StringComparison.OrdinalIgnoreCase) &&
                TryParseHotkey(registryHotkey, out uint rMods, out uint rVk) &&
                registeredCombos.Add((rMods, rVk)))
            {
                int id = _nextId++;
                if (Win32Interop.RegisterHotKey(_hwnd, id, rMods | Win32Interop.MOD_NOREPEAT, rVk))
                {
                    _idToTrigger[id] = binding.Trigger;
                }
            }
        }

        if (!pinHotkeyBoundInList &&
            !string.IsNullOrEmpty(pinHotkey) &&
            TryParseHotkey(pinHotkey, out uint pinMods, out uint pinVk) &&
            registeredCombos.Add((pinMods, pinVk)))
        {
            _pinToTopRegistered = Win32Interop.RegisterHotKey(_hwnd, PinToTopId, pinMods | Win32Interop.MOD_NOREPEAT, pinVk);
        }

        string radialHotkey = (settings.RadialWheelHotkey ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(radialHotkey) &&
            TryParseHotkey(radialHotkey, out uint rwMods, out uint rwVk) &&
            registeredCombos.Add((rwMods, rwVk)))
        {
            _radialWheelRegistered = Win32Interop.RegisterHotKey(_hwnd, RadialWheelId, rwMods | Win32Interop.MOD_NOREPEAT, rwVk);
        }
    }

    private void UnregisterActionHotkeys()
    {
        if (_hwnd == 0) return;
        if (_pinToTopRegistered)
        {
            Win32Interop.UnregisterHotKey(_hwnd, PinToTopId);
            _pinToTopRegistered = false;
        }
        if (_radialWheelRegistered)
        {
            Win32Interop.UnregisterHotKey(_hwnd, RadialWheelId);
            _radialWheelRegistered = false;
        }
        foreach (int id in _idToTrigger.Keys)
        {
            Win32Interop.UnregisterHotKey(_hwnd, id);
        }
        _idToTrigger.Clear();
        _nextId = 100;
    }

    public void UnregisterAll()
    {
        if (_hwnd == 0) return;
        Win32Interop.UnregisterHotKey(_hwnd, MasterPauseId);
        UnregisterActionHotkeys();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_HOTKEY)
        {
            int id = (int)wParam;
            if (id == MasterPauseId)
            {
                MasterPauseHotkeyFired?.Invoke();
                handled = true;
            }
            else if (id == PinToTopId)
            {
                DirectActionHotkeyFired?.Invoke(ActionType.TogglePinToTop);
                handled = true;
            }
            else if (id == RadialWheelId)
            {
                DirectActionHotkeyFired?.Invoke(ActionType.OpenRadialWheel);
                handled = true;
            }
            else if (_idToTrigger.TryGetValue(id, out var trigger))
            {
                HotkeyTriggerFired?.Invoke(trigger);
                handled = true;
            }
        }
        return 0;
    }

    public static bool TryParseHotkey(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        string keyPart = parts[^1];
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= Win32Interop.MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= Win32Interop.MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= Win32Interop.MOD_SHIFT;
                    break;
                case "WIN":
                case "LWIN":
                    modifiers |= Win32Interop.MOD_WIN;
                    break;
                default:
                    return false;
            }
        }

        vk = ParseVirtualKey(keyPart);
        return vk != 0;
    }

    private static uint ParseVirtualKey(string key)
    {
        if (key.Length == 1)
        {
            char c = char.ToUpperInvariant(key[0]);
            if (c is >= 'A' and <= 'Z') return c;
            if (c is >= '0' and <= '9') return c;
            return c switch
            {
                '[' => 0xDB, // VK_OEM_4
                ']' => 0xDD, // VK_OEM_6
                ',' => 0xBC, // VK_OEM_COMMA
                '.' => 0xBE, // VK_OEM_PERIOD
                '/' => 0xBF, // VK_OEM_2
                ';' => 0xBA, // VK_OEM_1
                '\'' => 0xDE, // VK_OEM_7
                '-' => 0xBD, // VK_OEM_MINUS
                '=' => 0xBB, // VK_OEM_PLUS
                '\\' => 0xDC, // VK_OEM_5
                '`' => 0xC0, // VK_OEM_3
                _ => 0
            };
        }

        return key.ToUpperInvariant() switch
        {
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "ENTER" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "F1" => 0x70,
            "F2" => 0x71,
            "F3" => 0x72,
            "F4" => 0x73,
            "F5" => 0x74,
            "F6" => 0x75,
            "F7" => 0x76,
            "F8" => 0x77,
            "F9" => 0x78,
            "F10" => 0x79,
            "F11" => 0x7A,
            "F12" => 0x7B,
            _ => 0
        };
    }

    public void Dispose()
    {
        UnregisterAll();
    }
}
