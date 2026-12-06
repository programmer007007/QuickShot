using Microsoft.Win32;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>Starts the app with Windows through HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
public sealed class RegistryAutoStartService : IAutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string _appName;
    private readonly string _exePath;

    /// <summary>Creates the service.</summary>
    /// <param name="appName">Registry value name.</param>
    /// <param name="exePath">Full path of the executable to launch.</param>
    public RegistryAutoStartService(string appName, string exePath)
    {
        _appName = appName;
        _exePath = exePath;
    }

    /// <inheritdoc />
    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                return PointsTo(key?.GetValue(_appName) as string, _exePath);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read the auto-start registry value.", ex);
                return false;
            }
        }
    }

    /// <inheritdoc />
    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            var command = BuildCommand(_exePath);
            key.SetValue(_appName, command, RegistryValueKind.String);
            Log.Info($"Auto-start enabled: {command}");
        }
        else
        {
            key.DeleteValue(_appName, throwOnMissingValue: false);
            Log.Info("Auto-start disabled.");
        }
    }

    /// <summary>Builds the Run value data: <c>"&lt;exe&gt;" --minimized</c>.</summary>
    internal static string BuildCommand(string exePath) => $"\"{exePath}\" --minimized";

    /// <summary>True if the Run value's executable is <paramref name="exePath"/> (case-insensitive, quotes optional).</summary>
    internal static bool PointsTo(string? value, string exePath)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        value = value.Trim();
        string exe;
        if (value.StartsWith('"'))
        {
            var end = value.IndexOf('"', 1);
            exe = end > 0 ? value[1..end] : value.Trim('"');
        }
        else
        {
            var idx = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            exe = idx >= 0 ? value[..(idx + 4)] : value;
        }
        try
        {
            return string.Equals(Path.GetFullPath(exe), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
