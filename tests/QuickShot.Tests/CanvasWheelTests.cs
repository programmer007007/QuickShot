using System.Drawing;
using System.Windows.Forms;
using QuickShot.Editor;

namespace QuickShot.Tests;

public class CanvasWheelTests
{
    [Theory]
    [InlineData(Keys.None, 1f, 0, 120)]
    [InlineData(Keys.Shift, 1f, 120, 0)]
    [InlineData(Keys.Control, 0.8f, -1, -1)]
    public void OnlyCtrlWheelZooms_TheRestScrolls(Keys keys, float zoom, int x, int y)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var doc = new EditorDocument(new Bitmap(2000, 2000));
                using var canvas = new EditorCanvas(doc) { Size = new Size(400, 300) };
                canvas.CreateControl();
                _ = canvas.Handle;
                canvas.HandleWheel(-120, new Point(50, 50), keys);
                Assert.Equal(zoom, canvas.Zoom, 3);
                if (x >= 0) Assert.Equal(new Point(-x, -y), canvas.AutoScrollPosition);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
