using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// The plugin's features and every game hook/member each one needs. SE2Core runs Declare() once the engine is
/// up, checks everything exists before patching anything, then patches only the features that are complete.
/// A game update that removes something switches off just the feature that needed it, with a log line.
/// Rules: targets as literals (typeof / "Full.Type.Name", "New|Old" method names), patch methods via nameof and
/// taking only the parameters they use, private members through f.NeedField/NeedMethod/NeedProperty, and
/// feature code outside hooks wrapped in feature.Run(...).
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Main = null!, Export = null!, Armor = null!, Progress = null!, Lights = null!, Construction = null!;

    public static void Declare()
    {
        Main = Feature.Define("ShipExport", f => { });
        // Shift+Minus in a cockpit: the ship's blocks to OBJ, glTF, shots and a website folder. The key is polled
        // every frame from the client scene's tick.
        Export = Feature.Define("Export ship (blocks)", f =>
        {
            // The camera system is not a session component: capture it when the camera changes.
            f.Postfix(typeof(Keen.Game2.Client.GameSystems.CameraSystems.CameraSystemComponent), "UpdateCameraControl",
                typeof(ExportController), nameof(ExportController.CapturePostfix));
            f.Postfix(typeof(Keen.VRage.DCS.Scenes.Scene), "Tick", typeof(ExportController), nameof(ExportController.TickPostfix));
            f.NeedMethod(typeof(Keen.VRage.Library.Filesystem.ContentCache.ContentCache), "TryTranslateResourceHandle");
            f.NeedMethod(typeof(Keen.VRage.Core.Model.Serialization.Binary.VRageBinaryModelReader), "ReadLOD");
        }, Main);
        // The armor hull: the armor collector's private per-sector geometry, run through the renderer's own
        // visible-side pass. Its own feature, so a game update that moves these only drops the hull.
        Armor = Feature.Define("Export armor", f =>
        {
            Type collector = typeof(Keen.Game2.Simulation.WorldObjects.CubeGrids.Armors.ArmorCollectorComponent);
            ArmorCapture.SectorDataField = f.NeedField(collector, "_sectorData");
            ArmorCapture.GeometryField = f.NeedField(collector.GetNestedType("SectorData", System.Reflection.BindingFlags.NonPublic), "GeometryData");
            f.NeedMethod(typeof(Keen.VRage.Game.Client.Armor.Systems.ArmorRenderSector), "ProcessGeometry");
        }, Export);
        // The export key hint and the progress cards on the right of the screen (Avalonia overlay, UI thread). Its own feature: if the
        // UI breaks after a game update, exports still work and report to the log only.
        Progress = Feature.Define("On-screen hint and progress", f => { }, Export);
        // Light blocks: glowing parts in the light's colour, and a glTF light each. Reads two private client
        // members (the material swapper's definition, the light renderer's HasLight); without them lights export
        // like any block.
        Lights = Feature.Define("Export lights", f =>
        {
            f.NeedField(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockMaterialSwapperComponent), "_definition");
            f.NeedProperty(typeof(Keen.Game2.Client.WorldObjects.Shared.Render.Lights.LightRenderComponent), "HasLight");
        }, Export);
        // Unfinished blocks in the game's construction colour; without it they keep their own paint.
        Construction = Feature.Define("Export construction colour", f =>
            f.NeedField(typeof(Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockRenderComponent), "_configuration"), Export);
    }
}
