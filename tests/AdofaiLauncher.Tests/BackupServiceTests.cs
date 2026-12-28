using System.IO.Compression;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Xunit;

namespace AdofaiLauncher.Tests;

public sealed class BackupServiceTests
{
    [Fact]
    public async Task ExportAndRestore_IncludesSettingsInstancesModsAndMaps()
    {
        using var ws = new TestWorkspace();
        var settingsService = new LauncherSettingsService(ws.Paths, ws.Logger);
        var backupService = new BackupService(ws.Paths, ws.Logger);

        // Seed settings, instance, mod store, and map store.
        settingsService.Save(new LauncherSettings { GamePath = ws.FakeGameDir, ActiveInstanceId = "inst-main" });
        Directory.CreateDirectory(ws.Paths.GetInstanceDirectory("inst-main"));
        File.WriteAllText(ws.Paths.GetInstanceConfigFile("inst-main"), """{"schemaVersion":1,"id":"inst-main","name":"Main","mods":[]}""");
        File.WriteAllText(ws.Paths.InstancesIndexFile, """{"schemaVersion":1,"instances":[{"id":"inst-main","name":"Main"}]}""");

        var modStore = ws.Paths.GetModStorePath("ModX");
        Directory.CreateDirectory(modStore);
        File.WriteAllText(Path.Combine(modStore, "ModX.dll"), "MOD_BINARY");

        var mapStore = ws.Paths.GetMapStorePath("MapY");
        Directory.CreateDirectory(mapStore);
        File.WriteAllText(Path.Combine(mapStore, "main.adofai"), "MAP_CONTENT");

        Directory.CreateDirectory(ws.Paths.UmmStoreDirectory);
        File.WriteAllText(Path.Combine(ws.Paths.UmmStoreDirectory, "version.txt"), "0.34.2");
        File.WriteAllText(ws.Paths.VersionsMetadataFile, """{"schemaVersion":1,"versions":[{"id":"local-test","displayName":"Local Test","installPath":"C:\\Fake"}]}""");

        var backupZip = Path.Combine(ws.Root, "backup.zip");
        var exportRes = await backupService.ExportBackupAsync(backupZip, "1.0.0");
        Assert.True(exportRes.Success);
        Assert.True(File.Exists(backupZip));

        // Mutate live data to verify restore brings back the exact snapshot (including UMM cache & versions.json).
        settingsService.Save(new LauncherSettings { GamePath = "C:\\OtherPath" });
        Directory.Delete(modStore, recursive: true);
        Directory.Delete(mapStore, recursive: true);
        File.Delete(Path.Combine(ws.Paths.UmmStoreDirectory, "version.txt"));
        File.Delete(ws.Paths.VersionsMetadataFile);

        var restoreRes = await backupService.RestoreBackupAsync(backupZip, isGameRunning: false);
        Assert.True(restoreRes.Success);

        Assert.Equal(ws.FakeGameDir, settingsService.Load().GamePath);
        Assert.Equal("MOD_BINARY", File.ReadAllText(Path.Combine(modStore, "ModX.dll")));
        Assert.Equal("MAP_CONTENT", File.ReadAllText(Path.Combine(mapStore, "main.adofai")));
        Assert.Equal("0.34.2", File.ReadAllText(Path.Combine(ws.Paths.UmmStoreDirectory, "version.txt")));
        Assert.Contains("local-test", File.ReadAllText(ws.Paths.VersionsMetadataFile));
    }

    [Fact]
    public async Task Restore_InvalidOrTamperedBackup_FailsWithZeroChanges()
    {
        using var ws = new TestWorkspace();
        var settingsService = new LauncherSettingsService(ws.Paths, ws.Logger);
        var backupService = new BackupService(ws.Paths, ws.Logger);

        settingsService.Save(new LauncherSettings { GamePath = ws.FakeGameDir });
        var backupZip = Path.Combine(ws.Root, "valid.zip");
        await backupService.ExportBackupAsync(backupZip, "1.0.0");

        // Tamper with settings.json inside backup ZIP so SHA-256 fails.
        using (var archive = ZipFile.Open(backupZip, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("settings.json")!;
            entry.Delete();
            var replacement = archive.CreateEntry("settings.json");
            using var writer = new StreamWriter(replacement.Open());
            writer.Write("""{"schemaVersion":1,"gamePath":"TAMPERED"}""");
        }

        var tamperedRes = await backupService.RestoreBackupAsync(backupZip, isGameRunning: false);
        Assert.False(tamperedRes.Success);
        // Live data MUST remain untouched.
        Assert.Equal(ws.FakeGameDir, settingsService.Load().GamePath);

        // Completely corrupted file also leaves live data untouched.
        var corruptZip = Path.Combine(ws.Root, "corrupt.zip");
        File.WriteAllText(corruptZip, "NOT_A_ZIP_FILE");
        var corruptRes = await backupService.RestoreBackupAsync(corruptZip, isGameRunning: false);
        Assert.False(corruptRes.Success);
        Assert.Equal(ws.FakeGameDir, settingsService.Load().GamePath);
    }
}
