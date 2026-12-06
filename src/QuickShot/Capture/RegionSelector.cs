using QuickShot.Core;

namespace QuickShot.Capture;

/// <summary>
/// Interactive region/window picker over a frozen desktop snapshot. Region mode: drag to select (release
/// confirms) or click to pick the window under the cursor. Window mode: click picks a window.
/// </summary>
public sealed class RegionSelector : IRegionSelector
{
    private readonly ISettingsService _settings;

    /// <summary>Creates the selector. <paramref name="settings"/> provides the magnifier default.</summary>
    public RegionSelector(ISettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <inheritdoc />
    public RegionSelection? Select(Bitmap desktopSnapshot, Rectangle virtualBounds, bool windowMode)
    {
        ArgumentNullException.ThrowIfNull(desktopSnapshot);
        if (virtualBounds.Width <= 0 || virtualBounds.Height <= 0) return null;

        // Enumerate windows before the overlay exists (our own process is skipped anyway).
        var windows = new WindowFinder();
        try
        {
            windows.Refresh(virtualBounds);
        }
        catch (Exception ex)
        {
            Log.Warn("RegionSelector: window enumeration failed; hover snapping disabled", ex);
        }

        using var form = new SelectorForm(desktopSnapshot, virtualBounds, windowMode, _settings.Current.ShowMagnifier, windows);
        form.ShowDialog();
        return form.Result;
    }
}
