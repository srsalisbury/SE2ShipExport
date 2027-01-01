using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.Game.Armor.Data;
using Keen.VRage.Game.Armor.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Utils;
using NVector2 = System.Numerics.Vector2;
using NVector3 = System.Numerics.Vector3;

namespace SE2ShipExport.Game;

/// <summary>
/// Turns the visible armor sides into plain data for <see cref="ArmorBuilder"/>: where each side goes, the side meshes
/// (.armside files, each read once) and the tiling materials of the armor skins. Export thread.
/// </summary>
internal sealed class ArmorSource
{
    private readonly ContentCache _content = Singleton<FileSystem>.Instance.ContentCache;
    private readonly Dictionary<ResourceHandle, ArmorBlockSide?> _files = [];
    private readonly Dictionary<string, VisibleSide> _sideByMeshKey = new(StringComparer.Ordinal);
    private readonly Dictionary<TilingArmorMaterialDefinition, string> _materialKeys = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, TilingArmorMaterialDefinition> _materialByKey = new(StringComparer.Ordinal);
    private readonly LimitedLog _unreadable = new(5);

    public ArmorSource(IEnumerable<VisibleSide> visibleSides) => Sides = visibleSides.Select(ToArmorSide).ToList();

    public IReadOnlyList<ArmorSide> Sides { get; }

    /// <summary>A side's full-detail mesh, or null when it can't be read.</summary>
    public ArmorMeshData? Mesh(string meshKey)
    {
        VisibleSide side = _sideByMeshKey[meshKey];
        if (FileOf(side.Side) is not { } file || !file.Nodes.TryGetValue(side.Place, out ArmorBlockSideNode node) || node.LODs.IsDefaultOrEmpty)
            return null;
        ArmorBlockSideMesh mesh = node.LODs[0];
        int count = mesh.Vertices.Length;
        var positions = new NVector3[count];
        var normals = new NVector3[count];
        var texCoords = new NVector2[count];
        for (int i = 0; i < count; i++)
        {
            VertexFormatArmor vertex = mesh.Vertices[i];
            var position = vertex.Position.ToVector4();
            positions[i] = new NVector3(position.X, position.Y, position.Z);
            normals[i] = GameVertexFormat.UnpackNormal(vertex.Normal.PackedValue);
            texCoords[i] = vertex.TexCoord.ToVector2().ToNumerics();
        }
        return new ArmorMeshData(positions, normals, texCoords, mesh.Indices.ToArray());
    }

    /// <summary>A skin's material: a pattern of tiles, each one of a few PBR materials, turned one of a few ways.</summary>
    public TilingMaterial? Material(string materialKey)
    {
        if (!_materialByKey.TryGetValue(materialKey, out TilingArmorMaterialDefinition? material))
            return null;
        MaterialTextures[] instances = material.MaterialInstances
            .Select((instance, number) => MaterialSource.TexturesOf(instance, $"{materialKey}_{number}")).ToArray();
        (int, int)[] tiles = material.Tiles.Select(tile => (tile.MaterialIndex, (int)tile.Transform)).ToArray();
        string name = instances.Length > 0 ? instances[0].Name : materialKey;
        return new TilingMaterial(name, instances, tiles, material.TilesCount.X, material.TilesCount.Y, material.TileSize.X, material.TileSize.Y);
    }

    private ArmorSide ToArmorSide(VisibleSide side)
    {
        string meshKey = $"{side.Side}|{side.Place.Position}|{side.Place.SizeMultiplier}";
        _sideByMeshKey[meshKey] = side;
        var offset = new NVector3(side.Offset.X, side.Offset.Y, side.Offset.Z);
        return new ArmorSide(meshKey, ArmorGeometry.SideTransform((int)side.Rotation.Forward, (int)side.Rotation.Up, offset),
            side.Color.ToPaint(), MaterialKeyOf(side), side.HasLockedTexture);
    }

    /// <summary>"" for a side without a skin, or whose skin has no material for it.</summary>
    private string MaterialKeyOf(VisibleSide side)
    {
        if (side.Skin is not { } skin)
            return "";
        // A side's file says which variant of the skin it wears (flat, slope...).
        TilingArmorMaterialDefinition? material =
            FileOf(side.Side)?.SideMaterialVariant is { } variant && skin.SideMaterials.TryGetValue(variant, out var forVariant)
                ? forVariant
                : skin.DefaultMaterial;
        if (material == null)
            return "";
        if (!_materialKeys.TryGetValue(material, out string? key))
        {
            _materialKeys[material] = key = "tiling" + _materialKeys.Count;
            _materialByKey[key] = material;
        }
        return key;
    }

    private ArmorBlockSide? FileOf(ResourceHandle side)
    {
        if (_files.TryGetValue(side, out ArmorBlockSide? loaded))
            return loaded;
        try
        {
            if (_content.TryTranslateResourceHandle(side, out FileHandle file))
                loaded = ArmorBlockSide.Load(new MemoryStream(file.ReadAllBytes()), file.Path);
        }
        catch (Exception ex)
        {
            _unreadable.Write($"Export: armor side {side} unreadable", ex);
        }
        return _files[side] = loaded;
    }
}
