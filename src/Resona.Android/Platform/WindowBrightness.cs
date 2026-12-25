using Android.App;

namespace Resona.Android.Platform;

/// <summary>
/// Applies the user's brightness choice to an activity's window. This needs no permission and leaves the device's own
/// brightness setting and screen timeout alone.
/// </summary>
internal static class WindowBrightness
{
    /// <summary>Must be called on the UI thread.</summary>
    /// <param name="activity">The activity whose window to change.</param>
    /// <param name="manual">The brightness from 0 to 1, or null to go back to the system's brightness.</param>
    public static void Apply(Activity activity, double? manual)
    {
        if (activity.Window is not { } window || window.Attributes is not { } attributes)
        {
            return;
        }

        // -1 is BRIGHTNESS_OVERRIDE_NONE: use the system brightness
        attributes.ScreenBrightness = manual is { } brightness ? (float)brightness : -1F;
        window.Attributes = attributes;
    }
}
