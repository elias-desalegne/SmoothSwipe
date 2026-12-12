using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// Pure geometric and contact-tracking helpers for multi-finger touch frames.
/// </summary>
internal static class TouchMath
{
    public static (double X, double Y) ComputeCentroid(IReadOnlyList<TouchContact> contacts)
    {
        double cx = 0;
        double cy = 0;
        int count = contacts.Count;
        for (int i = 0; i < count; i++)
        {
            cx += contacts[i].NormalizedX;
            cy += contacts[i].NormalizedY;
        }
        return count > 0 ? (cx / count, cy / count) : (0, 0);
    }

    public static double Distance(double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static TouchContact? FindContact(IReadOnlyList<TouchContact> contacts, uint id)
    {
        for (int i = 0; i < contacts.Count; i++)
        {
            if (contacts[i].ContactId == id)
                return contacts[i];
        }
        return null;
    }

    public static bool ContainsBothContacts(IReadOnlyList<TouchContact> contacts, uint id0, uint id1)
    {
        bool found0 = false;
        bool found1 = false;
        for (int i = 0; i < contacts.Count; i++)
        {
            uint id = contacts[i].ContactId;
            if (id == id0) found0 = true;
            else if (id == id1) found1 = true;
        }
        return found0 && found1;
    }

    public static bool HasFingerCoherence(
        IReadOnlyList<TouchContact> contacts,
        IReadOnlyDictionary<uint, (double X, double Y)> anchors,
        double dxTotal,
        double dyTotal,
        double swipeThreshold)
    {
        if (contacts.Count < 3 || anchors.Count == 0)
            return true;

        double len = Math.Sqrt(dxTotal * dxTotal + dyTotal * dyTotal);
        if (len < 0.001) return false;

        double ux = dxTotal / len;
        double uy = dyTotal / len;
        double minFingerTravel = swipeThreshold * 0.25;

        int tracked = 0;
        int aligned = 0;

        for (int i = 0; i < contacts.Count; i++)
        {
            if (anchors.TryGetValue(contacts[i].ContactId, out var anchor))
            {
                tracked++;
                double fx = contacts[i].NormalizedX - anchor.X;
                double fy = contacts[i].NormalizedY - anchor.Y;
                if (fx * ux + fy * uy >= minFingerTravel)
                {
                    aligned++;
                }
            }
        }

        return tracked < 2 || aligned >= tracked - 1;
    }
}
