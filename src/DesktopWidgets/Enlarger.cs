using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace DesktopWidgets;

/// <summary>
/// Makes a small photo four times as large with a small neural network, realesr-general-x4v3 of Real-ESRGAN (see
/// Model\LICENSE-Real-ESRGAN.txt), which draws clear edges where scaling only blurs. It runs here, on one core: a
/// second or so for the phone's background.
/// </summary>
internal static class Enlarger
{
    public const int Times = 4;
    private const int Depth = 64, Layers = 32;

    /// <summary>BGR32 pixels in, BGR32 pixels of the large picture out.</summary>
    public static byte[] Enlarge(byte[] small, int w, int h)
    {
        var weights = new Reader();
        var source = new float[w * h * 3]; // red, green, blue
        for (var i = 0; i < w * h; i++)
        for (var c = 0; c < 3; c++)
            source[i * 3 + c] = small[i * 4 + 2 - c] / 255f;

        var (from, to) = (new float[w * h * Depth], new float[w * h * Depth]);
        Layer(weights, source, 3, from, Depth, w, h);
        Bend(weights, from);
        for (var i = 0; i < Layers; i++)
        {
            Layer(weights, from, Depth, to, Depth, w, h);
            Bend(weights, to);
            (from, to) = (to, from);
        }
        const int last = 3 * Times * Times;
        Layer(weights, from, Depth, to, last, w, h);

        // Each pixel has become a square of new ones: what they differ by from the old one.
        var large = new byte[w * h * Times * Times * 4];
        for (var y = 0; y < h * Times; y++)
        for (var x = 0; x < w * Times; x++)
        {
            var old = y / Times * w + x / Times;
            var at = (y * w * Times + x) * 4;
            for (var c = 0; c < 3; c++)
            {
                var value = source[old * 3 + c] + to[old * last + c * Times * Times + y % Times * Times + x % Times];
                large[at + 2 - c] = (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
            }
            large[at + 3] = 255;
        }
        return large;
    }

    /// <summary>
    /// Fills that size with the middle of the picture. Each new pixel takes in its neighbours' share too, the less the
    /// farther away: the network's edges are so sharp that they would become steps at this size.
    /// </summary>
    public static byte[] Fit(byte[] pixels, int w, int h, int width, int height)
    {
        var scale = Math.Min((double)w / width, (double)h / height);
        var (left, top) = ((w - width * scale) / 2, (h - height * scale) / 2);
        var reach = Math.Max(1, scale);
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var (middleX, middleY) = (left + (x + 0.5) * scale - 0.5, top + (y + 0.5) * scale - 0.5);
            double blue = 0, green = 0, red = 0, all = 0;
            for (var row = Math.Max(0, (int)Math.Ceiling(middleY - reach)); row <= Math.Min(h - 1, middleY + reach); row++)
            for (var column = Math.Max(0, (int)Math.Ceiling(middleX - reach)); column <= Math.Min(w - 1, middleX + reach); column++)
            {
                var part = (1 - Math.Abs(row - middleY) / reach) * (1 - Math.Abs(column - middleX) / reach);
                var from = (row * w + column) * 4;
                (blue, green, red, all) = (blue + part * pixels[from], green + part * pixels[from + 1], red + part * pixels[from + 2], all + part);
            }
            var at = (y * width + x) * 4;
            (result[at], result[at + 1], result[at + 2], result[at + 3]) = ((byte)Math.Round(blue / all), (byte)Math.Round(green / all), (byte)Math.Round(red / all), 255);
        }
        return result;
    }

    /// <summary>Every new pixel from the nine around the old one; beyond the edge there is nothing.</summary>
    private static void Layer(Reader weights, float[] from, int channels, float[] to, int count, int w, int h)
    {
        var table = new float[9 * channels * count];
        for (var o = 0; o < count; o++)
        for (var i = 0; i < channels; i++)
        for (var t = 0; t < 9; t++)
            table[(t * channels + i) * count + o] = weights.Next();
        var start = new float[count];
        weights.Fill(start);

        var step = Vector<float>.Count;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var sum = to.AsSpan((y * w + x) * count, count);
            start.CopyTo(sum);
            for (var t = 0; t < 9; t++)
            {
                var (row, column) = (y + t / 3 - 1, x + t % 3 - 1);
                if (row < 0 || column < 0 || row >= h || column >= w)
                    continue;
                var pixel = (row * w + column) * channels;
                for (var i = 0; i < channels; i++)
                {
                    var value = from[pixel + i];
                    var share = table.AsSpan((t * channels + i) * count, count);
                    var many = new Vector<float>(value);
                    var o = 0;
                    for (; o <= count - step; o += step)
                        (new Vector<float>(sum[o..]) + many * new Vector<float>(share[o..])).CopyTo(sum[o..]);
                    for (; o < count; o++)
                        sum[o] += value * share[o];
                }
            }
        }
    }

    private static void Bend(Reader weights, float[] values)
    {
        var slope = new float[Depth];
        weights.Fill(slope);
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] < 0)
                values[i] *= slope[i % Depth];
        }
    }

    /// <summary>The network's numbers, one after another.</summary>
    private sealed class Reader
    {
        private readonly byte[] _data;
        private int _at;

        public Reader()
        {
            using var stream = typeof(Enlarger).Assembly.GetManifestResourceStream("enlarger.bin")!;
            _data = new byte[stream.Length];
            stream.ReadExactly(_data);
        }

        public float Next() => (float)MemoryMarshal.Cast<byte, Half>(_data)[_at++];

        public void Fill(float[] values)
        {
            for (var i = 0; i < values.Length; i++)
                values[i] = Next();
        }
    }
}
