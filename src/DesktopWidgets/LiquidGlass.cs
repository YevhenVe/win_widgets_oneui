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
/// shade below. Works from the full-resolution wallpaper on the CPU, so it needs neither a screen capture
/// nor a GPU. One instance per widget: it keeps a blurred crop around the widget and reuses it while the
/// widget moves within it.
/// </summary>
internal sealed class LiquidGlass
{
    private const double MaxBend = 1.15;    // displacement at the rim at 100 % refraction, as a share of the band
    private const double Fringe = 0.1;      // red is bent this much more, blue this much less
    private const int Slack = 160;          // extra crop around the widget so small moves reuse the blur
    private static readonly (double X, double Y) Light = Normalize(-0.35, -1);

    private byte[] _crop = Array.Empty<byte>(); // blurred BGRA crop of the full-resolution wallpaper
    private Int32Rect _cropRect;                 // its place in the wallpaper
    private int _cropVersion = -1;
    private int _cropBlur = -1;
    private WriteableBitmap? _bitmap;

    /// <summary>What the glass shows: BGRA pixels whose top left is at (OriginX, OriginY) on screen. A new Version drops the cached blur.</summary>
    public sealed record Source(byte[] Pixels, int Width, int Height, int OriginX, int OriginY, int Version);

    /// <summary>
    /// Draws the glass for a rounded rectangle at <paramref name="rect"/> (physical screen pixels) with the given
    /// corner radius (a pill when null). Shows <paramref name="source"/>, or the full-resolution wallpaper.
    /// Returns null when there is nothing to show.
    /// </summary>
    /// <summary>How far outside the shape the bent and blurred samples reach, for a corner radius in pixels.</summary>
    public static int Reach(double radius) => (int)Math.Ceiling(radius * MaxBend * (1 + Fringe)) + (int)Math.Round(Backdrop.FullBlurRadius) + 2;

    public WriteableBitmap? Render(Native.RECT rect, double refraction, double? cornerRadius = null, Source? source = null)
    {
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        // Slack only pays off for the wallpaper, which stays the same while the widget moves.
        var slack = source is null ? Slack : 0;
        if (source is null && Backdrop.TryGetFullPixels(out var wall, out var wallW, out var wallH, out var wallX, out var wallY))
            source = new Source(wall, wallW, wallH, wallX, wallY, Backdrop.FullVersion);
        if (width < 2 || height < 2 || source is null)
            return null;
        var (full, fullW, fullH, originX, originY) = (source.Pixels, source.Width, source.Height, source.OriginX, source.OriginY);

        double hw = width / 2.0, hh = height / 2.0;
        var radius = Math.Clamp(cornerRadius ?? Math.Min(hw, hh), 0, Math.Min(hw, hh));
        // The bending band follows the rounded corners: on a pill it reaches half the height.
        var band = Math.Max(1, radius);
        var bend = Math.Clamp(refraction, 0, 1) * band * MaxBend;
        var blur = (int)Math.Round(Backdrop.FullBlurRadius);

        // The pill in wallpaper pixels, and how far outside it the bent and blurred samples can reach.
        var reach = (int)Math.Ceiling(bend * (1 + Fringe)) + blur + 2;
        var need = new Int32Rect(rect.Left - originX - reach, rect.Top - originY - reach, width + reach * 2, height + reach * 2);
        if (_cropVersion != source.Version || _cropBlur != blur || !Contains(_cropRect, need))
            Crop(full, fullW, fullH, Inflate(need, slack), blur, source.Version);

        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);

        var stride = width * 4;
        var dst = new byte[stride * height];
        // Pill pixel (x, y) is crop pixel (x + dx, y + dy).
        double dx = rect.Left - originX - _cropRect.X, dy = rect.Top - originY - _cropRect.Y;
        int cw = _cropRect.Width, ch = _cropRect.Height, cs = cw * 4;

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
            double sx = x + 0.5 + dx, sy = y + 0.5 + dy;

            double r, g, b;
            if (offset < 0.01)
            {
                (b, g, r) = Sample(_crop, cs, cw, ch, sx, sy);
            }
            else
            {
                double ox = nx * offset, oy = ny * offset;
                (b, g, r) = Sample(_crop, cs, cw, ch, sx + ox, sy + oy);
                r = Sample(_crop, cs, cw, ch, sx + ox * (1 + Fringe), sy + oy * (1 + Fringe)).R;
                b = Sample(_crop, cs, cw, ch, sx + ox * (1 - Fringe), sy + oy * (1 - Fringe)).B;
            }

            // Rim light: bright where the edge faces the light, a soft shade where it faces away.
            var rim = Math.Pow(t, 3);
            var facing = nx * Light.X + ny * Light.Y;
            var highlight = rim * Math.Max(0, facing) * 0.6 + rim * 0.08;
            var shade = rim * Math.Max(0, -facing) * 0.2;
            r = (r + (255 - r) * highlight) * (1 - shade);
            g = (g + (255 - g) * highlight) * (1 - shade);
            b = (b + (255 - b) * highlight) * (1 - shade);

            var i = y * stride + x * 4;
            dst[i] = (byte)Math.Clamp(b * coverage, 0, 255);
            dst[i + 1] = (byte)Math.Clamp(g * coverage, 0, 255);
            dst[i + 2] = (byte)Math.Clamp(r * coverage, 0, 255);
            dst[i + 3] = (byte)Math.Round(coverage * 255);
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), dst, stride, 0);
        return _bitmap;
    }

    /// <summary>Copies a part of the wallpaper (edges extended past its borders) and blurs it.</summary>
    private void Crop(byte[] full, int fullW, int fullH, Int32Rect rect, int blur, int version)
    {
        int w = rect.Width, h = rect.Height, stride = w * 4;
        var crop = new byte[stride * h];
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Clamp(rect.Y + y, 0, fullH - 1);
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Clamp(rect.X + x, 0, fullW - 1);
                Buffer.BlockCopy(full, (sy * fullW + sx) * 4, crop, y * stride + x * 4, 4);
            }
        }
        if (blur > 0)
            BoxBlur(crop, w, h, blur);
        (_crop, _cropRect, _cropVersion, _cropBlur) = (crop, rect, version, blur);
    }

    /// <summary>Three box blur passes each way, close to a Gaussian of the given radius.</summary>
    private static void BoxBlur(byte[] p, int w, int h, int radius)
    {
        var box = Math.Max(1, (int)Math.Round(radius / 1.7)); // three boxes of this half-width ≈ the Gaussian
        var tmp = new byte[p.Length];
        for (var pass = 0; pass < 3; pass++)
        {
            BlurLine(p, tmp, w, h, box, horizontal: true);
            BlurLine(tmp, p, w, h, box, horizontal: false);
        }
    }

    private static void BlurLine(byte[] src, byte[] dst, int w, int h, int r, bool horizontal)
    {
        int lines = horizontal ? h : w, length = horizontal ? w : h;
        int step = horizontal ? 4 : w * 4, lineStep = horizontal ? w * 4 : 4;
        var window = r * 2 + 1;
        for (var line = 0; line < lines; line++)
        {
            var start = line * lineStep;
            for (var c = 0; c < 4; c++)
            {
                // Running sum with the edge pixels repeated.
                var sum = 0;
                for (var k = -r; k <= r; k++)
                    sum += src[start + Math.Clamp(k, 0, length - 1) * step + c];
                for (var i = 0; i < length; i++)
                {
                    dst[start + i * step + c] = (byte)(sum / window);
                    sum += src[start + Math.Min(i + r + 1, length - 1) * step + c] - src[start + Math.Max(i - r, 0) * step + c];
                }
            }
        }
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

    private static bool Contains(Int32Rect outer, Int32Rect inner) =>
        outer.Width > 0 && inner.X >= outer.X && inner.Y >= outer.Y &&
        inner.X + inner.Width <= outer.X + outer.Width && inner.Y + inner.Height <= outer.Y + outer.Height;

    private static Int32Rect Inflate(Int32Rect r, int by) => new(r.X - by, r.Y - by, r.Width + by * 2, r.Height + by * 2);

    private static (double X, double Y) Normalize(double x, double y)
    {
        var len = Math.Sqrt(x * x + y * y);
        return (x / len, y / len);
    }
}
