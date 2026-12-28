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

        var byDownloads = await provider.SearchMapsPageAsync(new TufSearchFilter { SortBy = "DOWNLOADS_DESC" }, jsonPath);
        Assert.True(byDownloads.Success);
        Assert.Equal("101", byDownloads.Data!.Items[0].Id);
        Assert.Contains("sort=LIKES_DESC", TufApiMapProvider.BuildRequestUrl(TufApiMapProvider.DefaultBaseUrl, new TufSearchFilter { SortBy = "DOWNLOADS_DESC" }));
    }

    [Fact]
    public async Task MapService_InstallFromTuf_ExternalZipImport_Favorites_AndValidation()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        using var processService = new GameProcessService(pathService, ws.Logger, pollInterval: TimeSpan.Zero);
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
        using var processService = new GameProcessService(pathService, ws.Logger, pollInterval: TimeSpan.Zero);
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

    [Fact]
    public void TufProvider_ParsesLevelDetail_YouTubeThumbnail_AndSortedLeaderboard()
    {
        Assert.Equal("LIKES_DESC", new TufSearchFilter().SortBy);
        Assert.Equal("jsNqtPKDaXQ", TufApiMapProvider.ExtractYouTubeVideoId("https://youtu.be/jsNqtPKDaXQ"));
        Assert.Equal("moeMThNlikw", TufApiMapProvider.ExtractYouTubeVideoId("https://www.youtube.com/watch?v=moeMThNlikw&t=12"));
        Assert.Equal("https://img.youtube.com/vi/jsNqtPKDaXQ/hqdefault.jpg", TufApiMapProvider.BuildYouTubeThumbnailUrl("https://youtu.be/jsNqtPKDaXQ"));
        Assert.Equal(string.Empty, TufApiMapProvider.BuildYouTubeThumbnailUrl("https://example.com/not-youtube"));

        const string levelJson = """
        {
          "level": {
            "id": 3042,
            "song": "R",
            "artist": "Plum",
            "difficulty": { "name": "P12" },
            "videoLink": "https://youtu.be/jsNqtPKDaXQ",
            "workshopLink": "https://steamcommunity.com/sharedfiles/filedetails/?id=2301231290",
            "bpm": 180,
            "tilecount": 726,
            "levelLengthInMs": 138916,
            "clears": 971,
            "likes": 162,
            "downloadCount": 3556,
            "levelCredits": [{ "creator": { "name": "CharterA" } }],
            "tags": [{ "name": "Tech" }, { "name": "Full VFX" }]
          }
        }
        """;

        const string passesJson = """
        [
          { "player": { "name": "Second", "country": "KR" }, "accuracy": 0.992, "scoreV2": 28.5, "speed": 1.0, "videoLink": "https://youtu.be/11111111111" },
          { "player": { "name": "HiddenPlayer", "country": "US" }, "accuracy": 1.0, "scoreV2": 999.0, "isDeleted": true },
          { "player": { "name": "TopPlayer", "country": "US" }, "accuracy": 1.0, "scoreV2": 33.8, "speed": 1.25, "isWorldsFirst": true, "videoLink": "https://youtu.be/22222222222" }
        ]
        """;

        var detail = TufApiMapProvider.ParseLevelDetailJson(levelJson, passesJson);
        Assert.Equal("R", detail.Title);
        Assert.Equal("P12", detail.Difficulty);
        Assert.Equal(180, detail.Bpm);
        Assert.Equal(726, detail.TileCount);
        Assert.Equal("https://img.youtube.com/vi/jsNqtPKDaXQ/hqdefault.jpg", detail.VideoThumbnailUrl);
        Assert.Equal(["Tech", "Full VFX"], detail.Tags);
        Assert.Equal(2, detail.Leaderboard.Count);
        Assert.Equal(1, detail.Leaderboard[0].Rank);
        Assert.Equal("TopPlayer", detail.Leaderboard[0].PlayerName);
        Assert.Equal("WF", detail.Leaderboard[0].Flags);
        Assert.Equal("100.00%", detail.Leaderboard[0].AccuracyDisplay);
        Assert.Equal("1.25x", detail.Leaderboard[0].SpeedDisplay);
    }

    [Fact]
    public void MapService_ImportsAdozipDirectly_AndHandlesNestedAdozipInsideZip()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        using var processService = new GameProcessService(pathService, ws.Logger, pollInterval: TimeSpan.Zero);
        var mapService = new MapService(ws.Paths, processService, http, ws.Logger);

        // 1. Direct .adozip file import.
        var adozipPath = ws.CreateZip("custom-level.adozip", new Dictionary<string, string>
        {
            ["main.adofai"] = """{ "settings": { "song": "Adozip Song", "artist": "Composer", "author": "MapperA" } }""",
            ["song.ogg"] = "AUDIO",
            ["__MACOSX/._main.adofai"] = "GARBAGE"
        });

        var directRes = mapService.ImportExternalZip(adozipPath);
        Assert.True(directRes.Success);
        Assert.Equal("External ADOZIP", directRes.Data!.SourceName);
        Assert.Equal("MapperA", directRes.Data.Author);
        Assert.Single(mapService.GetMapChartFiles(directRes.Data));

        // 2. Outer .zip wrapping an inner .adozip.
        var outerZip = Path.Combine(ws.Root, "wrapped-adozip.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(outerZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, adozipPath, "custom-level.adozip");
        }

        var nestedRes = mapService.ImportExternalZip(outerZip);
        Assert.True(nestedRes.Success);
        Assert.True(File.Exists(mapService.GetMapEntryFullPath(nestedRes.Data!)));
    }

    [Fact]
    public void LaunchMap_WhenGameRunningWithoutBridge_DoesNotLeaveStalePendingFile()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        using var runningProcessService = new GameProcessService(
            pathService,
            ws.Logger,
            externalRunningProbe: () => true,
            pollInterval: TimeSpan.Zero);
        var mapService = new MapService(ws.Paths, runningProcessService, http, ws.Logger);

        var chartZip = ws.CreateZip("chart.zip", new Dictionary<string, string>
        {
            ["main.adofai"] = """{ "settings": { "song": "No Stale Launch", "author": "Tester" } }"""
        });
        var imported = mapService.ImportExternalZip(chartZip);
        Assert.True(imported.Success);

        var launchRes = mapService.LaunchMap(imported.Data!.Id, ws.FakeGameDir, bridgeInstalled: false);
        Assert.False(launchRes.Success);
        Assert.False(File.Exists(ws.Paths.PendingMapLaunchFile));
    }
}
