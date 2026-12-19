using InterpolatIt.Core.Gpu;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace InterpolatIt.Core.Presentation;

/// <summary>The corner of the picture the fps readout is in.</summary>
public enum HudCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>The fps readout to draw into the overlay.</summary>
/// <param name="Corner">Where it is.</param>
/// <param name="Detailed">Three lines (the detected, target and actual rate) instead of one with the source's rate and
/// the one that reaches the screen.</param>
public sealed record HudOptions(HudCorner Corner = HudCorner.TopLeft, bool Detailed = false);

/// <summary>A piece of a line of the readout in one colour (0xAARRGGBB).</summary>
public readonly record struct HudRun(string Text, uint Color);

/// <summary>
/// The optional on-screen fps readout. It is a small opaque texture, re-rasterised with a built-in 5x7 bitmap font
/// only when the text changes and copied into a corner of the back buffer, so it costs nothing per frame and needs no
/// text-rendering dependency.
/// </summary>
public sealed unsafe class Hud : IDisposable
{
    private const int GlyphW = 5, GlyphH = 7, Padding = 6;

    public const uint White = 0xFFF2F2F2, Green = 0xFF6BE675, Yellow = 0xFFFFD257, Red = 0xFFFF6B5E, Dim = 0xFFA0A8B4;
    private const uint Background = 0xFF14161A;

    private readonly GpuDevice _gpu;
    private ID3D11Texture2D? _texture;
    private byte[] _pixels = [];
    private int _width, _height;
    private bool _hdr;
    private string _key = "";

    public Hud(GpuDevice gpu) => _gpu = gpu;

    /// <summary>Size of the readout in pixels, once it has a text.</summary>
    public int Width => _width;
    public int Height => _height;

    /// <summary>Green when the rate that reaches the screen is the one aimed for, yellow or red when it falls short.</summary>
    private static uint Rating(double target, double actual)
        => target <= 0 || actual <= 0 ? Dim : actual >= 0.97 * target ? Green : actual >= 0.90 * target ? Yellow : Red;

    /// <summary>
    /// The three lines of the detailed readout: the rate detected in the source (its locked rate, or the recent
    /// average of a free-running one), the output rate being aimed for and the rate that reaches the screen.
    /// </summary>
    public static HudRun[][] FpsLines(double detected, double target, double actual)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;      // the bitmap font has no decimal comma
        return
        [
            [new(string.Create(invariant, $"DETECTED {detected,6:F1} FPS"), detected > 0 ? White : Dim)],
            [new(string.Create(invariant, $"TARGET   {target,6:F1} FPS"), White)],
            [new(string.Create(invariant, $"ACTUAL   {actual,6:F1} FPS"), Rating(target, actual))],
        ];
    }

    /// <summary>
    /// The small readout, such as "24 → 200 FPS": the source's rate and the rate that reaches the screen. Where no
    /// frames are added (<paramref name="generating"/> is false) only the latter. A rate not known yet is a dash.
    /// </summary>
    public static HudRun[][] CompactLine(double source, double target, double actual, bool generating)
    {
        static string Rate(double fps) => fps > 0 ? Math.Round(fps).ToString(System.Globalization.CultureInfo.InvariantCulture) : "-";
        var shown = new HudRun($"{Rate(actual)} FPS", Rating(target, actual));
        return generating ? [[new($"{Rate(source)} → ", White), shown]] : [[shown]];
    }

    /// <summary>
    /// Where a readout of the given size goes in a picture: near its corner, in a window (not fullscreen) below the
    /// title bar when it is at the top. The distances grow with the size of the text.
    /// </summary>
    public static (int X, int Y) Place(HudCorner corner, int width, int height, int boxWidth, int boxHeight, int scale, bool fullscreen)
    {
        int margin = 8 * scale, top = fullscreen ? margin : 24 * scale;
        int x = corner is HudCorner.TopLeft or HudCorner.BottomLeft ? margin : width - boxWidth - margin;
        int y = corner is HudCorner.TopLeft or HudCorner.TopRight ? top : height - boxHeight - margin;
        return (Math.Max(0, Math.Min(x, width - boxWidth)), Math.Max(0, Math.Min(y, height - boxHeight)));
    }

    /// <summary>Pixels per dot of the font: 2 at 96 dpi, growing with the display's scaling and on a 4K picture.</summary>
    public static int ScaleFor(uint dpi, int pictureHeight)
        => Math.Clamp(Math.Max((int)Math.Round(2 * dpi / 96.0), pictureHeight >= 1600 ? 3 : 2), 2, 6);

    /// <summary>
    /// Sets the lines to show (text is upper-cased; unsupported characters render as blanks). Call under the GPU
    /// lock; the texture is only rebuilt when something changed. For a 16-bit scRGB target
    /// <paramref name="hdrWhite"/> is the scRGB value of SDR white, so that the readout is as bright as other windows;
    /// 0 is for an 8-bit target.
    /// </summary>
    public void SetText(ReadOnlySpan<HudRun[]> lines, int scale, float hdrWhite = 0)
    {
        scale = Math.Clamp(scale, 1, 6);
        string key = $"{scale}/{hdrWhite}";
        int columns = 0;
        foreach (var line in lines)
        {
            key += "|";
            foreach (var run in line) key += $"{run.Color:X8}{run.Text}";
            columns = Math.Max(columns, line.Sum(run => run.Text.Length));
        }
        if (key == _key) return;
        _key = key;

        int cell = (GlyphW + 1) * scale, lineHeight = (GlyphH + 2) * scale;
        int width = columns * cell + 2 * Padding, height = lines.Length * lineHeight + 2 * Padding;
        bool hdr = hdrWhite > 0;
        if (width != _width || height != _height || _texture is null || hdr != _hdr)
        {
            _texture?.Dispose();
            _width = width;
            _height = height;
            _hdr = hdr;
            _pixels = new byte[width * height * 4];
            var desc = new Texture2DDescription(hdr ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm, (uint)width, (uint)height, 1, 1, BindFlags.ShaderResource);
            _texture = _gpu.Device.CreateTexture2D(in desc);
        }

        fixed (byte* p = _pixels)
        {
            new Span<uint>(p, width * height).Fill(Background);
            for (int line = 0; line < lines.Length; line++)
            {
                int y0 = Padding + line * lineHeight, column = 0;
                foreach (var (text, color) in lines[line])
                {
                    foreach (char letter in text.ToUpperInvariant())
                    {
                        int x0 = Padding + column++ * cell;
                        if (!Font.TryGetValue(letter, out byte[]? glyph)) continue;
                        for (int gy = 0; gy < GlyphH; gy++)
                        {
                            for (int gx = 0; gx < GlyphW; gx++)
                            {
                                if ((glyph[gy] & (1 << (GlyphW - 1 - gx))) == 0) continue;
                                for (int sy = 0; sy < scale; sy++)
                                {
                                    uint* row = (uint*)p + (y0 + gy * scale + sy) * width + x0 + gx * scale;
                                    for (int sx = 0; sx < scale; sx++) row[sx] = color;
                                }
                            }
                        }
                    }
                }
            }
            if (!hdr) _gpu.Context.UpdateSubresource(_texture, 0, null, (nint)p, (uint)(width * 4), (uint)(width * height * 4));
            else
            {
                var light = new Half[width * height * 4];
                for (int i = 0; i < width * height; i++)
                {
                    for (int c = 0; c < 3; c++) light[4 * i + c] = (Half)(Linear(p[4 * i + 2 - c] / 255.0) * hdrWhite);
                    light[4 * i + 3] = (Half)1f;
                }
                fixed (Half* l = light) _gpu.Context.UpdateSubresource(_texture, 0, null, (nint)l, (uint)(width * 8), (uint)(width * height * 8));
            }
        }
    }

    private static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    /// <summary>Copies the readout into <paramref name="target"/> at (x, y), clipped to its size. Call under the GPU lock.</summary>
    public void Draw(ID3D11Texture2D target, int targetWidth, int targetHeight, int x, int y)
    {
        if (_texture is null || x < 0 || y < 0) return;
        int w = Math.Min(_width, targetWidth - x), h = Math.Min(_height, targetHeight - y);
        if (w <= 0 || h <= 0) return;
        _gpu.Context.CopySubresourceRegion(target, 0, (uint)x, (uint)y, 0, _texture, 0, new Vortice.Mathematics.Box(0, 0, 0, w, h, 1));
    }

    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;
    }

    private static readonly Dictionary<char, byte[]> Font = BuildFont();

    private static Dictionary<char, byte[]> BuildFont()
    {
        // 5x7 glyphs, one string of 35 cells per character, rows top to bottom.
        var source = new Dictionary<char, string>
        {
            ['0'] = ".###." + "#...#" + "#..##" + "#.#.#" + "##..#" + "#...#" + ".###.",
            ['1'] = "..#.." + ".##.." + "..#.." + "..#.." + "..#.." + "..#.." + ".###.",
            ['2'] = ".###." + "#...#" + "....#" + "...#." + "..#.." + ".#..." + "#####",
            ['3'] = ".###." + "#...#" + "....#" + "..##." + "....#" + "#...#" + ".###.",
            ['4'] = "...#." + "..##." + ".#.#." + "#..#." + "#####" + "...#." + "...#.",
            ['5'] = "#####" + "#...." + "####." + "....#" + "....#" + "#...#" + ".###.",
            ['6'] = "..##." + ".#..." + "#...." + "####." + "#...#" + "#...#" + ".###.",
            ['7'] = "#####" + "....#" + "...#." + "..#.." + ".#..." + ".#..." + ".#...",
            ['8'] = ".###." + "#...#" + "#...#" + ".###." + "#...#" + "#...#" + ".###.",
            ['9'] = ".###." + "#...#" + "#...#" + ".####" + "....#" + "...#." + ".##..",
            ['A'] = ".###." + "#...#" + "#...#" + "#####" + "#...#" + "#...#" + "#...#",
            ['B'] = "####." + "#...#" + "#...#" + "####." + "#...#" + "#...#" + "####.",
            ['C'] = ".###." + "#...#" + "#...." + "#...." + "#...." + "#...#" + ".###.",
            ['D'] = "####." + "#...#" + "#...#" + "#...#" + "#...#" + "#...#" + "####.",
            ['E'] = "#####" + "#...." + "#...." + "####." + "#...." + "#...." + "#####",
            ['F'] = "#####" + "#...." + "#...." + "####." + "#...." + "#...." + "#....",
            ['G'] = ".###." + "#...#" + "#...." + "#.###" + "#...#" + "#...#" + ".###.",
            ['H'] = "#...#" + "#...#" + "#...#" + "#####" + "#...#" + "#...#" + "#...#",
            ['I'] = ".###." + "..#.." + "..#.." + "..#.." + "..#.." + "..#.." + ".###.",
            ['J'] = "..###" + "...#." + "...#." + "...#." + "...#." + "#..#." + ".##..",
            ['K'] = "#...#" + "#..#." + "#.#.." + "##..." + "#.#.." + "#..#." + "#...#",
            ['L'] = "#...." + "#...." + "#...." + "#...." + "#...." + "#...." + "#####",
            ['M'] = "#...#" + "##.##" + "#.#.#" + "#.#.#" + "#...#" + "#...#" + "#...#",
            ['N'] = "#...#" + "##..#" + "#.#.#" + "#..##" + "#...#" + "#...#" + "#...#",
            ['O'] = ".###." + "#...#" + "#...#" + "#...#" + "#...#" + "#...#" + ".###.",
            ['P'] = "####." + "#...#" + "#...#" + "####." + "#...." + "#...." + "#....",
            ['Q'] = ".###." + "#...#" + "#...#" + "#...#" + "#.#.#" + "#..#." + ".##.#",
            ['R'] = "####." + "#...#" + "#...#" + "####." + "#.#.." + "#..#." + "#...#",
            ['S'] = ".####" + "#...." + "#...." + ".###." + "....#" + "....#" + "####.",
            ['T'] = "#####" + "..#.." + "..#.." + "..#.." + "..#.." + "..#.." + "..#..",
            ['U'] = "#...#" + "#...#" + "#...#" + "#...#" + "#...#" + "#...#" + ".###.",
            ['V'] = "#...#" + "#...#" + "#...#" + "#...#" + "#...#" + ".#.#." + "..#..",
            ['W'] = "#...#" + "#...#" + "#...#" + "#.#.#" + "#.#.#" + "##.##" + "#...#",
            ['X'] = "#...#" + "#...#" + ".#.#." + "..#.." + ".#.#." + "#...#" + "#...#",
            ['Y'] = "#...#" + "#...#" + ".#.#." + "..#.." + "..#.." + "..#.." + "..#..",
            ['Z'] = "#####" + "....#" + "...#." + "..#.." + ".#..." + "#...." + "#####",
            ['.'] = "....." + "....." + "....." + "....." + "....." + ".##.." + ".##..",
            [':'] = "....." + ".##.." + ".##.." + "....." + ".##.." + ".##.." + ".....",
            ['-'] = "....." + "....." + "....." + "#####" + "....." + "....." + ".....",
            ['/'] = "....#" + "....#" + "...#." + "..#.." + ".#..." + "#...." + "#....",
            ['%'] = "##..#" + "##.#." + "...#." + "..#.." + ".#..." + ".#.##" + "#..##",
            ['>'] = "#...." + ".#..." + "..#.." + "...#." + "..#.." + ".#..." + "#....",
            ['→'] = "....." + "..#.." + "...#." + "#####" + "...#." + "..#.." + ".....",
        };
        var font = new Dictionary<char, byte[]>();
        foreach (var (ch, cells) in source)
        {
            var rows = new byte[GlyphH];
            for (int y = 0; y < GlyphH; y++)
                for (int x = 0; x < GlyphW; x++)
                    if (cells[y * GlyphW + x] == '#') rows[y] |= (byte)(1 << (GlyphW - 1 - x));
            font[ch] = rows;
        }
        return font;
    }
}
