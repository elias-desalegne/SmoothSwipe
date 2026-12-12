namespace SmoothSwipe.Actions;

/// <summary>
/// Detects windows snapped together in a split-screen / Snap Layout arrangement on the same monitor
/// so SmoothSwipe features (minimize/restore, Ghost Mode, opacity scrub, pin, shelf, spotlight,
/// and monitor throw) can treat paired split-screen apps as a single cohesive unit.
/// </summary>
public static class SplitScreenGroupDetector
{
    private const int BorderOverlapTolerancePx = 44;
    private const int AdjacencyTolerancePx = 48;
    private const double MinAxisOverlapFraction = 0.45;
    private const double MinWorkAreaCoverageFraction = 0.78;
    private const double SingleWindowFullCoverageThreshold = 0.92;
    private const int MinWindowDimensionPx = 80;

    private readonly record struct WindowEntry(nint Hwnd, ScreenRect Rect);

    /// <summary>
    /// Returns the split-screen group containing <paramref name="anchorHwnd"/>, ordered with
    /// <paramref name="anchorHwnd"/> first followed by its paired windows in Z-order.
    /// If <paramref name="anchorHwnd"/> is not part of a valid split-screen layout, returns a
    /// single-element list containing only <paramref name="anchorHwnd"/>.
    /// </summary>
    public static IReadOnlyList<nint> DetectGroup(
        nint anchorHwnd,
        IWindowPlatform platform,
        Func<nint, bool> isValidWindow)
    {
        if (anchorHwnd == 0 || !isValidWindow(anchorHwnd) || platform.IsZoomed(anchorHwnd))
            return anchorHwnd == 0 ? [] : [anchorHwnd];

        if (!platform.GetWindowRect(anchorHwnd, out var anchorRect) ||
            anchorRect.Width < MinWindowDimensionPx ||
            anchorRect.Height < MinWindowDimensionPx)
        {
            return [anchorHwnd];
        }

        if (!platform.TryGetMonitorWorkArea(anchorHwnd, out var workArea) ||
            workArea.Width <= 0 ||
            workArea.Height <= 0)
        {
            return [anchorHwnd];
        }

        // A window that already covers nearly the entire monitor work area is not in split-screen.
        if (CoversNearlyFullWorkArea(anchorRect, workArea))
            return [anchorHwnd];

        // Collect visible, non-overlapping candidate windows on the same monitor in Z-order.
        // Iterating top-to-bottom ensures buried windows behind an active tile are ignored.
        var accepted = new List<WindowEntry> { new(anchorHwnd, anchorRect) };
        foreach (nint candidate in platform.EnumerateTopLevelWindows())
        {
            if (candidate == anchorHwnd) continue;
            if (!isValidWindow(candidate) || platform.IsZoomed(candidate)) continue;
            if (!platform.GetWindowRect(candidate, out var rect)) continue;
            if (rect.Width < MinWindowDimensionPx || rect.Height < MinWindowDimensionPx) continue;
            if (!workArea.Contains(rect.CenterX, rect.CenterY)) continue;
            if (CoversNearlyFullWorkArea(rect, workArea)) continue;

            bool overlapsAccepted = false;
            for (int i = 0; i < accepted.Count; i++)
            {
                if (SignificantlyOverlaps(accepted[i].Rect, rect))
                {
                    overlapsAccepted = true;
                    break;
                }
            }

            if (!overlapsAccepted)
            {
                accepted.Add(new WindowEntry(candidate, rect));
            }
        }

        if (accepted.Count < 2)
            return [anchorHwnd];

        // Expand connected component of adjacent tiles starting from anchorHwnd (index 0).
        var connected = new bool[accepted.Count];
        connected[0] = true;
        bool added;
        do
        {
            added = false;
            for (int i = 0; i < accepted.Count; i++)
            {
                if (!connected[i]) continue;
                for (int j = 0; j < accepted.Count; j++)
                {
                    if (connected[j]) continue;
                    if (AreAdjacent(accepted[i].Rect, accepted[j].Rect))
                    {
                        connected[j] = true;
                        added = true;
                    }
                }
            }
        } while (added);

        var group = new List<nint>(accepted.Count);
        long coveredArea = 0;
        long workAreaTotal = (long)workArea.Width * workArea.Height;

        for (int i = 0; i < accepted.Count; i++)
        {
            if (!connected[i]) continue;
            group.Add(accepted[i].Hwnd);
            coveredArea += ClampedAreaInWorkArea(accepted[i].Rect, workArea);
        }

        if (group.Count < 2)
            return [anchorHwnd];

        double coverage = (double)coveredArea / workAreaTotal;
        if (coverage < MinWorkAreaCoverageFraction)
            return [anchorHwnd];

        return group;
    }

    private static bool CoversNearlyFullWorkArea(ScreenRect rect, ScreenRect workArea)
    {
        int clampedW = Math.Max(0, Math.Min(rect.Right, workArea.Right) - Math.Max(rect.Left, workArea.Left));
        int clampedH = Math.Max(0, Math.Min(rect.Bottom, workArea.Bottom) - Math.Max(rect.Top, workArea.Top));
        return clampedW >= workArea.Width * SingleWindowFullCoverageThreshold &&
               clampedH >= workArea.Height * SingleWindowFullCoverageThreshold;
    }

    private static bool SignificantlyOverlaps(ScreenRect a, ScreenRect b)
    {
        int overlapW = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        int overlapH = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return overlapW > BorderOverlapTolerancePx && overlapH > BorderOverlapTolerancePx;
    }

    private static bool AreAdjacent(ScreenRect a, ScreenRect b)
    {
        int overlapW = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        int overlapH = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);

        bool horizontallyAdjacent =
            (Math.Abs(a.Right - b.Left) <= AdjacencyTolerancePx ||
             Math.Abs(b.Right - a.Left) <= AdjacencyTolerancePx) &&
            overlapH >= Math.Min(a.Height, b.Height) * MinAxisOverlapFraction;

        if (horizontallyAdjacent)
            return true;

        bool verticallyAdjacent =
            (Math.Abs(a.Bottom - b.Top) <= AdjacencyTolerancePx ||
             Math.Abs(b.Bottom - a.Top) <= AdjacencyTolerancePx) &&
            overlapW >= Math.Min(a.Width, b.Width) * MinAxisOverlapFraction;

        return verticallyAdjacent;
    }

    private static long ClampedAreaInWorkArea(ScreenRect rect, ScreenRect workArea)
    {
        int w = Math.Max(0, Math.Min(rect.Right, workArea.Right) - Math.Max(rect.Left, workArea.Left));
        int h = Math.Max(0, Math.Min(rect.Bottom, workArea.Bottom) - Math.Max(rect.Top, workArea.Top));
        return (long)w * h;
    }
}
