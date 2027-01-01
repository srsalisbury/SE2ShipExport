using System.Diagnostics;

namespace SE2ShipExport;

/// <summary>A hidden Edge or Chrome showing one page, with a profile of its own. Dispose ends it and deletes the profile.</summary>
internal sealed class HeadlessBrowser : IDisposable
{
    private static readonly string[] Programs = [@"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe"];

    private static readonly TimeSpan LongestExit = TimeSpan.FromSeconds(5), DeleteRetryDelay = TimeSpan.FromMilliseconds(300);
    private const int DeleteAttempts = 10;

    private readonly string _profile = Path.Combine(Path.GetTempPath(), $"SE2ShipExport-shots-{Guid.NewGuid():N}");
    private readonly ProcessGroup _group = new();
    private readonly Process? _process;

    /// <summary>Edge (on every Windows PC) or Chrome, or null.</summary>
    public static string? FindProgram()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ];
        return Programs.SelectMany(program => roots.Where(root => root.Length > 0).Select(root => Path.Combine(root, program)))
            .FirstOrDefault(File.Exists);
    }

    public HeadlessBrowser(string program, string url)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            ArgumentList =
            {
                "--headless=new", $"--user-data-dir={_profile}", "--no-first-run", "--no-default-browser-check",
                "--disable-extensions", "--mute-audio", "--hide-scrollbars", "--window-size=1280,720",
                "--enable-unsafe-swiftshader",   // software rendering on a PC where WebGL has no graphics card
                "--disable-background-timer-throttling", "--disable-renderer-backgrounding",
                url,
            },
        };
        try
        {
            _process = Process.Start(start) ?? throw new InvalidOperationException("the browser did not start");
            _group.Add(_process);   // the processes it starts join the group too
            try { _process.PriorityClass = ProcessPriorityClass.BelowNormal; }   // the game goes first
            catch { /* it has already handed over and exited */ }
            // Read what it prints, or a chatty browser blocks on a full pipe.
            _process.BeginErrorReadLine();
            _process.BeginOutputReadLine();
        }
        catch
        {
            Dispose();   // nobody else can: the caller never gets this object
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch { /* it is gone, or the group ends it below */ }
        try { _process?.WaitForExit(LongestExit); }
        catch { /* it never started */ }
        _process?.Dispose();
        _group.Dispose();   // ends every browser process left, also ones the first process handed over to
        DeleteProfile();
    }

    /// <summary>The browser lets go of its profile a moment after it exits.</summary>
    private void DeleteProfile()
    {
        for (int attempt = 0; attempt < DeleteAttempts && Directory.Exists(_profile); attempt++)
        {
            try { Directory.Delete(_profile, recursive: true); }
            catch { Thread.Sleep(DeleteRetryDelay); }
        }
    }
}
