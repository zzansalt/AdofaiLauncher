using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Xunit;

namespace AdofaiLauncher.Tests;

public sealed class ModAndLoaderTests
{
    [Fact]
    public async Task ModLoader_InstallUpdateUninstall_PreservesOriginalGameFiles()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var loader = new ModLoaderService(pathService, ws.Paths, http, ws.Logger);

        Assert.Equal(ModLoaderState.NotInstalled, loader.GetStatus(ws.FakeGameDir).State);

        var ummZipV1 = ws.CreateZip("umm-v1.zip", new Dictionary<string, string>
        {
            ["UnityModManagerInstaller/winhttp_x64.dll"] = "DOORSTOP_V1",
            ["UnityModManagerInstaller/UnityModManager.dll"] = "UMM_V1",
            ["UnityModManagerInstaller/0Harmony.dll"] = "HARMONY_V1",
            ["UnityModManagerInstaller/IrisSkin4.dll"] = "GUI_ONLY_SHOULD_SKIP"
        });

        var installRes = await loader.InstallOrUpdateAsync(ws.FakeGameDir, isUpdate: false, isGameRunning: false, customPackageSource: ummZipV1);
        Assert.True(installRes.Success);
        Assert.Equal(ModLoaderState.Installed, installRes.Data!.State);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "winhttp.dll")));
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "doorstop_config.ini")));
        Assert.True(File.Exists(Path.Combine(ws.FakeDataDir, "Managed", "UnityModManager", "Config.xml")));
        Assert.False(File.Exists(Path.Combine(ws.FakeDataDir, "Managed", "UnityModManager", "IrisSkin4.dll")));
        var paramsXml = File.ReadAllText(UmmParamsStore.GetParamsXmlPath(ws.FakeDataDir));
        Assert.Contains("Malgun Gothic", paramsXml);

        var ummZipV2 = ws.CreateZip("umm-v2.zip", new Dictionary<string, string>
        {
            ["x64/winhttp.dll"] = "DOORSTOP_V2",
            ["UnityModManager/UnityModManager.dll"] = "UMM_V2"
        });

        var updateRes = await loader.InstallOrUpdateAsync(ws.FakeGameDir, isUpdate: true, isGameRunning: false, customPackageSource: ummZipV2);
        Assert.True(updateRes.Success);
        Assert.Equal("UMM_V2", File.ReadAllText(Path.Combine(ws.FakeDataDir, "Managed", "UnityModManager", "UnityModManager.dll")));

        var uninstallRes = loader.Uninstall(ws.FakeGameDir, isGameRunning: false);
        Assert.True(uninstallRes.Success);
        Assert.Equal(ModLoaderState.NotInstalled, uninstallRes.Data!.State);

        // Original game files must never be modified or deleted.
        Assert.Equal("ORIGINAL_GAME_EXE", File.ReadAllText(ws.FakeGameExe));
        Assert.Equal("ORIGINAL_ASSEMBLY_CSHARP", File.ReadAllText(ws.FakeAssemblyCSharp));
    }

    [Fact]
    public async Task ModService_InstallUpdateToggleDelete_AndRejectsDuplicateAndUntrackedDelete()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);

        var modZipV1 = ws.CreateZip("samplemod-v1.zip", new Dictionary<string, string>
        {
            ["SampleMod/Info.json"] = """{"Id":"SampleMod","DisplayName":"Sample Mod","Author":"OriginalAuthor","Version":"1.0.0"}""",
            ["SampleMod/SampleMod.dll"] = "DLL_V1"
        });

        var catalogV1 = new ModCatalogItem
        {
            Id = "SampleMod",
            Name = "Sample Mod",
            Version = "1.0.0",
            Author = "OriginalAuthor",
            SourceName = "GitHub",
            SourceUrl = "https://github.com/example/SampleMod",
            DownloadUrl = modZipV1
        };

        var install = await modService.InstallModAsync(ws.FakeGameDir, catalogV1, isGameRunning: false);
        Assert.True(install.Success);

        // Duplicate install must fail.
        var duplicate = await modService.InstallModAsync(ws.FakeGameDir, catalogV1, isGameRunning: false);
        Assert.False(duplicate.Success);

        // Simulate user settings inside mod folder.
        var userSettingsPath = Path.Combine(ws.FakeGameDir, "Mods", "SampleMod", "Settings.xml");
        File.WriteAllText(userSettingsPath, "<Settings>user-value</Settings>");

        // Update must preserve Settings.xml and replace DLL.
        var modZipV2 = ws.CreateZip("samplemod-v2.zip", new Dictionary<string, string>
        {
            ["SampleMod/Info.json"] = """{"Id":"SampleMod","DisplayName":"Sample Mod","Author":"OriginalAuthor","Version":"2.0.0"}""",
            ["SampleMod/SampleMod.dll"] = "DLL_V2"
        });
        var catalogV2 = new ModCatalogItem
        {
            Id = "SampleMod",
            Name = "Sample Mod",
            Version = "2.0.0",
            Author = "OriginalAuthor",
            SourceName = "GitHub",
            SourceUrl = "https://github.com/example/SampleMod",
            DownloadUrl = modZipV2
        };

        var update = await modService.UpdateModAsync(ws.FakeGameDir, catalogV2, isGameRunning: false);
        Assert.True(update.Success);
        Assert.Equal("DLL_V2", File.ReadAllText(Path.Combine(ws.FakeGameDir, "Mods", "SampleMod", "SampleMod.dll")));
        Assert.Equal("<Settings>user-value</Settings>", File.ReadAllText(userSettingsPath));

        // Toggle enable/disable updates Params.xml.
        var disable = modService.SetModEnabled(ws.FakeGameDir, "SampleMod", false, isGameRunning: false);
        Assert.True(disable.Success);

        var installedList = modService.GetInstalledMods(ws.FakeGameDir, [catalogV2]);
        var modView = Assert.Single(installedList.Data!);
        Assert.False(modView.IsEnabled);
        Assert.Equal("OriginalAuthor", modView.Author);
        Assert.Equal("GitHub", modView.SourceName);
        Assert.Equal("2.0.0", modView.Version);

        // Untracked manual mod cannot be deleted by launcher.
        var manualModDir = Path.Combine(ws.FakeGameDir, "Mods", "ManualMod");
        Directory.CreateDirectory(manualModDir);
        File.WriteAllText(Path.Combine(manualModDir, "Info.json"), """{"Id":"ManualMod","DisplayName":"Manual"}""");
        var untrackedDelete = modService.DeleteMod(ws.FakeGameDir, "ManualMod", isGameRunning: false);
        Assert.False(untrackedDelete.Success);
        Assert.True(Directory.Exists(manualModDir));

        // Tracked mod deletes cleanly without touching manual mod or game files.
        var delete = modService.DeleteMod(ws.FakeGameDir, "SampleMod", isGameRunning: false);
        Assert.True(delete.Success);
        Assert.False(Directory.Exists(Path.Combine(ws.FakeGameDir, "Mods", "SampleMod")));
        Assert.True(Directory.Exists(manualModDir));
        Assert.Equal("ORIGINAL_GAME_EXE", File.ReadAllText(ws.FakeGameExe));
    }

    [Fact]
    public async Task ModService_RejectsZipSlipArchive()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var modService = new ModService(new GamePathService(ws.Logger), ws.Paths, http, ws.Logger);

        var evilZip = ws.CreateZip("evil.zip", new Dictionary<string, string>
        {
            ["../../evil.txt"] = "pwned",
            ["Info.json"] = """{"Id":"Evil"}"""
        });

        var res = await modService.InstallModAsync(ws.FakeGameDir, new ModCatalogItem
        {
            Id = "Evil",
            Name = "Evil",
            DownloadUrl = evilZip
        }, isGameRunning: false);

        Assert.False(res.Success);
    }

    [Fact]
    public async Task ModService_InstallFromZip_SupportsLowercaseInfoJson()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var modService = new ModService(new GamePathService(ws.Logger), ws.Paths, http, ws.Logger);

        var localZip = ws.CreateZip("KeyViewer.zip", new Dictionary<string, string>
        {
            ["info.json"] = """{"Id":"KeyViewer","DisplayName":"KeyViewer","Author":"c3nb","Version":"4.13.1"}""",
            ["KeyViewer.dll"] = "DLL_CONTENT"
        });

        var res = await modService.InstallFromZipAsync(ws.FakeGameDir, localZip, isGameRunning: false);
        Assert.True(res.Success);
        var installed = Assert.Single(res.Data!);
        Assert.Equal("KeyViewer", installed.Id);
        Assert.Equal("c3nb", installed.Author);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "KeyViewer", "KeyViewer.dll")));
    }

    [Fact]
    public async Task ModService_InstallsAllModsFromMultiModZipAndNestedZipBundle()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var modService = new ModService(new GamePathService(ws.Logger), ws.Paths, http, ws.Logger);

        // 1. Single ZIP containing two distinct mod folders.
        var multiFolderZip = ws.CreateZip("BundleTwoMods.zip", new Dictionary<string, string>
        {
            ["ModAlpha/Info.json"] = """{"Id":"ModAlpha","DisplayName":"Mod Alpha","Author":"DevA","Version":"1.2.0"}""",
            ["ModAlpha/ModAlpha.dll"] = "ALPHA_DLL",
            ["ModBeta/Info.json"] = """{"Id":"ModBeta","DisplayName":"Mod Beta","Author":"DevB","Version":"2.0.0"}""",
            ["ModBeta/ModBeta.dll"] = "BETA_DLL",
            ["__MACOSX/ModAlpha/._Info.json"] = "GARBAGE"
        });

        var multiRes = await modService.InstallFromZipAsync(ws.FakeGameDir, multiFolderZip, isGameRunning: false);
        Assert.True(multiRes.Success);
        Assert.Equal(2, multiRes.Data!.Count);
        Assert.Contains(multiRes.Data, m => m.Id == "ModAlpha" && m.Author == "DevA");
        Assert.Contains(multiRes.Data, m => m.Id == "ModBeta" && m.Author == "DevB");
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "ModAlpha", "ModAlpha.dll")));
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "ModBeta", "ModBeta.dll")));

        // 2. Outer ZIP containing two nested mod ZIPs.
        var inner1 = ws.CreateZip("InnerOne.zip", new Dictionary<string, string>
        {
            ["InnerOne/Info.json"] = """{"Id":"InnerOne","DisplayName":"Inner One","Author":"DevC","Version":"1.0.0"}""",
            ["InnerOne/InnerOne.dll"] = "ONE_DLL"
        });
        var inner2 = ws.CreateZip("InnerTwo.zip", new Dictionary<string, string>
        {
            ["InnerTwo/Info.json"] = """{"Id":"InnerTwo","DisplayName":"Inner Two","Author":"DevD","Version":"1.0.0"}""",
            ["InnerTwo/InnerTwo.dll"] = "TWO_DLL"
        });
        var nestedBundleZip = Path.Combine(ws.Root, "NestedBundle.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(nestedBundleZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, inner1, "InnerOne.zip");
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, inner2, "InnerTwo.zip");
        }

        var nestedRes = await modService.InstallFromZipAsync(ws.FakeGameDir, nestedBundleZip, isGameRunning: false);
        Assert.True(nestedRes.Success);
        Assert.Equal(2, nestedRes.Data!.Count);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "InnerOne", "InnerOne.dll")));
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "InnerTwo", "InnerTwo.dll")));
    }

    [Fact]
    public void ModService_InstallBridgeMod_CopiesAssetsAndEnablesInParams()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var modService = new ModService(new GamePathService(ws.Logger), ws.Paths, http, ws.Logger);

        var bridgeSrc = Path.Combine(ws.Root, "bridge-assets");
        Directory.CreateDirectory(bridgeSrc);
        File.WriteAllText(Path.Combine(bridgeSrc, "AdofaiLauncherBridge.dll"), "BRIDGE_DLL");
        File.WriteAllText(Path.Combine(bridgeSrc, "Info.json"), """{"Id":"AdofaiLauncherBridge","DisplayName":"AdofaiLauncher Map Bridge"}""");

        Assert.False(modService.IsBridgeModInstalled(ws.FakeGameDir));

        var res = modService.InstallBridgeMod(ws.FakeGameDir, bridgeSrc, isGameRunning: false);
        Assert.True(res.Success);
        Assert.True(modService.IsBridgeModInstalled(ws.FakeGameDir));

        var states = UmmParamsStore.ReadEnabledStates(ws.FakeDataDir);
        Assert.True(states[ModService.BridgeModId]);
    }

    [Fact]
    public void ModCatalogProvider_ParsesTufModsPayload_AndResolvesGitHubReleaseTagUrl()
    {
        const string tufModsJson = """
        {
          "total": 1,
          "hasMore": false,
          "mods": [
            {
              "id": 161,
              "slug": "tufhelper",
              "name": "TUFHelper",
              "creatorUsername": "coyami_ke",
              "version": "3.2.0",
              "description": "**Updated UI** <:V_lrad:123456> [Cloudflare](https://one.one.one.one/) https://example.com/raw",
              "downloadUrl": "https://github.com/coyami-ke/TUFHelper/releases/tag/v3.2.0",
              "imageUrl": "https://api.tuforums.com/cdn/images/mod_icon/test/original",
              "sourceUploadedAt": "2026-12-03T14:56:44.000Z",
              "isPinned": true,
              "likes": 14,
              "downloadCount": 1635,
              "tags": [{ "name": "Gameplay" }, { "name": "Overlay" }]
            }
          ]
        }
        """;

        var items = AdofaiLauncher.Core.Providers.JsonModCatalogProvider.ParseCatalogJson(tufModsJson);
        var mod = Assert.Single(items);
        Assert.Equal("tufhelper", mod.Id);
        Assert.Equal("TUFHelper", mod.Name);
        Assert.Equal("coyami_ke", mod.Author);
        Assert.Equal("TUF Mods", mod.SourceName);
        Assert.Equal("https://tuforums.com/mods/tufhelper", mod.SourceUrl);
        Assert.Equal(1635, mod.DownloadCount);
        Assert.Equal(14, mod.Likes);
        Assert.True(mod.IsPinned);
        Assert.DoesNotContain("<:V_lrad:", mod.Description);
        Assert.Contains("Updated UI", mod.Description);
        Assert.Contains("Updated UI", mod.FullDescription);
        Assert.Equal("https://api.tuforums.com/cdn/images/mod_icon/test/original", mod.ImageUrl);
        Assert.NotNull(mod.UpdatedAtUtc);
        Assert.Equal(["Gameplay", "Overlay"], mod.Tags);

        Assert.Equal(
            "https://api.github.com/repos/coyami-ke/TUFHelper/releases/tags/v3.2.0",
            ModService.TryBuildGitHubReleaseApiUrl("https://github.com/coyami-ke/TUFHelper/releases/tag/v3.2.0"));
        Assert.Equal(
            "https://api.github.com/repos/coyami-ke/TUFHelper/releases/tags/v3.2.0",
            ModService.TryBuildGitHubReleaseApiUrl("https://github.com/coyami-ke/TUFHelper/releases/download/v3.2.0/TUFHelper_3.2.0.Linux.zip"));
        Assert.Equal(
            "https://api.github.com/repos/coyami-ke/TUFHelper/releases/latest",
            ModService.TryBuildGitHubReleaseApiUrl("https://github.com/coyami-ke/TUFHelper/releases"));
        Assert.Null(ModService.TryBuildGitHubReleaseApiUrl("https://api.tuforums.com/cdn/abc-123"));
    }

    [Fact]
    public void ParseReleaseZipAssets_PrioritizesWindowsAssetAndFiltersNonZips()
    {
        const string releaseJson = """
        {
          "assets": [
            { "name": "checksums.sha256", "size": 512, "browser_download_url": "https://example.com/checksums.sha256" },
            { "name": "TUFHelper_3.2.0.Linux.zip", "size": 1048576, "browser_download_url": "https://example.com/TUFHelper_3.2.0.Linux.zip" },
            { "name": "TUFHelper_3.2.0.OSX.zip", "size": 1100000, "browser_download_url": "https://example.com/TUFHelper_3.2.0.OSX.zip" },
            { "name": "TUFHelper_3.2.0.Windows.zip", "size": 2097152, "browser_download_url": "https://example.com/TUFHelper_3.2.0.Windows.zip" }
          ]
        }
        """;

        var assets = ModService.ParseReleaseZipAssets(releaseJson);
        Assert.Equal(3, assets.Count);
        Assert.Equal("TUFHelper_3.2.0.Windows.zip", assets[0].Name);
        Assert.True(assets[0].IsRecommended);
        Assert.Equal("2.00 MB", assets[0].SizeDisplay);
        Assert.False(assets[1].IsRecommended);
        Assert.False(assets[2].IsRecommended);
    }

    [Fact]
    public async Task InstallMod_WithDownloadUrlOverride_InstallsChosenPackage()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);

        var linuxZip = ws.CreateZip("TUFHelper.Linux.zip", new Dictionary<string, string>
        {
            ["TUFHelper/Info.json"] = """{"Id":"TUFHelper","DisplayName":"TUFHelper","Author":"coyami-ke","Version":"3.2.0-linux"}""",
            ["TUFHelper/TUFHelper.dll"] = "LINUX_DLL"
        });
        var windowsZip = ws.CreateZip("TUFHelper.Windows.zip", new Dictionary<string, string>
        {
            ["TUFHelper/Info.json"] = """{"Id":"TUFHelper","DisplayName":"TUFHelper","Author":"coyami-ke","Version":"3.2.0-win"}""",
            ["TUFHelper/TUFHelper.dll"] = "WIN_DLL",
            ["TUFHelper/win/bundle"] = "WIN_BUNDLE"
        });

        var catalogItem = new ModCatalogItem
        {
            Id = "TUFHelper",
            Name = "TUFHelper",
            Version = "3.2.0",
            Author = "coyami-ke",
            SourceName = "TUF Mods",
            DownloadUrl = linuxZip
        };

        var result = await modService.InstallModAsync(
            ws.FakeGameDir,
            catalogItem,
            isGameRunning: false,
            downloadUrlOverride: windowsZip);

        Assert.True(result.Success, result.Message + " " + result.ErrorDetail);
        Assert.NotNull(result.Data);
        var installed = Assert.Single(result.Data);
        Assert.Equal("3.2.0-win", installed.Version);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "TUFHelper", "win", "bundle")));
    }

    [Fact]
    public void VersionComparer_ComparesSemVerAndIgnoresUnknownPlaceholders()
    {
        Assert.True(VersionComparer.IsNewerVersion("0.32.5.0", "0.34.2"));
        Assert.False(VersionComparer.IsNewerVersion("0.34.2.0", "0.34.2"));
        Assert.False(VersionComparer.IsNewerVersion("v2.0.0", "2.0.0"));
        Assert.False(VersionComparer.IsNewerVersion("2.0.0", "1.9.5"));
        Assert.False(VersionComparer.IsNewerVersion("2.0.0", "-"));
        Assert.False(VersionComparer.IsNewerVersion("2.0.0", ""));
        Assert.False(VersionComparer.IsNewerVersion("2.0.0", "unknown"));
        Assert.True(VersionComparer.IsNewerVersion("1.0.0-beta1", "1.0.0"));
        Assert.False(VersionComparer.IsNewerVersion("1.0.0", "1.0.0-beta1"));
    }

    [Fact]
    public void ModLoader_ParseLatestReleaseJson_ExtractsVersionAndInstallerZip()
    {
        const string json = """
        {
          "tag_name": "0.34.2",
          "html_url": "https://github.com/newman55/unity-mod-manager/releases/tag/0.34.2",
          "assets": [
            { "name": "notes.txt", "browser_download_url": "https://example.com/notes.txt" },
            { "name": "UnityModManagerInstaller.zip", "browser_download_url": "https://github.com/newman55/unity-mod-manager/releases/download/0.34.2/UnityModManagerInstaller.zip" }
          ]
        }
        """;

        var release = ModLoaderService.ParseLatestReleaseJson(json);
        Assert.NotNull(release);
        Assert.Equal("0.34.2", release.Version);
        Assert.EndsWith("UnityModManagerInstaller.zip", release.DownloadUrl);
    }

    [Fact]
    public async Task GetInstalledMods_OnlyFlagsStrictlyNewerValidCatalogVersions()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);

        var zipA = ws.CreateZip("mod-a.zip", new Dictionary<string, string>
        {
            ["ModA/Info.json"] = """{"Id":"ModA","DisplayName":"Mod A","Version":"2.0.0"}""",
            ["ModA/ModA.dll"] = "DLL"
        });
        var zipB = ws.CreateZip("mod-b.zip", new Dictionary<string, string>
        {
            ["ModB/Info.json"] = """{"Id":"ModB","DisplayName":"Mod B","Version":"1.2.0"}""",
            ["ModB/ModB.dll"] = "DLL"
        });

        await modService.InstallFromZipAsync(ws.FakeGameDir, zipA, isGameRunning: false);
        await modService.InstallFromZipAsync(ws.FakeGameDir, zipB, isGameRunning: false);

        var catalog = new List<ModCatalogItem>
        {
            new() { Id = "moda", Name = "Mod A", Version = "-", DownloadUrl = "https://example.com/a.zip" },
            new() { Id = "modb", Name = "Mod B", Version = "v1.3.0", DownloadUrl = "https://example.com/b.zip" }
        };

        var installed = modService.GetInstalledMods(ws.FakeGameDir, catalog);
        Assert.True(installed.Success);
        var modA = Assert.Single(installed.Data!, m => m.Id == "ModA");
        var modB = Assert.Single(installed.Data!, m => m.Id == "ModB");

        Assert.Null(modA.AvailableUpdateVersion);
        Assert.False(modA.HasUpdate);
        Assert.Equal("1.3.0", modB.AvailableUpdateVersion);
        Assert.True(modB.HasUpdate);
    }
}
