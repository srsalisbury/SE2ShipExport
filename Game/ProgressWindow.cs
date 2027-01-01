using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.Core.Platform;
using SE2Core;

namespace SE2ShipExport.Game;

/// <summary>
/// The plugin's overlay on the game's window: the export key hint (<see cref="HintOverlay"/>) and the stack of progress
/// cards on the right (<see cref="ProgressCard"/>). New cards slide in at the top; the others slide down to make room, and
/// up when one leaves. Hidden while a game menu shows the cursor. It only reads <see cref="ExportBoard"/>: plain data the
/// export thread writes. UI thread, except EnsureStarted and Shutdown.
/// </summary>
internal sealed class ProgressWindow
{
    private const double RightMargin = 28, CardGap = 10, TopFraction = 0.2;

    /// <summary>How far right of its place a card is when it is off screen.</summary>
    private const double OffScreen = ProgressCard.Width + RightMargin + 40;

    private const double SlideInTime = 0.35, MoveTime = 0.25, SlideOutTime = 0.3;   // seconds

    /// <summary>
    /// About 60 per second, for the slides. Animation times come from a clock, so a slow frame only makes the motion less
    /// smooth, never slower.
    /// </summary>
    private static readonly TimeSpan FrameTime = TimeSpan.FromMilliseconds(16);

    private static bool _isRequested;
    private static volatile bool _isShutDown;
    private static ProgressWindow? _instance;

    private readonly Window _window;
    private readonly OverlayLayer _layer;
    private readonly Canvas _root = new() { IsHitTestVisible = false };
    private readonly HintOverlay _hint;
    private readonly List<ProgressCard> _cards = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private readonly LimitedLog _cursorErrors = new(1);

    /// <summary>Client scene thread, every frame: installs the overlay once, when the game's window is up.</summary>
    public static void EnsureStarted()
    {
        if (_isRequested || _isShutDown)
            return;
        _isRequested = true;
        Dispatcher.UIThread.Post(() => Hooks.Progress.Run(Install));
    }

    /// <summary>Plugin unload: takes everything off screen.</summary>
    public static void Shutdown()
    {
        _isShutDown = true;
        if (_instance is { } installed)
            Dispatcher.UIThread.Post(installed.Remove);
    }

    private static void Install()
    {
        if (_isShutDown)
            return;
        Window? window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window == null || OverlayLayer.GetOverlayLayer(window) is not { } layer)
        {
            _isRequested = false;   // the window isn't up yet: try again next frame
            return;
        }
        _instance = new ProgressWindow(window, layer);
        Log.Write("Progress window: installed");
    }

    private ProgressWindow(Window window, OverlayLayer layer)
    {
        _window = window;
        _layer = layer;
        _hint = new HintOverlay(_root);
        _layer.Children.Add(_root);
        _timer = new DispatcherTimer(FrameTime, DispatcherPriority.Background, (_, _) => Hooks.Progress.Run(Refresh));
        _timer.Start();
    }

    private void Remove()
    {
        _timer.Stop();
        _layer.Children.Remove(_root);
    }

    private void Refresh()
    {
        if (_cards.Count == 0 && ExportBoard.IsEmpty && !_hint.IsActive)
            return;   // nothing on screen: no work, no allocations
        double now = _clock.Elapsed.TotalSeconds;
        Size size = _window.ClientSize;
        _root.IsVisible = !IsCursorShown();
        _root.Width = size.Width;
        _root.Height = size.Height;
        _hint.Update(size, now, _root.IsVisible);

        var current = ExportBoard.Current(DateTime.UtcNow);
        RemoveOldCards(current.Select(item => item.Card).ToList(), now);
        double top = size.Height * TopFraction;
        foreach (var (export, view) in current)
            top += ShowCard(export, view, top, now) + CardGap;
        foreach (ProgressCard card in _cards)
        {
            Canvas.SetLeft(card.Box, size.Width - RightMargin - ProgressCard.Width + card.Left.Value(now));
            Canvas.SetTop(card.Box, card.Top.Value(now));
        }
    }

    /// <summary>Cards that left the board slide out to the right, then go.</summary>
    private void RemoveOldCards(List<ExportProgress> current, double now)
    {
        foreach (ProgressCard card in _cards.Where(card => !card.IsLeaving && !current.Contains(card.Export)))
        {
            card.IsLeaving = true;
            card.Left.MoveTo(OffScreen, now, SlideOutTime);
        }
        foreach (ProgressCard card in _cards.Where(card => card.IsLeaving && !card.Left.IsMoving(now)).ToList())
        {
            _root.Children.Remove(card.Box);
            _cards.Remove(card);
        }
    }

    /// <summary>Updates an export's card, made on first use, and sends it to its place in the stack. Returns its height.</summary>
    private double ShowCard(ExportProgress export, CardView view, double top, double now)
    {
        ProgressCard? card = _cards.Find(card => ReferenceEquals(card.Export, export));
        if (card == null)
        {
            card = new ProgressCard(export);
            card.Top.Set(top);
            card.Left.Set(OffScreen);
            card.Left.MoveTo(0, now, SlideInTime);
            _cards.Add(card);
            _root.Children.Add(card.Box);
        }
        else
            card.Top.MoveTo(top, now, MoveTime);
        card.Show(view, now);
        card.Box.Measure(new Size(ProgressCard.Width, double.PositiveInfinity));
        return card.Box.DesiredSize.Height;
    }

    /// <summary>The game's own cursor flag: on while a menu (pause, terminal, inventory) is open.</summary>
    private bool IsCursorShown()
    {
        try
        {
            return EngineComponent.FromTag<IPlatformWindows>().Window.ShowCursor;
        }
        catch (Exception ex)
        {
            _cursorErrors.Write("Progress window: cannot read the cursor state, menus will not hide it", ex);
            return false;
        }
    }
}
