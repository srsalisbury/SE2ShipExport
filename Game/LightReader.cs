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

/// <summary>A light block as the player set it: colour, brightness, cone, and the glowing parts the game recolours.</summary>
/// <param name="Srgb">The light colour (sRGB, 0-1), as the glowing parts show it.</param>
/// <param name="Linear">The light colour (linear), for the light itself.</param>
/// <param name="GlowParts">Mesh part name to its glow material Guid (the parts the game swaps while the light is on).</param>
internal sealed record LightRead(NVector3 Srgb, NVector3 Linear, float Brightness, float RangeMultiplier, float? SpotAngle,
    bool On, IReadOnlyDictionary<string, string> GlowParts);

/// <summary>
/// Reads a light block on the engine thread. The light's colour and brightness are on its LightComponent
/// (SpotLightComponent / PointLightComponent); while the block works, the client's BlockMaterialSwapperComponent
/// swaps the glowing parts to PBREmissive materials tinted with that colour (ColoringMaterialSwapperComponent),
/// and the LightRenderComponent has a light in the scene. Damage, flicker and blink are ignored.
/// </summary>
internal static class LightReader
{
    public static LightRead? Read(Entity block)
    {
        LightComponent? light = (LightComponent?)block.TryGet<SpotLightComponent>() ?? block.TryGet<PointLightComponent>();
        if (light == null)
            return null;
        var c = light.LightColor;
        var linear = new NVector3(c.R, c.G, c.B);
        var s = c.ToSRGB();
        var srgb = new NVector3(s.R / 255f, s.G / 255f, s.B / 255f);
        float? spot = light is SpotLightComponent sl ? sl.Definition.OuterAngle : null;

        bool on = true;
        var glow = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Component comp in block.Components)
        {
            // The client's light: present (HasLight) only while the block works. Unreadable: assume on.
            if (comp is LightRenderComponent render && Bind.ReadAs<bool?>(render, "HasLight") is { } has)
                on = has;
            if (comp is BlockMaterialSwapperComponent swapper
                && Bind.ReadAs<BlockMaterialSwapperDefinition>(swapper, "_definition") is { } def)
                foreach (var (part, material) in def.WorkingReplacementsMeshParts)
                    if (material is PBREmissiveMaterialDefinition)
                        glow[part.ToString()] = material.Guid.ToString();
        }
        return new LightRead(srgb, linear, light.LightBrightness, light.Definition.FalloffRangeMultiplier, spot, on, glow);
    }
}
