using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.WorldObjects.Spectators;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>Which ship the player is in. Client scene thread.</summary>
internal static class Pilot
{
    /// <summary>A block is a child of its grid, a seated character of its seat: never more levels than this.</summary>
    private const int DeepestChild = 8;

    /// <summary>The client's camera system. It is not a session component, so a hook sets it when the camera changes.</summary>
    public static CameraSystemComponent? Camera { get; set; }

    /// <summary>The ship to export: the one the camera follows, else the one the player controls.</summary>
    public static Entity? ObservedShip() => Seats().Select(GridOf).FirstOrDefault(grid => grid != null);

    /// <summary>
    /// The ship the player flies. They stay in control of it while looking through the spectator camera, so coming back
    /// from that does not count as getting in again.
    /// </summary>
    public static Entity? ControlledShip() => GridOf(Controlled) ?? GridOf(Camera?.ObservedEntity);

    /// <summary>What may be the player's seat, or a character in it, most likely first.</summary>
    public static Entity?[] Seats() => [Camera?.ObservedEntity, Controlled];

    /// <summary>For the log: what the game says the player is doing.</summary>
    public static string Describe() => $"camera system: {(Camera == null ? "none" : "yes")}, " +
        $"observed: {Camera?.ObservedEntity?.DebugName ?? "none"}, controlled: {Controlled?.DebugName ?? "none"}";

    /// <summary>What the local player controls: their seat while they sit in a cockpit.</summary>
    private static Entity? Controlled =>
        Sessions.Client?.Get<SpectatingModesSessionComponent>()?.LocalPlayerController?.GetBottomControllable()?.Entity;

    /// <summary>The grid an entity is part of, or null.</summary>
    private static Entity? GridOf(Entity? entity)
    {
        for (int level = 0; entity != null && level < DeepestChild; level++, entity = entity.TryGet<HierarchyComponent>()?.Parent)
            if (entity.TryGet<CubeGridComponent>() != null)
                return entity;
        return null;
    }
}
