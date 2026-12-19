using System.Runtime.InteropServices;
using InterpolatIt.Core.Capture;
using InterpolatIt.Core.Gpu;
using InterpolatIt.Core.Native;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace InterpolatIt.ScreenProbe;

/// <summary>
/// Measures brightness on a display in HDR, in nits, and prints numbers only: no picture of the screen is written
/// anywhere. Two measurements:
///   * <see cref="Levels"/>: two small windows of our own with known values, one 8-bit (SDR) and one 16-bit scRGB, read
///     back from the composed desktop. It shows how Windows turns the codes of an SDR window into light.
///   * <see cref="Window"/>: a window's own 16-bit capture next to what the desktop shows at its place, with or without
///     the engine's overlay on top. Every picture on the screen is paired with the captured frame it was made from.
/// </summary>
internal static unsafe class HdrProbe
{
    private const double ScRgbWhite = DisplayColor.ScRgbWhiteNits;

    private static double SrgbToLinear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    private static double LinearToSrgb(double v) => v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;

    /// <summary>What an 8-bit sRGB picture whose white is <paramref name="white"/> nits keeps of a value.</summary>
    private static double Through8Bits(double nits, double white)
        => SrgbToLinear(Math.Round(255 * LinearToSrgb(Math.Clamp(nits / white, 0, 1))) / 255) * white;

    /// <summary>The composed desktop at one place, in 16 bits where the display is in HDR.</summary>
    private sealed class Desktop : IDisposable
    {
        private readonly GpuDevice _gpu;
        private readonly IDXGIOutputDuplication _duplication;
        private readonly Vortice.Mathematics.Box _box;
        public ID3D11Texture2D? Copy { get; private set; }

        public Desktop(GpuDevice gpu, RECT area)
        {
            _gpu = gpu;
            using var dxgiDevice = gpu.Device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            IDXGIOutput5? output = null;
            int left = 0, top = 0;
            int x = (area.Left + area.Right) / 2, y = (area.Top + area.Bottom) / 2;
            for (uint i = 0; adapter.EnumOutputs(i, out IDXGIOutput? o).Success; i++)
            {
                var r = o!.Description.DesktopCoordinates;
                if (x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom)
                {
                    output = o.QueryInterface<IDXGIOutput5>();
                    (left, top) = (r.Left, r.Top);
                    area = new RECT
                    {
                        Left = Math.Max(area.Left, r.Left), Top = Math.Max(area.Top, r.Top),
                        Right = Math.Min(area.Right, r.Right), Bottom = Math.Min(area.Bottom, r.Bottom),
                    };
                }
                o.Dispose();
            }
            if (output is null) throw new InvalidOperationException("the window is not on an output of the high-performance adapter");
            using (output)
                _duplication = output.DuplicateOutput1(gpu.Device, [Format.R16G16B16A16_Float, Format.B8G8R8A8_UNorm]);
            _box = new Vortice.Mathematics.Box(area.Left - left, area.Top - top, 0, area.Right - left, area.Bottom - top, 1);
        }

        /// <summary>Waits for the next desktop picture and keeps a copy of our place in it.</summary>
        public bool Next(uint timeoutMs, out double time)
        {
            time = 0;
            if (_duplication.AcquireNextFrame(timeoutMs, out OutduplFrameInfo info, out IDXGIResource? resource).Failure) return false;
            try
            {
                if (info.LastPresentTime == 0) return false;        // pointer movement only
                using var texture = resource!.QueryInterface<ID3D11Texture2D>();
                Copy ??= _gpu.Device.CreateTexture2D(new Texture2DDescription(texture.Description.Format,
                    (uint)_box.Width, (uint)_box.Height, 1, 1, BindFlags.ShaderResource));
                using (_gpu.UseContext()) _gpu.Context.CopySubresourceRegion(Copy, 0, 0, 0, 0, texture, 0, _box);
                time = Qpc.FromTicks(info.LastPresentTime);
                return true;
            }
            finally
            {
                resource?.Dispose();
                _duplication.ReleaseFrame();
            }
        }

        public void Dispose()
        {
            Copy?.Dispose();
            _duplication.Dispose();
        }
    }

    /// <summary>Reads every n-th pixel of a picture as scRGB half floats (R, G, B).</summary>
    private sealed class Sampler : IDisposable
    {
        private const string Shader =
            """
            Texture2D<float4> Source : register(t0);
            cbuffer P : register(b0) { int2 Origin; int Step; int Encoded; };
            float4 main(float4 pos : SV_Position) : SV_Target
            {
                float3 c = Source.Load(int3(Origin + int2(pos.xy) * Step + Step / 2, 0)).rgb;
                if (Encoded) c = c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);      // an 8-bit (SDR) desktop
                return float4(c, 1);
            }
            """;

        [StructLayout(LayoutKind.Sequential)]
        private struct Parameters { public int X, Y, Step, Encoded; }

        private readonly GpuDevice _gpu;
        private readonly ID3D11VertexShader _vs;
        private readonly ID3D11PixelShader _ps;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11Texture2D _small, _staging;
        private readonly ID3D11RenderTargetView _target;
        private readonly int _step;
        public int Width { get; }
        public int Height { get; }

        public Sampler(GpuDevice gpu, int width, int height, int step)
        {
            _gpu = gpu;
            _step = step;
            (Width, Height) = (width / step, height / step);
            _vs = gpu.Device.CreateVertexShader(ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0"));
            _ps = gpu.Device.CreatePixelShader(ShaderLibrary.CompileSource(Shader, "HdrSampler", "main", "ps_5_0"));
            _constants = gpu.Device.CreateBuffer((uint)sizeof(Parameters), BindFlags.ConstantBuffer);
            var desc = new Texture2DDescription(Format.R16G16B16A16_Float, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget);
            _small = gpu.Device.CreateTexture2D(desc);
            _target = gpu.Device.CreateRenderTargetView(_small);
            _staging = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)Width, (uint)Height, 1, 1,
                BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        }

        /// <summary>Reads the part of <paramref name="picture"/> that begins at (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public Half[] Read(ID3D11Texture2D picture, int x = 0, int y = 0)
        {
            var ctx = _gpu.Context;
            var values = new Half[Width * Height * 3];
            var p = new Parameters { X = x, Y = y, Step = _step, Encoded = picture.Description.Format == Format.B8G8R8A8_UNorm ? 1 : 0 };
            using var view = _gpu.Device.CreateShaderResourceView(picture);
            using (_gpu.UseContext())
            {
                ctx.UpdateSubresource(in p, _constants);
                ctx.OMSetRenderTargets(_target);
                ctx.RSSetViewport(0, 0, Width, Height);
                ctx.IASetInputLayout(null);
                ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                ctx.VSSetShader(_vs);
                ctx.PSSetShader(_ps);
                ctx.PSSetConstantBuffer(0, _constants);
                ctx.PSSetShaderResource(0, view);
                ctx.Draw(3, 0);
                ctx.PSUnsetShaderResources(0, 1);
                ctx.OMSetRenderTargets(0, [], null!);
                ctx.CopyResource(_staging, _small);
                var map = ctx.Map(_staging, 0, MapMode.Read);
                for (int row = 0; row < Height; row++)
                {
                    Half* from = (Half*)((byte*)map.DataPointer + (long)row * map.RowPitch);
                    for (int i = 0; i < Width; i++)
                        for (int c = 0; c < 3; c++) values[(row * Width + i) * 3 + c] = from[i * 4 + c];
                }
                ctx.Unmap(_staging, 0);
            }
            return values;
        }

        public void Dispose()
        {
            _target.Dispose(); _staging.Dispose(); _small.Dispose(); _constants.Dispose(); _ps.Dispose(); _vs.Dispose();
        }
    }

    // ------------------------------------------------------------------ known values in windows of our own

    private const int CellW = 16, CellH = 32, Columns = 32, Rows = 8;

    private static IDXGISwapChain1 Show(GpuDevice gpu, nint hwnd, ID3D11Texture2D picture)
    {
        using var dxgiDevice = gpu.Device.QueryInterface<IDXGIDevice1>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();
        var format = picture.Description.Format;
        var chain = factory.CreateSwapChainForHwnd(gpu.Device, hwnd, new SwapChainDescription1
        {
            Width = picture.Description.Width, Height = picture.Description.Height, Format = format,
            SampleDescription = new SampleDescription(1, 0), BufferUsage = Usage.RenderTargetOutput, BufferCount = 2,
            Scaling = Scaling.Stretch, SwapEffect = SwapEffect.FlipDiscard, AlphaMode = AlphaMode.Ignore,
        });
        if (format == Format.R16G16B16A16_Float)
            using (var chain3 = chain.QueryInterface<IDXGISwapChain3>()) chain3.SetColorSpace1(ColorSpaceType.RgbFullG10NoneP709);
        for (int i = 0; i < 2; i++)
        {
            using var back = chain.GetBuffer<ID3D11Texture2D>(0);
            using (gpu.UseContext()) gpu.Context.CopyResource(back, picture);
            chain.Present(1);
        }
        return chain;
    }

    /// <summary>Nits of cell <paramref name="i"/> of the 16-bit window: 0, then 0.0005 to 1000 in equal ratios.</summary>
    private static double CellNits(int i) => i == 0 ? 0 : 0.0005 * Math.Pow(2e6, (i - 1) / 254.0);

    private static ID3D11Texture2D Cells(GpuDevice gpu, bool sixteenBit)
    {
        int w = Columns * CellW, h = Rows * CellH, pixel = sixteenBit ? 8 : 4;
        var data = new byte[w * h * pixel];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int cell = y / CellH * Columns + x / CellW;
                var at = data.AsSpan((y * w + x) * pixel, pixel);
                if (sixteenBit)
                {
                    var v = MemoryMarshal.Cast<byte, Half>(at);
                    v[0] = v[1] = v[2] = (Half)(CellNits(cell) / ScRgbWhite);
                    v[3] = (Half)1f;
                }
                else
                {
                    at[0] = at[1] = at[2] = (byte)cell;
                    at[3] = 255;
                }
            }
        fixed (byte* p = data)
            return gpu.Device.CreateTexture2D(new Texture2DDescription(sixteenBit ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm,
                (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource), new SubresourceData((nint)p, (uint)(w * pixel), 0));
    }

    /// <summary>The middle of every cell, in nits (the green channel).</summary>
    private static double[] ReadCells(GpuDevice gpu, ID3D11Texture2D picture, int x)
    {
        using var sampler = new Sampler(gpu, Columns * CellW, Rows * CellH, CellW);
        var values = sampler.Read(picture, x);
        var nits = new double[Columns * Rows];
        for (int i = 0; i < nits.Length; i++)
            nits[i] = (double)values[((i / Columns * (CellH / CellW)) * sampler.Width + i % Columns) * 3 + 1] * ScRgbWhite;
        return nits;
    }

    public static int Levels(int left, int top)
    {
        using var gpu = GpuDevice.Create();
        int w = Columns * CellW, h = Rows * CellH;
        const uint popup = 0x80000000, topmostNoActivateTool = 0x08000088;
        using var sdr = new Win32Window("InterpolatItHdrLevels", "InterpolatIt levels 8 bit", popup, topmostNoActivateTool, left, top, w, h);
        using var hdr = new Win32Window("InterpolatItHdrLevels", "InterpolatIt levels 16 bit", popup, topmostNoActivateTool, left + w, top, w, h);
        foreach (nint window in new[] { sdr.Handle, hdr.Handle })
        {
            User32.ShowWindow(window, User32.SW_SHOWNOACTIVATE);
            User32.ShowWindow(window, User32.SW_SHOWNOACTIVATE);
        }
        Win32Window.PumpPending();
        using var codes = Cells(gpu, sixteenBit: false);
        using var light = Cells(gpu, sixteenBit: true);
        var color = DisplayColor.Of(sdr.Handle);
        using var desktop = new Desktop(gpu, new RECT { Left = left, Top = top, Right = left + 2 * w, Bottom = top + h });
        using var chainA = Show(gpu, sdr.Handle, codes);
        using var chainB = Show(gpu, hdr.Handle, light);
        double until = Qpc.Now + 1.0;
        while (Qpc.Now < until)
        {
            Win32Window.PumpPending();
            desktop.Next(50, out _);
        }
        if (desktop.Copy is null) { Console.WriteLine("no desktop picture was delivered"); return 1; }
        double white = color.Hdr ? color.SdrWhiteNits : ScRgbWhite;
        Console.WriteLine($"display: {(color.Hdr ? "HDR" : "SDR")}, SDR white {white:F1} nits, desktop read as {desktop.Copy.Description.Format}");

        double[] shown = ReadCells(gpu, desktop.Copy, 0);
        Console.WriteLine("\n8-bit window (what the overlay is today): code -> nits on the desktop");
        Console.WriteLine("  code    shown     sRGB curve   gamma 2.2");
        foreach (int k in new[] { 0, 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 64, 128, 192, 255 })
            Console.WriteLine($"  {k,4} {shown[k],10:F4} {SrgbToLinear(k / 255.0) * white,12:F4} {Math.Pow(k / 255.0, 2.2) * white,11:F4}");
        double Worst(Func<int, double> expected) => Enumerable.Range(8, 248).Max(k => Math.Abs(shown[k] / expected(k) - 1));
        Console.WriteLine($"  largest deviation, codes 8-255: sRGB {Worst(k => SrgbToLinear(k / 255.0) * white):P1}, gamma 2.2 {Worst(k => Math.Pow(k / 255.0, 2.2) * white):P1}");

        shown = ReadCells(gpu, desktop.Copy, w);
        Console.WriteLine("\n16-bit scRGB window: nits drawn -> nits on the desktop, and what today's 8-bit picture keeps of them");
        Console.WriteLine("     drawn     shown     8-bit");
        using var converter = new HdrConverter(gpu);
        using var eight = new GpuFrame(gpu, w, h);
        converter.Convert(light, w, h, eight.Target, color.CaptureScale);
        double[] kept = [.. ReadCells(gpu, eight.Texture, 0).Select(v => v / ScRgbWhite * white)];
        for (int i = 0; i < 255; i = i == 0 ? 1 : i + 12)
            Console.WriteLine($"{CellNits(i),10:F4} {shown[i],9:F4} {kept[i],9:F4}");
        Console.WriteLine($"  largest deviation of the 16-bit window above 0.01 nits: {Enumerable.Range(1, 254).Where(i => CellNits(i) > 0.01).Max(i => Math.Abs(shown[i] / CellNits(i) - 1)):P1}");
        Console.WriteLine($"  engine's shader against the formula used below: {Enumerable.Range(0, 255).Max(i => Math.Abs(kept[i] - Through8Bits(CellNits(i), white))):F4} nits at most");
        Console.WriteLine($"  first level that is not black after 8 bits: {CellNits(Array.FindIndex(kept, v => v > 0)):F4} nits drawn, {kept.First(v => v > 0):F4} shown");
        return 0;
    }

    // ------------------------------------------------------------------ a real window

    private static readonly double[] Edges = [0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 50, 100, 200, 400, 1000, 20000];

    private static double At(double[] sorted, double share) => sorted.Length == 0 ? 0 : sorted[(int)Math.Clamp(share * (sorted.Length - 1), 0, sorted.Length - 1)];

    private static bool SomethingInFront(nint window, RECT b)
    {
        for (int i = 1; i < 16; i++)
            for (int j = 1; j < 10; j++)
            {
                var point = new POINT { X = b.Left + b.Width * i / 16, Y = b.Top + b.Height * j / 10 };
                if (User32.GetAncestor(User32.WindowFromPoint(point), User32.GA_ROOT) != window) return true;
            }
        return false;
    }

    public static int Window(nint window, double seconds, string region, double keepShare, bool captureOnly, double shotEvery)
    {
        using var gpu = GpuDevice.Create();
        if (!Dwm.TryGetExtendedFrameBounds(window, out RECT bounds)) User32.GetWindowRect(window, out bounds);
        var color = DisplayColor.Of(window);
        double white = color.Hdr ? color.SdrWhiteNits : ScRgbWhite;
        double[] part = [.. region.Split(',').Select(double.Parse)];
        int x = (int)(part[0] * bounds.Width), y = (int)(part[1] * bounds.Height);
        int w = (int)(part[2] * bounds.Width) - x, h = (int)(part[3] * bounds.Height) - y;
        int step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(w * (double)h / 30000)));
        // Only this part is looked at: the rest of the window may be covered by something that is none of our business.
        var area = new RECT { Left = bounds.Left + x, Top = bounds.Top + y, Right = bounds.Left + x + w, Bottom = bounds.Top + y + h };
        using var sampler = new Sampler(gpu, w, h, step);
        using var own = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)bounds.Width, (uint)bounds.Height, 1, 1, BindFlags.ShaderResource));
        using var capture = new WgcCapture(gpu, window, highDynamicRange: true);
        using var desktop = captureOnly ? null : new Desktop(gpu, area);
        Console.WriteLine($"display: {(color.Hdr ? "HDR" : "SDR")}, SDR white {white:F0} nits; window {bounds.Width}x{bounds.Height}, every {step}. pixel of {w}x{h}");

        var sources = new List<(double Time, Half[] Values)>();
        var shots = new List<(double Time, Half[] Values)>();
        double end = Qpc.Now + seconds, nextShot = Qpc.Now + 0.4, nextLook = 0;
        while (Qpc.Now < end)
        {
            if (Qpc.Now >= nextLook)
            {
                nextLook = Qpc.Now + 0.25;
                if (desktop is not null && SomethingInFront(window, area)) { Console.WriteLine("INCONCLUSIVE: another window is in front of the measured one"); return 3; }
            }
            while (capture.TryAcquire(out CapturedFrame? frame))
            {
                using (frame)
                {
                    if (frame!.ContentWidth != bounds.Width || frame.ContentHeight != bounds.Height) continue;
                    using (gpu.UseContext())
                        gpu.Context.CopySubresourceRegion(own, 0, 0, 0, 0, frame.Texture, 0, new Vortice.Mathematics.Box(0, 0, 0, bounds.Width, bounds.Height, 1));
                    sources.Add((frame.Time, sampler.Read(own, x, y)));
                }
            }
            if (desktop is null) capture.FrameSignal.WaitOne(20);
            else if (desktop.Next(2, out double time) && Qpc.Now >= nextShot)
            {
                shots.Add((time, sampler.Read(desktop.Copy!)));
                nextShot = Qpc.Now + shotEvery;
            }
        }
        if (sources.Count == 0 || (desktop is not null && shots.Count == 0)) { Console.WriteLine($"nothing to compare: {sources.Count} captured frames, {shots.Count} desktop pictures"); return 1; }

        // ---- where the window changes (the video)
        var moving = new List<(int X, int Y)>();
        for (int i = 0; i < sampler.Width * sampler.Height; i++)
        {
            float low = float.MaxValue, high = float.MinValue;
            foreach (var (_, v) in sources) { float g = (float)v[3 * i + 1]; low = Math.Min(low, g); high = Math.Max(high, g); }
            if (high - low > 0.02f * high + 1e-4f) moving.Add((i % sampler.Width, i / sampler.Width));
        }
        if (moving.Count > 0)
        {
            int[] mx = [.. moving.Select(m => m.X).Order()], my = [.. moving.Select(m => m.Y).Order()];
            double Part(int[] sorted, double q, int size, int origin, int whole) => (origin + (double)sorted[(int)(q * (sorted.Length - 1))] / size * (whole == bounds.Width ? w : h)) / whole;
            Console.WriteLine(string.Create(null, $"changing part: {(double)moving.Count / (sampler.Width * sampler.Height):P0} of it, window {Part(mx, 0.005, sampler.Width, x, bounds.Width):F3},{Part(my, 0.005, sampler.Height, y, bounds.Height):F3},{Part(mx, 0.995, sampler.Width, x, bounds.Width):F3},{Part(my, 0.995, sampler.Height, y, bounds.Height):F3}"));
        }

        // ---- the window's own picture
        var luminance = new List<double>();
        double[] tooBright = [1.02, 1.05, 1.1, 1.25], outside = [0.0005, 0.005, 0.05];
        var bright = tooBright.Select(_ => new List<double>()).ToArray();
        var negative = outside.Select(_ => new List<double>()).ToArray();
        var faint = new List<double>();
        var relative = new List<double>();
        double halfCode = SrgbToLinear(0.5 / 255) * white, peak = 0;
        long blackPixels = 0, pixels = 0;
        foreach (var (_, v) in sources)
        {
            int n = v.Length / 3, f = 0, rel = 0;
            var b = new int[tooBright.Length];
            var o = new int[outside.Length];
            for (int i = 0; i < n; i++)
            {
                double r = (double)v[3 * i] * ScRgbWhite, g = (double)v[3 * i + 1] * ScRgbWhite, bl = (double)v[3 * i + 2] * ScRgbWhite;
                double most = Math.Max(r, Math.Max(g, bl)), least = Math.Min(r, Math.Min(g, bl)), l = 0.2126 * r + 0.7152 * g + 0.0722 * bl;
                peak = Math.Max(peak, most);
                for (int t = 0; t < b.Length; t++) if (most > tooBright[t] * white) b[t]++;
                for (int t = 0; t < o.Length; t++) if (least < -outside[t]) o[t]++;
                if (least < -(0.0005 + 0.05 * Math.Max(most, 0))) rel++;
                pixels++;
                if (most <= 1e-4) { blackPixels++; continue; }
                if (most < halfCode) f++;
                if (i % 8 == 0) luminance.Add(l);
            }
            for (int t = 0; t < b.Length; t++) bright[t].Add((double)b[t] / n);
            for (int t = 0; t < o.Length; t++) negative[t].Add((double)o[t] / n);
            faint.Add((double)f / n);
            relative.Add((double)rel / n);
        }
        double[] levels = [.. luminance.Order()];
        Console.WriteLine($"\nthe window's own picture: {sources.Count} frames, {(double)blackPixels / pixels:P1} of the pixels exactly black, brightest channel {peak:F1} nits");
        Console.WriteLine("  luminance of the others, nits: " + string.Join("  ", new[] { 0.001, 0.01, 0.05, 0.25, 0.5, 0.75, 0.95, 0.99, 0.999 }.Select(q => $"{100 * q:0.#}%={At(levels, q):G3}")));
        void Share(string what, List<double> shares)
        {
            double[] s = [.. shares.Order()];
            Console.WriteLine($"  {what,-44} per frame: lowest {At(s, 0):P3}  10% {At(s, 0.1):P3}  median {At(s, 0.5):P3}  highest {At(s, 1):P3}");
        }
        for (int t = 0; t < tooBright.Length; t++) Share($"brighter than {tooBright[t]:F2} x SDR white", bright[t]);
        for (int t = 0; t < outside.Length; t++) Share($"outside BT.709, a channel below -{outside[t]} nits", negative[t]);
        Share("outside BT.709 as the engine counts it", relative);
        Share($"not black, but black in 8 bits (< {halfCode:F4})", faint);

        // ---- how far outside BT.709: SDR video has a little of it too, where a browser does not clip the decoded colours
        int[] codes = [2, 4, 8, 12, 16, 24, 32, 48];
        double[] ratios = [0, 0.02, 0.05, 0.1];
        Console.WriteLine("\na channel below minus the light of this SDR code, and below minus this share of the pixel's brightest channel; share of the pixels, median / highest frame");
        Console.WriteLine("   code    nits" + string.Concat(ratios.Select(q => $"{q,20:P0}")));
        foreach (int code in codes)
        {
            double floor = SrgbToLinear(code / 255.0) * white;
            string line = $"  {code,5} {floor,7:F3}";
            foreach (double ratio in ratios)
            {
                double[] shares = [.. sources.Select(picture =>
                {
                    var v = picture.Values;
                    int hits = 0;
                    for (int i = 0; i + 2 < v.Length; i += 3)
                    {
                        double most = (double)Half.Max(v[i], Half.Max(v[i + 1], v[i + 2])) * ScRgbWhite, least = (double)Half.Min(v[i], Half.Min(v[i + 1], v[i + 2])) * ScRgbWhite;
                        if (least < -floor && least < -ratio * most) hits++;
                    }
                    return 3.0 * hits / v.Length;
                }).Order()];
                line += $"{At(shares, 0.5),11:P3}{At(shares, 1),9:P2}";
            }
            Console.WriteLine(line);
        }

        if (desktop is null) return 0;

        // ---- how often each brightness occurs: in the window, and in all pictures on the screen, generated ones too
        double[] limits = [-1e-4, 1e-4, 0.005, 0.02, 0.0376, 0.1, 0.5, white, 1.02 * white, double.MaxValue];
        double[] Occurrence(List<(double Time, Half[] Values)> pictures)
        {
            var counts = new double[limits.Length];
            foreach (var (_, v) in pictures)
                foreach (var channel in v) counts[Array.FindIndex(limits, limit => (double)channel * ScRgbWhite <= limit)]++;
            double all = counts.Sum();
            return [.. counts.Select(n => n / all)];
        }
        double[] inWindow = Occurrence(sources), onScreen = Occurrence(shots);
        Console.WriteLine("\nall pictures: channel value up to (nits), share in the window, share on the screen");
        for (int i = 0; i < limits.Length; i++)
            Console.WriteLine($"  {(i == limits.Length - 1 ? "above" : $"{limits[i]:0.####}"),10} {inWindow[i],10:P3} {onScreen[i],10:P3}");

        Console.WriteLine($"  brightest on the screen: {shots.Max(shot => (double)shot.Values.Max()) * ScRgbWhite:F1} nits");
        double[] means = [.. shots.Select(shot => shot.Values.Average(v => (double)v) * ScRgbWhite)];
        Console.WriteLine($"  mean of a whole picture on the screen: lowest {means.Min():F3}, median {means.Order().ElementAt(means.Length / 2):F3}, highest {means.Max():F3} nits, {shots.Count} pictures in {shots[^1].Time - shots[0].Time:F2} s");

        // ---- what the screen shows of it
        double Code(double nits) => 255 * LinearToSrgb(Math.Clamp(nits / white, 0, 1));
        var pairs = new List<(double Residual, double Age, Half[] Source, Half[] Shown)>();
        foreach (var (time, shown) in shots)
        {
            (double Residual, double Age, Half[]? Source) best = (double.MaxValue, 0, null);
            foreach (var (at, source) in sources)
            {
                if (at > time + 0.03 || at < time - 0.35) continue;
                double sum = 0;
                int n = 0;
                for (int i = 0; i < shown.Length; i += 7, n++) sum += Math.Abs(Code((double)shown[i] * ScRgbWhite) - Code((double)source[i] * ScRgbWhite));
                if (sum / n < best.Residual) best = (sum / n, time - at, source);
            }
            if (best.Source is not null) pairs.Add((best.Residual, best.Age, best.Source, shown));
        }
        var chosen = pairs.OrderBy(p => p.Residual).Take(Math.Max(3, (int)(keepShare * pairs.Count))).ToList();
        if (chosen.Count == 0) { Console.WriteLine("no desktop picture could be paired with a captured frame"); return 1; }
        Console.WriteLine($"\nwhat the screen shows: {shots.Count} pictures, the {chosen.Count} that match a captured frame best " +
                          $"(difference {chosen[^1].Residual:F2} of 255 at most, {1000 * chosen.Average(p => p.Age):F0} ms after it)");
        var count = new long[Edges.Length + 2];
        var black = new long[count.Length];
        double[] inSum = new double[count.Length], outSum = new double[count.Length], eightSum = new double[count.Length], eightDiff = new double[count.Length];
        foreach (var (_, _, source, shown) in chosen)
            for (int i = 0; i < source.Length; i++)
            {
                double a = (double)source[i] * ScRgbWhite, c = (double)shown[i] * ScRgbWhite, e = Through8Bits(a, white);
                int bin = a < -1e-4 ? 0 : a <= 1e-4 ? 1 : 2 + Math.Min(Edges.Length - 1, Array.FindIndex(Edges, edge => a < edge));
                count[bin]++;
                inSum[bin] += a; outSum[bin] += c; eightSum[bin] += e; eightDiff[bin] += Math.Abs(c - e);
                if (Math.Abs(c) < 1e-4) black[bin]++;
            }
        long total = count.Sum();
        Console.WriteLine("  channel value, nits     share   window mean   screen mean   screen black   8-bit formula   |screen - formula|");
        for (int bin = 0; bin < count.Length; bin++)
        {
            if (count[bin] == 0) continue;
            string name = bin == 0 ? "negative" : bin == 1 ? "0" : $"{(bin == 2 ? 0 : Edges[bin - 3])} - {Edges[bin - 2]}";
            double n = count[bin];
            Console.WriteLine($"  {name,-20} {n / total,8:P2} {inSum[bin] / n,12:F4} {outSum[bin] / n,13:F4} {black[bin] / n,13:P1} {eightSum[bin] / n,15:F4} {eightDiff[bin] / n,16:F4}");
        }
        return 0;
    }
}
