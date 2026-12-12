using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.WorldObjects.Spectators;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Input;
using Keen.VRage.Input;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// Shift+Minus (rebindable, id "export") while flying a ship: collect the ship on the client scene thread, then
/// load meshes and write the files on the export thread. Exports queue up (one runs at a time); each shows a
/// progress card on screen (ProgressWindow).
/// </summary>
internal static class ExportController
{
    private static Shortcut? _export;
    private static CameraSystemComponent? _camera;

    /// <summary>A ship copied out of the game, waiting for (or in) the export thread.</summary>
    private sealed record Job(ShipSnapshot Snapshot, List<ArmorSideRaw>? Armor, ExportProgress Progress);

    private static readonly Queue<Job> Jobs = new();
    private static bool _workerRunning;   // under lock (Jobs)

    /// <summary>Postfix on CameraSystemComponent.UpdateCameraControl (runs on camera changes): remembers the client's camera system.</summary>
    public static void CapturePostfix(CameraSystemComponent __instance) => _camera = __instance;

    /// <summary>Postfix on Scene.Tick: the per-frame driver, client scene only.</summary>
    public static void TickPostfix(Scene __instance)
    {
        if (!ReferenceEquals(__instance, Sessions.Client?.Scene))
            return;
        Hooks.Export.Run(Update);
        Hooks.Progress.Run(ProgressWindow.EnsureStarted);
        Hooks.Progress.Run(ShowKeyHint);
    }

    private static void Update()
    {
        _export ??= Shortcut.Get("export", "Shift+Keyboard::OemMinus");
        IInputDevice? keyboard = ManualSingleton<InputDeviceManager>.Instance?.Keyboard;
        if (keyboard == null || !_export.Pressed(keyboard))
            return;
        Entity? controlled = ControlledEntity();
        Entity? grid = FindGrid(_camera?.ObservedEntity) ?? FindGrid(controlled);
        if (grid == null)
        {
            Log.Write($"Export: sit in a ship's cockpit first (camera system: {(_camera == null ? "none" : "yes")}, " +
                $"observed: {_camera?.ObservedEntity?.DebugName ?? "none"}, controlled: {controlled?.DebugName ?? "none"})");
            ExportBoard.Notice("SHIP EXPORT", "Sit in a ship's cockpit to export it.");
            return;
        }
        if (ExportBoard.Active(grid) is { } already)
        {
            Log.Write("Export: this ship is already queued or exporting");
            already.Flash();
            return;
        }
        if (ExportBoard.Waiting >= ExportBoard.MaxWaiting)
        {
            Log.Write("Export: queue full");
            ExportBoard.Notice("EXPORT QUEUE FULL", $"{ExportBoard.MaxWaiting} ships are waiting. Try again when one is done.");
            return;
        }

        // Engine thread: copy everything needed out of the game, now (the player may fly off or change the ship).
        // The rest runs on the export thread, one ship at a time.
        ShipSnapshot snapshot = GridCollector.Collect(grid);
        GridCollector.SetFrame(snapshot, grid, _camera?.ObservedEntity, controlled);
        Log.Write($"Export: oriented by {snapshot.FrameFrom ?? "nothing (grid axes kept)"}");
        Log.Write($"Export: '{snapshot.Name}' - {snapshot.Blocks.Count - snapshot.Subparts} blocks + {snapshot.Subparts} moving parts, " +
            $"{snapshot.ArmorBlocks} armor blocks, {snapshot.DistinctModels} distinct models");
        List<ArmorSideRaw>? armor = null;
        string armorStatus = "armor export is off";
        var armorClock = System.Diagnostics.Stopwatch.StartNew();
        Hooks.Armor.Run(() => armor = ArmorReader.Collect(grid, out armorStatus));
        Log.Write($"Export: armor - {armorStatus} ({armorClock.ElapsedMilliseconds} ms on the engine thread)");

        ExportProgress progress = ExportBoard.Add(snapshot.Name, grid);
        progress.Finish(ExportStep.Copy, $"{snapshot.Blocks.Count + (armor?.Count ?? 0):N0} parts");
        lock (Jobs)
        {
            Jobs.Enqueue(new Job(snapshot, armor, progress));
            if (_workerRunning)
                return;
            _workerRunning = true;
        }
        // Our own thread, not the thread pool: the game's file readers allocate from a per-thread BumpAllocator
        // that must be initialized on that thread. Pool threads the game hasn't used yet don't have one, and every
        // model read on them failed (NullReferenceException in BumpAllocator.Allocate). We own this thread, so we
        // initialize the allocator here and release it when the queue is empty.
        try
        {
            new System.Threading.Thread(Worker) { Name = "SE2ShipExport", IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal }
                .Start();
        }
        catch (Exception ex)
        {
            // No thread, no exports: fail what is queued and let the next key press try again.
            Log.Write($"Export: could not start the export thread: {ex.Message}");
            while (Next() is { } job)
                job.Progress.Fail("Could not start the export: see the plugin log.");
        }
    }

    private static readonly ShipWatch Watch = new();
    private static readonly System.Diagnostics.Stopwatch WatchClock = System.Diagnostics.Stopwatch.StartNew();
    private static double _nextWatch;

    /// <summary>On getting into a ship, shows which key exports it.</summary>
    private static void ShowKeyHint()
    {
        double now = WatchClock.Elapsed.TotalSeconds;
        if (_export == null || now < _nextWatch)
            return;
        _nextWatch = now + 0.25;
        // The pilot stays in control of the ship while looking through the spectator camera, so coming back from it
        // does not count as getting in again.
        if (!Watch.Entered(FindGrid(ControlledEntity()) ?? FindGrid(_camera?.ObservedEntity), now))
            return;
        Log.Write("Hint: in a ship, showing the export key");
        HintOverlay.Show(_export.Label);
    }

    /// <summary>The export thread: works through the queue, then ends.</summary>
    private static void Worker()
    {
        Keen.VRage.Library.Memory.BumpAllocator? allocator = null;
        WorkerPool? pool = null;
        try
        {
            allocator = Keen.VRage.Library.Memory.BumpAllocator.Instance;
            if (!allocator.Initialized)
                allocator.Initialize();
            pool = new WorkerPool();   // texture work in parallel; game reads stay on this thread
            while (Next() is { } job)
                Export(job, pool);
        }
        catch (Exception ex)
        {
            Log.Write($"Export thread failed: {ex}");
            while (Next() is { } job)
                job.Progress.Fail("Export failed: see the plugin log.");
        }
        finally
        {
            pool?.Dispose();
            try { allocator?.Dispose(); }
            catch (Exception ex) { Log.Write($"Export: allocator release failed: {ex.Message}"); }
            Log.Flush();
        }
    }

    /// <summary>The next queued job, or null (and the worker counts as stopped) when the queue is empty.</summary>
    private static Job? Next()
    {
        lock (Jobs)
        {
            if (Jobs.Count > 0)
                return Jobs.Dequeue();
            _workerRunning = false;
            return null;
        }
    }

    /// <summary>
    /// One ship, step by step. Only reading the models and writing the textures and the OBJ are essential; the armor,
    /// each .glb, the shots and the website folder only warn when they fail, so the rest still gets written.
    /// </summary>
    private static void Export(Job job, WorkerPool pool)
    {
        ShipSnapshot snapshot = job.Snapshot;
        ExportProgress p = job.Progress;
        p.Begin();
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            p.Start(ExportStep.Models);
            ShipModel model = ModelLoader.Build(snapshot, p.Reporter(ExportStep.Models));
            p.Finish(ExportStep.Models, $"{model.Meshes.Count} models");

            string folder = ExportFolder(snapshot.Name);
            p.Start(ExportStep.Textures);
            MaterialBuilder.Result mats = MaterialBuilder.Build(model, MaterialSource.Get, folder, TextureSize, Log.Write, pool,
                p.Reporter(ExportStep.Textures));
            Log.Write($"Export: {mats.Materials} materials, {mats.Textures} textures written, {mats.Missing} without textures");
            if (mats.Missing > 0)
                p.Warn(ExportStep.Textures, $"{mats.Missing} materials grey");
            p.Finish(ExportStep.Textures, $"{mats.Materials} materials");

            WriteArmor(job, model, folder, pool);
            model.Reorient(snapshot.Frame);   // blocks and hull alike: cockpit forward = +Z, up = +Y

            p.Start(ExportStep.Obj);
            TextureDedupe.Result dedupe = TextureDedupe.Run(model, folder);
            if (dedupe.MaterialsMerged > 0)
                Log.Write($"Export: {dedupe.MaterialsMerged} identical materials merged, {dedupe.FilesDeleted} duplicate textures " +
                    $"dropped ({dedupe.BytesSaved / 1024} KB)");
            string path = Path.Combine(folder, FileName(snapshot.Name) + ".obj");
            int triangles = ObjWriter.Write(model, path);
            Log.Write($"Export: wrote {path} ({model.Placements.Count} blocks, {triangles} triangles, {clock.ElapsedMilliseconds} ms)");
            p.Finish(ExportStep.Obj, $"{triangles:N0} triangles");

            List<string> glbs = WriteGlbs(p, model, folder, snapshot.Name, pool);
            ShotsAndWeb(p, folder, snapshot, glbs);
            Log.Write($"Export: '{snapshot.Name}' done in {clock.ElapsedMilliseconds} ms");
            p.Complete($"Saved to Documents\\SE2ShipExport\\{Path.GetFileName(folder)}");
        }
        catch (Exception ex)
        {
            Log.Write($"Export failed: {ex}");
            Settle(pool);
            p.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Log.Flush();
        }
    }

    /// <summary>The armor hull into the model. A failure only warns: the blocks are still exported.</summary>
    private static void WriteArmor(Job job, ShipModel model, string folder, WorkerPool pool)
    {
        ExportProgress p = job.Progress;
        p.Start(ExportStep.Armor);
        if (job.Armor is not { Count: > 0 } armor)
        {
            p.Finish(ExportStep.Armor, job.Armor == null ? "off" : "no armor");
            return;
        }
        try
        {
            var (sides, meshes, materials) = ArmorReader.Prepare(armor);
            ArmorBuilder.Result hull = ArmorBuilder.Build(model, sides, meshes, materials, folder, ArmorTextureSize, Log.Write,
                pool, p.Reporter(ExportStep.Armor));
            Log.Write($"Export: armor - {hull.Sides} sides in {hull.Groups} groups, {hull.Triangles} triangles, " +
                $"{hull.Textures} textures, {hull.MissingSides} sides without a mesh");
            p.Finish(ExportStep.Armor, $"{hull.Sides:N0} sides");
        }
        catch (Exception ex)
        {
            Log.Write($"Export: armor failed, exporting the blocks only: {ex}");
            Settle(pool);
            p.Warn(ExportStep.Armor, "failed: blocks only");
        }
    }

    /// <summary>
    /// The glTF files: full detail, and a light one (the game's LOD1, smaller textures) for phones. Each on its
    /// own: a failure costs only that file. Returns the files written, full one first.
    /// </summary>
    private static List<string> WriteGlbs(ExportProgress p, ShipModel model, string folder, string shipName, WorkerPool pool)
    {
        var glbs = new List<string>();
        foreach (var (suffix, step, options) in new[]
        {
            ("", ExportStep.Glb, new GlbWriter.Options(Web: false, MaxTextureSize: 1024, ArmorTextureSize: 2048)),
            ("_web", ExportStep.WebGlb, new GlbWriter.Options(Web: true, MaxTextureSize: 512, ArmorTextureSize: 1024, Quality: 80)),
        })
        {
            p.Start(step);
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string glb = Path.Combine(folder, FileName(shipName) + suffix + ".glb");
                GlbWriter.Result r = GlbWriter.Write(model, folder, glb, options, pool, p.Reporter(step));
                Log.Write($"Export: wrote {Path.GetFileName(glb)} ({r.Bytes / 1024 / 1024.0:0.0} MB: {r.Triangles} triangles, " +
                    $"{r.Meshes} meshes for {r.Nodes - 1} parts, {r.Images} images {r.ImageBytes / 1024 / 1024.0:0.0} MB, {clock.ElapsedMilliseconds} ms)");
                p.Finish(step, $"{r.Bytes / 1024 / 1024.0:0.0} MB");
                glbs.Add(glb);
            }
            catch (Exception ex)
            {
                Log.Write($"Export: .glb{suffix} failed: {ex}");
                Settle(pool);
                p.Warn(step, "failed");
            }
        }
        return glbs;
    }

    /// <summary>After a failed step: let the pool's queued work finish before the next step starts.</summary>
    private static void Settle(WorkerPool pool)
    {
        try { pool.WaitAll(); }
        catch { /* those jobs belong to the step that failed */ }
    }

    /// <summary>
    /// Renders the shots and blueprint (shots\) with a hidden browser, then writes the website folder (web\). Both
    /// only warn on failure: the models are already saved. Needs the full .glb (the first one written).
    /// </summary>
    private static void ShotsAndWeb(ExportProgress p, string folder, ShipSnapshot snapshot, List<string> glbs)
    {
        string assets = Path.Combine(Path.GetDirectoryName(typeof(ExportController).Assembly.Location) ?? ".", "web");
        p.Start(ExportStep.Shots);
        string shots = Path.Combine(folder, "shots");
        if (glbs.Count == 0)
            p.Warn(ExportStep.Shots, "no .glb");
        else
        {
            try
            {
                ShotRenderer.Result r = ShotRenderer.Render(assets, glbs[0], shots,
                    BlueprintSettings.For(snapshot.Name, snapshot.Blocks.Count - snapshot.Subparts + snapshot.ArmorBlocks,
                        Path.Combine(Path.GetDirectoryName(folder) ?? folder, BlueprintSettings.FileName), Log.Write),
                    TimeSpan.FromMinutes(4), p.Reporter(ExportStep.Shots), Log.Write);
                Log.Write($"Export: {r.Shots} shots in {r.Time.TotalSeconds:0.0} s{(r.Error != null ? $" - {r.Error}" : "")}");
                if (r.Error != null)
                    p.Warn(ExportStep.Shots, r.Shots > 0 ? $"{r.Shots} images, then: {r.Error}" : r.Error);
                p.Finish(ExportStep.Shots, r.Error == null ? $"{r.Shots} images" : "");
            }
            catch (Exception ex)
            {
                Log.Write($"Export: shots failed: {ex}");
                p.Warn(ExportStep.Shots, "failed");
            }
        }

        p.Start(ExportStep.Web);
        if (glbs.Count == 0)
        {
            p.Warn(ExportStep.Web, "no .glb");
            return;
        }
        try
        {
            string web = WebPackage.Write(assets, folder, snapshot.Name, glbs, Path.Combine(shots, "poster.jpg"));
            Log.Write($"Export: website folder {web}");
            p.Finish(ExportStep.Web, "web\\index.html");
        }
        catch (Exception ex)
        {
            Log.Write($"Export: website folder failed: {ex}");
            p.Warn(ExportStep.Web, "failed");
        }
    }

    /// <summary>What the local player controls: their seat while they sit in a cockpit.</summary>
    private static Entity? ControlledEntity() =>
        Sessions.Client?.Get<SpectatingModesSessionComponent>()?.LocalPlayerController?.GetBottomControllable()?.Entity;

    /// <summary>The grid a block or seated character belongs to (blocks are children of their grid).</summary>
    private static Entity? FindGrid(Entity? e)
    {
        for (int i = 0; e != null && i < 8; i++, e = e.TryGet<HierarchyComponent>()?.Parent)
            if (e.TryGet<CubeGridComponent>() != null)
                return e;
        return null;
    }

    /// <summary>Largest texture side written: the nearest mip level not above it (game textures go to 4096).</summary>
    private const int TextureSize = 1024;

    /// <summary>Largest armor pattern texture side: one full repeat of the tile pattern (2x2 tiles).</summary>
    private const int ArmorTextureSize = 2048;

    /// <summary>Documents\SE2ShipExport\&lt;ship&gt;_&lt;time&gt;\ - a new folder per export, never overwriting one.</summary>
    private static string ExportFolder(string shipName)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SE2ShipExport");
        string baseName = $"{FileName(shipName)}_{DateTime.Now:yyyyMMdd_HHmmss}";
        string folder = Path.Combine(root, baseName);
        for (int i = 2; Directory.Exists(folder); i++)
            folder = Path.Combine(root, $"{baseName}_{i}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string FileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Length > 0 ? name : "Ship";
    }
}
