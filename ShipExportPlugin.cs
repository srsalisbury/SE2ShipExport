using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport;

/// <summary>
/// SE2ShipExport: exports the ship you are flying as a 3D model (see README.md). This is the entry point the game
/// loads. The ship is copied on the engine thread in one frame; everything else runs on a background thread, with
/// progress cards on the right of the screen.
///
/// Game\     the only code that touches the game: Hooks.cs declares each feature and the game members it needs.
/// *.cs      the plugin's own logic on plain data, unit tested. Its only game reference is the math library.
/// SE2Core\  shared core from Keen's prototype toolkit (log, sessions, features). Not edited here.
///
/// Load: SpaceEngineers2.exe "-plugins:C:\path\to\SE2ShipExport.dll"
/// Log:  %APPDATA%\SpaceEngineers2\ShipExport\ShipExport*.log
/// </summary>
public class ShipExportPlugin : IPlugin, IDisposable
{
    private readonly Timer _timer;
    private bool _installed;
    private int _tickQueued;
    private volatile bool _disposed;

    public ShipExportPlugin(PluginHost host)
    {
        // Keep the constructor tiny. The game relaunches itself once at startup, so this runs in
        // a bootstrapper process too, long before the engine or Avalonia exist. Never patch,
        // bind ports or touch game/Avalonia types here.
        Log.Init("ShipExport");
        Log.Write("Plugin loaded.");
        _timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    private void Pump()
    {
        try
        {
            // Only the process that brings up the engine gets past this check.
            if (!_disposed && VRageCore.HasValue)
            {
                if (!_installed)
                {
                    _installed = true;
                    // Declares every feature, checks all its game hooks/members exist, then patches
                    // only the features that are complete. Logs one ON/OFF line per feature.
                    try { Feature.InstallAll(new HarmonyLib.Harmony("se2.shipexport")); }
                    catch (Exception ex) { Log.Write($"Install failed: {ex}"); }
                }

                // Game state is only safe to touch on the engine thread: queue a 1 Hz tick there.
                if (Interlocked.CompareExchange(ref _tickQueued, 1, 0) == 0)
                {
                    Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
                    {
                        Interlocked.Exchange(ref _tickQueued, 0);
                        if (_disposed)
                            return;
                        try { Sessions.Refresh(); }
                        catch (Exception ex) { Log.Write($"Session refresh failed: {ex.Message}"); }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Pump error: {ex.Message}");
        }
        Log.Flush();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        Game.ProgressWindow.Shutdown();
        Log.Close();
    }
}
