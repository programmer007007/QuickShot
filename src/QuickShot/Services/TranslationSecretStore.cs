using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>
/// Stores translation API keys in a small JSON file after encrypting each key with Windows DPAPI
/// (current-user scope). Plain-text keys never reach settings.json. A corrupt entry is ignored and logged.
/// </summary>
internal sealed class TranslationSecretStore
{
    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<TranslationProviderKind, string> _keys = new();

    /// <summary>Loads the vault from <paramref name="path"/> (missing/corrupt files are tolerated).</summary>
    public TranslationSecretStore(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>Returns the decrypted key for a provider, or an empty string.</summary>
    public string GetApiKey(TranslationProviderKind provider)
    {
        lock (_gate) return _keys.TryGetValue(provider, out var key) ? key : string.Empty;
    }

    /// <summary>Encrypts and writes all non-empty keys and removes keys that are now empty.</summary>
    public void SaveApiKeys(IReadOnlyDictionary<TranslationProviderKind, string> apiKeys)
    {
        lock (_gate)
        {
            var next = new Dictionary<TranslationProviderKind, string>();
            foreach (var info in TranslationProviders.All)
            {
                if (!apiKeys.TryGetValue(info.Kind, out var key) || string.IsNullOrWhiteSpace(key)) continue;
                next[info.Kind] = key.Trim();
            }

            if (SameKeys(_keys, next)) return;

            var onDisk = new Dictionary<string, string>();
            foreach (var (kind, key) in next) onDisk[kind.ToString()] = Protect(key);
            var json = JsonSerializer.Serialize(onDisk, new JsonSerializerOptions { WriteIndented = true });
            JsonSettingsService.WriteAtomic(_path, json);
            _keys = next;
        }
    }

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            var json = File.ReadAllText(_path);
            var onDisk = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (onDisk is null) return;
            var loaded = new Dictionary<TranslationProviderKind, string>();
            foreach (var (name, cipher) in onDisk)
            {
                if (string.IsNullOrWhiteSpace(cipher)) continue;
                if (!Enum.TryParse<TranslationProviderKind>(name, ignoreCase: true, out var provider) ||
                    !Enum.IsDefined(provider))
                    continue;
                try
                {
                    loaded[provider] = Unprotect(cipher);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Could not decrypt the saved translation API key for {provider}.", ex);
                }
            }
            _keys = loaded;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the translation API key vault '{_path}'.", ex);
            _keys = new();
        }
    }

    private static bool SameKeys(Dictionary<TranslationProviderKind, string> a, Dictionary<TranslationProviderKind, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (kind, value) in a)
            if (!b.TryGetValue(kind, out var other) || !string.Equals(value, other, StringComparison.Ordinal)) return false;
        return true;
    }

    private static string Protect(string secret)
    {
        var plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            return Convert.ToBase64String(Transform(plain, protect: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static string Unprotect(string protectedBase64)
    {
        var cipher = Convert.FromBase64String(protectedBase64);
        var plain = Transform(cipher, protect: false);
        try
        {
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inputBlob = new DataBlob { Size = input.Length, Data = Marshal.AllocHGlobal(input.Length) };
        var outputBlob = default(DataBlob);
        try
        {
            Marshal.Copy(input, 0, inputBlob.Data, input.Length);
            bool ok = protect
                ? CryptProtectData(ref inputBlob, "QuickShot translation API key", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN, out outputBlob)
                : CryptUnprotectData(ref inputBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CRYPTPROTECT_UI_FORBIDDEN, out outputBlob);
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not protect the API key.");

            var output = new byte[outputBlob.Size];
            Marshal.Copy(outputBlob.Data, output, 0, outputBlob.Size);
            return output;
        }
        finally
        {
            if (inputBlob.Data != IntPtr.Zero) Marshal.FreeHGlobal(inputBlob.Data);
            if (outputBlob.Data != IntPtr.Zero) LocalFree(outputBlob.Data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, IntPtr optionalEntropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, IntPtr optionalEntropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
