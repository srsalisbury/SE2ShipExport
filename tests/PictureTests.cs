using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace SE2ShipExport.Tests;

public class WebPackageTests
{
    internal static string Assets => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "web"));

    [Fact]
    public void Page_uses_local_three_js_and_the_ship()
    {
        string page = WebPackage.Page(File.ReadAllText(Path.Combine(Assets, "viewer.html")), "My <Ship>.glb", "My <Ship>", hasPoster: true);
        Assert.DoesNotContain("cdn.jsdelivr", page);
        Assert.Contains("\"./three/three.module.js\"", page);
        Assert.Contains("\"three/addons/\": \"./three/addons/\"", page);
        Assert.Contains("<body data-model=\"My%20%3CShip%3E.glb\" data-poster=\"poster.jpg\">", page);
        Assert.Contains("<title>My &lt;Ship&gt;</title>", page);
    }

    [Fact]
    public void Every_local_import_exists()
    {
        foreach (string script in Directory.GetFiles(Path.Combine(Assets, "three", "addons"), "*.js", SearchOption.AllDirectories))
            foreach (Match import in Regex.Matches(File.ReadAllText(script), @"from '(\.[^']+)'"))
            {
                string imported = import.Groups[1].Value;
                Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(script)!, imported)), $"{script} imports {imported}");
            }
    }
}

public class BlueprintSettingsTests
{
    private const string Settings = """
        {
          // a comment and a trailing comma are fine
          "logo": "logo.svg",
          "ships": { "My Ship Mk2": { "title": "My Ship", "class": "Light Fighter", "released": "2026-12-01" }, },
        }
        """;

    [Fact]
    public void A_listed_ship_gets_its_title_block_and_others_the_day_they_are_drawn()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("blueprint.json"), Settings);
        File.WriteAllText(folder.File("logo.svg"), "<svg/>");

        BlueprintInfo listed = BlueprintSettings.For("my ship mk2", 12, folder.File("blueprint.json"));
        Assert.Equal(new BlueprintInfo("my ship mk2", 12, "Released 1 December 2026", "My Ship", "Light Fighter", folder.File("logo.svg")), listed);

        BlueprintInfo other = BlueprintSettings.For("Other", 3, folder.File("blueprint.json"));
        Assert.Equal(BlueprintInfo.DrawnToday("Other", 3) with { Logo = folder.File("logo.svg") }, other);
    }

    [Theory]
    [InlineData("not json", "unreadable")]
    [InlineData("""{ "logo": "nowhere.svg" }""", "not found")]
    [InlineData("""{ "ships": { "S": { "released": "1.12.2026" } } }""", "not a yyyy-MM-dd date")]
    public void Settings_that_cannot_be_used_are_logged_and_left_out(string settings, string expectedLog)
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("blueprint.json"), settings);
        var log = new List<string>();
        Assert.Equal(BlueprintInfo.DrawnToday("S", 1), BlueprintSettings.For("S", 1, folder.File("blueprint.json"), log.Add));
        Assert.Contains(expectedLog, Assert.Single(log));
    }
}

public class ShotRendererTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("studio_hero.png", true)]
    [InlineData("poster.jpg", true)]
    [InlineData("../evil.png", false)]
    [InlineData("a.exe", false)]
    [InlineData("UPPER.png", false)]
    public void Image_names_are_checked(string name, bool isSafe) => Assert.Equal(isSafe, ShotServer.SafeImageName(name) != null);

    [Fact]
    public async Task Server_hands_out_its_files_saves_images_and_hears_the_end()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("ship.glb"), "a ship");
        var progress = new List<(int, int)>();
        using var server = new ShotServer(WebPackageTests.Assets, folder.File("ship.glb"), folder.Path,
            BlueprintInfo.DrawnToday("Test", 7), (done, total) => progress.Add((done, total)), output.WriteLine);
        using var page = new HttpClient { BaseAddress = new Uri(server.PageUrl) };

        Assert.Equal("a ship", await page.GetStringAsync("model.glb"));
        Assert.Contains("\"blocks\":7", await page.GetStringAsync("info.json"));
        foreach (string forbidden in new[] { "three/..%2F..%2FREADME.md", "viewer.html" })   // outside the folder, not on the list
            Assert.False((await page.GetAsync(forbidden)).IsSuccessStatusCode, forbidden);

        await page.PostAsync("shot/poster.jpg", new ByteArrayContent([1, 2, 3]));
        await page.PostAsync("progress?done=1&total=2", null);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(folder.File("poster.jpg")));
        Assert.Equal(1, server.ImagesSaved);
        Assert.Equal((1, 2), Assert.Single(progress));

        Assert.False(server.WaitForEnd(TimeSpan.Zero));
        await page.PostAsync("done", new StringContent("ok"));
        Assert.True(server.WaitForEnd(TimeSpan.FromSeconds(5)));
        Assert.True(server.EndedWell);
    }

    /// <summary>Renders the real shots of an export: set SE2SHOTS_GLB to a .glb (opt-in, needs Edge or Chrome).</summary>
    [Fact]
    public void Render_shots_of_a_real_export()
    {
        string? glb = Environment.GetEnvironmentVariable("SE2SHOTS_GLB");
        if (string.IsNullOrEmpty(glb))
            return;
        string outFolder = Environment.GetEnvironmentVariable("SE2SHOTS_OUT") ?? Path.Combine(Path.GetTempPath(), "se2shots");
        ShotRenderer.Result result = ShotRenderer.Render(WebPackageTests.Assets, glb, outFolder, BlueprintInfo.DrawnToday("Test Ship", 1234),
            TimeSpan.FromMinutes(5), (done, total) => output.WriteLine($"{done}/{total}"), output.WriteLine);
        output.WriteLine($"{result.Shots} shots, error: {result.Error ?? "none"}, {result.Time.TotalSeconds:0.0} s");
        Assert.Null(result.Error);
        string web = WebPackage.Write(WebPackageTests.Assets, outFolder, "Test Ship", [glb], Path.Combine(outFolder, "poster.jpg"));
        Assert.True(File.Exists(Path.Combine(web, "index.html")));
    }
}

public class HeadlessBrowserTests
{
    [Fact]
    public void A_browser_that_cannot_start_says_so()
    {
        using var folder = new TempFolder();
        Assert.ThrowsAny<Exception>(() => new HeadlessBrowser(folder.File("nothing.exe"), "about:blank"));
    }
}
