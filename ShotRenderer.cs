using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SE2ShipExport;

/// <summary>
/// Renders the shots and blueprint of an exported ship: serves web\shots.html, three.js and the .glb from a
/// localhost-only server, opens the page in a hidden (headless) Edge or Chrome, and saves the images the page
/// posts back to &lt;export&gt;\shots\. Plain C#: any thread (the export thread calls it), no game code.
/// </summary>
public static class ShotRenderer
{
    /// <summary>
    /// What the blueprint's title block shows. Date is the whole date line ("Released 1 December 2026"); Title
    /// replaces the in-game name, Class goes beside it, and Logo (an image file) is drawn in the blueprint's ink.
    /// </summary>
    public sealed record Info(string Name, int Blocks, string Date, string? Title = null, string? Class = null, string? Logo = null);

    public sealed record Result(int Shots, string? Error, TimeSpan Time);

    /// <summary>Saved next to the shots: the ship's in-game name and block count.</summary>
    public const string SourceFile = "blueprint-source.json";

    private static readonly TimeSpan NoContact = TimeSpan.FromSeconds(30);

    /// <summary>Edge (on every Windows PC) or Chrome, or null.</summary>
    public static string? FindBrowser()
    {
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        foreach (string exe in new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" })
            foreach (string root in roots)
                if (root.Length > 0 && File.Exists(Path.Combine(root, exe)))
                    return Path.Combine(root, exe);
        return null;
    }

    /// <param name="assets">The plugin's web folder (shots.html, three\).</param>
    /// <param name="glb">The ship to render.</param>
    /// <param name="outFolder">Where the images go (created).</param>
    /// <param name="progress">(images done, images) as they arrive.</param>
    public static Result Render(string assets, string glb, string outFolder, Info info, TimeSpan timeout,
        Action<int, int>? progress = null, Action<string>? log = null)
    {
        var clock = Stopwatch.StartNew();
        string? browser = FindBrowser();
        if (browser == null)
            return new Result(0, "no Edge or Chrome found", clock.Elapsed);
        if (!File.Exists(Path.Combine(assets, "shots.html")))
            return new Result(0, $"shots.html missing from {assets}", clock.Elapsed);

        Directory.CreateDirectory(outFolder);
        // What the blueprint needs that the .glb doesn't hold, so tools\redraw-blueprint can draw it again later.
        try { File.WriteAllText(Path.Combine(outFolder, SourceFile), JsonSerializer.Serialize(new { name = info.Name, blocks = info.Blocks })); }
        catch (Exception ex) { log?.Invoke($"Shots: {SourceFile} not written: {ex.Message}"); }
        using var server = Start(out int port);
        string profile = Path.Combine(Path.GetTempPath(), "SE2ShipExport-shots-" + Guid.NewGuid().ToString("N")[..8]);
        int shots = 0, requests = 0;
        string? status = null;
        var finished = new ManualResetEventSlim();
        byte[] infoJson = JsonSerializer.SerializeToUtf8Bytes(new { name = info.Title ?? info.Name, blocks = info.Blocks, date = info.Date, @class = info.Class,
            logo = info.Logo == null ? null : "logo" + Path.GetExtension(info.Logo).ToLowerInvariant() });

        // One request at a time is plenty: the page sends its images in order.
        var serving = new Thread(() =>
        {
            while (server.IsListening && !finished.IsSet)
            {
                HttpListenerContext ctx;
                try { ctx = server.GetContext(); }
                catch { break; }   // stopped
                try
                {
                    Interlocked.Increment(ref requests);
                    Handle(ctx);
                }
                catch (Exception ex)
                {
                    log?.Invoke($"Shots: request {ctx.Request.Url?.AbsolutePath} failed: {ex.Message}");
                    try { ctx.Response.StatusCode = 500; } catch { }
                }
                finally
                {
                    try { ctx.Response.Close(); } catch { }
                }
            }
        }) { IsBackground = true, Name = "SE2ShipExport shots" };
        serving.Start();

        void Handle(HttpListenerContext ctx)
        {
            string path = Uri.UnescapeDataString(ctx.Request.Url?.AbsolutePath ?? "/").TrimStart('/');
            if (ctx.Request.HttpMethod == "POST")
            {
                using var body = new MemoryStream();
                ctx.Request.InputStream.CopyTo(body);
                if (path.StartsWith("shot/", StringComparison.Ordinal) && SafeImageName(path[5..]) is { } name)
                {
                    File.WriteAllBytes(Path.Combine(outFolder, name), body.ToArray());
                    shots++;
                }
                else if (path == "progress")
                {
                    var q = ctx.Request.QueryString;
                    if (int.TryParse(q["done"], out int d) && int.TryParse(q["total"], out int t))
                        progress?.Invoke(d, t);
                }
                else if (path == "log")
                    log?.Invoke("Shots: " + Encoding.UTF8.GetString(body.ToArray()));
                else if (path == "done")
                {
                    status = Encoding.UTF8.GetString(body.ToArray());
                    finished.Set();
                }
                return;
            }
            if (path == "info.json")
            {
                Send(ctx, infoJson, "application/json");
                return;
            }
            string? file = path switch
            {
                "" or "shots.html" => Path.Combine(assets, "shots.html"),
                "model.glb" => glb,
                _ when info.Logo != null && path == "logo" + Path.GetExtension(info.Logo).ToLowerInvariant() => info.Logo,
                _ when path.StartsWith("three/", StringComparison.Ordinal) => Inside(assets, path),
                _ => null,
            };
            if (file == null || !File.Exists(file))
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            Send(ctx, File.ReadAllBytes(file), ContentType(file));
        }

        Process? process = null;
        using var job = new KillJob();
        try
        {
            var start = new ProcessStartInfo(browser)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true,
            };
            foreach (string arg in new[]
            {
                "--headless=new", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check",
                "--disable-extensions", "--mute-audio", "--hide-scrollbars", "--window-size=1280,720",
                "--enable-unsafe-swiftshader", "--disable-background-timer-throttling", "--disable-renderer-backgrounding",
                $"http://localhost:{port}/shots.html",
            })
                start.ArgumentList.Add(arg);
            process = Process.Start(start);
            if (process == null)
                return new Result(0, "the browser did not start", clock.Elapsed);
            job.Add(process);   // the browser processes it starts join the job too
            process.ErrorDataReceived += (_, _) => { };   // drain, or a chatty browser blocks on a full pipe
            process.OutputDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();

            var deadline = clock.Elapsed + timeout;
            // The browser's first process may hand over to another and exit, so its exit means nothing: the page
            // has to make contact within NoContact instead.
            // After that, a page that goes quiet (a failed import, a lost WebGL context, a crashed renderer) ends
            // the run after NoContact too, rather than holding the export queue until the deadline.
            int seen = 0;
            TimeSpan lastContact = TimeSpan.Zero;
            while (!finished.Wait(250))
            {
                int now = Volatile.Read(ref requests);
                if (now != seen)
                {
                    seen = now;
                    lastContact = clock.Elapsed;
                }
                if (seen == 0 && clock.Elapsed > NoContact)
                    return new Result(shots, $"the render page never loaded ({NoContact.TotalSeconds:0} s)", clock.Elapsed);
                if (seen > 0 && clock.Elapsed - lastContact > NoContact)
                    return new Result(shots, $"the render page stopped answering ({NoContact.TotalSeconds:0} s)", clock.Elapsed);
                if (clock.Elapsed > deadline)
                    return new Result(shots, $"timed out after {timeout.TotalSeconds:0} s", clock.Elapsed);
            }
            return new Result(shots, status == "ok" ? null : "the render page reported an error (see the log)", clock.Elapsed);
        }
        catch (Exception ex)
        {
            return new Result(shots, ex.Message, clock.Elapsed);
        }
        finally
        {
            finished.Set();
            try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); } catch { }
            try { process?.WaitForExit(5000); } catch { }
            process?.Dispose();
            job.Dispose();   // ends every browser process left (also ones the first process handed over to)
            try { server.Stop(); } catch { }
            for (int i = 0; i < 10 && Directory.Exists(profile); i++)
            {
                try { Directory.Delete(profile, recursive: true); }
                catch { Thread.Sleep(300); }   // the browser lets go of its profile a moment after it exits
            }
        }
    }

    /// <summary>A listener on a free localhost port (only this PC can reach it).</summary>
    private static HttpListener Start(out int port)
    {
        var random = new Random();
        for (int attempt = 0; ; attempt++)
        {
            port = random.Next(49152, 65000);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException) when (attempt < 20)
            {
                listener.Close();
            }
        }
    }

    private static void Send(HttpListenerContext ctx, byte[] data, string type)
    {
        ctx.Response.ContentType = type;
        ctx.Response.ContentLength64 = data.Length;
        ctx.Response.OutputStream.Write(data);
    }

    /// <summary>A file under the assets folder, or null for anything that tries to leave it.</summary>
    private static string? Inside(string root, string relative)
    {
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    internal static string? SafeImageName(string name) =>
        Regex.IsMatch(name, @"^[a-z0-9_\-]{1,40}\.(png|jpg)$") ? name : null;

    private static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".glb" => "model/gltf-binary",
        ".json" => "application/json",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        _ => "application/octet-stream",
    };

    /// <summary>A Windows job object that ends all its processes when closed (kill-on-close).</summary>
    private sealed class KillJob : IDisposable
    {
        private IntPtr _handle = CreateJobObject(IntPtr.Zero, null);

        public KillJob()
        {
            if (_handle == IntPtr.Zero)
                return;
            var info = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = 0x2000 } };   // KILL_ON_JOB_CLOSE
            SetInformationJobObject(_handle, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimits>());
        }

        public void Add(Process p)
        {
            if (_handle != IntPtr.Zero)
                AssignProcessToJobObject(_handle, p.Handle);
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
                CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;   // IO_COUNTERS
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, uint length);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }

    public static string Today() => DateTime.Now.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
