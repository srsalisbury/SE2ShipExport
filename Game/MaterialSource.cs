using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// A game material (its definition Guid, from the model's MaterialAssignments) to its texture files: the
/// PBRMaterialDefinition's colour-metal and extensions textures, read as raw DDS bytes. Background thread:
/// read-only lookups of loaded definitions and content files.
/// </summary>
internal static class MaterialSource
{
    public static MaterialTextures? Get(string key)
    {
        if (!Guid.TryParse(LightGlow.Parse(key, out var glow), out Guid id))
            return null;
        DefinitionManager definitions = Singleton<DefinitionManager>.Instance;
        if (!definitions.TryGetDefinition<PBRMaterialDefinition>(id, out PBRMaterialDefinition? def))
        {
            string kind = definitions.TryGetDefinition(id, out Definition? other) ? other.GetType().Name : "no definition";
            Log.Write($"Export: material {id} is not a PBR material ({kind}): exported grey");
            return null;
        }
        return FromDefinition(def, "material_" + key[..8], withNormalRoughness: true) with { Glow = glow };
    }

    /// <summary>A PBR material's colour-metal and extensions textures (also used for armor's parallax materials).</summary>
    public static MaterialTextures FromDefinition(PBRMaterialDefinition def, string fallbackName, bool withNormalRoughness = false)
    {
        ContentCache cache = Singleton<FileSystem>.Instance.ContentCache;
        byte[]? cm = null, ext = null, nr = null;
        string? name = null;
        if (def.ColorMetalTexture is { } cmHandle)
            cm = Read(cache, cmHandle, out name);
        if (def.ExtensionsTexture is { } extHandle)
            ext = Read(cache, extHandle, out _);
        byte[]? displacement = null;
        if (withNormalRoughness && def is PBRParallaxMaterialDefinition parallax && parallax.DisplacementTexture is { } dHandle)
            displacement = Read(cache, dHandle, out _);
        if (withNormalRoughness && def.NormalRoughnessTexture is { } nrHandle)
            nr = Read(cache, nrHandle, out _);
        if (cm == null)
            Log.Write($"Export: material {fallbackName} has no readable colour texture: exported grey");
        if (name != null && name.EndsWith("_cm", StringComparison.OrdinalIgnoreCase))
            name = name[..^3];
        return new MaterialTextures(name ?? fallbackName, cm, ext, nr, displacement);
    }

    private static byte[]? Read(ContentCache cache, ResourceHandle handle, out string? name)
    {
        name = null;
        if (!cache.TryTranslateResourceHandle(handle, out FileHandle file))
            return null;
        name = Path.GetFileNameWithoutExtension(file.Path);
        return ModelLoader.ReadAll(file);
    }
}
