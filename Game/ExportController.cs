using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.VRage.Core.Input;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// The plugin's work in every frame, on the client scene's thread: watches the export key (Shift+Minus, rebindable, id
/// "export"), copies the ship out of the game a few milliseconds per frame (<see cref="ShipCopy"/>) and hands it to the
/// <see cref="ExportQueue"/>. Also shows which key it is when the player gets into a ship.
/// </summary>
internal static class ExportController
{
    /// <summary>Time per frame for copying a ship: Keen's guide allows plugins about 8 ms, and the game has to fit too.</summary>
    private static readonly TimeSpan CopyBudget = TimeSpan.FromMilliseconds(3);

    /// <summary>How often to look whether the player got into a ship.</summary>
    private const double WatchInterval = 0.25;   // seconds

    private static readonly Queue<ShipCopy> Copies = new();
    private static readonly ShipWatch Watch = new();
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double _nextWatch;
    private static Shortcut? _exportKey;

    /// <summary>Postfix on CameraSystemComponent.UpdateCameraControl (runs on camera changes): remembers the client's camera system.</summary>
    public static void CapturePostfix(CameraSystemComponent __instance) => Pilot.Camera = __instance;

    /// <summary>Postfix on Scene.Tick: the per-frame driver, client scene only.</summary>
    public static void TickPostfix(Scene __instance)
    {
        if (!ReferenceEquals(__instance, Sessions.Client?.Scene))
            return;
        Hooks.Export.Run(CheckExportKey);
        Hooks.Export.Run(ContinueCopying);
        Hooks.Progress.Run(ProgressWindow.EnsureStarted);
        Hooks.Progress.Run(ShowKeyHint);
    }

    private static void CheckExportKey()
    {
        _exportKey ??= Shortcut.Get("export", "Shift+Keyboard::OemMinus");
        IInputDevice? keyboard = ManualSingleton<InputDeviceManager>.Instance?.Keyboard;
        if (keyboard == null || !_exportKey.WasPressed(keyboard))
            return;
        if (Pilot.ObservedShip() is not { } grid)
        {
            Log.Write($"Export: sit in a ship's cockpit first ({Pilot.Describe()})");
            ExportBoard.Notice("SHIP EXPORT", "Sit in a ship's cockpit to export it.");
        }
        else if (ExportBoard.Active(grid) is { } already)
        {
            Log.Write("Export: this ship is already queued or exporting");
            already.Flash();
        }
        else if (ExportBoard.Waiting >= ExportBoard.MaxWaiting)
        {
            Log.Write("Export: queue full");
            ExportBoard.Notice("EXPORT QUEUE FULL", $"{ExportBoard.MaxWaiting} ships are waiting. Try again when one is done.");
        }
        else
            StartCopying(grid);
    }

    /// <summary>Takes what must be from this moment (the armor, which way the seat faces) and queues the rest for copying.</summary>
    private static void StartCopying(Entity grid)
    {
        ShipSnapshot snapshot = ShipSnapshot.Of(grid, Pilot.Seats());
        Log.Write($"Export: oriented by {snapshot.FrameFrom ?? "nothing (grid axes kept)"}");
        ArmorCapture? armor = null;
        string armorStatus = Hooks.Armor.On ? "not readable (see the error above)" : "armor export is off";
        Hooks.Armor.Run(() => armor = ArmorCapture.Of(grid, out armorStatus));
        Log.Write($"Export: armor - {armorStatus}");
        var job = new ExportJob(snapshot, armor, ExportBoard.Add(snapshot.Name, grid));
        Copies.Enqueue(new ShipCopy(job, Sessions.Client!.Scene, grid));
    }

    /// <summary>Copies a slice of the next ship, and passes it on when it is complete.</summary>
    private static void ContinueCopying()
    {
        if (!Copies.TryPeek(out ShipCopy? copy))
            return;
        try
        {
            if (!copy.Continue(CopyBudget))
                return;
        }
        catch (Exception ex)
        {
            Copies.Dequeue();
            copy.Job.Armor?.Dispose();
            copy.Job.Progress.Fail("Could not read the ship: see the plugin log.");
            Log.Write($"Export: copying the ship failed: {ex}");
            return;
        }
        Copies.Dequeue();
        copy.Report();
        ExportQueue.Add(copy.Job);
    }

    /// <summary>On getting into a ship, shows which key exports it.</summary>
    private static void ShowKeyHint()
    {
        double now = Clock.Elapsed.TotalSeconds;
        if (_exportKey == null || now < _nextWatch)
            return;
        _nextWatch = now + WatchInterval;
        if (!Watch.HasEntered(Pilot.ControlledShip(), now))
            return;
        Log.Write("Hint: in a ship, showing the export key");
        HintOverlay.Show(_exportKey.Label);
    }
}
