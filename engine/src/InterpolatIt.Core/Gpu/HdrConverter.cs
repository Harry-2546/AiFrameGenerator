using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using InterpolatIt.Core.Capture;

namespace InterpolatIt.Core.Gpu;

/// <summary>How much of a captured picture an SDR window cannot contain, as shares of its pixels.</summary>
/// <param name="Brighter">Brighter than SDR white.</param>
/// <param name="Outside">With a colour outside BT.709.</param>
public readonly record struct HdrContent(double Brighter, double Outside);

/// <summary>
/// Takes 16-bit scRGB frames (captured from a display in HDR) into the engine. Either as the 8-bit sRGB picture the
/// window has on an SDR display, scaled so that the window's white is white again (see <see cref="DisplayColor"/>), or,
/// for HDR video, into the HDR frame format (see <see cref="HdrEncoding"/>) with its brightness as it is. It also
/// measures whether there is HDR content in them.
/// </summary>
public sealed unsafe class HdrConverter : IDisposable
{
    /// <summary>A channel this many times SDR white is brighter than anything an SDR window shows.</summary>
    private const float BrighterThanWhite = 1.05f;

    /// <summary>A channel is outside BT.709 below minus this many nits...</summary>
    private const float OutsideNits = 0.0005f;

    /// <summary>...and minus this share of the pixel's brightest channel. SDR video has negative channels too when a
    /// browser converts its colours for a display in HDR, but small ones: in two test clips (fully saturated colours; a
    /// dark picture with noise) up to 78 % of the pixels had one, up to 28 % beyond 1 % of the brightest channel, and
    /// none beyond 5 %.</summary>
    private const float OutsideShare = 0.05f;

    /// <summary>About this many pixels are looked at per frame.</summary>
    private const int ContentSamples = 80_000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Settings
    {
        public float Scale;
        public Vector3 Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ContentSettings
    {
        public uint Width, Height, OffsetX, OffsetY, Step;
        public float Bright, OutsideFloor, OutsideShare;
    }

    private readonly GpuDevice _gpu;
    private readonly ID3D11VertexShader _vertex;
    private readonly ID3D11PixelShader _toSdr, _toHdrFrame;
    private readonly ID3D11ComputeShader _content;
    private readonly ID3D11Buffer _constants, _contentConstants;
    private readonly ID3D11Texture2D _counts, _countsStaging;
    private readonly ID3D11UnorderedAccessView _countsTarget;
    private ID3D11Texture2D? _source;           // the capture pool's textures are copied here to be read by the shader
    private ID3D11ShaderResourceView? _sourceView;
    private int _width, _height;
    private bool _pending;
    private uint _round;

    public HdrConverter(GpuDevice gpu)
    {
        _gpu = gpu;
        _vertex = gpu.Device.CreateVertexShader(ShaderLibrary.Compile("Fullscreen.hlsl", "main", "vs_5_0"));
        _toSdr = gpu.Device.CreatePixelShader(ShaderLibrary.Compile("HdrToSdr.hlsl", "main", "ps_5_0"));
        _toHdrFrame = gpu.Device.CreatePixelShader(ShaderLibrary.Compile("HdrCapture.hlsl", "main", "ps_5_0"));
        _content = gpu.Device.CreateComputeShader(ShaderLibrary.Compile("HdrContent.hlsl", "main", "cs_5_0"));
        _constants = gpu.Device.CreateBuffer((uint)sizeof(Settings), BindFlags.ConstantBuffer);
        _contentConstants = gpu.Device.CreateBuffer((uint)sizeof(ContentSettings), BindFlags.ConstantBuffer);
        var desc = new Texture2DDescription(Format.R32_UInt, 4, 1, 1, 1, BindFlags.UnorderedAccess);
        _counts = gpu.Device.CreateTexture2D(desc);
        _countsTarget = gpu.Device.CreateUnorderedAccessView(_counts);
        _countsStaging = gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R32_UInt, 4, 1, 1, 1,
            BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
    }

    /// <summary>Converts the top-left <paramref name="width"/> x <paramref name="height"/> pixels of
    /// <paramref name="captured"/> into the 8-bit <paramref name="target"/>.</summary>
    public void Convert(ID3D11Texture2D captured, int width, int height, ID3D11RenderTargetView target, float scale)
        => Draw(captured, width, height, target, _toSdr, scale);

    /// <summary>Takes the top-left <paramref name="width"/> x <paramref name="height"/> pixels of
    /// <paramref name="captured"/> into an HDR frame, brightness and colours unchanged.</summary>
    public void Keep(ID3D11Texture2D captured, int width, int height, ID3D11RenderTargetView target)
        => Draw(captured, width, height, target, _toHdrFrame, 1);

    private void Draw(ID3D11Texture2D captured, int width, int height, ID3D11RenderTargetView target, ID3D11PixelShader shader, float scale)
    {
        if (_source is null || width > _width || height > _height)
        {
            _sourceView?.Dispose();
            _source?.Dispose();
            _width = Math.Max(width, _width);
            _height = Math.Max(height, _height);
            _source = _gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, (uint)_width, (uint)_height,
                1, 1, BindFlags.ShaderResource));
            _sourceView = _gpu.Device.CreateShaderResourceView(_source);
        }
        var settings = new Settings { Scale = scale };
        var ctx = _gpu.Context;
        using (_gpu.UseContext())
        {
            ctx.CopySubresourceRegion(_source, 0, 0, 0, 0, captured, 0, new Vortice.Mathematics.Box(0, 0, 0, width, height, 1));
            ctx.UpdateSubresource(in settings, _constants);
            ctx.OMSetRenderTargets(target);
            ctx.RSSetViewport(0, 0, width, height);
            ctx.IASetInputLayout(null);
            ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            ctx.VSSetShader(_vertex);
            ctx.PSSetShader(shader);
            ctx.PSSetConstantBuffer(0, _constants);
            ctx.PSSetShaderResource(0, _sourceView!);
            ctx.Draw(3, 0);
            ctx.PSUnsetShaderResources(0, 1);
            ctx.OMSetRenderTargets(0, [], null!);
        }
    }

    /// <summary>
    /// Measures the HDR content of the frame converted last. The result of an earlier frame is returned when it has
    /// arrived from the graphics card, otherwise null; nothing is waited for.
    /// </summary>
    public HdrContent? MeasureContent(int width, int height, double sdrWhiteNits)
    {
        if (_sourceView is null) return null;
        HdrContent? result = null;
        var ctx = _gpu.Context;
        using (_gpu.UseContext())
        {
            if (_pending)
            {
                var mapped = ctx.Map(_countsStaging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out var map);
                if (mapped == Vortice.DXGI.ResultCode.WasStillDrawing) return null;
                mapped.CheckError();
                uint* counts = (uint*)map.DataPointer;
                if (counts[2] > 0) result = new HdrContent((double)counts[0] / counts[2], (double)counts[1] / counts[2]);
                ctx.Unmap(_countsStaging, 0);
            }
            uint step = (uint)Math.Max(1, Math.Ceiling(Math.Sqrt((double)width * height / ContentSamples)));
            _round++;
            var settings = new ContentSettings
            {
                Width = (uint)width, Height = (uint)height, Step = step, OffsetX = _round * 5 % step, OffsetY = _round * 3 % step,
                Bright = (float)(BrighterThanWhite * sdrWhiteNits / DisplayColor.ScRgbWhiteNits),
                OutsideFloor = (float)(OutsideNits / DisplayColor.ScRgbWhiteNits), OutsideShare = OutsideShare,
            };
            ctx.UpdateSubresource(in settings, _contentConstants);
            ctx.ClearUnorderedAccessView(_countsTarget, new Vortice.Mathematics.Int4(0, 0, 0, 0));
            ctx.CSSetShader(_content);
            ctx.CSSetConstantBuffer(0, _contentConstants);
            ctx.CSSetShaderResource(0, _sourceView);
            ctx.CSSetUnorderedAccessView(0, _countsTarget);
            ctx.Dispatch(((uint)width / step + 8) / 8, ((uint)height / step + 8) / 8, 1);
            ctx.CSUnsetUnorderedAccessView(0);
            ctx.CSUnsetShaderResources(0, 1);
            ctx.CopyResource(_countsStaging, _counts);
            _pending = true;
        }
        return result;
    }

    public void Dispose()
    {
        _sourceView?.Dispose();
        _source?.Dispose();
        _countsTarget.Dispose();
        _counts.Dispose();
        _countsStaging.Dispose();
        _contentConstants.Dispose();
        _constants.Dispose();
        _content.Dispose();
        _toHdrFrame.Dispose();
        _toSdr.Dispose();
        _vertex.Dispose();
    }
}
