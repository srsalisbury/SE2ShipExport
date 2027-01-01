using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SE2ShipExport;

/// <summary>
/// The web server behind <see cref="ShotRenderer"/>, on a free port that only this PC can reach. The page web\shots.html
/// reads its files, the ship and the title block from it, and posts back:
///   shot/&lt;name&gt;   an image, saved to the output folder
///   progress       ?done=&amp;total=
///   log            a line for the log
///   done           "ok", or what failed
/// </summary>
internal sealed partial class ShotServer : IDisposable
{
    public const string PageName = "shots.html";

    private const int FirstPort = 49152, LastPort = 65000, PortAttempts = 20;
    private const string ImageRoute = "shot/";

    private readonly string _assets, _glb, _outFolder;
    private readonly string? _logo, _logoUrl;
    private readonly byte[] _infoJson;
    private readonly Action<int, int>? _progress;
    private readonly Action<string>? _log;
    private readonly HttpListener _listener;
    private readonly ManualResetEventSlim _ended = new();
    private int _requests, _imagesSaved;

    /// <param name="assets">The plugin's web folder (shots.html, three\).</param>
    /// <param name="progress">(images done, images), on the server's thread.</param>
    public ShotServer(string assets, string glb, string outFolder, BlueprintInfo info, Action<int, int>? progress, Action<string>? log)
    {
        _assets = assets;
        _glb = glb;
        _outFolder = outFolder;
        _logo = info.Logo;
        _logoUrl = info.Logo == null ? null : "logo" + Path.GetExtension(info.Logo).ToLowerInvariant();
        _infoJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            name = info.Title ?? info.Name, blocks = info.Blocks, date = info.Date, @class = info.Class, logo = _logoUrl,
        });
        _progress = progress;
        _log = log;
        _listener = ListenOnFreePort(out int port);
        PageUrl = $"http://localhost:{port}/{PageName}";
        new Thread(Serve) { IsBackground = true, Name = "SE2ShipExport shots" }.Start();
    }

    public string PageUrl { get; }
    /// <summary>How many requests have come in: a growing number means the page is alive.</summary>
    public int Requests => Volatile.Read(ref _requests);
    public int ImagesSaved => Volatile.Read(ref _imagesSaved);
    /// <summary>The page finished without an error.</summary>
    public bool EndedWell { get; private set; }

    /// <summary>Waits for the page to say it is done; false when <paramref name="time"/> passed first.</summary>
    public bool WaitForEnd(TimeSpan time) => _ended.Wait(time);

    public void Dispose()
    {
        _ended.Set();
        try { _listener.Close(); }
        catch (ObjectDisposedException) { }
    }

    private static HttpListener ListenOnFreePort(out int port)
    {
        for (int attempt = 1; ; attempt++)
        {
            port = Random.Shared.Next(FirstPort, LastPort);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException) when (attempt < PortAttempts)
            {
                listener.Close();   // taken: try another
            }
        }
    }

    /// <summary>The server's thread. One request at a time is plenty: the page sends its images in order.</summary>
    private void Serve()
    {
        while (!_ended.IsSet)
        {
            HttpListenerContext context;
            try { context = _listener.GetContext(); }
            catch { return; }   // closed
            Interlocked.Increment(ref _requests);
            string path = "";
            try
            {
                path = Uri.UnescapeDataString(context.Request.Url?.AbsolutePath ?? "/").TrimStart('/');
                if (context.Request.HttpMethod == "POST")
                    Receive(path, context.Request);
                else
                    Send(path, context.Response);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Shots: request {path} failed: {ex.Message}");
                try { context.Response.StatusCode = (int)HttpStatusCode.InternalServerError; }
                catch { /* part of the answer is already out */ }
            }
            finally
            {
                try { context.Response.Close(); }
                catch { /* the page hung up */ }
            }
        }
    }

    private void Receive(string path, HttpListenerRequest request)
    {
        using var received = new MemoryStream();
        request.InputStream.CopyTo(received);
        byte[] body = received.ToArray();
        if (path.StartsWith(ImageRoute, StringComparison.Ordinal))
        {
            if (SafeImageName(path[ImageRoute.Length..]) is not { } name)
                return;
            File.WriteAllBytes(Path.Combine(_outFolder, name), body);
            Interlocked.Increment(ref _imagesSaved);
        }
        else if (path == "progress")
        {
            NameValueCollection query = request.QueryString;
            if (int.TryParse(query["done"], out int done) && int.TryParse(query["total"], out int total))
                _progress?.Invoke(done, total);
        }
        else if (path == "log")
            _log?.Invoke("Shots: " + Encoding.UTF8.GetString(body));
        else if (path == "done")
        {
            EndedWell = body.AsSpan().SequenceEqual("ok"u8);
            _ended.Set();
        }
    }

    private void Send(string path, HttpListenerResponse response)
    {
        if (path == "info.json")
        {
            Send(response, new MemoryStream(_infoJson), ".json");
            return;
        }
        string? file = FileFor(path);
        if (file == null || !File.Exists(file))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }
        Send(response, File.OpenRead(file), Path.GetExtension(file));   // streamed: a big .glb doesn't fit in one array
    }

    private static void Send(HttpListenerResponse response, Stream content, string extension)
    {
        using (content)
        {
            response.ContentType = ContentType(extension);
            response.ContentLength64 = content.Length;
            content.CopyTo(response.OutputStream);
        }
    }

    private string? FileFor(string path)
    {
        if (path is "" or PageName)
            return Path.Combine(_assets, PageName);
        if (path == "model.glb")
            return _glb;
        if (path == _logoUrl)
            return _logo;
        return path.StartsWith("three/", StringComparison.Ordinal) ? FileInside(_assets, path) : null;
    }

    /// <summary>A file under <paramref name="folder"/>, or null for anything that tries to leave it ("../").</summary>
    private static string? FileInside(string folder, string relativePath)
    {
        string file = Path.GetFullPath(Path.Combine(folder, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string inside = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return file.StartsWith(inside, StringComparison.OrdinalIgnoreCase) ? file : null;
    }

    /// <summary>The name when it is a plain image file name, else null: it becomes a file on disk.</summary>
    internal static string? SafeImageName(string name) => PlainImageName().IsMatch(name) ? name : null;

    [GeneratedRegex(@"^[a-z0-9_\-]{1,40}\.(png|jpg)\z")]
    private static partial Regex PlainImageName();

    private static string ContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".glb" => "model/gltf-binary",
        ".json" => "application/json",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        _ => "application/octet-stream",
    };
}
