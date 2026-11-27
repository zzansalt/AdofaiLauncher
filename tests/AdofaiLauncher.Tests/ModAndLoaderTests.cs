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
        Assert.Equal("KeyViewer", res.Data!.Id);
        Assert.Equal("c3nb", res.Data.Author);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "KeyViewer", "KeyViewer.dll")));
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
}
