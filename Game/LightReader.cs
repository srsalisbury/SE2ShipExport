using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.Shared.Render.Lights;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.Point;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.Spot;
using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.DCS.Components;
using SE2Core;
using NVector3 = System.Numerics.Vector3;

namespace SE2ShipExport.Game;

/// <summary>A light block as the player set it, in the game's units.</summary>
/// <param name="Srgb">The light colour (sRGB, 0-1), as the glowing parts show it.</param>
/// <param name="Linear">The light colour (linear), for the light itself.</param>
/// <param name="SpotAngle">Null for a light that shines all around.</param>
/// <param name="GlowParts">Mesh part name to its glow material Guid (the parts the game swaps while the light is on).</param>
internal sealed record LightSettings(NVector3 Srgb, NVector3 Linear, float Brightness, float RangeMultiplier, float? SpotAngle,
    bool IsOn, IReadOnlyDictionary<string, string> GlowParts)
{
    /// <summary>Mesh part name to the material key that glows in the light's colour.</summary>
    public IEnumerable<KeyValuePair<string, string>> GlowingMaterials() =>
        GlowParts.Select(part => KeyValuePair.Create(part.Key, LightGlow.Key(part.Value, Srgb)));
}

/// <summary>
/// Reads a light block. The light's colour and brightness are on its LightComponent
/// (SpotLightComponent / PointLightComponent); while the block works, the client's BlockMaterialSwapperComponent
/// swaps the glowing parts to PBREmissive materials tinted with that colour (ColoringMaterialSwapperComponent),
/// and the LightRenderComponent has a light in the scene. Damage, flicker and blink are ignored. Client scene thread.
/// </summary>
internal static class LightReader
{
    /// <summary>Null when the block has no light.</summary>
    public static LightSettings? Read(Entity block)
    {
        LightComponent? light = (LightComponent?)block.TryGet<SpotLightComponent>() ?? block.TryGet<PointLightComponent>();
        if (light == null)
            return null;
        bool isOn = true;
        var glowParts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Component component in block.Components)
        {
            // The client's light is there only while the block works. Unreadable: assume it does.
            if (component is LightRenderComponent render && Bind.ReadAs<bool?>(render, "HasLight") is { } hasLight)
                isOn = hasLight;
            if (component is BlockMaterialSwapperComponent swapper
                && Bind.ReadAs<BlockMaterialSwapperDefinition>(swapper, "_definition") is { } definition)
                foreach (var (part, material) in definition.WorkingReplacementsMeshParts)
                    if (material is PBREmissiveMaterialDefinition)
                        glowParts[part.ToString()] = material.Guid.ToString();
        }
        var linear = light.LightColor;
        var srgb = linear.ToSRGB();   // bytes
        return new LightSettings(new NVector3(srgb.R, srgb.G, srgb.B) / 255f, new NVector3(linear.R, linear.G, linear.B),
            light.LightBrightness, light.Definition.FalloffRangeMultiplier, (light as SpotLightComponent)?.Definition.OuterAngle, isOn, glowParts);
    }
}
