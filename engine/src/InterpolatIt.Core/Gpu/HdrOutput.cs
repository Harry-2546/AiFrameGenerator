using System.Numerics;
using System.Runtime.InteropServices;
using InterpolatIt.Core.Capture;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace InterpolatIt.Core.Gpu;

/// <summary>
/// Where HDR frames (see <see cref="HdrEncoding"/>) leave the engine: into the overlay's 16-bit scRGB back buffer with
/// the brightness they were captured with, or as an 8-bit picture for a recording. Call under the GPU lock.
/// </summary>
public sealed unsafe class HdrOutput : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Settings
    {
        public float Scale;
        public Vector3 Padding;
    }

    private readonly GpuDevice _gpu;
    private readonly ID3D11VertexShader _vertex;
    private readonly ID3D11PixelShader _present, _toSdr;
    private readonly ID3D11Buffer _constants;
    private readonly GpuFrame?[] _between = new GpuFrame?[2];
    private GpuFrame? _sdr;

    /// <summary>Compiles the shaders (a tenth of a second the first time), so that the first HDR frame does not hold up
    /// the presentation. Safe to call from any thread.</summary>
    public static void Compile()
    {
        ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0");
        ShaderLibrary.Compile("HdrPresent.hlsl", "main", "ps_5_0");
        ShaderLibrary.Compile("HdrFrameToSdr.hlsl", "main", "ps_5_0");
    }

    public HdrOutput(GpuDevice gpu)
    {
        _gpu = gpu;
        _vertex = gpu.Device.CreateVertexShader(ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0"));
        _present = gpu.Device.CreatePixelShader(ShaderLibrary.Compile("HdrPresent.hlsl", "main", "ps_5_0"));
        _toSdr = gpu.Device.CreatePixelShader(ShaderLibrary.Compile("HdrFrameToSdr.hlsl", "main", "ps_5_0"));
        _constants = gpu.Device.CreateBuffer((uint)sizeof(Settings), BindFlags.ConstantBuffer);
    }

    /// <summary>An HDR picture for a step between the frame and the back buffer (0: the crop, 1: the sharpening).</summary>
    public GpuFrame Between(int step, int width, int height) => Fit(ref _between[step], width, height, hdr: true);

    private GpuFrame Fit(ref GpuFrame? frame, int width, int height, bool hdr)
    {
        if (frame is { } existing && existing.Width == width && existing.Height == height) return existing;
        frame?.Dispose();
        return frame = new GpuFrame(_gpu, width, height, hdr);
    }

    /// <summary>Draws an HDR picture into a 16-bit scRGB target of the same size.</summary>
    public void Present(ID3D11ShaderResourceView picture, int width, int height, ID3D11RenderTargetView target)
        => Draw(picture, width, height, target, _present, 1);

    /// <summary>The picture in 8 bits with SDR white at 1.0, brighter values clipped. Valid until the next call.</summary>
    public GpuFrame ToSdr(GpuFrame frame, double sdrWhiteNits)
    {
        var sdr = Fit(ref _sdr, frame.Width, frame.Height, hdr: false);
        Draw(frame.View, frame.Width, frame.Height, sdr.Target, _toSdr,
            (float)(DisplayColor.ScRgbWhiteNits / (sdrWhiteNits > 0 ? sdrWhiteNits : DisplayColor.ScRgbWhiteNits)));
        return sdr;
    }

    private void Draw(ID3D11ShaderResourceView source, int width, int height, ID3D11RenderTargetView target, ID3D11PixelShader shader, float scale)
    {
        var ctx = _gpu.Context;
        var settings = new Settings { Scale = scale };
        ctx.UpdateSubresource(in settings, _constants);
        ctx.OMSetRenderTargets(target);
        ctx.RSSetViewport(0, 0, width, height);
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_vertex);
        ctx.PSSetShader(shader);
        ctx.PSSetConstantBuffer(0, _constants);
        ctx.PSSetShaderResource(0, source);
        ctx.Draw(3, 0);
        ctx.PSUnsetShaderResources(0, 1);
        ctx.OMSetRenderTargets(0, [], null!);
    }

    public void Dispose()
    {
        foreach (var frame in _between) frame?.Dispose();
        _sdr?.Dispose();
        _constants.Dispose();
        _toSdr.Dispose();
        _present.Dispose();
        _vertex.Dispose();
    }
}
