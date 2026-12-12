using System.Collections;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Armors;
using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Armor.Data;
using Keen.VRage.Game.Armor.Definitions;
using Keen.VRage.Game.Client.Armor.Systems;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using NVector2 = System.Numerics.Vector2;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;

namespace SE2ShipExport.Game;

/// <summary>One visible armor side as the game hands it out (engine thread copy; definitions are immutable).</summary>
internal sealed record ArmorSideRaw(ResourceHandle Side, NodePlace Place, Vector3I Offset, IntegerOrientation Rotation,
    ColorHSV Color, ArmorSkinDefinition? Skin, bool LockedUvs);

/// <summary>
/// Reads a grid's armor hull: the per-sector geometry the armor collector keeps (private _sectorData), run
/// through the renderer's own visible-side pass (ArmorRenderSector.ProcessGeometry), copied to plain records.
/// Then, on a background thread, side meshes (.armside) and tiling materials for <see cref="ArmorBuilder"/>.
/// </summary>
internal static class ArmorReader
{
    /// <summary>ArmorCollectorComponent._sectorData and SectorData.GeometryData, bound by Hooks.</summary>
    public static FieldInfo? SectorDataField, GeometryField;

    /// <summary>Engine thread (client scene): every visible armor side of the grid, or null with a reason.</summary>
    public static List<ArmorSideRaw>? Collect(Entity grid, out string status)
    {
        if (grid.TryGet<ArmorCollectorComponent>() is not { } collector)
        {
            status = "the grid has no armor collector on the client";
            return null;
        }
        if (SectorDataField?.GetValue(collector) is not IDictionary sectors || GeometryField == null)
        {
            status = "armor sector data not readable";
            return null;
        }
        var sides = new List<ArmorSideRaw>();
        int sectorCount = 0;
        foreach (object? sector in sectors.Values)
        {
            if (sector == null || GeometryField.GetValue(sector) is not ArmorSectorGeometryData geometry || geometry.IsEmpty)
                continue;
            sectorCount++;
            geometry.Pin();   // keeps the sector's buffers alive while we read them
            try
            {
                using IArmorSector.ProcessedArmorGeometry processed = ArmorRenderSector.ProcessGeometry(geometry, isRemovingInvisibleSides: true);
                foreach (var (id, infos) in processed.SideNodes)
                    foreach (IArmorSector.SideNodeInfo info in infos)
                        sides.Add(new ArmorSideRaw(id.Side, id.NodePlace, info.Offset, info.Rotation, info.ColoringHSV,
                            info.Skin, info.LockedUVs == TextureCoordinateLock.UV));
            }
            finally
            {
                geometry.Unpin();
            }
        }
        status = $"{sides.Count} visible sides in {sectorCount} sectors";
        return sides;
    }

    /// <summary>
    /// Background thread: plain sides plus the mesh and material sources for ArmorBuilder. Loads each side
    /// file once (its material variant decides the skin's material).
    /// </summary>
    public static (List<ArmorSide> Sides, Func<string, ArmorMeshData?> Meshes, Func<string, TilingMaterial?> Materials)
        Prepare(List<ArmorSideRaw> raw)
    {
        ContentCache cache = Singleton<FileSystem>.Instance.ContentCache;
        var files = new Dictionary<ResourceHandle, ArmorBlockSide?>();
        var placesByKey = new Dictionary<string, (ResourceHandle Side, NodePlace Place)>(StringComparer.Ordinal);
        var materialKeys = new Dictionary<TilingArmorMaterialDefinition, string>(ReferenceEqualityComparer.Instance);
        int failed = 0;

        ArmorBlockSide? FileOf(ResourceHandle h)
        {
            if (files.TryGetValue(h, out ArmorBlockSide? f))
                return f;
            try
            {
                f = cache.TryTranslateResourceHandle(h, out FileHandle file)
                    ? ArmorBlockSide.Load(new MemoryStream(ModelLoader.ReadAll(file)), file.Path)   // in memory, see ModelLoader
                    : null;
            }
            catch (Exception ex)
            {
                if (failed++ < 5)
                    Log.Write($"Export: armor side {h} unreadable: {(failed == 1 ? $"{ex} [thrown in {ex.TargetSite?.DeclaringType?.FullName}.{ex.TargetSite?.Name}]" : ex.Message)}");
                f = null;
            }
            return files[h] = f;
        }

        var sides = new List<ArmorSide>(raw.Count);
        foreach (ArmorSideRaw r in raw)
        {
            string meshKey = $"{r.Side}|{r.Place.Position}|{r.Place.SizeMultiplier}";
            placesByKey[meshKey] = (r.Side, r.Place);
            ArmorBlockSide? file = FileOf(r.Side);
            TilingArmorMaterialDefinition? material = null;
            if (r.Skin != null)
                material = file?.SideMaterialVariant is { } variant && r.Skin.SideMaterials.TryGetValue(variant, out var m)
                    ? m : r.Skin.DefaultMaterial;
            string materialKey = "";
            if (material != null && !materialKeys.TryGetValue(material, out materialKey!))
                materialKeys[material] = materialKey = "tiling" + materialKeys.Count;
            var offset = new NVector3(r.Offset.X, r.Offset.Y, r.Offset.Z);
            sides.Add(new ArmorSide(meshKey, ArmorBuilder.SideTransform((int)r.Rotation.Forward, (int)r.Rotation.Up, offset),
                new NVector4(r.Color.Values.X, r.Color.Values.Y, r.Color.Values.Z, r.Color.Values.W), materialKey, r.LockedUvs));
        }

        ArmorMeshData? Mesh(string key)
        {
            if (!placesByKey.TryGetValue(key, out var at) || FileOf(at.Side) is not { } file
                || !file.Nodes.TryGetValue(at.Place, out ArmorBlockSideNode node) || node.LODs.IsDefaultOrEmpty)
                return null;
            ArmorBlockSideMesh lod = node.LODs[0];
            int n = lod.Vertices.Length;
            var positions = new NVector3[n];
            var normals = new NVector3[n];
            var uvs = new NVector2[n];
            for (int i = 0; i < n; i++)
            {
                VertexFormatArmor v = lod.Vertices[i];
                Vector4 p = v.Position.ToVector4();
                positions[i] = new NVector3(p.X, p.Y, p.Z);
                // Not four bytes: two 16-bit halves (x with z's sign, y), see ArmorBuilder.UnpackNormal.
                normals[i] = ArmorBuilder.UnpackNormal(v.Normal.PackedValue);
                Vector2 t = v.TexCoord.ToVector2();
                uvs[i] = new NVector2(t.X, t.Y);
            }
            return new ArmorMeshData(positions, normals, uvs, lod.Indices.ToArray());
        }

        var byKey = materialKeys.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal);
        TilingMaterial? Material(string key)
        {
            if (!byKey.TryGetValue(key, out TilingArmorMaterialDefinition? def))
                return null;
            MaterialTextures[] instances = def.MaterialInstances
                .Select((m, i) => MaterialSource.FromDefinition(m, $"{key}_{i}", withNormalRoughness: true)).ToArray();
            (int, int)[] tiles = def.Tiles.Select(t => (t.MaterialIndex, (int)t.Transform)).ToArray();
            string name = instances.Length > 0 ? instances[0].Name : key;
            return new TilingMaterial(name, instances, tiles, def.TilesCount.X, def.TilesCount.Y, def.TileSize.X, def.TileSize.Y);
        }

        return (sides, Mesh, Material);
    }
}
