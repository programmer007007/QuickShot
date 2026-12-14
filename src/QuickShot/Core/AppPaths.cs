namespace QuickShot.Core;

public static class AppPaths
{
    public const string AppName = "QuickShot";

    public static string DataDir { get; } = Ensure(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName));

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string HistoryFile => Path.Combine(DataDir, "history.json");
    public static string TranslationSecretsFile => Path.Combine(DataDir, "translation-secrets.dat");
    public static string LogDir => Ensure(Path.Combine(DataDir, "logs"));
    public static string TempDir => Ensure(Path.Combine(Path.GetTempPath(), AppName));

    public static string ExecutablePath => Environment.ProcessPath ?? Application.ExecutablePath;

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
