using SE2ShipExport;
using Xunit;
using Xunit.Abstractions;

public class WebTests
{
    private readonly ITestOutputHelper _out;
    public WebTests(ITestOutputHelper output) => _out = output;

    private static string Assets => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "web"));

    [Fact]
    public void PageUsesLocalThreeAndTheShip()
    {
        string page = WebPackage.Page(File.ReadAllText(Path.Combine(Assets, "viewer.html")), "My <Ship>.glb", "My <Ship>", poster: true);
        Assert.DoesNotContain("cdn.jsdelivr", page);
        Assert.Contains("\"./three/three.module.js\"", page);
        Assert.Contains("\"three/addons/\": \"./three/addons/\"", page);
        Assert.Contains("<body data-model=\"My%20%3CShip%3E.glb\" data-poster=\"poster.jpg\">", page);
        Assert.Contains("<title>My &lt;Ship&gt;</title>", page);
    }

    [Fact]
    public void EveryLocalImportExists()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Assets, "three", "addons"), "*.js", SearchOption.AllDirectories))
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), @"from '(\.[^']+)'"))
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(file)!, m.Groups[1].Value)), $"{file} imports {m.Groups[1].Value}");
    }

    [Theory]
    [InlineData("studio_hero.png", true)]
    [InlineData("poster.jpg", true)]
    [InlineData("../evil.png", false)]
    [InlineData("a.exe", false)]
    [InlineData("UPPER.png", false)]
    public void ImageNamesAreChecked(string name, bool ok) => Assert.Equal(ok, ShotRenderer.SafeImageName(name) != null);

    /// <summary>Renders the real shots of an export: set SE2SHOTS_GLB to a .glb (opt-in, needs Edge or Chrome).</summary>
    [Fact]
    public void RenderShotsOfARealExport()
    {
        string? glb = Environment.GetEnvironmentVariable("SE2SHOTS_GLB");
        if (string.IsNullOrEmpty(glb))
            return;
        string outFolder = Environment.GetEnvironmentVariable("SE2SHOTS_OUT") ?? Path.Combine(Path.GetTempPath(), "se2shots");
        var r = ShotRenderer.Render(Assets, glb, outFolder, new ShotRenderer.Info("Test Ship", 1234, ShotRenderer.Today()),
            TimeSpan.FromMinutes(5), (d, t) => _out.WriteLine($"{d}/{t}"), _out.WriteLine);
        _out.WriteLine($"{r.Shots} shots, error: {r.Error ?? "none"}, {r.Time.TotalSeconds:0.0} s");
        Assert.Null(r.Error);
        string web = WebPackage.Write(Assets, outFolder, "Test Ship", new[] { glb }, Path.Combine(outFolder, "poster.jpg"));
        Assert.True(File.Exists(Path.Combine(web, "index.html")));
    }
}
