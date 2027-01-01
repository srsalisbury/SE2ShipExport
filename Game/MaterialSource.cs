using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.ContentCache;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// Finds the texture files of a game material and reads them as raw DDS bytes. Export thread: read-only lookups of loaded
/// definitions and content files.
/// </summary>
internal static class MaterialSource
{
    private const string ColorMetalSuffix = "_cm";

    /// <param name="materialKey">
    /// The material definition's Guid, from the model's MaterialAssignments, or a glowing one's (<see cref="LightGlow.Key"/>).
    /// </param>
    /// <returns>Null when the game has no such PBR material: it is exported grey.</returns>
    public static MaterialTextures? Get(string materialKey)
    {
        if (!Guid.TryParse(LightGlow.Parse(materialKey, out var glow), out Guid id))
            return null;
        DefinitionManager definitions = Singleton<DefinitionManager>.Instance;
        if (definitions.TryGetDefinition<PBRMaterialDefinition>(id, out PBRMaterialDefinition? material))
            return TexturesOf(material, "material_" + materialKey[..8]) with { Glow = glow };
        string kind = definitions.TryGetDefinition(id, out Definition? other) ? other.GetType().Name : "no definition";
        Log.Write($"Export: material {id} is not a PBR material ({kind}): exported grey");
        return null;
    }

    /// <summary>A block's or an armor tile's textures.</summary>
    /// <param name="fallbackName">For a material without a colour texture to name it after.</param>
    public static MaterialTextures TexturesOf(PBRMaterialDefinition material, string fallbackName)
    {
        byte[]? colorMetal = Read(material.ColorMetalTexture, out string? name);
        if (colorMetal == null)
            Log.Write($"Export: material {fallbackName} has no readable colour texture: exported grey");
        if (name?.EndsWith(ColorMetalSuffix, StringComparison.OrdinalIgnoreCase) == true)
            name = name[..^ColorMetalSuffix.Length];
        return new MaterialTextures(name ?? fallbackName, colorMetal, Read(material.ExtensionsTexture, out _),
            Read(material.NormalRoughnessTexture, out _), Read((material as PBRParallaxMaterialDefinition)?.DisplacementTexture, out _));
    }

    /// <param name="name">The file's name without extension, or null when the material has no such texture.</param>
    private static byte[]? Read(ResourceHandle? texture, out string? name)
    {
        name = null;
        if (texture is not { } handle || !Singleton<FileSystem>.Instance.ContentCache.TryTranslateResourceHandle(handle, out FileHandle file))
            return null;
        name = Path.GetFileNameWithoutExtension(file.Path);
        using Stream content = file.OpenRead();
        return Dds.ReadSmall(content, TextureLimits.BlockSize);   // enough for armor too: a tile is at most half its pattern
    }
}
