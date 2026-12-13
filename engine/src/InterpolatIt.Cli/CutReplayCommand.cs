using InterpolatIt.Timing;

namespace InterpolatIt.Cli;

/// <summary>
/// Replays a file written with the app's <c>--cut-trace FILE</c> through the current scene-cut check, to see on a
/// real video what it finds and why (without the window, the browser or the graphics card).
/// </summary>
internal static class CutReplayCommand
{
    public static int Run(Args a)
    {
        string path = a.Get("file") ?? throw new ArgumentException("--file FILE is required.");
        bool all = a.Has("all");
        var tracker = new SceneCutTracker();
        float[]? previous = null;
        int frames = 0, recordedCuts = 0, cuts = 0, unrelated = 0, sudden = 0;
        var found = new List<int>();
        var recorded = new List<int>();

        using var reader = new BinaryReader(File.OpenRead(path));
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            int width = reader.ReadInt32(), height = reader.ReadInt32();
            bool compared = reader.ReadBoolean(), recordedCut = reader.ReadBoolean();
            var luma = new float[width * height];
            for (int i = 0; i < luma.Length; i++) luma[i] = reader.ReadSingle();
            if (recordedCut) { recordedCuts++; recorded.Add(frames); }
            if (previous is not null && previous.Length != luma.Length) { tracker.Clear(); previous = null; }
            if (compared && previous is not null)
            {
                bool cut = tracker.IsCut(previous, luma, width, height);
                var c = tracker.Last;
                if (cut) { cuts++; found.Add(frames); }
                if (c.Unrelated) unrelated++;
                if (c.Sudden) sudden++;
                if (all || cut || c.Share >= 0.2)
                    Console.WriteLine($"frame {frames,5}: {(cut ? "CUT" : "   ")} {(c.Unrelated ? "unrelated" : "         ")} {(c.Sudden ? "sudden" : "      ")} " +
                                      $"tiles {c.Tiles,4}  strong {c.Share,6:P0}  change {c.Change * 255,5:F1}  usual {c.Usual * 255,5:F1}" +
                                      (recordedCut ? "  (the app found a cut here)" : ""));
            }
            previous = luma;
            frames++;
        }

        Console.WriteLine($"{frames} frames: {cuts} cuts now ({unrelated} unrelated pictures, {sudden} sudden changes), " +
                          $"{recordedCuts} found by the app that wrote the trace");
        Console.WriteLine("now:      " + string.Join(" ", found));
        Console.WriteLine("recorded: " + string.Join(" ", recorded));
        return 0;
    }
}
