using InterpolatIt.Core.Capture;
using InterpolatIt.Core.Gpu;
using InterpolatIt.Core.Native;
using InterpolatIt.Timing;
using Vortice.Direct3D11;

namespace InterpolatIt.Core.Pipeline;

public sealed partial class InterpolationSession
{
    /// <summary>
    /// Decides for each captured frame of a window on a display in HDR whether it is kept as HDR video or brought to the
    /// 8-bit SDR picture, and tells the stats. Belongs to the pipeline thread.
    /// </summary>
    private sealed class HdrFollower(InterpolationSession session) : IDisposable
    {
        private readonly HdrVideoDetector _detector = new();
        private HdrOutput? _output;
        private Task? _shaders;             // for the overlay, ready before the first HDR frame gets there

        public void Follow(DisplayColor display, FrameStore store)
        {
            if (display.Hdr || session.Options.HdrVideo == HdrVideoMode.Always) _shaders ??= Task.Run(HdrOutput.Compile);
            var ctx = session._ctx;
            var mode = session.Options.HdrVideo;
            if (store.TakeHdrContent() is { } content)
            {
                ctx.Stats.HdrContent = content;
                _detector.Observe(content.Brighter, content.Outside, Qpc.Now);
            }
            if (!display.Hdr)
            {
                _detector.Reset();
                ctx.HdrProblem = null;          // another display may do better
            }
            store.MeasureHdrAgainst = display.Hdr && mode == HdrVideoMode.Auto ? display.WhiteNits : 0;

            bool found = mode == HdrVideoMode.Always || (mode == HdrVideoMode.Auto && _detector.IsHdrVideo);
            string? problem = found ? ctx.HdrProblem : null;
            bool keep = found && problem is null;
            if (keep != store.HdrVideo)
                session.Trace(keep ? "HDR video: kept in HDR" : problem is null ? "no HDR video: 8-bit frames" : $"HDR video as SDR: {problem}");
            store.HdrVideo = keep;
            ctx.Stats.HdrVideo = keep;
            ctx.Stats.HdrProblem = problem;
        }

        /// <summary>The frame as the recorder takes it: in 8 bits. HDR video is clipped at SDR white.</summary>
        public ID3D11Texture2D ForRecording(GpuFrame frame)
        {
            if (!frame.Hdr) return frame.Texture;
            var gpu = session._ctx.Gpu;
            using (gpu.UseContext()) return (_output ??= new HdrOutput(gpu)).ToSdr(frame, session._ctx.Stats.SdrWhiteNits).Texture;
        }

        public void Dispose() => _output?.Dispose();
    }
}
