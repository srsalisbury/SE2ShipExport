using System.Diagnostics;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// Exports one copied ship, step by step (<see cref="ExportStep"/>). Reading the models and writing the textures and the
/// OBJ are essential; the armor, each .glb and the pictures only warn when they fail, so the rest still gets written.
/// Export thread.
/// </summary>
internal sealed class ExportPipeline(ExportJob job, WorkerPool pool)
{
    private readonly ShipSnapshot _snapshot = job.Snapshot;
    private readonly ExportProgress _progress = job.Progress;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public void Run()
    {
        _progress.Begin();
        try
        {
            ShipModel model = ReadModels();
            string folder = ExportFolder.Create(_snapshot.Name);
            WriteTextures(model, folder);
            AddArmor(model, folder);
            model.Reorient(_snapshot.Frame);   // blocks and hull alike: cockpit forward = +Z, up = +Y
            WriteObj(model, folder);
            List<string> glbs = WriteGlbs(model, folder);
            Log.Write($"Export: '{_snapshot.Name}' models saved in {_clock.ElapsedMilliseconds} ms");
            PictureQueue.Add(new SavedExport(folder, _snapshot.Name, _snapshot.BlockCount, glbs, _progress));
        }
        catch (Exception ex)
        {
            Log.Write($"Export failed: {ex}");
            LetPoolFinish();
            _progress.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            job.Armor?.Dispose();
            Log.Flush();
        }
    }

    private ShipModel ReadModels()
    {
        _progress.Start(ExportStep.Models);
        var (model, unreadable) = ModelLoader.Load(_snapshot, _progress.Reporter(ExportStep.Models));
        if (unreadable > 0)
            _progress.Warn(ExportStep.Models, $"{unreadable} models unreadable");
        _progress.Finish(ExportStep.Models, $"{model.Meshes.Count} models");
        return model;
    }

    private void WriteTextures(ShipModel model, string folder)
    {
        _progress.Start(ExportStep.Textures);
        MaterialBuilder.Result result = MaterialBuilder.Build(model, MaterialSource.Get, folder, TextureLimits.BlockSize, Log.Write,
            pool, _progress.Reporter(ExportStep.Textures));
        Log.Write($"Export: {result.Materials} materials, {result.Textures} textures written, {result.Missing} without textures");
        if (result.Missing > 0)
            _progress.Warn(ExportStep.Textures, $"{result.Missing} materials grey");
        _progress.Finish(ExportStep.Textures, $"{result.Materials} materials");
    }

    private void AddArmor(ShipModel model, string folder)
    {
        bool done = OptionalStep.Run(_progress, ExportStep.Armor, "failed: blocks only", () =>
        {
            if (job.Armor is not { } armor)
            {
                if (Hooks.Armor.On)   // the log has the reason since the key press
                    _progress.Warn(ExportStep.Armor, "not readable: blocks only");
                return "off";
            }
            if (armor.IsEmpty)
                return "no armor";
            var source = new ArmorSource(armor.ReadVisibleSides());
            ArmorBuilder.Result hull = ArmorBuilder.Build(model, source.Sides, source.Mesh, source.Material, folder, TextureLimits.ArmorPatternSize,
                Log.Write, pool, _progress.Reporter(ExportStep.Armor));
            Log.Write($"Export: armor - {hull.Sides} sides in {hull.Looks} looks, {hull.Triangles} triangles, " +
                $"{hull.Textures} textures, {hull.MissingSides} sides without a mesh");
            return $"{hull.Sides:N0} sides";
        });
        if (!done)
            LetPoolFinish();
    }

    private void WriteObj(ShipModel model, string folder)
    {
        _progress.Start(ExportStep.Obj);
        TextureDedupe.Result dedupe = TextureDedupe.Run(model, folder);
        if (dedupe.MaterialsMerged > 0)
            Log.Write($"Export: {dedupe.MaterialsMerged} identical materials merged, {dedupe.FilesDeleted} duplicate textures " +
                $"dropped ({dedupe.BytesSaved / 1024} KB)");
        string path = Path.Combine(folder, ExportFolder.FileName(_snapshot.Name) + ".obj");
        int triangles = ObjWriter.Write(model, path, pool);
        Log.Write($"Export: wrote {path} ({model.Placements.Count} blocks, {triangles} triangles, {_clock.ElapsedMilliseconds} ms)");
        _progress.Finish(ExportStep.Obj, $"{triangles:N0} triangles");
    }

    /// <summary>
    /// The glTF files: full detail, and a light one (the game's LOD1, smaller textures) for phones. Each on its
    /// own: a failure costs only that file. Returns the files written, full one first.
    /// </summary>
    private List<string> WriteGlbs(ShipModel model, string folder)
    {
        var written = new List<string>();
        WriteGlb(ExportStep.Glb, suffix: "", web: false);
        WriteGlb(ExportStep.WebGlb, suffix: "_web", web: true);
        return written;

        void WriteGlb(ExportStep step, string suffix, bool web)
        {
            string path = Path.Combine(folder, ExportFolder.FileName(_snapshot.Name) + suffix + ".glb");
            bool done = OptionalStep.Run(_progress, step, "failed", () =>
            {
                var clock = Stopwatch.StartNew();
                GlbWriter.Result result = GlbWriter.Write(model, path, web, pool);
                Log.Write($"Export: wrote {Path.GetFileName(path)} ({Megabytes(result.Bytes)}: {result.Triangles} triangles, " +
                    $"{result.Meshes} meshes for {result.Nodes - 1} parts, {result.Images} images {Megabytes(result.ImageBytes)}, " +
                    $"{clock.ElapsedMilliseconds} ms)");
                if (result.MeshErrors.Count > 0)
                {
                    Log.Write($"Export: {result.MeshErrors.Count} broken meshes left out of it, such as {result.MeshErrors[0]}");
                    _progress.Warn(step, $"{result.MeshErrors.Count} models left out");
                }
                return Megabytes(result.Bytes);
            });
            if (done)
                written.Add(path);
            else
                LetPoolFinish();
        }
    }

    /// <summary>After a failed step: lets its queued work finish before the next step starts.</summary>
    private void LetPoolFinish()
    {
        try { pool.WaitAll(); }
        catch { /* those jobs belong to the step that failed */ }
    }

    private static string Megabytes(long bytes) => $"{bytes / 1024 / 1024.0:0.0} MB";
}
