namespace LanMessenger.App.Views;

/// <summary>
/// Decides whether the conversation follows new items. It follows only from the bottom (or within
/// <see cref="NearBottomThreshold"/> pixels of it), so a reader who scrolled up keeps their place.
/// </summary>
public static class TimelineScrollPolicy
{
    public const double NearBottomThreshold = 48;

    public static bool ShouldFollow(double offsetY, double extentHeight, double viewportHeight)
    {
        if (extentHeight <= viewportHeight)
            return true;
        var distanceFromBottom = extentHeight - (offsetY + viewportHeight);
        return distanceFromBottom <= NearBottomThreshold;
    }
}
