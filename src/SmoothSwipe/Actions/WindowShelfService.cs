using SmoothSwipe.Native;

namespace SmoothSwipe.Actions;

public enum ShelfEdge
{
    Left,
    Right
}

public sealed record ShelvedWindowSnapshot(nint Hwnd, ScreenRect OriginalRect, bool WasZoomed);

public sealed class ShelvedWindowState
{
    public nint Hwnd { get; init; }
    public ShelfEdge Edge { get; init; }
    public ScreenRect OriginalRect { get; init; }
    public ScreenRect MonitorWorkArea { get; init; }
    public bool WasZoomed { get; init; }
    public string Title { get; init; } = string.Empty;
    public bool IsPeeking { get; set; }
    public int SlotIndex { get; init; }
    public IReadOnlyList<ShelvedWindowSnapshot> PairedWindows { get; init; } = [];
}

/// <summary>
/// Manages Window Shelf / Edge Peek state: tucks active windows cleanly onto the left or right
/// screen edge, peeks them back out on hover, restores original bounds on un-dock, and guarantees
/// all shelved windows are restored on app exit.
/// </summary>
public sealed class WindowShelfService : IDisposable
{
    private readonly IWindowPlatform _platform;
    private readonly Dictionary<nint, ShelvedWindowState> _shelved = new();

    public IReadOnlyCollection<ShelvedWindowState> ShelvedWindows => _shelved.Values;

    public event Action<ShelvedWindowState>? WindowShelved;
    public event Action<nint>? WindowUnshelved;
    public event Action<ShelvedWindowState>? WindowPeekChanged;

    public WindowShelfService(IWindowPlatform platform)
    {
        _platform = platform;
    }

    public bool IsShelved(nint hwnd) =>
        _shelved.ContainsKey(hwnd) ||
        _shelved.Values.Any(s => s.PairedWindows.Any(p => p.Hwnd == hwnd));

    public ShelvedWindowState? ShelfWindow(nint hwnd, ShelfEdge edge, string title) =>
        ShelfWindowGroup(hwnd == 0 ? [] : [hwnd], edge, title);

    public ShelvedWindowState? ShelfWindowGroup(IReadOnlyList<nint> hwnds, ShelfEdge edge, string title)
    {
        PruneDeadWindows();
        var liveHwnds = hwnds.Where(h => h != 0 && _platform.IsWindow(h)).Distinct().ToList();
        if (liveHwnds.Count == 0) return null;

        foreach (nint h in liveHwnds)
        {
            nint? existingKey = FindShelvedKey(h);
            if (existingKey is not null)
            {
                UnshelfWindow(existingKey.Value);
                return null;
            }
        }

        nint primary = liveHwnds[0];
        if (!_platform.TryGetMonitorWorkArea(primary, out var workArea))
        {
            workArea = new ScreenRect(0, 0, 1920, 1040);
        }

        var snapshots = new List<ShelvedWindowSnapshot>(liveHwnds.Count);
        foreach (nint h in liveHwnds)
        {
            if (!_platform.GetWindowRect(h, out var origRect))
                continue;

            bool wasZoomed = _platform.IsZoomed(h);
            if (wasZoomed)
            {
                _platform.ShowWindow(h, Win32Interop.SW_RESTORE);
                if (_platform.GetWindowRect(h, out var restoredRect) && restoredRect.Width > 0 && restoredRect.Height > 0)
                {
                    origRect = restoredRect;
                }
            }

            if (!_platform.ShowWindow(h, Win32Interop.SW_HIDE))
            {
                if (!_platform.IsWindow(h)) continue;
            }

            snapshots.Add(new ShelvedWindowSnapshot(h, origRect, wasZoomed));
        }

        if (snapshots.Count == 0) return null;

        var usedSlots = _shelved.Values
            .Where(s => s.Edge == edge && s.MonitorWorkArea == workArea)
            .Select(s => s.SlotIndex)
            .ToHashSet();
        int slotIndex = 0;
        while (usedSlots.Contains(slotIndex)) slotIndex++;

        var primarySnap = snapshots[0];
        var state = new ShelvedWindowState
        {
            Hwnd = primarySnap.Hwnd,
            Edge = edge,
            OriginalRect = primarySnap.OriginalRect,
            MonitorWorkArea = workArea,
            WasZoomed = primarySnap.WasZoomed,
            Title = string.IsNullOrWhiteSpace(title) ? "Shelved Window" : title,
            IsPeeking = false,
            SlotIndex = slotIndex,
            PairedWindows = snapshots
        };

        _shelved[primarySnap.Hwnd] = state;
        WindowShelved?.Invoke(state);
        return state;
    }

    private nint? FindShelvedKey(nint hwnd)
    {
        if (_shelved.ContainsKey(hwnd)) return hwnd;
        foreach (var kvp in _shelved)
        {
            if (kvp.Value.PairedWindows.Any(p => p.Hwnd == hwnd))
                return kvp.Key;
        }
        return null;
    }

    public bool PeekWindow(nint hwnd)
    {
        PruneDeadWindows();
        if (!_shelved.TryGetValue(hwnd, out var state)) return false;

        var snapshots = GetLiveSnapshots(state);
        if (snapshots.Count == 0)
        {
            RemoveDead(hwnd);
            return false;
        }

        if (state.IsPeeking) return true;

        var work = state.MonitorWorkArea;
        if (snapshots.Count == 1)
        {
            var snap = snapshots[0];
            int peekW = Math.Clamp(snap.OriginalRect.Width, 360, Math.Max(360, (int)(work.Width * 0.65)));
            int peekH = Math.Clamp(snap.OriginalRect.Height, 260, work.Height);
            int peekX = state.Edge == ShelfEdge.Left
                ? work.Left
                : work.Right - peekW;
            int peekY = Math.Clamp(snap.OriginalRect.Top, work.Top, Math.Max(work.Top, work.Bottom - peekH));

            _platform.SetWindowPos(snap.Hwnd, 0, peekX, peekY, peekW, peekH, Win32Interop.SWP_SHOWWINDOW);
            _platform.ShowWindow(snap.Hwnd, Win32Interop.SW_SHOW);
        }
        else
        {
            int unionLeft = snapshots.Min(s => s.OriginalRect.Left);
            int unionTop = snapshots.Min(s => s.OriginalRect.Top);
            int unionRight = snapshots.Max(s => s.OriginalRect.Right);
            int unionBottom = snapshots.Max(s => s.OriginalRect.Bottom);
            int unionW = Math.Max(1, unionRight - unionLeft);
            int unionH = Math.Max(1, unionBottom - unionTop);

            int peekW = Math.Clamp((int)Math.Round(work.Width * 0.68), 480, work.Width);
            int peekH = Math.Clamp(unionH, 260, work.Height);
            int peekX = state.Edge == ShelfEdge.Left ? work.Left : work.Right - peekW;
            int peekY = Math.Clamp(unionTop, work.Top, Math.Max(work.Top, work.Bottom - peekH));

            for (int i = snapshots.Count - 1; i >= 0; i--)
            {
                var snap = snapshots[i];
                double relX = (snap.OriginalRect.Left - unionLeft) / (double)unionW;
                double relY = (snap.OriginalRect.Top - unionTop) / (double)unionH;
                double relW = snap.OriginalRect.Width / (double)unionW;
                double relH = snap.OriginalRect.Height / (double)unionH;

                int x = peekX + (int)Math.Round(relX * peekW);
                int y = peekY + (int)Math.Round(relY * peekH);
                int w = Math.Max(160, (int)Math.Round(relW * peekW));
                int h = Math.Max(160, (int)Math.Round(relH * peekH));

                _platform.SetWindowPos(snap.Hwnd, 0, x, y, w, h, Win32Interop.SWP_SHOWWINDOW);
                _platform.ShowWindow(snap.Hwnd, Win32Interop.SW_SHOW);
            }
        }

        _platform.AllowSetForegroundWindow();
        _platform.ForceForegroundWindow(snapshots[0].Hwnd);

        state.IsPeeking = true;
        WindowPeekChanged?.Invoke(state);
        return true;
    }

    public bool RetractPeek(nint hwnd)
    {
        if (!_shelved.TryGetValue(hwnd, out var state)) return false;
        if (!state.IsPeeking) return false;

        foreach (var snap in GetLiveSnapshots(state))
        {
            _platform.ShowWindow(snap.Hwnd, Win32Interop.SW_HIDE);
        }

        state.IsPeeking = false;
        WindowPeekChanged?.Invoke(state);
        return true;
    }

    public bool UnshelfWindow(nint hwnd)
    {
        nint? key = FindShelvedKey(hwnd);
        if (key is null || !_shelved.Remove(key.Value, out var state)) return false;

        var snapshots = GetLiveSnapshots(state);
        for (int i = snapshots.Count - 1; i >= 0; i--)
        {
            var snap = snapshots[i];
            _platform.ShowWindow(snap.Hwnd, Win32Interop.SW_SHOW);
            var orig = snap.OriginalRect;
            if (orig.Width > 0 && orig.Height > 0)
            {
                _platform.SetWindowPos(snap.Hwnd, 0, orig.Left, orig.Top, orig.Width, orig.Height, Win32Interop.SWP_SHOWWINDOW);
            }
            if (snap.WasZoomed)
            {
                _platform.PostSysCommand(snap.Hwnd, Win32Interop.SC_MAXIMIZE);
            }
        }

        if (snapshots.Count > 0)
        {
            _platform.AllowSetForegroundWindow();
            _platform.ForceForegroundWindow(snapshots[0].Hwnd);
        }

        WindowUnshelved?.Invoke(state.Hwnd);
        return true;
    }

    public void PruneDeadWindows()
    {
        foreach (var (key, state) in _shelved.ToList())
        {
            if (GetLiveSnapshots(state).Count == 0)
            {
                RemoveDead(key);
            }
        }
    }

    private List<ShelvedWindowSnapshot> GetLiveSnapshots(ShelvedWindowState state)
    {
        if (state.PairedWindows.Count > 0)
        {
            return state.PairedWindows.Where(p => _platform.IsWindow(p.Hwnd)).ToList();
        }
        return _platform.IsWindow(state.Hwnd)
            ? [new ShelvedWindowSnapshot(state.Hwnd, state.OriginalRect, state.WasZoomed)]
            : [];
    }

    private void RemoveDead(nint hwnd)
    {
        if (_shelved.Remove(hwnd))
        {
            WindowUnshelved?.Invoke(hwnd);
        }
    }

    public void RestoreAllShelvedWindows()
    {
        foreach (nint hwnd in _shelved.Keys.ToList())
        {
            UnshelfWindow(hwnd);
        }
    }

    public void Dispose()
    {
        RestoreAllShelvedWindows();
    }
}
