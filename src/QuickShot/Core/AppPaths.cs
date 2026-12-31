namespace QuickShot.Core;

public static class AppPaths
{
    public const string AppName = "QuickShot";

    /// <summary>Product version without the "+commit" suffix, e.g. "1.5.0".</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>"QuickShot 1.5.0", for window titles and the tray tooltip.</summary>
    public static string AppNameWithVersion => $"{AppName} {Version}";

    private static string ReadVersion()
    {
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        var v = System.Reflection.CustomAttributeExtensions
                    .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(asm)?.InformationalVersion
                ?? asm.GetName().Version?.ToString() ?? "1.0";
        int plus = v.IndexOf('+');
        return plus > 0 ? v[..plus] : v;
    }

    public static string DataDir { get; } = Ensure(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName));

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string HistoryFile => Path.Combine(DataDir, "history.json");
    public static string TranslationSecretsFile => Path.Combine(DataDir, "translation-secrets.dat");
    public static string LogDir => Ensure(Path.Combine(DataDir, "logs"));
    /// <summary>Every screenshot of the last days, when the user keeps them.</summary>
    public static string CapturesDir => Path.Combine(TempDir, "Captures");
    public static string TempDir => Ensure(Path.Combine(Path.GetTempPath(), AppName));

    public static string ExecutablePath => Environment.ProcessPath ?? Application.ExecutablePath;

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
