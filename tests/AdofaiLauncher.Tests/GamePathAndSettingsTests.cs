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

        var malformed = service.ValidateGamePath("C:\\Invalid:Middle|Path*?");
        Assert.False(malformed.IsValid);
    }

    [Fact]
    public async Task GameProcessService_DetectsPreLaunchedExternalExit_AndExternalStart()
    {
        using var ws = new TestWorkspace();
        var pathService = new GamePathService(ws.Logger);
        var externalAlive = true;

        using var processService = new GameProcessService(
            pathService,
            ws.Logger,
            externalRunningProbe: () => Volatile.Read(ref externalAlive),
            pollInterval: TimeSpan.FromMilliseconds(35));

        // 1. ADOFAI was already running before launcher startup.
        Assert.True(processService.IsGameRunning);

        var exitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        processService.RunningStateChanged += running =>
        {
            if (!running)
                exitTcs.TrySetResult(false);
            else
                startTcs.TrySetResult(true);
        };

        // 2. ADOFAI exits externally while launcher is open -> launcher must detect exit.
        Volatile.Write(ref externalAlive, false);
        var exitedState = await exitTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(exitedState);
        Assert.False(processService.IsGameRunning);

        // 3. ADOFAI is launched externally (e.g. via Steam) -> launcher must detect start.
        Volatile.Write(ref externalAlive, true);
        var startedState = await startTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(startedState);
        Assert.True(processService.IsGameRunning);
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

    [Fact]
    public async Task ResetServices_ResetModsMapsAndSettingsSafely()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        using var processService = new GameProcessService(pathService, ws.Logger, pollInterval: TimeSpan.Zero);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);
        var mapService = new MapService(ws.Paths, processService, http, ws.Logger);
        var instanceService = new InstanceService(ws.Paths, pathService, processService, modService, ws.Logger);
        var settingsService = new LauncherSettingsService(ws.Paths, ws.Logger);

        // Install a mod + map + customize settings.
        var modZip = ws.CreateZip("SampleMod.zip", new Dictionary<string, string>
        {
            ["SampleMod/Info.json"] = """{"Id":"SampleMod","DisplayName":"Sample Mod","Version":"1.0.0"}""",
            ["SampleMod/SampleMod.dll"] = "DLL"
        });
        var modRes = await modService.InstallFromZipAsync(ws.FakeGameDir, modZip, isGameRunning: false);
        Assert.True(modRes.Success);
        var defaultInst = instanceService.EnsureDefaultInstance();
        instanceService.SyncModIntoInstance(defaultInst.Id, modRes.Data![0], enabled: true);

        var mapZip = ws.CreateZip("SampleMap.zip", new Dictionary<string, string>
        {
            ["main.adofai"] = """{ "settings": { "song": "Test Song", "author": "Tester" } }"""
        });
        Assert.True(mapService.ImportExternalZip(mapZip).Success);

        var customSettings = settingsService.Load();
        customSettings.Language = "ko";
        customSettings.IsDarkTheme = true;
        customSettings.ModCatalogUrl = "https://example.test/mods.json";
        settingsService.Save(customSettings);

        // Reset mods must fail while game is running.
        Assert.False(modService.ResetAllMods(ws.FakeGameDir, isGameRunning: true).Success);

        // Reset mods clears Mods folder, store, metadata, Params.xml states, and instance lists without touching game exe.
        Assert.True(modService.ResetAllMods(ws.FakeGameDir, isGameRunning: false).Success);
        instanceService.ClearAllInstanceMods();
        Assert.Empty(Directory.GetDirectories(Path.Combine(ws.FakeGameDir, "Mods")));
        Assert.Empty(Directory.GetDirectories(ws.Paths.ModStoreDirectory));
        Assert.Empty(modService.LoadMetadata().Mods);
        Assert.Empty(UmmParamsStore.ReadEnabledStates(ws.FakeDataDir));
        Assert.Empty(instanceService.LoadInstanceConfig(defaultInst.Id)!.Mods);
        Assert.Equal("ORIGINAL_GAME_EXE", File.ReadAllText(ws.FakeGameExe));

        // Reset maps clears map store and metadata.
        Assert.True(mapService.ResetAllMaps().Success);
        Assert.Empty(Directory.GetDirectories(ws.Paths.MapStoreDirectory));
        Assert.Empty(mapService.GetInstalledMaps());

        // Reset settings restores defaults while preserving LastSeenAppVersion.
        var reset = settingsService.Reset(preserveLastSeenAppVersion: "1.0.3");
        Assert.Equal("en", reset.Language);
        Assert.False(reset.IsDarkTheme);
        Assert.Equal(string.Empty, reset.ModCatalogUrl);
        Assert.Equal("1.0.3", reset.LastSeenAppVersion);
    }
}
