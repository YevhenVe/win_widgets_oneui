using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopWidgets;

/// <summary>
/// "Liquid glass": the wallpaper under the pill, bent at the rim like a thick glass lens.
/// For every pixel the distance to the pill's edge (a rounded-rectangle SDF) and the direction to it are
/// worked out; inside a band along the edge the wallpaper is sampled further out, more so towards the
/// rim (the pow(t, 2.2) falloff), and not at all in the middle. Red, green and blue are bent by slightly
/// different amounts for a hint of colour fringing, and the rim gets a highlight from above and a soft
/// shade below. Done on the CPU from the backdrop image, so it needs neither a screen capture nor a GPU.
/// </summary>
internal static class LiquidGlass
{
    private const double BandShare = 0.42;  // width of the bending band, as a share of the pill height
    private const double MaxBend = 0.55;    // displacement at the rim at 100 % refraction, as a share of the band
    private const double Fringe = 0.08;     // red is bent this much more, blue this much less
    private static readonly (double X, double Y) Light = Normalize(-0.35, -1);

    /// <summary>
    /// Draws the glass for a pill of <paramref name="width"/>×<paramref name="height"/> physical pixels whose
    /// area in the backdrop image is <paramref name="area"/>. Reuses <paramref name="target"/> when it has the
    /// right size. Returns null when there is no backdrop.
    /// </summary>
    public static WriteableBitmap? Render(int width, int height, Rect area, double refraction, WriteableBitmap? target)
    {
        if (width < 2 || height < 2 || !Backdrop.TryGetPixels(out var src, out var srcStride, out var srcWidth, out var srcHeight))
            return null;
        if (target is null || target.PixelWidth != width || target.PixelHeight != height)
            target = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);

        var stride = width * 4;
        var dst = new byte[stride * height];
        double hw = width / 2.0, hh = height / 2.0;
        var radius = Math.Min(hw, hh);
        var band = Math.Max(1, height * BandShare);
        var bend = Math.Clamp(refraction, 0, 1) * band * MaxBend;
        double scaleX = area.Width / width, scaleY = area.Height / height;

        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            // Signed distance to the rounded rectangle (negative inside) and the outward normal.
            double px = x + 0.5 - hw, py = y + 0.5 - hh;
            double qx = Math.Abs(px) - (hw - radius), qy = Math.Abs(py) - (hh - radius);
            double dist, nx, ny;
            if (qx > 0 && qy > 0)
            {
                var len = Math.Sqrt(qx * qx + qy * qy);
                dist = len - radius;
                nx = qx / len * Math.Sign(px);
                ny = qy / len * Math.Sign(py);
            }
            else if (qx > qy)
            {
                dist = qx - radius;
                (nx, ny) = (Math.Sign(px), 0);
            }
            else
            {
                dist = qy - radius;
                (nx, ny) = (0, Math.Sign(py));
            }

            var coverage = Math.Clamp(0.5 - dist, 0, 1); // anti-aliased edge
            if (coverage <= 0)
                continue;

            // 1 at the rim, 0 deeper than the band.
            var t = Math.Clamp(1 + dist / band, 0, 1);
            var offset = bend * Math.Pow(t, 2.2);
            double sx = area.X + (x + 0.5) * scaleX, sy = area.Y + (y + 0.5) * scaleY;

            double r, g, b;
            if (offset < 0.01)
            {
                (b, g, r) = Sample(src, srcStride, srcWidth, srcHeight, sx, sy);
            }
            else
            {
                double ox = nx * offset * scaleX, oy = ny * offset * scaleY;
                (b, g, r) = Sample(src, srcStride, srcWidth, srcHeight, sx + ox, sy + oy);
                r = Sample(src, srcStride, srcWidth, srcHeight, sx + ox * (1 + Fringe), sy + oy * (1 + Fringe)).R;
                b = Sample(src, srcStride, srcWidth, srcHeight, sx + ox * (1 - Fringe), sy + oy * (1 - Fringe)).B;
            }

            // Rim light: bright where the edge faces the light, a soft shade where it faces away.
            var rim = Math.Pow(t, 4);
            var facing = nx * Light.X + ny * Light.Y;
            var highlight = rim * Math.Max(0, facing) * 0.55 + rim * 0.06;
            var shade = rim * Math.Max(0, -facing) * 0.18;
            r = (r + (255 - r) * highlight) * (1 - shade);
            g = (g + (255 - g) * highlight) * (1 - shade);
            b = (b + (255 - b) * highlight) * (1 - shade);

            var i = y * stride + x * 4;
            dst[i] = (byte)Math.Clamp(b * coverage, 0, 255);
            dst[i + 1] = (byte)Math.Clamp(g * coverage, 0, 255);
            dst[i + 2] = (byte)Math.Clamp(r * coverage, 0, 255);
            dst[i + 3] = (byte)Math.Round(coverage * 255);
        }

        target.WritePixels(new Int32Rect(0, 0, width, height), dst, stride, 0);
        return target;
    }

    /// <summary>Bilinear sample of a BGRA image, clamped at its edges.</summary>
    private static (double B, double G, double R) Sample(byte[] p, int stride, int w, int h, double x, double y)
    {
        x = Math.Clamp(x - 0.5, 0, w - 1.001);
        y = Math.Clamp(y - 0.5, 0, h - 1.001);
        int x0 = (int)x, y0 = (int)y;
        double fx = x - x0, fy = y - y0;
        int i00 = y0 * stride + x0 * 4, i10 = i00 + 4, i01 = i00 + stride, i11 = i01 + 4;
        double Lerp(int c) =>
            (p[i00 + c] * (1 - fx) + p[i10 + c] * fx) * (1 - fy) + (p[i01 + c] * (1 - fx) + p[i11 + c] * fx) * fy;
        return (Lerp(0), Lerp(1), Lerp(2));
    }

    private static (double X, double Y) Normalize(double x, double y)
    {
        var len = Math.Sqrt(x * x + y * y);
        return (x / len, y / len);
    }
}
