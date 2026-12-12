using SmoothSwipe.Models;

namespace SmoothSwipe.Engine;

/// <summary>
/// Filters out a single stationary thumb resting along the bottom edge of the touchpad
/// so two-finger scrolling or single-finger tracking is not misclassified as 3+ fingers.
/// </summary>
internal sealed class ThumbRejectionFilter
{
    private const double ThumbZoneY = 0.86;
    private const double ThumbUpperFingerMaxY = 0.78;

    private readonly Dictionary<uint, (double X, double Y)> _thumbAnchors = new(4);
    private readonly List<TouchContact> _filtered = new(8);

    public IReadOnlyList<TouchContact> Filter(IReadOnlyList<TouchContact> contacts, AppSettings settings)
    {
        if (!settings.EnableRestingThumbFilter || contacts.Count < 3)
        {
            if (contacts.Count == 0)
            {
                _thumbAnchors.Clear();
            }
            return contacts;
        }

        int thumbIdx = -1;
        int upperCount = 0;

        for (int i = 0; i < contacts.Count; i++)
        {
            var c = contacts[i];
            if (c.NormalizedY >= ThumbZoneY)
            {
                if (thumbIdx != -1)
                {
                    // Multiple contacts in bottom zone -> not a single resting thumb
                    return contacts;
                }

                if (!_thumbAnchors.TryGetValue(c.ContactId, out var anchor))
                {
                    anchor = (c.NormalizedX, c.NormalizedY);
                    _thumbAnchors[c.ContactId] = anchor;
                }

                double drift = TouchMath.Distance(c.NormalizedX, c.NormalizedY, anchor.X, anchor.Y);
                if (drift <= settings.TapMaxMovement * 1.5)
                {
                    thumbIdx = i;
                }
            }
            else if (c.NormalizedY <= ThumbUpperFingerMaxY)
            {
                upperCount++;
            }
        }

        if (thumbIdx == -1 || upperCount < 2)
            return contacts;

        _filtered.Clear();
        for (int i = 0; i < contacts.Count; i++)
        {
            if (i != thumbIdx)
            {
                _filtered.Add(contacts[i]);
            }
        }
        return _filtered;
    }

    public void Reset() => _thumbAnchors.Clear();
}
