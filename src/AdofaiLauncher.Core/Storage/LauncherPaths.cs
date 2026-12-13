namespace AdofaiLauncher.Core.Storage;

public sealed class LauncherPaths
{
    public LauncherPaths(string? dataRoot = null)
    {
        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdofaiLauncher")
            : Path.GetFullPath(dataRoot);
    }

    public string DataRoot { get; }
    public string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public string ModsMetadataFile => Path.Combine(DataRoot, "mods-metadata.json");
    public string MapsMetadataFile => Path.Combine(DataRoot, "maps-metadata.json");
    public string PendingMapLaunchFile => Path.Combine(DataRoot, "pending-map-launch.json");
    public string InstancesDirectory => Path.Combine(DataRoot, "instances");
    public string InstancesIndexFile => Path.Combine(InstancesDirectory, "instances.json");
    public string StoreDirectory => Path.Combine(DataRoot, "store");
    public string ModStoreDirectory => Path.Combine(StoreDirectory, "mods");
    public string MapStoreDirectory => Path.Combine(StoreDirectory, "maps");
    public string UmmStoreDirectory => Path.Combine(StoreDirectory, "umm");
    public string VersionsDirectory => Path.Combine(DataRoot, "versions");
    public string VersionsMetadataFile => Path.Combine(VersionsDirectory, "versions.json");
    public string SteamCmdDirectory => Path.Combine(DataRoot, "tools", "steamcmd");
    public string SteamCmdExePath => Path.Combine(SteamCmdDirectory, "steamcmd.exe");
    public string LogsDirectory => Path.Combine(DataRoot, "logs");
    public string TempDirectory => Path.Combine(DataRoot, "temp");

    public string GetInstanceDirectory(string instanceId) => Path.Combine(InstancesDirectory, instanceId);
    public string GetInstanceConfigFile(string instanceId) => Path.Combine(GetInstanceDirectory(instanceId), "instance-config.json");
    public string GetInstanceModConfigsDirectory(string instanceId) => Path.Combine(GetInstanceDirectory(instanceId), "mod-configs");
    public string GetModStorePath(string modId) => Path.Combine(ModStoreDirectory, SanitizeSegment(modId));
    public string GetMapStorePath(string folderName) => Path.Combine(MapStoreDirectory, SanitizeSegment(folderName));
    public string GetVersionInstallPath(string versionId) => Path.Combine(VersionsDirectory, SanitizeSegment(versionId));

    public void EnsureBaseDirectories()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(InstancesDirectory);
        Directory.CreateDirectory(ModStoreDirectory);
        Directory.CreateDirectory(MapStoreDirectory);
        Directory.CreateDirectory(UmmStoreDirectory);
        Directory.CreateDirectory(VersionsDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(TempDirectory);
    }

    public static string SanitizeSegment(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        cleaned = cleaned.Replace("..", "_", StringComparison.Ordinal).Trim('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "item" : cleaned;
    }
}
