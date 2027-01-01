using System.Collections;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Armors;
using Keen.VRage.Core.Render;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Armor.Data;
using Keen.VRage.Game.Armor.Definitions;
using Keen.VRage.Game.Client.Armor.Systems;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;

namespace SE2ShipExport.Game;

/// <summary>One visible armor side as the game hands it out (definitions are immutable).</summary>
/// <param name="Side">The side's mesh file.</param>
/// <param name="Place">Which of the meshes in that file.</param>
/// <param name="Offset">In half cells.</param>
internal sealed record VisibleSide(ResourceHandle Side, NodePlace Place, Vector3I Offset, IntegerOrientation Rotation,
    ColorHSV Color, ArmorSkinDefinition? Skin, bool HasLockedTexture);

/// <summary>
/// A ship's armor hull as it was when the export started: the geometry the game's armor collector keeps per grid sector,
/// pinned so the game doesn't free it before the export thread has read it. Dispose unpins it.
/// </summary>
internal sealed class ArmorCapture : IDisposable
{
    /// <summary>ArmorCollectorComponent._sectorData and SectorData.GeometryData, private in the game; bound by Hooks.</summary>
    public static FieldInfo? SectorDataField, GeometryField;

    private readonly List<ArmorSectorGeometryData> _sectors = [];

    public bool IsEmpty => _sectors.Count == 0;

    /// <summary>
    /// Client scene thread: holds on to the grid's armor as it is now, or null when it can't be read. Costs next to nothing: the
    /// game replaces a sector's geometry when the hull changes and never edits it, and its own jobs pin it the same way.
    /// </summary>
    public static ArmorCapture? Of(Entity grid, out string status)
    {
        if (grid.TryGet<ArmorCollectorComponent>() is not { } collector)
        {
            status = "none (the grid has no armor collector on the client)";
            return new ArmorCapture();
        }
        if (SectorDataField?.GetValue(collector) is not IDictionary sectors || GeometryField == null)
        {
            status = "armor sector data not readable";
            return null;
        }
        var capture = new ArmorCapture();
        try
        {
            foreach (object? sector in sectors.Values)
                if (sector != null && GeometryField.GetValue(sector) is ArmorSectorGeometryData { IsEmpty: false } geometry)
                {
                    geometry.Pin();
                    capture._sectors.Add(geometry);
                }
        }
        catch
        {
            capture.Dispose();   // or the sectors pinned so far would never be freed
            throw;
        }
        status = $"{capture._sectors.Count} sectors";
        return capture;
    }

    /// <summary>Export thread: the sides that can be seen, worked out by the renderer's own code.</summary>
    public List<VisibleSide> ReadVisibleSides()
    {
        var sides = new List<VisibleSide>();
        foreach (ArmorSectorGeometryData geometry in _sectors)
        {
            using IArmorSector.ProcessedArmorGeometry processed = ArmorRenderSector.ProcessGeometry(geometry, isRemovingInvisibleSides: true);
            foreach (var (mesh, copies) in processed.SideNodes)
                foreach (IArmorSector.SideNodeInfo copy in copies)
                    sides.Add(new VisibleSide(mesh.Side, mesh.NodePlace, copy.Offset, copy.Rotation, copy.ColoringHSV, copy.Skin,
                        copy.LockedUVs == TextureCoordinateLock.UV));
        }
        return sides;
    }

    public void Dispose()
    {
        foreach (ArmorSectorGeometryData geometry in _sectors)
            geometry.Unpin();
        _sectors.Clear();
    }
}
