using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Xunit;

namespace AdofaiLauncher.Tests;

public sealed class InstanceServiceTests
{
    [Fact]
    public async Task InstanceService_CreateCloneSwitchDelete_IsolatesModsAndConfigs_AndBlocksWhenRunning()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);
        var instanceService = new InstanceService(ws.Paths, pathService, processService, modService, ws.Logger);

        // Install two mods into shared store.
        var zipA = ws.CreateZip("modA.zip", new Dictionary<string, string>
        {
            ["ModA/Info.json"] = """{"Id":"ModA","DisplayName":"Mod A","Author":"A","Version":"1.0"}""",
            ["ModA/ModA.dll"] = "DLL_A"
        });
        var zipB = ws.CreateZip("modB.zip", new Dictionary<string, string>
        {
            ["ModB/Info.json"] = """{"Id":"ModB","DisplayName":"Mod B","Author":"B","Version":"1.0"}""",
            ["ModB/ModB.dll"] = "DLL_B"
        });

        await modService.InstallModAsync(ws.FakeGameDir, new ModCatalogItem { Id = "ModA", Name = "Mod A", DownloadUrl = zipA }, false);
        await modService.InstallModAsync(ws.FakeGameDir, new ModCatalogItem { Id = "ModB", Name = "Mod B", DownloadUrl = zipB }, false);

        var inst1 = instanceService.CreateInstance("Profile1", "-windowed").Data!;
        inst1.Mods.Add(new InstanceModEntry { ModId = "ModA", FolderName = "ModA", Enabled = true });
        instanceService.SaveInstanceConfig(inst1);

        // Clone Profile1 -> Profile2 and give Profile2 different mod set.
        var inst2 = instanceService.CloneInstance(inst1.Id, "Profile2").Data!;
        inst2.Mods.Clear();
        inst2.Mods.Add(new InstanceModEntry { ModId = "ModB", FolderName = "ModB", Enabled = false });
        instanceService.SaveInstanceConfig(inst2);

        // Switch to Profile1: only ModA deployed, enabled=true.
        var sw1 = instanceService.SwitchInstance(inst1.Id, null, ws.FakeGameDir, isGameRunning: false);
        Assert.True(sw1.Success);
        Assert.True(Directory.Exists(Path.Combine(ws.FakeGameDir, "Mods", "ModA")));
        Assert.False(Directory.Exists(Path.Combine(ws.FakeGameDir, "Mods", "ModB")));
        File.WriteAllText(Path.Combine(ws.FakeGameDir, "Mods", "ModA", "Settings.xml"), "<Profile1/>");

        // Switch while game is running MUST be blocked.
        var blocked = instanceService.SwitchInstance(inst2.Id, inst1.Id, ws.FakeGameDir, isGameRunning: true);
        Assert.False(blocked.Success);

        // Switch to Profile2 while stopped: ModA removed from game Mods/, ModB deployed & disabled in Params.xml.
        var sw2 = instanceService.SwitchInstance(inst2.Id, inst1.Id, ws.FakeGameDir, isGameRunning: false);
        Assert.True(sw2.Success);
        Assert.False(Directory.Exists(Path.Combine(ws.FakeGameDir, "Mods", "ModA")));
        Assert.True(Directory.Exists(Path.Combine(ws.FakeGameDir, "Mods", "ModB")));
        var states = UmmParamsStore.ReadEnabledStates(ws.FakeDataDir);
        Assert.False(states["ModB"]);

        // Switch back to Profile1: Profile1's Settings.xml for ModA is restored!
        var sw1Back = instanceService.SwitchInstance(inst1.Id, inst2.Id, ws.FakeGameDir, isGameRunning: false);
        Assert.True(sw1Back.Success);
        Assert.Equal("<Profile1/>", File.ReadAllText(Path.Combine(ws.FakeGameDir, "Mods", "ModA", "Settings.xml")));

        // Delete active instance while game running is blocked; deleting inactive succeeds and preserves others.
        Assert.False(instanceService.DeleteInstance(inst1.Id, inst1.Id, isGameRunning: true).Success);
        Assert.True(instanceService.DeleteInstance(inst2.Id, inst1.Id, isGameRunning: false).Success);
        Assert.Single(instanceService.GetAllInstances());
    }

    [Fact]
    public void EnsureDefaultInstance_UsesEnglishNameByDefault()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);
        var instanceService = new InstanceService(ws.Paths, pathService, processService, modService, ws.Logger);

        AdofaiLauncher.Core.Localization.CoreStrings.CurrentLanguage = "en";
        var def = instanceService.EnsureDefaultInstance();
        Assert.Equal("Default Instance", def.Name);
        Assert.Equal(GameVersionIds.DefaultPublic, def.GameVersionId);
    }

    [Fact]
    public async Task GameVersionService_ParsesSteamBranches_RegistersLocalVersions_AndResolvesPerInstancePaths()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);
        var instanceService = new InstanceService(ws.Paths, pathService, processService, modService, ws.Logger);
        var versionService = new GameVersionService(ws.Paths, pathService, http, ws.Logger);

        // 1. Parse Valve VDF app_info_print output with public + private branches.
        const string sampleAppInfo = """
        "977950"
        {
            "depots"
            {
                "branches"
                {
                    "public"
                    {
                        "buildid"		"16000001"
                        "timeupdated"		"1730000000"
                    }
                    "beta"
                    {
                        "buildid"		"16000099"
                        "description"		"Public beta branch"
                    }
                    "older-2.9.8"
                    {
                        "buildid"		"14000100"
                        "description"		"Legacy 2.9.8"
                    }
                    "internal-qa"
                    {
                        "buildid"		"16000200"
                        "pwdrequired"		"1"
                        "description"		"Private QA"
                    }
                }
            }
        }
        """;

        var parsedBranches = GameVersionService.ParseSteamBranchesFromAppInfo(sampleAppInfo);
        Assert.Equal(4, parsedBranches.Count);
        Assert.Equal("public", parsedBranches[0].Name);
        Assert.Equal("16000001", parsedBranches[0].BuildId);
        Assert.Equal("public (build 16000001)", parsedBranches[0].ToString());
        Assert.Contains(parsedBranches, b => b.Name == "internal-qa" && b.PasswordRequired);

        // Verify AWC 2027 tournament preset is included in defaults and preserved when merging fetched branches.
        Assert.Contains(GameVersionService.GetDefaultPublicBranches(),
            b => b.Name == "awc2027" && b.PresetBetaPassword == "towardthetower" && b.PasswordRequired);
        var mergedBranches = GameVersionService.MergePresetBranches(parsedBranches);
        Assert.Contains(mergedBranches,
            b => b.Name == "awc2027" && b.PresetBetaPassword == "towardthetower");

        // Verify custom presets JSON file loads dynamically and custom versions root directory resolves properly.
        var customPresetsPath = Path.Combine(ws.Root, "steam-branch-presets.json");
        File.WriteAllText(customPresetsPath, """
        [
          { "name": "awc2027", "descriptionEn": "AWC 2027 Tournament", "descriptionKo": "AWC 2027 대회용", "betaPassword": "towardthetower" },
          { "name": "awc2028", "descriptionEn": "AWC 2028 Tournament", "descriptionKo": "AWC 2028 대회용", "betaPassword": "futurecode" }
        ]
        """);
        var loadedPresets = GameVersionService.LoadPresetBranches(customPresetsPath);
        Assert.Equal(2, loadedPresets.Count);
        Assert.Contains(loadedPresets, p => p.Name == "awc2028" && p.PresetBetaPassword == "futurecode");

        Assert.Equal(ws.Paths.VersionsDirectory, versionService.ResolveVersionsRootDirectory(null));
        var customRoot = Path.Combine(ws.Root, "CustomVersions");
        Assert.Equal(Path.GetFullPath(customRoot), versionService.ResolveVersionsRootDirectory(customRoot));

        // Verify ReadAppManifestMetadata extracts buildid, BetaKey, and PrivateDepots description,
        // and ValidateDownloadedBranch catches SteamCMD silent fallback to public.
        var fakeManifestDir = Path.Combine(ws.Root, "fake-awc", "steamapps");
        Directory.CreateDirectory(fakeManifestDir);
        File.WriteAllText(Path.Combine(fakeManifestDir, "appmanifest_977950.acf"), """
        "AppState"
        {
            "appid"		"977950"
            "buildid"		"27252795"
            "UserConfig"
            {
                "BetaKey"		"awc2027"
            }
            "PrivateDepots"
            {
                "branches"
                {
                    "awc2027"
                    {
                        "buildid"		"27252795"
                        "description"		"For AWC 2027 Participants"
                        "pwdrequired"		"1"
                    }
                }
            }
        }
        """);
        var manifest = GameVersionService.ReadAppManifestMetadata(Path.Combine(ws.Root, "fake-awc"));
        Assert.Equal("27252795", manifest.BuildId);
        Assert.Equal("awc2027", manifest.BetaKey);
        Assert.Equal("For AWC 2027 Participants", manifest.Description);

        Assert.True(GameVersionService.ValidateDownloadedBranch("awc2027", isPrivateBranch: true, actualBetaKey: "awc2027").Success);
        Assert.False(GameVersionService.ValidateDownloadedBranch("awc2027", isPrivateBranch: true, actualBetaKey: "").Success);
        Assert.False(GameVersionService.ValidateDownloadedBranch("awc2027", isPrivateBranch: true, actualBetaKey: "beta").Success);
        Assert.True(GameVersionService.ValidateDownloadedBranch("public", isPrivateBranch: false, actualBetaKey: "").Success);

        // Verify loginusers.vdf and SteamCMD config.vdf account name detection.
        var fakeLoginUsers = Path.Combine(ws.Root, "loginusers.vdf");
        File.WriteAllText(fakeLoginUsers, """
        "users"
        {
            "76561198000000001"
            {
                "AccountName"		"old_user"
                "MostRecent"		"0"
            }
            "76561198000000002"
            {
                "AccountName"		"active_player"
                "MostRecent"		"1"
            }
        }
        """);
        Assert.Equal("active_player", GameVersionService.ParseSteamLoginUsersAccount(fakeLoginUsers));

        var fakeSteamCmdCfg = Path.Combine(ws.Root, "config.vdf");
        File.WriteAllText(fakeSteamCmdCfg, """
        "InstallConfigStore"
        {
            "Software"
            {
                "Valve"
                {
                    "Steam"
                    {
                        "Accounts"
                        {
                            "cached_cmd_user"
                            {
                                "SteamID"		"76561198000000002"
                            }
                        }
                    }
                }
            }
        }
        """);
        Assert.Equal("cached_cmd_user", GameVersionService.ParseSteamCmdCachedAccount(fakeSteamCmdCfg));

        // 2. Default instance uses DefaultPublic and resolves to main GamePath.
        var defaultInst = instanceService.EnsureDefaultInstance();
        var defaultResolved = versionService.ResolveInstanceGamePath(defaultInst, ws.FakeGameDir);
        Assert.True(defaultResolved.Success);
        Assert.Equal(ws.FakeGameDir, defaultResolved.Data);

        // 3. Register a local private game version folder and assign it to a cloned instance.
        var localAltGameDir = Path.Combine(ws.Root, "ADOFAI-Private-r120");
        var localAltDataDir = Path.Combine(localAltGameDir, "A Dance of Fire and Ice_Data");
        Directory.CreateDirectory(localAltDataDir);
        File.WriteAllText(Path.Combine(localAltGameDir, "A Dance of Fire and Ice.exe"), "ALT_EXE");

        var reg = versionService.RegisterLocalVersion(localAltGameDir, "r120 Private", "private-r120", isPrivate: true);
        Assert.True(reg.Success);
        Assert.True(reg.Data!.IsPrivateBranch);
        Assert.True(reg.Data.IsLocalCustom);

        defaultInst.GameVersionId = reg.Data.Id;
        Assert.True(instanceService.SaveInstanceConfig(defaultInst).Success);

        var cloned = instanceService.CloneInstance(defaultInst.Id, "Cloned Private");
        Assert.True(cloned.Success);
        Assert.Equal(reg.Data.Id, cloned.Data!.GameVersionId);

        var altResolved = versionService.ResolveInstanceGamePath(cloned.Data, ws.FakeGameDir);
        Assert.True(altResolved.Success);
        Assert.Equal(Path.GetFullPath(localAltGameDir), altResolved.Data);

        // 4. Reject missing private beta code & invalid branch name before running SteamCMD.
        var missingCode = await versionService.DownloadSteamBranchAsync("secret-branch", "tester", betaPassword: "", isPrivateBranch: true);
        Assert.False(missingCode.Success);
        var badBranch = await versionService.DownloadSteamBranchAsync("bad branch;rm", "tester");
        Assert.False(badBranch.Success);

        // 5. Unlinking local version preserves external folder on disk and resets instances to DefaultPublic.
        Assert.False(versionService.DeleteVersion(GameVersionIds.DefaultPublic, isGameRunning: false).Success);
        Assert.True(versionService.DeleteVersion(reg.Data.Id, isGameRunning: false).Success);
        Assert.True(Directory.Exists(localAltGameDir));

        instanceService.ResetVersionOnInstances(reg.Data.Id);
        Assert.Equal(GameVersionIds.DefaultPublic, instanceService.LoadInstanceConfig(cloned.Data.Id)!.GameVersionId);
    }

    [Fact]
    public async Task ConPtyProcess_StripsAnsi_ParsesProgress_AndRunsRealWindowsCommand()
    {
        var stripped = ConPtyProcess.StripAnsiAndControlSequences("\x1B]0;SteamCMD\x07\x1B[32mUpdate state (0x61) downloading, progress: 42.75 (100 / 234)\x1B[0m\r\n");
        Assert.Equal("Update state (0x61) downloading, progress: 42.75 (100 / 234)\n", stripped);
        Assert.Equal(42.75, ConPtyProcess.TryParseSteamCmdProgressPercent(stripped));
        Assert.True(ConPtyProcess.LooksLikePasswordPrompt("Logging in user 'player' to Steam Public...\npassword:"));
        Assert.False(ConPtyProcess.LooksLikePasswordPrompt("Steam Guard code:"));
        Assert.Equal("\"C:\\My Dir\\steamcmd.exe\" +login user +force_install_dir \"C:\\My Versions\\awc2027\"",
            ConPtyProcess.BuildCommandLine(@"C:\My Dir\steamcmd.exe", ["+login", "user", "+force_install_dir", @"C:\My Versions\awc2027"]));

        if (OperatingSystem.IsWindows())
        {
            var captured = new System.Text.StringBuilder();
            using var conPty = new ConPtyProcess();
            conPty.OutputReceived += chunk => captured.Append(chunk);
            var cmdExe = Environment.GetEnvironmentVariable("ComSpec") ?? @"C:\Windows\System32\cmd.exe";
            var exit = await conPty.RunAsync(cmdExe, ["/c", "echo", "CONPTY_SMOKE_OK"], Environment.CurrentDirectory);
            Assert.Equal(0, exit);
            Assert.Contains("CONPTY_SMOKE_OK", captured.ToString());
        }
    }

    [Fact]
    public async Task PerInstanceUmmAndMods_PreserveModsOnUmmUninstallAndInstanceSwitch()
    {
        using var ws = new TestWorkspace();
        using var http = new HttpClient();
        var pathService = new GamePathService(ws.Logger);
        var processService = new GameProcessService(pathService, ws.Logger);
        var modLoader = new ModLoaderService(pathService, ws.Paths, http, ws.Logger);
        var modService = new ModService(pathService, ws.Paths, http, ws.Logger);
        var instanceService = new InstanceService(ws.Paths, pathService, processService, modService, ws.Logger, modLoader);

        // Install UMM once -> cached into shared store/umm.
        var ummZip = ws.CreateZip("umm-test.zip", new Dictionary<string, string>
        {
            ["UnityModManagerInstaller/winhttp_x64.dll"] = "DOORSTOP",
            ["UnityModManagerInstaller/UnityModManager.dll"] = "UMM_DLL"
        });
        Assert.True((await modLoader.InstallOrUpdateAsync(ws.FakeGameDir, isUpdate: false, isGameRunning: false, customPackageSource: ummZip)).Success);
        Assert.True(modLoader.HasCachedUmmStore());

        // Install a mod into Modded instance.
        var modZip = ws.CreateZip("KeepMod.zip", new Dictionary<string, string>
        {
            ["KeepMod/Info.json"] = """{"Id":"KeepMod","DisplayName":"Keep Mod","Version":"1.0.0"}""",
            ["KeepMod/KeepMod.dll"] = "MOD_DLL"
        });
        var modInstall = await modService.InstallFromZipAsync(ws.FakeGameDir, modZip, isGameRunning: false);
        Assert.True(modInstall.Success);

        var moddedInst = instanceService.CreateInstance("Modded").Data!;
        moddedInst.EnableUmm = true;
        moddedInst.Mods.Add(new InstanceModEntry { ModId = "KeepMod", FolderName = "KeepMod", Enabled = true });
        instanceService.SaveInstanceConfig(moddedInst);

        var vanillaInst = instanceService.CreateInstance("Vanilla").Data!;
        vanillaInst.EnableUmm = false;
        instanceService.SaveInstanceConfig(vanillaInst);

        // Switch to Vanilla: UMM is removed cleanly, Mods/KeepMod is removed from game dir,
        // BUT KeepMod MUST remain in shared store AND remain visible in GetInstalledMods!
        Assert.True(instanceService.SwitchInstance(vanillaInst.Id, moddedInst.Id, ws.FakeGameDir, isGameRunning: false).Success);
        Assert.Equal(ModLoaderState.NotInstalled, modLoader.GetStatus(ws.FakeGameDir).State);
        Assert.False(Directory.Exists(Path.Combine(ws.FakeGameDir, "Mods", "KeepMod")));
        Assert.True(Directory.Exists(ws.Paths.GetModStorePath("KeepMod")));
        var modsWhileVanilla = modService.GetInstalledMods(ws.FakeGameDir);
        Assert.True(modsWhileVanilla.Success);
        var keepModView = Assert.Single(modsWhileVanilla.Data!);
        Assert.Equal("KeepMod", keepModView.Id);
        Assert.False(keepModView.IsEnabled);

        // Switch back to Modded: UMM is automatically restored from store/umm AND KeepMod is redeployed!
        Assert.True(instanceService.SwitchInstance(moddedInst.Id, vanillaInst.Id, ws.FakeGameDir, isGameRunning: false).Success);
        Assert.Equal(ModLoaderState.Installed, modLoader.GetStatus(ws.FakeGameDir).State);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "KeepMod", "KeepMod.dll")));

        // Manual UMM uninstall must preserve Mods/KeepMod AND Params.xml!
        Assert.True(modLoader.Uninstall(ws.FakeGameDir, isGameRunning: false).Success);
        Assert.True(File.Exists(Path.Combine(ws.FakeGameDir, "Mods", "KeepMod", "KeepMod.dll")));
        Assert.True(File.Exists(UmmParamsStore.GetParamsXmlPath(ws.FakeDataDir)));
        Assert.Single(modService.GetInstalledMods(ws.FakeGameDir).Data!);
    }
}
