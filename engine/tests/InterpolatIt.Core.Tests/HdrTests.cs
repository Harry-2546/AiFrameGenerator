using InterpolatIt.Core.Gpu;
using InterpolatIt.Core.Presentation;
using InterpolatIt.Core.Util;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace InterpolatIt.Core.Tests;

/// <summary>The way of a captured HDR frame through the engine, on the graphics card with the engine's own shaders.</summary>
public sealed unsafe class HdrTests
{
    private const double White = 248;       // nits, what Windows calls "SDR content brightness"

    private static readonly double[] Nits =
        [0, 0.0005, 0.001, 0.002, 0.005, 0.01, 0.02, 0.0376, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 20, 50, 100, 203, 248, 400, 600, 1000, 2000, 4000, 10000];

    private static ID3D11Texture2D Light(GpuDevice gpu, (double R, double G, double B)[] nits, int height = 1)
    {
        var data = new Half[nits.Length * height * 4];
        for (int i = 0; i < nits.Length * height; i++)
        {
            var (r, g, b) = nits[i % nits.Length];
            (data[4 * i], data[4 * i + 1], data[4 * i + 2], data[4 * i + 3]) = ((Half)(r / 80), (Half)(g / 80), (Half)(b / 80), (Half)1f);
        }
        fixed (Half* p = data)
            return gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)nits.Length, (uint)height, 1, 1,
                BindFlags.ShaderResource), new SubresourceData((nint)p, (uint)(nits.Length * 8), 0));
    }

    private static (double R, double G, double B)[] ReadLight(GpuDevice gpu, ID3D11Texture2D picture, int width)
    {
        using var staging = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)width, 1, 1, 1,
            BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        using (gpu.UseContext())
        {
            gpu.Context.CopyResource(staging, picture);
            var map = gpu.Context.Map(staging, 0, MapMode.Read);
            var p = (Half*)map.DataPointer;
            var result = new (double, double, double)[width];
            for (int i = 0; i < width; i++) result[i] = ((double)p[4 * i] * 80, (double)p[4 * i + 1] * 80, (double)p[4 * i + 2] * 80);
            gpu.Context.Unmap(staging, 0);
            return result;
        }
    }

    /// <summary>Captured light -> HDR frame -> the overlay's 16-bit back buffer.</summary>
    private static (double R, double G, double B)[] ThroughTheEngine(GpuDevice gpu, (double R, double G, double B)[] nits)
    {
        using var captured = Light(gpu, nits);
        using var converter = new HdrConverter(gpu);
        using var frame = new GpuFrame(gpu, nits.Length, 1, hdr: true);
        using var output = new HdrOutput(gpu);
        using var back = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)nits.Length, 1, 1, 1, BindFlags.RenderTarget));
        using var target = gpu.Device.CreateRenderTargetView(back);
        converter.Keep(captured, nits.Length, 1, frame.Target);
        using (gpu.UseContext()) output.Present(frame.View, nits.Length, 1, target);
        return ReadLight(gpu, back, nits.Length);
    }

    /// <summary>Half a step of a 10-bit PQ picture at this brightness, plus what half precision rounds.</summary>
    private static double Tolerance(double nits)
    {
        double code = HdrEncoding.PqEncode(nits) * HdrEncoding.MaxCode;
        double low = HdrEncoding.PqDecode(Math.Max(0, code - 0.51) / HdrEncoding.MaxCode), high = HdrEncoding.PqDecode((code + 0.51) / HdrEncoding.MaxCode);
        return Math.Max(nits - low, high - nits) + 0.001 * nits + 1e-5;
    }

    [Fact]
    public void Brightness_from_0_to_10000_nits_survives_within_half_a_step_of_ten_bit_pq()
    {
        using var gpu = GpuDevice.Create();
        var shown = ThroughTheEngine(gpu, [.. Nits.Select(n => (n, n, n))]);
        for (int i = 0; i < Nits.Length; i++)
            foreach (double value in new[] { shown[i].R, shown[i].G, shown[i].B })
                Assert.True(Math.Abs(value - Nits[i]) <= Tolerance(Nits[i]), $"{Nits[i]} nits came out as {value}");
        Assert.True(Tolerance(0.0376) < 0.04 * 0.0376 && Tolerance(100) < 0.01 * 100, "the steps are finer than 4 % in the shadows and 1 % in the mid-tones");
    }

    [Fact]
    public void Shadows_that_8_bits_turn_black_stay_apart()
    {
        using var gpu = GpuDevice.Create();
        double[] shadows = [0.001, 0.002, 0.004, 0.008, 0.015, 0.025, 0.035];
        (double, double, double)[] grey = [.. shadows.Select(n => (n, n, n))];
        var shown = ThroughTheEngine(gpu, grey);
        for (int i = 0; i < shadows.Length; i++) Assert.True(shown[i].G > (i == 0 ? 0 : 1.3 * shown[i - 1].G));

        // The SDR picture has nothing there: that is what was seen as crushed blacks.
        using var captured = Light(gpu, grey);
        using var converter = new HdrConverter(gpu);
        using var sdr = new GpuFrame(gpu, shadows.Length, 1);
        converter.Convert(captured, shadows.Length, 1, sdr.Target, (float)(80 / White));
        byte[] pixels = gpu.ReadBack(sdr.Texture, shadows.Length, 1);
        for (int i = 0; i < shadows.Length; i++) Assert.Equal(0, pixels[4 * i + 1]);
    }

    [Fact]
    public void Colours_outside_bt709_keep_their_negative_channel()
    {
        using var gpu = GpuDevice.Create();
        // The BT.2020 primaries at 100 nits per channel, and a DCI-P3 red, in BT.709 terms.
        (double R, double G, double B)[] colours = [(166.05, -12.46, -1.82), (-58.76, 113.29, -10.06), (-7.28, -0.83, 111.87), (122.49, -4.21, -1.96)];
        var shown = ThroughTheEngine(gpu, colours);
        for (int i = 0; i < colours.Length; i++)
        {
            double tolerance = 0.012 * Math.Max(colours[i].R, Math.Max(colours[i].G, colours[i].B));
            Assert.InRange(shown[i].R, colours[i].R - tolerance, colours[i].R + tolerance);
            Assert.InRange(shown[i].G, colours[i].G - tolerance, colours[i].G + tolerance);
            Assert.InRange(shown[i].B, colours[i].B - tolerance, colours[i].B + tolerance);
        }
    }

    [Fact]
    public void Sdr_content_on_an_hdr_desktop_comes_back_as_its_own_8_bit_codes()
    {
        using var gpu = GpuDevice.Create();
        static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        using var captured = Light(gpu, [.. Enumerable.Range(0, 256).Select(k => Linear(k / 255.0) * White).Select(n => (n, n, n))]);
        using var converter = new HdrConverter(gpu);
        using var sdr = new GpuFrame(gpu, 256, 1);
        converter.Convert(captured, 256, 1, sdr.Target, (float)(80 / White));
        byte[] pixels = gpu.ReadBack(sdr.Texture, 256, 1);
        for (int k = 0; k < 256; k++) Assert.Equal(k, pixels[4 * k + 1]);
    }

    [Fact]
    public void The_network_sees_an_hdr_frame_as_it_sees_the_sdr_picture_and_highlights_stay_visible()
    {
        const int size = 64;
        using var gpu = GpuDevice.Create();
        double[] levels = [0.5, 2, 5, 10, 20, 40, 80, 110, 248, 500, 1000, 4000];
        using var captured = Light(gpu, [.. Enumerable.Range(0, size).Select(x => levels[x * levels.Length / size]).Select(n => (n, n, n))], size);
        using var converter = new HdrConverter(gpu);
        using var sdr = new GpuFrame(gpu, size, size);
        using var hdr = new GpuFrame(gpu, size, size, hdr: true);
        converter.Convert(captured, size, size, sdr.Target, (float)(80 / White));
        converter.Keep(captured, size, size, hdr.Target);
        using var analyzer = new FrameAnalyzer(gpu);
        analyzer.Configure(size, size);
        float[] Tensor(GpuFrame frame, double white)
        {
            using var buffer = new NativeBuffer(analyzer.TensorBytes);
            analyzer.Analyze(frame.View, size, size, size, size, buffer.Pointer, white);
            var row = new float[size];
            for (int x = 0; x < size; x++) row[x] = (float)((Half*)buffer.Pointer)[8 * size + x];
            return row;
        }
        float[] asSdr = Tensor(sdr, 0), asHdr = Tensor(hdr, White);
        double before = 0;
        for (int x = 0; x < size; x++)
        {
            double nits = levels[x * levels.Length / size];
            if (nits <= 110) Assert.InRange(asHdr[x] - asSdr[x], -0.006, 0.006);        // up to where the curve bends
            Assert.InRange(asHdr[x], 0, 1);
            if (x > 0 && nits > levels[(x - 1) * levels.Length / size]) Assert.True(asHdr[x] > before + 0.01, $"{nits} nits does not stand out");
            before = asHdr[x];
        }
    }

    [Fact]
    public void Black_bars_are_found_around_a_dark_hdr_picture_and_cut_off()
    {
        const int width = 640, height = 360, bar = 48;
        using var gpu = GpuDevice.Create();
        // A picture of 0.1 to 1 nits: black for the SDR rule (1.3 nits here), not for the HDR one. The bars have a little
        // compression noise.
        var light = new (double, double, double)[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double n = y < bar || y >= height - bar ? 0.002 * ((x + y) % 2) : 0.1 + 0.9 * ((x / 8 + y / 8) % 2);
                light[y * width + x] = (n, n, n);
            }
        var data = new Half[width * height * 4];
        for (int i = 0; i < light.Length; i++) (data[4 * i], data[4 * i + 1], data[4 * i + 2], data[4 * i + 3]) = ((Half)(light[i].Item1 / 80), (Half)(light[i].Item2 / 80), (Half)(light[i].Item3 / 80), (Half)1f);
        ID3D11Texture2D captured;
        fixed (Half* p = data)
            captured = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, width, height, 1, 1, BindFlags.ShaderResource),
                new SubresourceData((nint)p, width * 8, 0));
        using var converter = new HdrConverter(gpu);
        using var frame = new GpuFrame(gpu, width, height, hdr: true);
        using (captured) converter.Keep(captured, width, height, frame.Target);

        using var probe = new BlackBarProbe(gpu);
        for (int i = 0; i < 60 && probe.Active == default; i++)
        {
            double now = 1 + 0.13 * i;
            for (int wait = 0; wait < 20; wait++)               // until the measurement before this one has arrived
            {
                using (gpu.UseContext()) probe.ReadLatest(width, height, now);
                gpu.WaitForGpu();
            }
            using (gpu.UseContext()) probe.Sample(frame, i, now);
        }
        Assert.InRange(probe.Active.TopBottom, bar - 4, bar);
        Assert.Equal(0, probe.Active.Sides);
    }

    [Fact]
    public void The_fps_readout_is_as_bright_as_other_windows()
    {
        using var gpu = GpuDevice.Create();
        using var hud = new Hud(gpu);
        using (gpu.UseContext()) hud.SetText([[new HudRun("8", Hud.White)]], 2, (float)(White / 80));
        using var row = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)hud.Width, 1, 1, 1, BindFlags.RenderTarget));
        double brightest = 0, darkest = double.MaxValue;
        for (int y = 0; y < hud.Height; y++)
        {
            using var whole = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)hud.Width, (uint)hud.Height, 1, 1, BindFlags.RenderTarget));
            using (gpu.UseContext())
            {
                hud.Draw(whole, hud.Width, hud.Height, 0, 0);
                gpu.Context.CopySubresourceRegion(row, 0, 0, 0, 0, whole, 0, new Vortice.Mathematics.Box(0, y, 0, hud.Width, y + 1, 1));
            }
            foreach (var pixel in ReadLight(gpu, row, hud.Width)) { brightest = Math.Max(brightest, pixel.G); darkest = Math.Min(darkest, pixel.G); }
        }
        Assert.InRange(brightest, 219, 221);        // F2 of an sRGB white of 248 nits
        Assert.InRange(darkest, 1.5, 2.5);          // 16, its background
    }

    [Fact]
    public void Hdr_content_is_measured_and_sdr_content_is_not_taken_for_it()
    {
        using var gpu = GpuDevice.Create();
        HdrContent Measure((double, double, double)[] row)
        {
            using var converter = new HdrConverter(gpu);
            using var captured = Light(gpu, row, 100);
            using var target = new GpuFrame(gpu, row.Length, 100);
            HdrContent? content = null;
            for (int i = 0; i < 200 && content is null; i++)        // what arrives is the result of an earlier frame
            {
                converter.Convert(captured, row.Length, 100, target.Target, 1);
                content = converter.MeasureContent(row.Length, 100, White);
                gpu.WaitForGpu();
            }
            return content ?? throw new InvalidOperationException("no measurement arrived");
        }
        (double, double, double)[] Row(int count, (double, double, double) some, (double, double, double) rest)
            => [.. Enumerable.Range(0, 200).Select(x => x < count ? some : rest)];

        var sdr = Measure(Row(100, (White, White, White), (White, 0, 0)));              // white and pure red
        Assert.Equal(0, sdr.Brighter);
        Assert.Equal(0, sdr.Outside);
        var rounded = Measure(Row(100, (239, -2.4, 0.1), (0.3, -0.004, 0.2)));         // saturated SDR colours as a browser hands them over
        Assert.Equal(0, rounded.Outside);
        Assert.Equal(0.25, Measure(Row(50, (600, 600, 600), (10, 10, 10))).Brighter, 3);
        Assert.Equal(0.10, Measure(Row(20, (3, -0.2, 0.1), (0.01, 0.01, 0.01))).Outside, 3);
    }
}
