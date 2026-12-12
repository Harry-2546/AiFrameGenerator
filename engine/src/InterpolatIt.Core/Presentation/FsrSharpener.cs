using System.Runtime.InteropServices;
using InterpolatIt.Core.Gpu;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace InterpolatIt.Core.Presentation;

/// <summary>
/// AMD FSR 1 sharpening (RCAS) of the picture the overlay shows, at the picture's own size. The amount is FSR's
/// linear one: 0 leaves the picture as it is, 1 is the strongest sharpening FSR allows. RCAS limits itself where
/// a pixel would leave the range of its neighbours, so edges do not get bright or dark halos. Amounts up to
/// <see cref="MaxAmount"/> enlarge the change of the strongest setting beyond that, at the cost of halos and noise.
/// </summary>
public sealed unsafe class FsrSharpener : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public float Sharpness;
        public int LastX, LastY;
        public float Padding;
    }

    private readonly GpuDevice _gpu;
    private readonly ID3D11VertexShader _vertex;
    private readonly ID3D11PixelShader _pixel;
    private readonly ID3D11Buffer _parameters;
    private GpuFrame? _scratch;

    /// <summary>The largest amount: twice the change of FSR's strongest setting.</summary>
    public const float MaxAmount = 2f;

    /// <summary>Compiles the shaders (a fraction of a second the first time; later calls use the cached result).
    /// Safe to call from any thread, to have them ready before a <see cref="FsrSharpener"/> is made.</summary>
    public static void Compile()
    {
        ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0");
        ShaderLibrary.Compile("Fsr1Rcas.hlsl", "main", "ps_5_0");
    }

    public FsrSharpener(GpuDevice gpu)
    {
        _gpu = gpu;
        _vertex = gpu.Device.CreateVertexShader(ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0"));
        _pixel = gpu.Device.CreatePixelShader(ShaderLibrary.Compile("Fsr1Rcas.hlsl", "main", "ps_5_0"));
        _parameters = gpu.Device.CreateBuffer((uint)sizeof(Parameters), BindFlags.ConstantBuffer);
    }

    /// <summary>A picture-sized texture to draw into when the picture has to be made first (the crop) and then
    /// sharpened. Kept between frames; replaced when the size changes.</summary>
    public GpuFrame Scratch(int width, int height)
    {
        if (_scratch is { } scratch && scratch.Width == width && scratch.Height == height) return scratch;
        _scratch?.Dispose();
        return _scratch = new GpuFrame(_gpu, width, height);
    }

    /// <summary>Sharpens <paramref name="source"/> (<paramref name="width"/> x <paramref name="height"/>) into
    /// <paramref name="target"/>, which has the same size. Call under the GPU lock; queued like any draw.</summary>
    public void Draw(ID3D11ShaderResourceView source, int width, int height, ID3D11RenderTargetView target, float amount)
    {
        var ctx = _gpu.Context;
        var args = new Parameters { Sharpness = Math.Clamp(amount, 0f, MaxAmount), LastX = width - 1, LastY = height - 1 };
        ctx.UpdateSubresource(in args, _parameters);
        ctx.OMSetRenderTargets(target);
        ctx.RSSetViewport(0, 0, width, height);
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_vertex);
        ctx.PSSetShader(_pixel);
        ctx.PSSetConstantBuffer(0, _parameters);
        ctx.PSSetShaderResource(0, source);
        ctx.Draw(3, 0);
        ctx.PSUnsetShaderResources(0, 1);
        ctx.OMSetRenderTargets(0, [], null!);
    }

    public void Dispose()
    {
        _scratch?.Dispose();
        _parameters.Dispose();
        _pixel.Dispose();
        _vertex.Dispose();
    }
}
