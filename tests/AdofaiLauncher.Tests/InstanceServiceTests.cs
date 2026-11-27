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
    }
}
