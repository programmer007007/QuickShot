using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using QuickShot.Core;

namespace QuickShot.UI;

/// <summary>
/// A small round, topmost, semi-transparent badge near the cursor that counts down before a delayed
/// capture. It never takes focus; Esc or a click on the badge cancels.
/// </summary>
public sealed class CountdownForm : Form
{
    private const int VK_ESCAPE = 0x1B;
    private const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    private readonly int _seconds;
    private readonly Stopwatch _clock = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 40 };
    private readonly TaskCompletionSource<bool> _result = new();
    private bool _completed;

    private CountdownForm(int seconds)
    {
        _seconds = seconds;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x10, 0x18, 0x24);
        Opacity = 0.88;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        Cursor = Cursors.Hand;
        Text = "QuickShot countdown";

        var cursor = Cursor.Position;
        int dpi = Ui.DpiAt(cursor);
        int size = 76 * dpi / 96;
        var work = Screen.FromPoint(cursor).WorkingArea;
        int x = cursor.X + 24 * dpi / 96, y = cursor.Y + 24 * dpi / 96;
        if (x + size > work.Right) x = cursor.X - size - 12 * dpi / 96;
        if (y + size > work.Bottom) y = cursor.Y - size - 12 * dpi / 96;
        Bounds = new Rectangle(Math.Max(work.Left, x), Math.Max(work.Top, y), size, size);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(0, 0, size, size);
            Region = new Region(path);
        }

        _timer.Tick += OnTick;
    }

    /// <summary>
    /// Shows the countdown and completes with true when it reaches zero, or false if cancelled.
    /// The badge is closed before the task completes. Must be called on the UI thread.
    /// </summary>
    public static Task<bool> RunAsync(int seconds)
    {
        if (seconds <= 0) return Task.FromResult(true);
        var form = new CountdownForm(seconds);
        form.Show();
        form._clock.Start();
        form._timer.Start();
        return form._result.Task;
    }

    /// <inheritdoc />
    protected override bool ShowWithoutActivation => true;

    /// <inheritdoc />
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    private int Remaining => Math.Max(0, (int)Math.Ceiling(_seconds - _clock.Elapsed.TotalSeconds));

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            if ((GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0) { Finish(false); return; }
            if (_clock.Elapsed.TotalSeconds >= _seconds) { Finish(true); return; }
            Invalidate(); // redraw the progress ring smoothly
        }
        catch (Exception ex)
        {
            Log.Error("Countdown tick failed.", ex);
            Finish(false);
        }
    }

    /// <inheritdoc />
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Finish(false);
    }

    /// <inheritdoc />
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _result.TrySetResult(_completed);
        base.OnFormClosed(e);
    }

    private void Finish(bool completed)
    {
        _completed = completed;
        _timer.Stop();
        Hide();
        Close(); // OnFormClosed completes the task once the badge is gone
    }

    /// <inheritdoc />
    protected override void OnPaint(PaintEventArgs e)
    {
        try
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float w = ClientSize.Width;
            float stroke = Math.Max(3f, w * 0.06f);
            var ring = new RectangleF(stroke, stroke, w - 2 * stroke, w - 2 * stroke);

            using (var bg = new Pen(Color.FromArgb(70, 255, 255, 255), stroke))
                g.DrawEllipse(bg, ring);
            double fraction = Math.Clamp(_clock.Elapsed.TotalSeconds / _seconds, 0, 1);
            float sweep = (float)(360 * (1 - fraction));
            if (sweep > 0.5f)
            {
                using var fg = new Pen(Theme.AccentHover, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(fg, ring, -90, sweep);
            }

            int value = Math.Max(1, Remaining);
            using var font = new Font(Theme.FontName, w * 0.36f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(value.ToString(), font, Brushes.White, new RectangleF(0, 0, w, w), sf);
        }
        catch (Exception ex)
        {
            Log.Error("Countdown paint failed.", ex);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
