using System.Numerics;
using System.Runtime.InteropServices;
using InterpolatIt.Core.Gpu;
using InterpolatIt.Core.Presentation;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace InterpolatIt.Core.Tests;

public sealed class FsrTests
{
    [Theory]
    [InlineData("Fsr1Rcas.hlsl")]
    [InlineData("Fsr1EasuCrop.hlsl")]
    public void The_fsr_shaders_compile_for_direct3d_11(string file)
    {
        byte[] code = ShaderLibrary.Compile(file, "main", "ps_5_0");
        Assert.NotEmpty(code);
    }

    [Fact]
    public void Sharpening_leaves_flat_areas_alone_and_steepens_edges_by_the_amount()
    {
        const int width = 64, height = 16;
        using var gpu = GpuDevice.Create();
        using var source = new GpuFrame(gpu, width, height);
        using var target = new GpuFrame(gpu, width, height);
        using var sharpener = new FsrSharpener(gpu);

        // A soft step from dark grey to light grey across the middle columns.
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                byte level = (byte)(x < 30 ? 60 : x > 33 ? 190 : 60 + (x - 29) * 26);
                int i = (y * width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = level;
                pixels[i + 3] = 255;
            }
        using (gpu.UseContext())
            unsafe
            {
                fixed (byte* p = pixels)
                    gpu.Context.UpdateSubresource(source.Texture, 0, null, (nint)p, (uint)(width * 4), (uint)pixels.Length);
            }

        byte[] Sharpened(float amount)
        {
            using (gpu.UseContext()) sharpener.Draw(source.View, width, height, target.Target, amount);
            return gpu.ReadBack(target.Texture, width, height);
        }
        static int At(byte[] picture, int x) => picture[(8 * width + x) * 4 + 1];

        byte[] none = Sharpened(0);
        byte[] some = Sharpened(0.5f);
        byte[] most = Sharpened(1);
        byte[] beyond = Sharpened(2);

        for (int x = 0; x < width; x++) Assert.InRange(At(none, x) - pixels[(8 * width + x) * 4 + 1], -1, 1);
        Assert.InRange(At(most, 10) - 60, -1, 1);      // flat areas keep their level
        Assert.InRange(At(most, 50) - 190, -1, 1);
        // Where the ramp begins the dark side gets darker, where it ends the light side gets lighter, more so
        // with a larger amount. (Inside a straight ramp nothing changes: RCAS sharpens curvature.)
        Assert.True(At(some, 29) < At(none, 29) && At(most, 29) < At(some, 29));
        Assert.True(At(some, 34) > At(none, 34) && At(most, 34) > At(some, 34));
        // Beyond FSR's range the change grows further, and flat areas still stay as they are.
        Assert.True(At(beyond, 29) < At(most, 29) && At(beyond, 34) > At(most, 34));
        Assert.InRange(At(beyond, 10) - 60, -1, 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CropParameters
    {
        public Vector4 PreferredDestination, PreferredSource, FallbackDestination, FallbackSource;
        public Vector2 InvSize;
        public uint GuardEnabled, Padding;
    }

    [Fact]
    public void Fsr_crop_upscaling_keeps_the_crop_edges_and_makes_a_sharper_step_than_bilinear()
    {
        // A 32 x 16 crop at (16, 8) of a 64 x 32 picture, shown 4x as large. Outside the crop the picture is
        // black (bars); inside it is a step from 100 to 220 at x = 32.
        const int width = 64, height = 32, outWidth = 128, outHeight = 64;
        using var gpu = GpuDevice.Create();
        using var source = new GpuFrame(gpu, width, height);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool inside = x is >= 16 and < 48 && y is >= 8 and < 24;
                byte level = (byte)(!inside ? 0 : x < 32 ? 100 : 220);
                int i = (y * width + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = level;
                pixels[i + 3] = 255;
            }
        using (gpu.UseContext())
            unsafe
            {
                fixed (byte* p = pixels)
                    gpu.Context.UpdateSubresource(source.Texture, 0, null, (nint)p, (uint)(width * 4), (uint)pixels.Length);
            }
        var args = new CropParameters
        {
            PreferredDestination = new Vector4(0, 0, outWidth, outHeight),
            PreferredSource = new Vector4(16, 8, 32, 16),
            InvSize = new Vector2(1f / width, 1f / height),
        };
        args.FallbackDestination = args.PreferredDestination;
        args.FallbackSource = args.PreferredSource;

        byte[] fsr = DrawCrop(gpu, "Fsr1EasuCrop.hlsl", source, args, outWidth, outHeight);
        byte[] bilinear = DrawCrop(gpu, "PresentCrop.hlsl", source, args, outWidth, outHeight);
        static int At(byte[] picture, int x, int y) => picture[(y * outWidth + x) * 4 + 1];

        for (int y = 0; y < outHeight; y += 7)
        {
            Assert.InRange(At(fsr, 0, y), 97, 103);          // the bars do not darken the crop's edges
            Assert.InRange(At(fsr, outWidth - 1, y), 217, 223);
            Assert.InRange(At(fsr, 20, y), 97, 103);
            Assert.InRange(At(fsr, 108, y), 217, 223);
        }
        // The step is steeper: the largest change between two neighbouring pixels is larger (measured 40 against
        // bilinear's 30).
        int Steepest(byte[] picture) => Enumerable.Range(1, outWidth - 1).Max(x => At(picture, x, 32) - At(picture, x - 1, 32));
        Assert.True(Steepest(fsr) > Steepest(bilinear) + 5, $"FSR {Steepest(fsr)}, bilinear {Steepest(bilinear)}");
    }

    private static unsafe byte[] DrawCrop(GpuDevice gpu, string shader, GpuFrame source, CropParameters args, int width, int height)
    {
        using var target = new GpuFrame(gpu, width, height);
        using var vertex = gpu.Device.CreateVertexShader(ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0"));
        using var pixel = gpu.Device.CreatePixelShader(ShaderLibrary.Compile(shader, "main", "ps_5_0"));
        using var sampler = gpu.Device.CreateSamplerState(SamplerDescription.LinearClamp);
        using var constants = gpu.Device.CreateBuffer((uint)sizeof(CropParameters), BindFlags.ConstantBuffer);
        using (gpu.UseContext())
        {
            var ctx = gpu.Context;
            ctx.UpdateSubresource(in args, constants);
            ctx.OMSetRenderTargets(target.Target);
            ctx.RSSetViewport(0, 0, width, height);
            ctx.IASetInputLayout(null);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.VSSetShader(vertex);
            ctx.PSSetShader(pixel);
            ctx.PSSetConstantBuffer(0, constants);
            ctx.PSSetSampler(0, sampler);
            ctx.PSSetShaderResource(0, source.View);
            ctx.Draw(3, 0);
            ctx.PSUnsetShaderResources(0, 1);
            ctx.OMSetRenderTargets(0, [], null!);
        }
        return gpu.ReadBack(target.Texture, width, height);
    }
}
