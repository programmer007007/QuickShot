using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace QuickShot.Editor;

/// <summary>Pixel effects used by the Blur and Pixelate annotations (pure managed code, no unsafe).</summary>
internal static class ImageEffects
{
    /// <summary>Returns a blurred copy of <paramref name="region"/> of <paramref name="source"/> (three box-blur passes ≈ Gaussian).</summary>
    public static Bitmap Blur(Bitmap source, Rectangle region, int radius)
    {
        radius = Math.Max(1, radius);
        // Blur a padded area so the edges of the region pick up their real neighbours.
        int pad = radius * 3;
        var padded = Rectangle.Intersect(Rectangle.Inflate(region, pad, pad), new Rectangle(Point.Empty, source.Size));
        using var work = Extract(source, padded);
        int w = work.Width, h = work.Height;
        var px = ReadPixels(work);
        var tmp = new int[px.Length];
        for (int pass = 0; pass < 3; pass++)
        {
            BoxHorizontal(px, tmp, w, h, radius);
            BoxVertical(tmp, px, w, h, radius);
        }
        WritePixels(work, px);
        var result = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(work, new Rectangle(0, 0, region.Width, region.Height),
            new Rectangle(region.X - padded.X, region.Y - padded.Y, region.Width, region.Height), GraphicsUnit.Pixel);
        return result;
    }

    /// <summary>Returns a mosaic copy of <paramref name="region"/> with square blocks of <paramref name="block"/> pixels.</summary>
    public static Bitmap Pixelate(Bitmap source, Rectangle region, int block)
    {
        block = Math.Max(2, block);
        var work = Extract(source, region);
        int w = work.Width, h = work.Height;
        var px = ReadPixels(work);
        for (int by = 0; by < h; by += block)
        for (int bx = 0; bx < w; bx += block)
        {
            int ex = Math.Min(bx + block, w), ey = Math.Min(by + block, h);
            long a = 0, r = 0, gr = 0, b = 0; int n = 0;
            for (int y = by; y < ey; y++)
            for (int x = bx; x < ex; x++)
            {
                int c = px[y * w + x];
                a += (c >> 24) & 0xFF; r += (c >> 16) & 0xFF; gr += (c >> 8) & 0xFF; b += c & 0xFF; n++;
            }
            int avg = (int)((a / n) << 24 | (r / n) << 16 | (gr / n) << 8 | (b / n));
            for (int y = by; y < ey; y++)
            for (int x = bx; x < ex; x++)
                px[y * w + x] = avg;
        }
        WritePixels(work, px);
        return work;
    }

    private static Bitmap Extract(Bitmap source, Rectangle rect)
    {
        var bmp = new Bitmap(Math.Max(1, rect.Width), Math.Max(1, rect.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(source, new Rectangle(0, 0, bmp.Width, bmp.Height), rect, GraphicsUnit.Pixel);
        return bmp;
    }

    private static int[] ReadPixels(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var px = new int[bmp.Width * bmp.Height];
            if (data.Stride == bmp.Width * 4)
                Marshal.Copy(data.Scan0, px, 0, px.Length);
            else
                for (int y = 0; y < bmp.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, px, y * bmp.Width, bmp.Width);
            return px;
        }
        finally { bmp.UnlockBits(data); }
    }

    private static void WritePixels(Bitmap bmp, int[] px)
    {
        var data = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride == bmp.Width * 4)
                Marshal.Copy(px, 0, data.Scan0, px.Length);
            else
                for (int y = 0; y < bmp.Height; y++)
                    Marshal.Copy(px, y * bmp.Width, data.Scan0 + y * data.Stride, bmp.Width);
        }
        finally { bmp.UnlockBits(data); }
    }

    // Sliding-window box blur, O(n) regardless of radius. Edges are clamped.
    private static void BoxHorizontal(int[] src, int[] dst, int w, int h, int r)
    {
        int div = r * 2 + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            int sa = 0, sr = 0, sg = 0, sb = 0;
            for (int i = -r; i <= r; i++)
            {
                int c = src[row + Math.Clamp(i, 0, w - 1)];
                sa += (c >> 24) & 0xFF; sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF;
            }
            for (int x = 0; x < w; x++)
            {
                dst[row + x] = (sa / div) << 24 | (sr / div) << 16 | (sg / div) << 8 | (sb / div);
                int cOut = src[row + Math.Max(x - r, 0)];
                int cIn = src[row + Math.Min(x + r + 1, w - 1)];
                sa += ((cIn >> 24) & 0xFF) - ((cOut >> 24) & 0xFF);
                sr += ((cIn >> 16) & 0xFF) - ((cOut >> 16) & 0xFF);
                sg += ((cIn >> 8) & 0xFF) - ((cOut >> 8) & 0xFF);
                sb += (cIn & 0xFF) - (cOut & 0xFF);
            }
        }
    }

    private static void BoxVertical(int[] src, int[] dst, int w, int h, int r)
    {
        int div = r * 2 + 1;
        for (int x = 0; x < w; x++)
        {
            int sa = 0, sr = 0, sg = 0, sb = 0;
            for (int i = -r; i <= r; i++)
            {
                int c = src[Math.Clamp(i, 0, h - 1) * w + x];
                sa += (c >> 24) & 0xFF; sr += (c >> 16) & 0xFF; sg += (c >> 8) & 0xFF; sb += c & 0xFF;
            }
            for (int y = 0; y < h; y++)
            {
                dst[y * w + x] = (sa / div) << 24 | (sr / div) << 16 | (sg / div) << 8 | (sb / div);
                int cOut = src[Math.Max(y - r, 0) * w + x];
                int cIn = src[Math.Min(y + r + 1, h - 1) * w + x];
                sa += ((cIn >> 24) & 0xFF) - ((cOut >> 24) & 0xFF);
                sr += ((cIn >> 16) & 0xFF) - ((cOut >> 16) & 0xFF);
                sg += ((cIn >> 8) & 0xFF) - ((cOut >> 8) & 0xFF);
                sb += (cIn & 0xFF) - (cOut & 0xFF);
            }
        }
    }
}
