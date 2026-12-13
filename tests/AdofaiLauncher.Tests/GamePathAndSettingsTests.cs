using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Xunit;

namespace AdofaiLauncher.Tests;

public sealed class GamePathAndSettingsTests
{
    [Fact]
    public void ValidateGamePath_AcceptsValidGameDir_AndRejectsInvalidDir()
    {
        using var ws = new TestWorkspace();
        var service = new GamePathService(ws.Logger);

        var ok = service.ValidateGamePath(ws.FakeGameDir);
        Assert.True(ok.IsValid);
        Assert.Equal(ws.FakeGameExe, ok.ExecutablePath);
        Assert.Equal(ws.FakeDataDir, ok.DataDirectoryPath);

        var bad = service.ValidateGamePath(ws.Root);
        Assert.False(bad.IsValid);
    }

    [Fact]
    public void AutoDetectGamePath_FindsGameViaSteamLibraryFoldersVdf()
    {
        using var ws = new TestWorkspace();
        var steamRoot = Path.Combine(ws.Root, "Steam");
        var extraLib = Path.Combine(ws.Root, "SteamLib2");
        var gameDir = Path.Combine(extraLib, "steamapps", "common", "A Dance of Fire and Ice");
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        Directory.CreateDirectory(Path.Combine(gameDir, "A Dance of Fire and Ice_Data"));
        File.WriteAllText(Path.Combine(gameDir, "A Dance of Fire and Ice.exe"), "exe");

        var escapedLib = extraLib.Replace(@"\", @"\\");
        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
            $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path" "{{escapedLib}}"
                }
            }
            """);

        var service = new GamePathService(ws.Logger, () => steamRoot);
        var detected = service.AutoDetectGamePath();

        Assert.True(detected.IsValid);
        Assert.Equal(Path.GetFullPath(gameDir), detected.NormalizedPath);
    }

    [Fact]
    public void SettingsService_PersistsAcrossReload_AndRejectsUnsupportedSchemaVersion()
    {
        using var ws = new TestWorkspace();
        var service = new LauncherSettingsService(ws.Paths, ws.Logger);

        var defaultSettings = service.Load();
        Assert.Equal("en", defaultSettings.Language);
        Assert.Equal("https://github.com/zzansalt/AdofaiLauncher", defaultSettings.UpdateRepositoryUrl);

        var settings = new LauncherSettings
        {
            GamePath = ws.FakeGameDir,
            ActiveInstanceId = "inst-1",
            TufApiBaseUrl = "https://example.test/tuf",
            Language = "ko"
        };
        service.Save(settings);

        var reloaded = service.Load();
        Assert.Equal(ws.FakeGameDir, reloaded.GamePath);
        Assert.Equal("inst-1", reloaded.ActiveInstanceId);
        Assert.Equal("https://example.test/tuf", reloaded.TufApiBaseUrl);
        Assert.Equal("ko", reloaded.Language);

        File.WriteAllText(ws.Paths.SettingsFile, """{ "schemaVersion": 999 }""");
        Assert.Throws<InvalidDataException>(() => service.Load());
    }

    [Fact]
    public void FileLogger_WritesAndReadsDailyLogFile()
    {
        using var ws = new TestWorkspace();
        ws.Logger.Info("Test", "Hello launcher log");

        Assert.True(File.Exists(ws.Logger.CurrentLogFilePath));
        var lines = ws.Logger.ReadRecentLines(10);
        Assert.Contains(lines, l => l.Contains("Hello launcher log"));
    }

    [Fact]
    public void GitHubReleaseProvider_ParsesMarkdownBlocks_AndExtractsMarkdownAndHtmlImages()
    {
        Assert.True(AdofaiLauncher.Core.Providers.GitHubReleaseProvider.TryParseOwnerRepo(
            "https://github.com/zzansalt/AdofaiLauncher", out var owner, out var repo));
        Assert.Equal("zzansalt", owner);
        Assert.Equal("AdofaiLauncher", repo);

        const string releaseJson = """
        {
          "tag_name": "v1.0.3",
          "name": "AdofaiLauncher v1.0.3",
          "html_url": "https://github.com/zzansalt/AdofaiLauncher/releases/tag/v1.0.3",
          "published_at": "2026-12-13T12:00:00Z",
          "body": "## What's New\n- **Release Notes Modal** added\n- TUF Mods download sort\n![Preview](https://github.com/user-attachments/assets/sample-img-1)\n<img width=\"600\" src=\"https://raw.githubusercontent.com/zzansalt/AdofaiLauncher/main/assets/brand/adofailauncher-icon-512.png\" />"
        }
        """;

        var notes = AdofaiLauncher.Core.Providers.GitHubReleaseProvider.ParseReleaseJson(releaseJson);
        Assert.Equal("1.0.3", notes.Version);
        Assert.Equal("AdofaiLauncher v1.0.3", notes.Title);
        Assert.Equal(2, notes.SummaryLines.Count);
        Assert.Contains(notes.Blocks, b => b.IsHeading && b.Text == "What's New");
        Assert.Contains(notes.Blocks, b => b.IsBullet && b.Text == "Release Notes Modal added");
        var images = notes.Blocks.Where(b => b.IsImage).ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal("https://github.com/user-attachments/assets/sample-img-1", images[0].ImageUrl);
        Assert.Equal("https://raw.githubusercontent.com/zzansalt/AdofaiLauncher/main/assets/brand/adofailauncher-icon-512.png", images[1].ImageUrl);
    }
}
