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
}
