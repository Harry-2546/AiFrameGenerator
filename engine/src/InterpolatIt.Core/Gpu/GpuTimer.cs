using Vortice.Direct3D11;

namespace InterpolatIt.Core.Gpu;

/// <summary>
/// Measures how long the graphics card spends on a stretch of queued work, with Direct3D timestamp queries.
/// The result arrives a few frames later and is read without waiting; a measurement the driver marks as
/// unreliable (the GPU clock changed in between) is left out. Use under the GPU lock.
/// </summary>
public sealed class GpuTimer : IDisposable
{
    private const int Slots = 4;
    private readonly GpuDevice _gpu;
    private readonly ID3D11Query[] _disjoint = new ID3D11Query[Slots], _start = new ID3D11Query[Slots], _end = new ID3D11Query[Slots];
    private readonly bool[] _pending = new bool[Slots];
    private int _next, _active = -1;

    /// <summary>Running average in milliseconds; 0 until the first measurement has come back.</summary>
    public double Milliseconds { get; private set; }

    public GpuTimer(GpuDevice gpu)
    {
        _gpu = gpu;
        for (int i = 0; i < Slots; i++)
        {
            _disjoint[i] = gpu.Device.CreateQuery(QueryType.TimestampDisjoint, QueryFlags.None);
            _start[i] = gpu.Device.CreateQuery(QueryType.Timestamp, QueryFlags.None);
            _end[i] = gpu.Device.CreateQuery(QueryType.Timestamp, QueryFlags.None);
        }
    }

    public void Begin()
    {
        Collect();
        _active = -1;
        if (_pending[_next]) return;        // all slots still in flight: this one goes unmeasured
        _active = _next;
        _gpu.Context.Begin(_disjoint[_active]);
        _gpu.Context.End(_start[_active]);
    }

    public void End()
    {
        if (_active < 0) return;
        _gpu.Context.End(_end[_active]);
        _gpu.Context.End(_disjoint[_active]);
        _pending[_active] = true;
        _next = (_active + 1) % Slots;
        _active = -1;
    }

    public void Reset()
    {
        Milliseconds = 0;
    }

    private void Collect()
    {
        var ctx = _gpu.Context;
        for (int i = 0; i < Slots; i++)
        {
            if (!_pending[i]) continue;
            if (!ctx.GetData(_disjoint[i], AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint clock)) continue;
            if (!ctx.GetData(_start[i], AsyncGetDataFlags.DoNotFlush, out ulong start)) continue;
            if (!ctx.GetData(_end[i], AsyncGetDataFlags.DoNotFlush, out ulong end)) continue;
            _pending[i] = false;
            if (clock.Disjoint || clock.Frequency == 0 || end < start) continue;
            double ms = (end - start) * 1000.0 / clock.Frequency;
            Milliseconds = Milliseconds == 0 ? ms : 0.9 * Milliseconds + 0.1 * ms;
        }
    }

    public void Dispose()
    {
        for (int i = 0; i < Slots; i++)
        {
            _disjoint[i].Dispose();
            _start[i].Dispose();
            _end[i].Dispose();
        }
    }
}
