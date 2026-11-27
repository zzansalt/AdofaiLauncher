using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Providers;
using AdofaiLauncher.Core.Services;
using Xunit;

namespace AdofaiLauncher.Tests;

public sealed class MapServiceTests
{
    [Fact]
    public async Task TufProvider_ParsesAndFiltersLevels_WithAuthorAndSource()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var provider = new TufApiMapProvider(http);

        var jsonPath = Path.Combine(ws.Root, "tuf-sample.json");
        File.WriteAllText(jsonPath,
            """
            {
              "results": [
                { "id": 101, "song": "Solar Flare", "artist": "ComposerA", "charter": "CharterOne", "difficulty": "U4", "dlLink": "https://example.test/101.zip", "downloadCount": 1240, "likes": 87 },
                { "id": 102, "song": "Ice Orbit", "artist": "ComposerB", "charter": "CharterTwo", "difficulty": "P12", "dlLink": "https://example.test/102.zip", "downloadCount": 320, "likes": 19 }
              ]
            }
            """);

        var result = await provider.SearchMapsAsync(new TufSearchFilter { Query = "Solar", Difficulty = "U" }, jsonPath);
        Assert.True(result.Success);
        var map = Assert.Single(result.Data!);
        Assert.Equal("Solar Flare", map.Title);
        Assert.Equal("CharterOne", map.Author);
        Assert.Equal("TUF", map.SourceName);
        Assert.Equal(1240, map.DownloadCount);
        Assert.Equal(87, map.Likes);
        Assert.Contains("101", map.SourceUrl);

        // Verify exact PGU range filter, URL builder, & offset pagination.
        var range = await provider.SearchMapsPageAsync(new TufSearchFilter { MinDifficulty = "P10", MaxDifficulty = "P15" }, jsonPath);
        Assert.True(range.Success);
        Assert.Equal("102", Assert.Single(range.Data!.Items).Id);
        Assert.Equal(1, range.Data.TotalCount);
        Assert.False(range.Data.HasMore);

        var url = TufApiMapProvider.BuildRequestUrl(TufApiMapProvider.DefaultBaseUrl,
            new TufSearchFilter { Query = "Aozora", MinDifficulty = "P5", MaxDifficulty = "G3", SortBy = "DIFF_DESC", Limit = 20, Offset = 20 });
        Assert.Contains("pguRange=P5%2CG3", url);
        Assert.Contains("sort=DIFF_DESC", url);
        Assert.Contains("offset=20", url);

        var page2 = await provider.SearchMapsPageAsync(new TufSearchFilter { Limit = 1, Offset = 1 }, jsonPath);
        Assert.True(page2.Success);
        Assert.Equal("102", Assert.Single(page2.Data!.Items).Id);
    }

    [Fact]
    public async Task MapService_InstallFromTuf_ExternalZipImport_Favorites_AndValidation()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var mapService = new MapService(ws.Paths, processService, http, ws.Logger);

        var tufZip = ws.CreateZip("tuf-101.zip", new Dictionary<string, string>
        {
            ["main.adofai"] = """{ "settings": { "song": "Solar Flare", "artist": "ComposerA", "author": "CharterOne" } }""",
            ["song.ogg"] = "audio"
        });

        var tufItem = new TufMapItem
        {
            Id = "101",
            Title = "Solar Flare",
            Artist = "ComposerA",
            Author = "CharterOne",
            Difficulty = "U4",
            SourceName = "The Universal Forums (TUF)",
            SourceUrl = "https://tuforums.com/levels/101",
            DownloadUrl = tufZip
        };

        var installRes = await mapService.InstallFromTufAsync(tufItem);
        Assert.True(installRes.Success);
        Assert.True(File.Exists(mapService.GetMapEntryFullPath(installRes.Data!)));

        // Duplicate TUF map install fails.
        var dupRes = await mapService.InstallFromTufAsync(tufItem);
        Assert.False(dupRes.Success);

        // External ZIP import extracts .adofai metadata.
        var extZip = ws.CreateZip("external-chart.zip", new Dictionary<string, string>
        {
            ["level.adofai"] = """{ "settings": { "song": "External Song", "artist": "ExtArtist", "author": "ExtAuthor" } }"""
        });
        var extRes = mapService.ImportExternalZip(extZip);
        Assert.True(extRes.Success);
        Assert.Equal("ExtAuthor", extRes.Data!.Author);
        Assert.Equal("External ZIP", extRes.Data.SourceName);

        // Toggle favorite and filter.
        var fav = mapService.ToggleFavorite(extRes.Data.Id);
        Assert.True(fav.Success);
        Assert.True(fav.Data);

        var favOnly = mapService.GetInstalledMaps(favoritesOnly: true);
        Assert.Single(favOnly);
        Assert.Equal(extRes.Data.Id, favOnly[0].Id);

        // ZIP without .adofai file must fail.
        var badZip = ws.CreateZip("no-adofai.zip", new Dictionary<string, string> { ["readme.txt"] = "hello" });
        var badRes = mapService.ImportExternalZip(badZip);
        Assert.False(badRes.Success);
    }

    [Fact]
    public void MapService_ListsMultipleChartFiles_WithMainFirst_AndWritesPendingLaunchFile()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var mapService = new MapService(ws.Paths, processService, http, ws.Logger);

        var multiZip = ws.CreateZip("multi-chart.zip", new Dictionary<string, string>
        {
            ["backup.adofai"] = """{ "settings": { "song": "Backup Version", "author": "Tester" } }""",
            ["main.adofai"] = """{ "settings": { "song": "Main Version", "author": "Tester" } }""",
            ["nerf/nerf.adofai"] = """{ "settings": { "song": "Nerf Version", "author": "Tester" } }"""
        });

        var imported = mapService.ImportExternalZip(multiZip);
        Assert.True(imported.Success);

        var charts = mapService.GetMapChartFiles(imported.Data!);
        Assert.Equal(3, charts.Count);
        Assert.Equal("main.adofai", charts[0].FileName);
        Assert.Contains(charts, c => c.FileName == "backup.adofai");
        Assert.Contains(charts, c => c.FileName == "nerf.adofai");

        // Reject path traversal outside map folder.
        var traversal = mapService.LaunchMap(imported.Data!.Id, ws.FakeGameDir, selectedRelativeChartFile: "..\\..\\evil.adofai");
        Assert.False(traversal.Success);
    }
}
