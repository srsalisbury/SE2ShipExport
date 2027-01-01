using System.Diagnostics;

namespace SE2ShipExport.Bench;

/// <summary>Runs the same steps as Game\ExportPipeline on a <see cref="BenchShip"/> and prints how long each took.</summary>
internal static class ExportTimer
{
    public static void Run(string content, string outputFolder, string size, int runs)
    {
        var loading = Stopwatch.StartNew();
        var ship = new BenchShip(content, BenchSize.Named(size));
        Console.WriteLine($"input: {ship.Description}, loaded in {loading.ElapsedMilliseconds} ms");
        for (int run = 0; run < runs; run++)
            RunOnce(ship, Path.Combine(outputFolder, $"{size}_{run}"), $"{size} run {run}");
    }

    private static void RunOnce(BenchShip ship, string folder, string title)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        ShipModel model = ship.NewModel();

        GC.Collect();
        using var process = Process.GetCurrentProcess();
        long allocatedBefore = GC.GetTotalAllocatedBytes();
        TimeSpan pausedBefore = GC.GetTotalPauseDuration(), processorBefore = process.TotalProcessorTime;
        var total = Stopwatch.StartNew();
        List<string> steps = Export(ship, model, folder);
        total.Stop();

        process.Refresh();
        long written = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        Console.WriteLine($"{title}: total {total.ElapsedMilliseconds} ms | {string.Join(" | ", steps)}" +
            $" | cpu {(process.TotalProcessorTime - processorBefore).TotalSeconds:0.0} s" +
            $" | gc pauses {(GC.GetTotalPauseDuration() - pausedBefore).TotalMilliseconds:0} ms" +
            $" | allocated {Megabytes(GC.GetTotalAllocatedBytes() - allocatedBefore)} | peak {Megabytes(process.PeakWorkingSet64)}" +
            $" | {model.Placements.Count} parts, {model.Materials.Count} materials | files {Megabytes(written)}");
    }

    /// <summary>Every step that writes model files. Returns "name milliseconds" for each.</summary>
    private static List<string> Export(BenchShip ship, ShipModel model, string folder)
    {
        using GpuDecoder? gpu = Environment.GetEnvironmentVariable("SE2_NO_GPU") == null ? new GpuDecoder(Console.WriteLine) : null;
        Dds.Gpu = gpu;
        int? workers = Environment.GetEnvironmentVariable("SE2_WORKERS") is { } number ? int.Parse(number) : null;
        using var pool = new WorkerPool(workers);

        var times = new List<string>();
        Time("textures", () => MaterialBuilder.Build(model, ship.TexturesFor(model), folder, TextureLimits.BlockSize, Console.WriteLine, pool));
        Time("armor", () => ArmorBuilder.Build(model, ship.ArmorSides(), BenchShip.ArmorPlate, ship.ArmorMaterial, folder,
            TextureLimits.ArmorPatternSize, Console.WriteLine, pool));
        Time("dedupe", () => TextureDedupe.Run(model, folder));
        Time("obj", () => ObjWriter.Write(model, Path.Combine(folder, "ship.obj"), pool));
        Time("glb", () => GlbWriter.Write(model, Path.Combine(folder, "ship.glb"), web: false, pool));
        Time("web", () => GlbWriter.Write(model, Path.Combine(folder, "ship_web.glb"), web: true, pool));
        return times;

        void Time(string name, Action step)
        {
            var clock = Stopwatch.StartNew();
            step();
            times.Add($"{name} {clock.ElapsedMilliseconds}");
        }
    }

    private static string Megabytes(long bytes) => $"{bytes >> 20} MB";
}
