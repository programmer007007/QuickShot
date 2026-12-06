using System.Media;
using QuickShot.Core;

namespace QuickShot.Services;

/// <summary>Tray balloon notifications and the synthesized capture "shutter" sound.</summary>
public sealed class NotificationService : INotificationService
{
    private static readonly Lazy<byte[]> ShutterWav = new(CreateShutterWav);

    private readonly ISettingsService _settings;
    private NotifyIcon? _icon;
    private Action? _pendingClick;

    /// <summary>Creates the service.</summary>
    public NotificationService(ISettingsService settings) => _settings = settings;

    /// <summary>Called once by TrayApplicationContext; balloons are shown through this icon.</summary>
    public void Attach(NotifyIcon icon)
    {
        ArgumentNullException.ThrowIfNull(icon);
        if (_icon is not null)
        {
            _icon.BalloonTipClicked -= OnBalloonClicked;
            _icon.BalloonTipClosed -= OnBalloonClosed;
        }
        _icon = icon;
        _icon.BalloonTipClicked += OnBalloonClicked;
        _icon.BalloonTipClosed += OnBalloonClosed;
    }

    /// <inheritdoc />
    public void Show(string title, string message, NotificationKind kind = NotificationKind.Info, Action? onClick = null)
    {
        Log.Info($"Notification [{kind}] {title}: {message}");
        if (_icon is null || !_settings.Current.ShowNotifications) return;
        try
        {
            // Only the latest balloon's handler is kept, so clicking it never runs an older action.
            _pendingClick = onClick;
            _icon.ShowBalloonTip(5000,
                string.IsNullOrEmpty(title) ? AppPaths.AppName : title,
                string.IsNullOrEmpty(message) ? " " : message,
                MapIcon(kind));
        }
        catch (Exception ex)
        {
            Log.Warn("Could not show balloon notification.", ex);
        }
    }

    /// <inheritdoc />
    public void PlayCaptureSound()
    {
        if (!_settings.Current.PlaySound) return;
        try
        {
            var player = new SoundPlayer(new MemoryStream(ShutterWav.Value, writable: false));
            player.Play(); // asynchronous
        }
        catch (Exception ex)
        {
            Log.Warn("Could not play capture sound.", ex);
        }
    }

    /// <summary>Maps a notification kind to a balloon icon.</summary>
    internal static ToolTipIcon MapIcon(NotificationKind kind) => kind switch
    {
        NotificationKind.Warning => ToolTipIcon.Warning,
        NotificationKind.Error => ToolTipIcon.Error,
        _ => ToolTipIcon.Info,
    };

    private void OnBalloonClicked(object? sender, EventArgs e)
    {
        var action = _pendingClick;
        _pendingClick = null;
        if (action is null) return;
        try { action(); }
        catch (Exception ex) { Log.Error("Notification click handler failed.", ex); }
    }

    private void OnBalloonClosed(object? sender, EventArgs e) => _pendingClick = null;

    /// <summary>
    /// Synthesizes a ~120 ms camera-shutter click: a low-passed noise burst with a fast exponential decay,
    /// followed ~55 ms later by a softer, lower second click. Returns a PCM 16-bit mono 44.1 kHz WAV.
    /// </summary>
    internal static byte[] CreateShutterWav()
    {
        const int sampleRate = 44100;
        var count = sampleRate * 120 / 1000;
        var samples = new float[count];
        var rng = new Random(1234);

        void Click(int start, float amp, float decayMs, float lowpass, float toneHz)
        {
            float lp = 0;
            for (var i = start; i < count; i++)
            {
                var t = (i - start) / (float)sampleRate;
                var env = amp * MathF.Exp(-t * 1000f / decayMs);
                if (env < 0.0005f) break;
                var noise = (float)(rng.NextDouble() * 2 - 1);
                lp += lowpass * (noise - lp); // one-pole low-pass: softer, less hissy
                var tone = MathF.Sin(2 * MathF.PI * toneHz * t) * 0.35f;
                var attack = Math.Min(1f, (i - start) / 40f); // ~1 ms attack avoids a hard pop
                samples[i] += (lp * 0.8f + tone) * env * attack;
            }
        }

        Click(0, 0.85f, 9f, 0.55f, 1800f);
        Click(sampleRate * 55 / 1000, 0.45f, 12f, 0.35f, 1200f);

        using var ms = new MemoryStream(44 + count * 2);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + count * 2);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write((short)1); // mono
        w.Write(sampleRate);
        w.Write(sampleRate * 2); // byte rate
        w.Write((short)2); // block align
        w.Write((short)16); // bits per sample
        w.Write("data"u8);
        w.Write(count * 2);
        foreach (var s in samples) w.Write((short)Math.Clamp(s * 32767f, short.MinValue, short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
