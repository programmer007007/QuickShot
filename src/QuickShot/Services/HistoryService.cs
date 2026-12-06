using System.Text.Json;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>Thread-safe capture/upload history persisted as a JSON list (newest first).</summary>
public sealed class HistoryService : IHistoryService
{
    private readonly string _path;
    private readonly ISettingsService _settings;
    private readonly object _gate = new();
    private readonly List<HistoryEntry> _entries;

    /// <summary>Creates the service and loads the history file (a corrupt file yields an empty history).</summary>
    /// <param name="path">Full path of the history JSON file.</param>
    /// <param name="settings">Settings, for <see cref="AppSettings.HistoryLimit"/>.</param>
    public HistoryService(string path, ISettingsService settings)
    {
        _path = path;
        _settings = settings;
        _entries = Load(path);
        Trim();
    }

    /// <summary>A snapshot of the entries, newest first.</summary>
    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_gate) return _entries.ToArray(); }
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Add(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            _entries.Insert(0, entry);
            Trim();
            Persist();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Remove(HistoryEntry entry)
    {
        bool removed;
        lock (_gate)
        {
            removed = _entries.Remove(entry);
            if (removed) Persist();
        }
        if (removed) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            Persist();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Trim()
    {
        var limit = Math.Max(1, _settings.Current.HistoryLimit);
        if (_entries.Count > limit) _entries.RemoveRange(limit, _entries.Count - limit);
    }

    private void Persist()
    {
        try
        {
            JsonSettingsService.WriteAtomic(_path, JsonSerializer.Serialize(_entries, JsonSettingsService.JsonOptions));
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not save history to '{_path}'.", ex);
        }
    }

    private static List<HistoryEntry> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var list = JsonSerializer.Deserialize<List<HistoryEntry?>>(File.ReadAllText(path), JsonSettingsService.JsonOptions);
            return list?.OfType<HistoryEntry>().OrderByDescending(e => e.Timestamp).ToList() ?? [];
        }
        catch (Exception ex)
        {
            Log.Warn($"History file '{path}' is unreadable; starting with an empty history.", ex);
            return [];
        }
    }
}
