using System.Drawing;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>In-memory group save session: while active, saves land in the chosen folder.</summary>
public sealed class GroupSaveService : IGroupSaveService
{
    private readonly IOutputService _output;
    private readonly ISettingsService _settings;

    public GroupSaveService(IOutputService output, ISettingsService settings)
    {
        _output = output;
        _settings = settings;
    }

    /// <inheritdoc />
    public bool IsActive => Folder is not null;

    /// <inheritdoc />
    public string? Folder { get; private set; }

    /// <inheritdoc />
    public int SavedCount { get; private set; }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Start(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var full = Path.GetFullPath(folder);
        Directory.CreateDirectory(full);
        Folder = full;
        SavedCount = 0;
        Log.Info($"Group save started: '{full}'.");
        try
        {
            if (!string.Equals(_settings.Current.LastGroupFolder, full, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Current.LastGroupFolder = full;
                _settings.Save();
            }
        }
        catch (Exception ex) { Log.Warn("Remembering the group folder failed.", ex); }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (Folder is null) return;
        Log.Info($"Group save stopped after {SavedCount} screenshot(s) in '{Folder}'.");
        Folder = null;
        SavedCount = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public string Save(Image image, CaptureInfo info)
    {
        var folder = Folder ?? throw new InvalidOperationException("No group save is active.");
        var path = _output.SaveToFolder(image, info, folder);
        SavedCount++;
        Changed?.Invoke(this, EventArgs.Empty);
        return path;
    }

    /// <summary>Short display name of a folder ("Shots" for D:\Work\Shots, "D:\" for a drive root).</summary>
    public static string DisplayName(string folder)
    {
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? folder : name;
    }
}
