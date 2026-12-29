using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;

namespace DesktopWidgets;

/// <summary>
/// The sums of <see cref="LiquidGlass"/> on the graphics card, through Direct3D 11 compute shaders: the blur, the bent
/// edge, and the finished pixels read back. Only for glass over a live picture of the screen; the device is let go
/// after half a minute without use. Without a suitable card, or after an error, callers get null and use the processor.
/// </summary>
internal static unsafe class GpuGlass
{
    /// <summary>One picture to draw. The layout matches the shader's constants, in groups of 16 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Shape
    {
        internal int SourceWidth, SourceHeight, CropX, CropY;
        internal int CropWidth, CropHeight, Taps, Unused;
        public int Width, Height; // of the result
        public float OffsetX, OffsetY; // from the shape's pixels to the crop's
        public float Step, HalfWidth, HalfHeight, Corner;
        public float Exponent, Grow, Band, Bend;
        public float Fringe, Edge, Left, Unused2; // Left: where the result starts in the shape
    }

    private static readonly object Gate = new();
    private static readonly Timer Idle = new(_ => Release(), null, Timeout.Infinite, Timeout.Infinite);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    private static IntPtr _device, _context, _across, _down, _bend, _constants;
    private static Buffer _source, _half, _blurred, _weights, _result, _readable;
    private static DateTime _failed = DateTime.MinValue;
    private static (LiquidGlass.Source? Source, Int32Rect Crop, int Blur) _ready; // what _blurred holds

    /// <summary>Draws into <paramref name="pixels"/> (BGRA, premultiplied); false when it could not.</summary>
    public static bool Render(LiquidGlass.Source source, Int32Rect crop, int blur, Shape shape, byte[] pixels) => Try(() => Draw(source, crop, blur, shape, pixels));

    /// <summary>Blurs ahead of the first picture; false when it could not.</summary>
    public static bool Blur(LiquidGlass.Source source, Int32Rect crop, int blur) => Try(() => Prepare(source, crop, blur, default));

    /// <summary>Gets the card ready on another thread, for a glass that is about to show.</summary>
    public static void Warm() => Task.Run(() => Try(() => { }));

    private static bool Try(Action draw)
    {
        if (!SettingsStore.Current.GlassOnGpu)
            return false;
        lock (Gate)
        {
            if (DateTime.UtcNow - _failed < RetryAfter)
                return false;
            try
            {
                if (_device == IntPtr.Zero)
                    Create();
                draw();
                Idle.Change(30_000, Timeout.Infinite);
                return true;
            }
            catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                _failed = DateTime.UtcNow; // no such card, or its driver was restarted
                Release();
                return false;
            }
        }
    }

    private static void Prepare(LiquidGlass.Source source, Int32Rect crop, int blur, Shape shape)
    {
        (shape.SourceWidth, shape.SourceHeight, shape.CropX, shape.CropY) = (source.Width, source.Height, crop.X, crop.Y);
        (shape.CropWidth, shape.CropHeight) = (crop.Width, crop.Height);
        var weights = Weights(blur);
        shape.Taps = weights.Length - 1;
        Update(_constants, &shape);

        if (!ReferenceEquals(_ready.Source, source) || _ready.Crop != crop || _ready.Blur != blur)
        {
            _ready = default;
            Fit(ref _source, source.Width * source.Height, Kind.Input);
            Fit(ref _half, crop.Width * crop.Height, Kind.Both);
            Fit(ref _blurred, crop.Width * crop.Height, Kind.Both);
            Fit(ref _weights, 256, Kind.Input);
            fixed (float* w = weights)
                Update(_weights.Pointer, w, weights.Length);
            fixed (byte* p = source.Pixels)
                Update(_source.Pointer, p, source.Width * source.Height);
            Run(_across, _source.Input, _weights.Input, _half.Output, crop.Width, crop.Height);
            Run(_down, _half.Input, _weights.Input, _blurred.Output, crop.Width, crop.Height);
            _ready = (source, crop, blur);
        }
    }

    private static void Draw(LiquidGlass.Source source, Int32Rect crop, int blur, Shape shape, byte[] pixels)
    {
        Prepare(source, crop, blur, shape);
        var count = shape.Width * shape.Height;
        Fit(ref _result, count, Kind.Both);
        Fit(ref _readable, _result.Count, Kind.Readable);
        Run(_bend, _blurred.Input, IntPtr.Zero, _result.Output, shape.Width, shape.Height);

        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Method(_context, 47))(_context, _readable.Pointer, _result.Pointer); // CopyResource
        ((delegate* unmanaged<IntPtr, void>)Method(_context, 111))(_context); // Flush: off it goes
        // Asleep until the card is done: the driver's own way to wait keeps a processor core busy.
        Mapped mapped = default;
        var result = StillDrawing;
        for (var tries = 0; tries < 20 && result == StillDrawing; tries++)
        {
            LiveBackdrop.Pause(0.5);
            result = Map(0x100000, &mapped); // without waiting
        }
        Check(result == StillDrawing ? Map(0, &mapped) : result);
        Marshal.Copy(mapped.Data, pixels, 0, count * 4);
        ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)Method(_context, 15))(_context, _readable.Pointer, 0); // Unmap
    }

    private const int StillDrawing = unchecked((int)0x887A000A);

    /// <summary>Opens the finished picture to read.</summary>
    private static int Map(uint flags, Mapped* mapped) =>
        ((delegate* unmanaged<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Method(_context, 14))(_context, _readable.Pointer, 0, 1, flags, mapped);

    /// <summary>One side of the blur's bell curve: three box blurs in one go, as the processor does them.</summary>
    internal static float[] Weights(int blur)
    {
        if (blur <= 0)
            return new[] { 1f };
        var box = Math.Min(80, Math.Max(1, (int)Math.Round(blur / 1.7)));
        var curve = new double[] { 1 };
        for (var pass = 0; pass < 3; pass++)
        {
            var next = new double[curve.Length + box * 2];
            for (var i = 0; i < curve.Length; i++)
            for (var k = 0; k <= box * 2; k++)
                next[i + k] += curve[i] / (box * 2 + 1);
            curve = next;
        }
        var side = new float[box * 3 + 1];
        for (var i = 0; i < side.Length; i++)
            side[i] = (float)curve[box * 3 + i];
        return side;
    }

    private static void Run(IntPtr shader, IntPtr input, IntPtr weights, IntPtr output, int width, int height)
    {
        var inputs = stackalloc IntPtr[] { input, weights };
        var constants = _constants;
        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, uint, void>)Method(_context, 69))(_context, shader, null, 0); // CSSetShader
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)Method(_context, 71))(_context, 0, 1, &constants); // CSSetConstantBuffers
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)Method(_context, 67))(_context, 0, 2, inputs); // CSSetShaderResources
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, uint*, void>)Method(_context, 68))(_context, 0, 1, &output, null); // CSSetUnorderedAccessViews
        ((delegate* unmanaged<IntPtr, uint, uint, uint, void>)Method(_context, 41))(_context, (uint)(width + 7) / 8, (uint)(height + 7) / 8, 1); // Dispatch
        // A buffer can't be read while it is still bound as an output.
        (inputs[0], inputs[1], output) = (IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, void>)Method(_context, 67))(_context, 0, 2, inputs);
        ((delegate* unmanaged<IntPtr, uint, uint, IntPtr*, uint*, void>)Method(_context, 68))(_context, 0, 1, &output, null);
    }

    // Device and buffers

    private static void Create()
    {
        IntPtr device, context;
        var level = 0xB000; // 11.0
        // The card Windows itself uses for the main screen; on laptops mostly the economical one.
        Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, &level, 1, 7, &device, null, &context));
        (_device, _context) = (device, context);
        _across = Shader("Across");
        _down = Shader("Down");
        _bend = Shader("Bend");
        var description = new BufferDescription { Bytes = sizeof(Shape), Bind = 4 };
        IntPtr constants;
        Check(((delegate* unmanaged<IntPtr, BufferDescription*, void*, IntPtr*, int>)Method(_device, 3))(_device, &description, null, &constants));
        _constants = constants;
    }

    private static readonly Dictionary<string, byte[]> Compiled = new(); // kept when the card is let go

    private static IntPtr Shader(string entry)
    {
        if (!Compiled.TryGetValue(entry, out var data))
            Compiled[entry] = data = Compile(entry);
        IntPtr shader;
        fixed (byte* p = data)
            Check(((delegate* unmanaged<IntPtr, void*, nint, IntPtr, IntPtr*, int>)Method(_device, 18))(_device, p, data.Length, IntPtr.Zero, &shader)); // CreateComputeShader
        return shader;
    }

    private static byte[] Compile(string entry)
    {
        var code = Encoding.ASCII.GetBytes(Hlsl);
        IntPtr blob, errors = IntPtr.Zero;
        var result = D3DCompile(code, code.Length, null, IntPtr.Zero, IntPtr.Zero, entry, "cs_5_0", 1 << 15, 0, &blob, &errors); // optimize fully
        if (errors != IntPtr.Zero)
        {
            var text = Marshal.PtrToStringAnsi(((delegate* unmanaged<IntPtr, IntPtr>)Method(errors, 3))(errors));
            Free(ref errors);
            if (result < 0)
                throw new InvalidOperationException(text);
        }
        Check(result);
        var data = new byte[((delegate* unmanaged<IntPtr, nint>)Method(blob, 4))(blob)];
        Marshal.Copy(((delegate* unmanaged<IntPtr, IntPtr>)Method(blob, 3))(blob), data, 0, data.Length);
        Free(ref blob);
        return data;
    }

    private enum Kind
    {
        Input, // for shaders to read
        Both, // and to write
        Readable, // for the processor
    }

    /// <summary>A buffer of 32-bit values with its views.</summary>
    private struct Buffer
    {
        public IntPtr Pointer, Input, Output;
        public int Count;
    }

    /// <summary>Makes the buffer large enough; true when it is a new one. The readable one has to have exactly the size of its source.</summary>
    private static bool Fit(ref Buffer buffer, int count, Kind kind)
    {
        if (kind == Kind.Readable ? buffer.Count == count : buffer.Count >= count)
            return false;
        Free(ref buffer);
        count = kind == Kind.Readable ? count : count + count / 4; // the shape grows on every frame of an animation
        var description = new BufferDescription
        {
            Bytes = count * 4, Stride = 4,
            Bind = kind switch { Kind.Input => 8, Kind.Both => 8 | 0x80, _ => 0 },
            Usage = kind == Kind.Readable ? 3 : 0, Access = kind == Kind.Readable ? 0x20000 : 0, Misc = kind == Kind.Readable ? 0 : 0x40,
        };
        IntPtr pointer, view;
        Check(((delegate* unmanaged<IntPtr, BufferDescription*, void*, IntPtr*, int>)Method(_device, 3))(_device, &description, null, &pointer)); // CreateBuffer
        buffer.Pointer = pointer;
        if (kind != Kind.Readable)
        {
            Check(((delegate* unmanaged<IntPtr, IntPtr, void*, IntPtr*, int>)Method(_device, 7))(_device, pointer, null, &view)); // CreateShaderResourceView
            buffer.Input = view;
        }
        if (kind == Kind.Both)
        {
            Check(((delegate* unmanaged<IntPtr, IntPtr, void*, IntPtr*, int>)Method(_device, 8))(_device, pointer, null, &view)); // CreateUnorderedAccessView
            buffer.Output = view;
        }
        buffer.Count = count;
        return true;
    }

    private static void Update(IntPtr buffer, void* data, int count = 0)
    {
        var box = new Box { Right = count * 4, Bottom = 1, Back = 1 };
        ((delegate* unmanaged<IntPtr, IntPtr, uint, Box*, void*, uint, uint, void>)Method(_context, 48))(_context, buffer, 0, count == 0 ? null : &box, data, 0, 0); // UpdateSubresource
    }

    private static void Release()
    {
        lock (Gate)
        {
            _ready = default;
            Free(ref _source);
            Free(ref _half);
            Free(ref _blurred);
            Free(ref _weights);
            Free(ref _result);
            Free(ref _readable);
            Free(ref _constants);
            Free(ref _across);
            Free(ref _down);
            Free(ref _bend);
            Free(ref _context);
            Free(ref _device);
        }
    }

    private static void Free(ref Buffer buffer)
    {
        Free(ref buffer.Input);
        Free(ref buffer.Output);
        Free(ref buffer.Pointer);
        buffer.Count = 0;
    }

    private static void Free(ref IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
            Marshal.Release(pointer);
        pointer = IntPtr.Zero;
    }

    /// <summary>A method of a COM object by its place in the interface, as in d3d11.h.</summary>
    private static void* Method(IntPtr instance, int index) => (*(void***)instance)[index];

    private static void Check(int result)
    {
        if (result < 0)
            throw new COMException("Direct3D", result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDescription
    {
        public int Bytes, Usage, Bind, Access, Misc, Stride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public int Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped
    {
        public IntPtr Data;
        public int RowPitch, DepthPitch;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, int flags, int* levels, int levelCount, int sdk, IntPtr* device, int* level, IntPtr* context);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, nint size, string? name, IntPtr defines, IntPtr include, string entry, string target, int flags, int effectFlags, IntPtr* code, IntPtr* errors);

    // The same steps as in LiquidGlass.Render, whose comments explain them.
    private const string Hlsl = """
        cbuffer Shape : register(b0)
        {
            int2 SourceSize, CropPlace;
            int2 CropSize; int Taps, Unused;
            int2 Size; float2 Offset;
            float Step, HalfWidth, HalfHeight, Corner;
            float Exponent, Grow, Band, Bend0;
            float Fringe, Edge, Left, Unused2;
        };
        StructuredBuffer<uint> Input : register(t0);
        StructuredBuffer<float> Weights : register(t1);
        RWStructuredBuffer<uint> Output : register(u0);

        float3 Unpack(uint c) { return float3(c & 255, (c >> 8) & 255, (c >> 16) & 255); }
        uint Pack(float3 c, float a) { uint4 v = uint4(clamp(float4(c, a) + 0.5, 0, 255)); return v.x | (v.y << 8) | (v.z << 16) | (v.w << 24); }

        [numthreads(8, 8, 1)]
        void Across(uint3 id : SV_DispatchThreadID)
        {
            if (any((int2)id.xy >= CropSize)) return;
            int2 p = CropPlace + (int2)id.xy;
            int row = clamp(p.y, 0, SourceSize.y - 1) * SourceSize.x;
            float3 sum = 0;
            for (int k = -Taps; k <= Taps; k++)
                sum += Unpack(Input[row + clamp(p.x + k, 0, SourceSize.x - 1)]) * Weights[abs(k)];
            Output[id.y * CropSize.x + id.x] = Pack(sum, 255);
        }

        [numthreads(8, 8, 1)]
        void Down(uint3 id : SV_DispatchThreadID)
        {
            if (any((int2)id.xy >= CropSize)) return;
            float3 sum = 0;
            for (int k = -Taps; k <= Taps; k++)
                sum += Unpack(Input[clamp((int)id.y + k, 0, CropSize.y - 1) * CropSize.x + id.x]) * Weights[abs(k)];
            Output[id.y * CropSize.x + id.x] = Pack(sum, 255);
        }

        float3 Sample(float2 p)
        {
            p = clamp(p - 0.5, 0, CropSize - 1.001);
            int2 i = (int2)p;
            float2 f = p - i;
            int at = i.y * CropSize.x + i.x;
            return lerp(lerp(Unpack(Input[at]), Unpack(Input[at + 1]), f.x),
                lerp(Unpack(Input[at + CropSize.x]), Unpack(Input[at + CropSize.x + 1]), f.x), f.y);
        }

        [numthreads(8, 8, 1)]
        void Bend(uint3 id : SV_DispatchThreadID)
        {
            if (any((int2)id.xy >= Size)) return;
            float2 place = (id.xy + 0.5) * Step + float2(Left, 0);
            float2 p = place - float2(HalfWidth, HalfHeight);
            float2 q = abs(p) - (float2(HalfWidth, HalfHeight) - Corner);
            float distance;
            float2 normal;
            if (q.x > 0 && q.y > 0)
            {
                // The larger side is taken out, or the powers of a squircle leave a float's range.
                float most = max(q.x, q.y);
                float2 u = q / most;
                distance = most * pow(pow(u.x, Exponent) + pow(u.y, Exponent), 1 / Exponent) - Corner;
                normal = normalize(pow(u, Exponent - 1)) * sign(p);
            }
            else if (q.x > q.y)
            {
                distance = q.x - Corner;
                normal = float2(sign(p.x), 0);
            }
            else
            {
                distance = q.y - Corner;
                normal = float2(0, sign(p.y));
            }
            float coverage = saturate((Edge - (distance - Grow)) / (Edge * 2));
            float3 color = 0;
            if (coverage > 0)
            {
                float offset = Bend0 * pow(saturate(1 + distance / Band), 2.2);
                float2 at = place + Offset;
                color = Sample(at + normal * offset);
                if (offset >= 0.01)
                {
                    color.z = Sample(at + normal * offset * (1 + Fringe)).z;
                    color.x = Sample(at + normal * offset * (1 - Fringe)).x;
                }
            }
            Output[id.y * Size.x + id.x] = Pack(color * coverage, coverage * 255);
        }
        """;
}
