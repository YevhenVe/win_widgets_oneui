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
/// different amounts for a hint of colour fringing. No lighting is added. Over the wallpaper it works from the full-resolution picture on the processor, so it needs
/// neither a screen capture nor a graphics card; over a live picture <see cref="GpuGlass"/> does the same sums if it can. One instance per widget: it keeps a blurred crop around the widget and reuses it while the
/// widget moves within it.
/// </summary>
internal sealed class LiquidGlass
{
    private const double MaxBend = 1.15;    // displacement at the rim at 100 % refraction, as a share of the band
    private const double Fringe = 0.1;      // red is bent this much more, blue this much less
    private const int Slack = 160;          // extra crop around the widget so small moves reuse the blur

    private byte[] _crop = Array.Empty<byte>(); // blurred BGRA crop of the full-resolution wallpaper
    private Int32Rect _cropRect;                 // its place in the wallpaper
    private int _cropVersion = -1;
    private int _cropBlur = -1;
    private WriteableBitmap? _bitmap;
    private byte[] _pixels = Array.Empty<byte>();
    private Source? _gpuSource;
    private Int32Rect _gpuCrop; // the part of it the graphics card blurs

    /// <summary>What the glass shows: BGRA pixels whose top left is at (OriginX, OriginY) on screen. A new Version drops the cached blur.</summary>
    public sealed record Source(byte[] Pixels, int Width, int Height, int OriginX, int OriginY, int Version)
    {
        private static int _captures;

        /// <summary>A picture of the screen, with a version no other has.</summary>
        public Source(byte[] pixels, Native.RECT area)
            : this(pixels, area.Right - area.Left, area.Bottom - area.Top, area.Left, area.Top, System.Threading.Interlocked.Increment(ref _captures))
        {
        }
    }

    /// <summary>How far outside the shape the bent and blurred samples reach, for a bending band in pixels.</summary>
    public static int Reach(double band) => (int)Math.Ceiling(band * MaxBend * (1 + Fringe)) + (int)Math.Round(Backdrop.FullBlurRadius) + 2;

    /// <summary>
    /// Blurs the source once for everything inside <paramref name="area"/> (screen pixels), so an animation that
    /// moves and resizes the shape within it does not blur again on every frame.
    /// </summary>
    public void Prepare(Native.RECT area, double maxBand, Source source)
    {
        var reach = Reach(maxBand);
        var blur = (int)Math.Round(Backdrop.FullBlurRadius);
        var rect = new Int32Rect(area.Left - source.OriginX - reach, area.Top - source.OriginY - reach,
            area.Right - area.Left + reach * 2, area.Bottom - area.Top + reach * 2);
        (_gpuSource, _gpuCrop) = (source, rect);
        if (!GpuGlass.Blur(source, rect, blur))
            Crop(source.Pixels, source.Width, source.Height, rect, blur, source.Version);
    }

    /// <summary>Takes over what another glass has blurred, for a second shape over the same picture.</summary>
    public void Share(LiquidGlass other) =>
        (_gpuSource, _gpuCrop, _crop, _cropRect, _cropVersion, _cropBlur) = (other._gpuSource, other._gpuCrop, other._crop, other._cropRect, other._cropVersion, other._cropBlur);

    /// <summary>
    /// Draws the glass for a rounded rectangle at <paramref name="rect"/> (physical screen pixels) with the given
    /// corner radius (a pill when null). Shows <paramref name="source"/>, or the full-resolution wallpaper.
    /// With <paramref name="step"/> 2 the bitmap is drawn at half resolution (for frames of an animation) and is
    /// meant to be stretched to the shape's size. The bending band follows the rounded corners but is at least
    /// <paramref name="minBand"/> pixels wide, so nearly square corners still get the effect along the edges.
    /// Returns null when there is nothing to show.
    /// </summary>
    public WriteableBitmap? Render(Native.RECT rect, double refraction, double? cornerRadius = null, Source? source = null, int step = 1, double minBand = 0, bool smooth = false)
    {
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        step = Math.Max(1, step);
        // Slack only pays off for the wallpaper, which stays the same while the widget moves.
        var slack = source is null ? Slack : 0;
        var live = source;
        if (source is null && Backdrop.TryGetFullPixels(out var wall, out var wallW, out var wallH, out var wallX, out var wallY))
            source = new Source(wall, wallW, wallH, wallX, wallY, Backdrop.FullVersion);
        if (width < 2 || height < 2 || source is null)
            return null;
        var (full, fullW, fullH, originX, originY) = (source.Pixels, source.Width, source.Height, source.OriginX, source.OriginY);

        double hw = width / 2.0, hh = height / 2.0;
        var radius = Math.Clamp(cornerRadius ?? Math.Min(hw, hh), 0, Math.Min(hw, hh));
        // The bending band follows the rounded corners (on a pill it reaches half the height), never narrower than minBand.
        var band = Math.Max(1, Math.Min(Math.Max(radius, minBand), Math.Min(hw, hh)));
        var bend = Math.Clamp(refraction, 0, 1) * band * MaxBend;
        var blur = (int)Math.Round(Backdrop.FullBlurRadius);

        // The pill in wallpaper pixels, and how far outside it the bent and blurred samples can reach.
        var reach = (int)Math.Ceiling(bend * (1 + Fringe)) + blur + 2;
        var need = new Int32Rect(rect.Left - originX - reach, rect.Top - originY - reach, width + reach * 2, height + reach * 2);

        // Output size: every step-th screen pixel.
        int outW = (width + step - 1) / step, outH = (height + step - 1) / step;
        if (_bitmap is null || _bitmap.PixelWidth != outW || _bitmap.PixelHeight != outH)
            _bitmap = new WriteableBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32, null);

        var stride = outW * 4;
        if (_pixels.Length != stride * outH)
            _pixels = new byte[stride * outH];
        var dst = _pixels;
        var edge = 0.5 * step; // anti-aliasing width in screen pixels

        // Squircle corners: the same superellipse as Corners.Squircle. The exact edge comes from the shape's mask,
        // so the glass is made a pixel larger to leave no gap under it.
        var corner = radius;
        var exponent = 2.0;
        var grow = 0.0;
        if (smooth && radius > 0.5)
        {
            (corner, exponent) = Corners.Superellipse(radius, hw * 2, hh * 2);
            grow = 1;
        }

        if (live is not null)
        {
            if (_gpuSource != live || !Contains(_gpuCrop, need))
                (_gpuSource, _gpuCrop) = (live, need);
            var shape = new GpuGlass.Shape
            {
                Width = outW, Height = outH, Step = step, HalfWidth = (float)hw, HalfHeight = (float)hh,
                OffsetX = rect.Left - originX - _gpuCrop.X, OffsetY = rect.Top - originY - _gpuCrop.Y,
                Corner = (float)corner, Exponent = (float)exponent, Grow = (float)grow, Band = (float)band, Bend = (float)bend, Fringe = (float)Fringe, Edge = (float)edge,
            };
            if (GpuGlass.Render(live, _gpuCrop, blur, shape, dst))
            {
                _bitmap.WritePixels(new Int32Rect(0, 0, outW, outH), dst, stride, 0);
                return _bitmap;
            }
        }

        if (_cropVersion != source.Version || _cropBlur != blur || !Contains(_cropRect, need))
            Crop(full, fullW, fullH, Inflate(need, slack), blur, source.Version);

        Array.Clear(dst);
        // Shape pixel (x, y) is crop pixel (x + dx, y + dy).
        double dx = rect.Left - originX - _cropRect.X, dy = rect.Top - originY - _cropRect.Y;
        int cw = _cropRect.Width, ch = _cropRect.Height, cs = cw * 4;

        for (var outY = 0; outY < outH; outY++)
        for (var outX = 0; outX < outW; outX++)
        {
            // The centre of this output pixel, in screen pixels from the shape's top left.
            double fx = (outX + 0.5) * step, fy = (outY + 0.5) * step;
            // Signed distance to the rounded rectangle (negative inside) and the outward normal.
            double px = fx - hw, py = fy - hh;
            double qx = Math.Abs(px) - (hw - corner), qy = Math.Abs(py) - (hh - corner);
            double dist, nx, ny;
            if (qx > 0 && qy > 0)
            {
                if (exponent == 2)
                {
                    var len = Math.Sqrt(qx * qx + qy * qy);
                    dist = len - corner;
                    nx = qx / len * Math.Sign(px);
                    ny = qy / len * Math.Sign(py);
                }
                else
                {
                    var len = Math.Pow(Math.Pow(qx, exponent) + Math.Pow(qy, exponent), 1 / exponent);
                    dist = len - corner;
                    double gx = Math.Pow(qx, exponent - 1), gy = Math.Pow(qy, exponent - 1);
                    var glen = Math.Sqrt(gx * gx + gy * gy);
                    nx = gx / glen * Math.Sign(px);
                    ny = gy / glen * Math.Sign(py);
                }
            }
            else if (qx > qy)
            {
                dist = qx - corner;
                (nx, ny) = (Math.Sign(px), 0);
            }
            else
            {
                dist = qy - corner;
                (nx, ny) = (0, Math.Sign(py));
            }

            var coverage = Math.Clamp((edge - (dist - grow)) / (edge * 2), 0, 1); // anti-aliased edge
            if (coverage <= 0)
                continue;

            // 1 at the rim, 0 deeper than the band.
            var t = Math.Clamp(1 + dist / band, 0, 1);
            var offset = bend * Math.Pow(t, 2.2);
            double sx = fx + dx, sy = fy + dy;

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

            var i = outY * stride + outX * 4;
            dst[i] = (byte)Math.Clamp(b * coverage, 0, 255);
            dst[i + 1] = (byte)Math.Clamp(g * coverage, 0, 255);
            dst[i + 2] = (byte)Math.Clamp(r * coverage, 0, 255);
            dst[i + 3] = (byte)Math.Round(coverage * 255);
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, outW, outH), dst, stride, 0);
        return _bitmap;
    }

    /// <summary>Copies a part of the wallpaper (edges extended past its borders) and blurs it.</summary>
    private void Crop(byte[] full, int fullW, int fullH, Int32Rect rect, int blur, int version)
    {
        int w = rect.Width, h = rect.Height, stride = w * 4;
        var crop = new byte[stride * h];
        // The part inside the source is copied a row at a time; outside it, the edge pixels are repeated.
        int x0 = Math.Clamp(-rect.X, 0, w), x1 = Math.Clamp(fullW - rect.X, x0, w);
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Clamp(rect.Y + y, 0, fullH - 1);
            var row = y * stride;
            if (x1 > x0)
                Buffer.BlockCopy(full, (sy * fullW + rect.X + x0) * 4, crop, row + x0 * 4, (x1 - x0) * 4);
            for (var x = 0; x < x0; x++)
                Buffer.BlockCopy(full, sy * fullW * 4, crop, row + x * 4, 4);
            for (var x = x1; x < w; x++)
                Buffer.BlockCopy(full, (sy * fullW + fullW - 1) * 4, crop, row + x * 4, 4);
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
            for (var c = 0; c < 3; c++) // blue, green, red: alpha is never read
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
}
