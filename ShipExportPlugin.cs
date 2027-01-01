using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2ShipExport;

/// <summary>
/// SE2ShipExport: exports the ship you are flying as a 3D model. This is the entry point the game loads; the work starts
/// in Game\ExportController. How it all fits together is in docs\architecture.md.
///
/// Load: SpaceEngineers2.exe "-plugins:C:\path\to\SE2ShipExport.dll"
/// Log:  %APPDATA%\SpaceEngineers2\ShipExport\ShipExport*.log
/// </summary>
public class ShipExportPlugin : IPlugin, IDisposable
{
    private static readonly TimeSpan FirstPump = TimeSpan.FromSeconds(2), PumpInterval = TimeSpan.FromSeconds(1);

    private readonly Timer _timer;
    private bool _isInstalled;
    private int _isRefreshQueued;   // 0 or 1
    private volatile bool _isDisposed;

    public ShipExportPlugin(PluginHost host)
    {
        // Keep the constructor tiny. The game relaunches itself once at startup, so this runs in
        // a bootstrapper process too, long before the engine or Avalonia exist. Never patch,
        // bind ports or touch game/Avalonia types here.
        Log.Init("ShipExport");
        Log.Write("Plugin loaded.");
        _timer = new Timer(_ => Pump(), null, FirstPump, PumpInterval);
    }

    /// <summary>Timer thread, every second: installs the plugin once the engine is up, then keeps the sessions current.</summary>
    private void Pump()
    {
        try
        {
            // Only the process that brings up the engine gets past this check.
            if (!_isDisposed && VRageCore.HasValue)
            {
                Install();
                QueueSessionRefresh();
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Pump error: {ex.Message}");
        }
        Log.Flush();
    }

    /// <summary>
    /// Once: declares every feature, checks all its game hooks/members exist, then patches only the features that are
    /// complete. Logs one ON/OFF line per feature.
    /// </summary>
    private void Install()
    {
        if (_isInstalled)
            return;
        _isInstalled = true;
        try { Feature.InstallAll(new HarmonyLib.Harmony("se2.shipexport")); }
        catch (Exception ex) { Log.Write($"Install failed: {ex}"); }
    }

    /// <summary>Game state is only safe to touch on the engine thread: queues the refresh there, one at a time.</summary>
    private void QueueSessionRefresh()
    {
        if (Interlocked.Exchange(ref _isRefreshQueued, 1) == 1)
            return;
        Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
        {
            Interlocked.Exchange(ref _isRefreshQueued, 0);
            if (_isDisposed)
                return;
            try { Sessions.Refresh(); }
            catch (Exception ex) { Log.Write($"Session refresh failed: {ex.Message}"); }
        });
    }

    public void Dispose()
    {
        _isDisposed = true;
        _timer.Dispose();
        Game.ProgressWindow.Shutdown();
        Log.Close();
    }
}
