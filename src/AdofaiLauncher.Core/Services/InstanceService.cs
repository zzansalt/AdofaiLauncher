using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class InstanceService
{
    private static readonly string[] PerModConfigFiles = ["Settings.xml", "Config.json", "settings.json"];

    private readonly LauncherPaths _paths;
    private readonly GamePathService _gamePathService;
    private readonly GameProcessService _gameProcessService;
    private readonly ModService _modService;
    private readonly ModLoaderService? _modLoaderService;
    private readonly FileLogger _logger;

    public InstanceService(
        LauncherPaths paths,
        GamePathService gamePathService,
        GameProcessService gameProcessService,
        ModService modService,
        FileLogger logger,
        ModLoaderService? modLoaderService = null)
    {
        _paths = paths;
        _gamePathService = gamePathService;
        _gameProcessService = gameProcessService;
        _modService = modService;
        _modLoaderService = modLoaderService;
        _logger = logger;
    }

    public InstancesIndexDocument LoadIndex() =>
        JsonStore.LoadOrDefault(
            _paths.InstancesIndexFile,
            SchemaVersions.CurrentInstances,
            i => i.SchemaVersion,
            () => new InstancesIndexDocument());

    private void SaveIndex(InstancesIndexDocument index)
    {
        index.SchemaVersion = SchemaVersions.CurrentInstances;
        JsonStore.SaveAtomic(_paths.InstancesIndexFile, index);
    }

    public InstanceConfig EnsureDefaultInstance()
    {
        var index = LoadIndex();
        if (index.Instances.Count > 0)
        {
            var first = index.Instances[0];
            var loaded = LoadInstanceConfig(first.Id);
            if (loaded is not null)
                return loaded;
        }

        var created = CreateInstance(
            CoreStrings.T("Default Instance", "기본 인스턴스"),
            string.Empty,
            CoreStrings.T("Default mod setup", "기본 모드 구성"));
        return created.Data!;
    }

    public IReadOnlyList<InstanceConfig> GetAllInstances()
    {
        var index = LoadIndex();
        var result = new List<InstanceConfig>();
        foreach (var summary in index.Instances)
        {
            var cfg = LoadInstanceConfig(summary.Id);
            if (cfg is not null)
                result.Add(cfg);
        }

        return result;
    }

    public InstanceConfig? LoadInstanceConfig(string instanceId)
    {
        var cfgPath = _paths.GetInstanceConfigFile(instanceId);
        if (!File.Exists(cfgPath))
            return null;

        var cfg = JsonStore.LoadOrDefault(
            cfgPath,
            SchemaVersions.CurrentInstances,
            c => c.SchemaVersion,
            () => new InstanceConfig { Id = instanceId });

        if (string.IsNullOrWhiteSpace(cfg.GameVersionId))
            cfg.GameVersionId = GameVersionIds.DefaultPublic;

        return cfg;
    }

    public OperationResult<InstanceConfig> CreateInstance(string name, string? launchArguments = null, string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return OperationResult<InstanceConfig>.Fail(CoreStrings.T("Please enter an instance name.", "인스턴스 이름을 입력해 주세요."));

        var trimmedName = name.Trim();
        var index = LoadIndex();
        if (index.Instances.Any(i => i.Name.Equals(trimmedName, StringComparison.OrdinalIgnoreCase)))
            return OperationResult<InstanceConfig>.Fail(CoreStrings.T($"An instance named '{trimmedName}' already exists.", $"'{trimmedName}' 이름의 인스턴스가 이미 존재합니다."));

        var id = $"{LauncherPaths.SanitizeSegment(trimmedName)}-{Guid.NewGuid().ToString("N")[..6]}";
        var instanceDir = _paths.GetInstanceDirectory(id);
        Directory.CreateDirectory(instanceDir);
        Directory.CreateDirectory(_paths.GetInstanceModConfigsDirectory(id));

        var config = new InstanceConfig
        {
            SchemaVersion = SchemaVersions.CurrentInstances,
            Id = id,
            Name = trimmedName,
            LaunchArguments = launchArguments?.Trim() ?? string.Empty,
            Notes = notes?.Trim() ?? string.Empty,
            Mods = []
        };

        JsonStore.SaveAtomic(_paths.GetInstanceConfigFile(id), config);

        index.Instances.Add(new InstanceSummary
        {
            Id = id,
            Name = trimmedName,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        SaveIndex(index);

        _logger.Info("Instances", CoreStrings.T($"Created instance: {trimmedName} ({id})", $"인스턴스 생성됨: {trimmedName} ({id})"));
        return OperationResult<InstanceConfig>.Ok(config, CoreStrings.T($"Created instance '{trimmedName}'.", $"'{trimmedName}' 인스턴스를 생성했습니다."));
    }

    public OperationResult<InstanceConfig> CloneInstance(string sourceInstanceId, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return OperationResult<InstanceConfig>.Fail(CoreStrings.T("Please enter a name for the cloned instance.", "복제할 새 인스턴스 이름을 입력해 주세요."));

        var sourceConfig = LoadInstanceConfig(sourceInstanceId);
        if (sourceConfig is null)
            return OperationResult<InstanceConfig>.Fail(CoreStrings.T("Source instance not found.", "복제할 원본 인스턴스를 찾을 수 없습니다."));

        var created = CreateInstance(newName, sourceConfig.LaunchArguments, sourceConfig.Notes);
        if (!created.Success || created.Data is null)
            return created;

        var cloned = created.Data;
        cloned.GameVersionId = string.IsNullOrWhiteSpace(sourceConfig.GameVersionId)
            ? GameVersionIds.DefaultPublic
            : sourceConfig.GameVersionId;
        cloned.EnableUmm = sourceConfig.EnableUmm;
        cloned.Mods = sourceConfig.Mods
            .Select(m => new InstanceModEntry
            {
                ModId = m.ModId,
                FolderName = m.FolderName,
                Enabled = m.Enabled
            })
            .ToList();

        JsonStore.SaveAtomic(_paths.GetInstanceConfigFile(cloned.Id), cloned);

        var sourceModConfigs = _paths.GetInstanceModConfigsDirectory(sourceInstanceId);
        var destModConfigs = _paths.GetInstanceModConfigsDirectory(cloned.Id);
        if (Directory.Exists(sourceModConfigs))
            ZipSafety.CopyDirectory(sourceModConfigs, destModConfigs);

        _logger.Info("Instances", CoreStrings.T($"Cloned instance: {sourceConfig.Name} -> {cloned.Name}", $"인스턴스 복제됨: {sourceConfig.Name} -> {cloned.Name} (게임 복제 없음)"));
        return OperationResult<InstanceConfig>.Ok(cloned, CoreStrings.T($"Cloned '{sourceConfig.Name}' to '{cloned.Name}'.", $"'{sourceConfig.Name}'을(를) '{cloned.Name}'(으)로 복제했습니다."));
    }

    public OperationResult DeleteInstance(string instanceId, string? activeInstanceId, bool isGameRunning)
    {
        if (isGameRunning && string.Equals(instanceId, activeInstanceId, StringComparison.OrdinalIgnoreCase))
            return OperationResult.Fail(CoreStrings.T("Cannot delete the active instance while the game is running.", "현재 실행 중인 인스턴스는 삭제할 수 없습니다. 게임을 종료한 뒤 다시 시도해 주세요."));

        var index = LoadIndex();
        var summary = index.Instances.FirstOrDefault(i => i.Id.Equals(instanceId, StringComparison.OrdinalIgnoreCase));
        if (summary is null)
            return OperationResult.Fail(CoreStrings.T("Instance not found.", "삭제할 인스턴스를 찾을 수 없습니다."));

        var instanceDir = _paths.GetInstanceDirectory(instanceId);
        if (Directory.Exists(instanceDir))
            Directory.Delete(instanceDir, recursive: true);

        index.Instances.Remove(summary);
        SaveIndex(index);

        _logger.Info("Instances", CoreStrings.T($"Deleted instance: {summary.Name} ({instanceId})", $"인스턴스 삭제됨: {summary.Name} ({instanceId}). 다른 인스턴스와 게임 원본 파일은 보존됩니다."));
        return OperationResult.Ok(CoreStrings.T($"Deleted '{summary.Name}' instance folder.", $"'{summary.Name}' 인스턴스 폴더만 삭제했습니다. (다른 인스턴스 및 원본 게임 파일 보존)"));
    }

    public OperationResult SaveInstanceConfig(InstanceConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Id) || string.IsNullOrWhiteSpace(config.Name))
            return OperationResult.Fail(CoreStrings.T("Instance ID and name are required.", "인스턴스 ID와 이름은 필수입니다."));

        var index = LoadIndex();
        var summary = index.Instances.FirstOrDefault(i => i.Id.Equals(config.Id, StringComparison.OrdinalIgnoreCase));
        if (summary is null)
            return OperationResult.Fail(CoreStrings.T("Instance does not exist.", "저장할 인스턴스가 존재하지 않습니다."));

        config.SchemaVersion = SchemaVersions.CurrentInstances;
        Directory.CreateDirectory(_paths.GetInstanceDirectory(config.Id));
        Directory.CreateDirectory(_paths.GetInstanceModConfigsDirectory(config.Id));
        JsonStore.SaveAtomic(_paths.GetInstanceConfigFile(config.Id), config);

        summary.Name = config.Name.Trim();
        SaveIndex(index);

        _logger.Info("Instances", CoreStrings.T($"Saved instance config: {config.Name} ({config.Mods.Count} mods)", $"인스턴스 구성 저장됨: {config.Name} (모드 {config.Mods.Count}개)"));
        return OperationResult.Ok(CoreStrings.T($"Saved '{config.Name}' configuration.", $"'{config.Name}' 인스턴스 구성을 저장했습니다."));
    }

    public OperationResult SwitchInstance(
        string targetInstanceId,
        string? currentActiveInstanceId,
        string gamePath,
        bool isGameRunning,
        string? currentActiveGamePath = null)
    {
        if (isGameRunning)
            return OperationResult.Fail(CoreStrings.T("Cannot switch instances while the game is running.", "게임이 실행 중일 때는 인스턴스를 전환할 수 없습니다. 게임을 먼저 종료해 주세요."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult.Fail(validation.Message);

        var targetConfig = LoadInstanceConfig(targetInstanceId);
        if (targetConfig is null)
            return OperationResult.Fail(CoreStrings.T("Target instance not found.", "전환할 인스턴스를 찾을 수 없습니다."));

        var gameModsDir = Path.Combine(validation.NormalizedPath, "Mods");
        Directory.CreateDirectory(gameModsDir);

        try
        {
            // 1. Snapshot current active instance's per-mod config files before switching away.
            if (!string.IsNullOrWhiteSpace(currentActiveInstanceId))
            {
                var snapshotModsDir = !string.IsNullOrWhiteSpace(currentActiveGamePath)
                    ? Path.Combine(currentActiveGamePath, "Mods")
                    : gameModsDir;
                CaptureCurrentModConfigs(currentActiveInstanceId, snapshotModsDir);
            }

            // 2. Remove launcher-managed mod folders not included in target instance.
            var enabledStates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var targetFolderSet = targetConfig.Mods
                .Select(m => string.IsNullOrWhiteSpace(m.FolderName) ? LauncherPaths.SanitizeSegment(m.ModId) : m.FolderName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var modDir in Directory.GetDirectories(gameModsDir))
            {
                var folderName = Path.GetFileName(modDir);
                var markerPath = Path.Combine(modDir, ModService.ManagedMarkerFile);
                var isManaged = File.Exists(markerPath);
                if (isManaged && !targetFolderSet.Contains(folderName))
                {
                    // Ensure the mod binary exists in the shared store before removing it from game Mods/.
                    var markerModId = File.ReadAllText(markerPath).Trim();
                    var resolvedRemovedId = string.IsNullOrWhiteSpace(markerModId) ? folderName : markerModId;
                    var storeBackupDir = _paths.GetModStorePath(resolvedRemovedId);
                    if (!Directory.Exists(storeBackupDir))
                        ZipSafety.CopyDirectory(modDir, storeBackupDir);

                    enabledStates[resolvedRemovedId] = false;
                    Directory.Delete(modDir, recursive: true);
                }
            }

            // 3. Deploy target instance's mods from shared store (no game duplication; single mod binary store).
            var targetModConfigsRoot = _paths.GetInstanceModConfigsDirectory(targetInstanceId);

            foreach (var entry in targetConfig.Mods)
            {
                var folderName = string.IsNullOrWhiteSpace(entry.FolderName)
                    ? LauncherPaths.SanitizeSegment(entry.ModId)
                    : entry.FolderName;

                var storeDir = _paths.GetModStorePath(entry.ModId);
                var destDir = Path.Combine(gameModsDir, folderName);

                if (Directory.Exists(storeDir))
                {
                    if (Directory.Exists(destDir))
                        Directory.Delete(destDir, recursive: true);

                    ZipSafety.CopyDirectory(storeDir, destDir);
                    File.WriteAllText(Path.Combine(destDir, ModService.ManagedMarkerFile), entry.ModId);
                }

                // Restore instance-specific mod settings if present.
                var savedModCfgDir = Path.Combine(targetModConfigsRoot, LauncherPaths.SanitizeSegment(entry.ModId));
                if (Directory.Exists(savedModCfgDir) && Directory.Exists(destDir))
                {
                    foreach (var cfgFile in Directory.GetFiles(savedModCfgDir))
                        File.Copy(cfgFile, Path.Combine(destDir, Path.GetFileName(cfgFile)), overwrite: true);
                }

                enabledStates[entry.ModId] = entry.Enabled;
            }

            // 4. Sync UMM Params.xml to reflect target instance's enabled states.
            if (enabledStates.Count > 0)
                UmmParamsStore.WriteEnabledStates(validation.DataDirectoryPath, enabledStates);

            // 5. Apply per-instance UMM loader state (enable from cache or disable cleanly without deleting Mods/).
            if (_modLoaderService is not null)
            {
                var ummRes = _modLoaderService.ApplyInstanceUmmState(validation.NormalizedPath, targetConfig.EnableUmm, isGameRunning);
                if (!ummRes.Success)
                    return OperationResult.Fail(ummRes.Message, ummRes.ErrorDetail);
            }

            _logger.Info("Instances", CoreStrings.T($"Switched to instance: {targetConfig.Name} ({targetConfig.Mods.Count} mods)", $"인스턴스 전환 완료: {targetConfig.Name} (모드 {targetConfig.Mods.Count}개 적용)"));
            return OperationResult.Ok(CoreStrings.T($"Switched to '{targetConfig.Name}'.", $"'{targetConfig.Name}' 인스턴스로 전환했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Instances", CoreStrings.T($"Failed to switch instance: {targetInstanceId}", $"인스턴스 전환 실패: {targetInstanceId}"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to switch instance.", "인스턴스 전환 중 오류가 발생했습니다."), ex.Message);
        }
    }

    public OperationResult LaunchInstance(
        string targetInstanceId,
        string? currentActiveInstanceId,
        string gamePath,
        string? currentActiveGamePath = null)
    {
        var switchResult = SwitchInstance(targetInstanceId, currentActiveInstanceId, gamePath, _gameProcessService.IsGameRunning, currentActiveGamePath);
        if (!switchResult.Success)
            return switchResult;

        var config = LoadInstanceConfig(targetInstanceId);
        if (config is null)
            return OperationResult.Fail(CoreStrings.T("Failed to load instance configuration.", "인스턴스 구성을 불러올 수 없습니다."));

        return _gameProcessService.LaunchGame(gamePath, config.LaunchArguments);
    }

    public void SyncModIntoInstance(string instanceId, InstalledModRecord mod, bool enabled = true)
    {
        var cfg = LoadInstanceConfig(instanceId);
        if (cfg is null)
            return;

        var existing = cfg.Mods.FirstOrDefault(m => m.ModId.Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            cfg.Mods.Add(new InstanceModEntry
            {
                ModId = mod.Id,
                FolderName = mod.FolderName,
                Enabled = enabled
            });
        }
        else
        {
            existing.FolderName = mod.FolderName;
            existing.Enabled = enabled;
        }

        SaveInstanceConfig(cfg);
    }

    public void RemoveModFromAllInstances(string modId)
    {
        foreach (var cfg in GetAllInstances())
        {
            if (cfg.Mods.RemoveAll(m => m.ModId.Equals(modId, StringComparison.OrdinalIgnoreCase)) > 0)
                SaveInstanceConfig(cfg);
        }
    }

    public void ClearAllInstanceMods()
    {
        foreach (var cfg in GetAllInstances())
        {
            if (cfg.Mods.Count > 0)
            {
                cfg.Mods.Clear();
                SaveInstanceConfig(cfg);
            }

            var modConfigsRoot = _paths.GetInstanceModConfigsDirectory(cfg.Id);
            if (Directory.Exists(modConfigsRoot))
                Directory.Delete(modConfigsRoot, recursive: true);
        }
    }

    public void ResetVersionOnInstances(string deletedVersionId)
    {
        foreach (var cfg in GetAllInstances())
        {
            if (cfg.GameVersionId.Equals(deletedVersionId, StringComparison.OrdinalIgnoreCase))
            {
                cfg.GameVersionId = GameVersionIds.DefaultPublic;
                SaveInstanceConfig(cfg);
            }
        }
    }

    private void CaptureCurrentModConfigs(string instanceId, string gameModsDir)
    {
        var cfg = LoadInstanceConfig(instanceId);
        if (cfg is null || !Directory.Exists(gameModsDir))
            return;

        var modConfigsRoot = _paths.GetInstanceModConfigsDirectory(instanceId);
        Directory.CreateDirectory(modConfigsRoot);

        foreach (var entry in cfg.Mods)
        {
            var folderName = string.IsNullOrWhiteSpace(entry.FolderName)
                ? LauncherPaths.SanitizeSegment(entry.ModId)
                : entry.FolderName;

            var modDir = Path.Combine(gameModsDir, folderName);
            if (!Directory.Exists(modDir))
                continue;

            var saveDir = Path.Combine(modConfigsRoot, LauncherPaths.SanitizeSegment(entry.ModId));
            foreach (var cfgName in PerModConfigFiles)
            {
                var src = Path.Combine(modDir, cfgName);
                if (!File.Exists(src))
                    continue;

                Directory.CreateDirectory(saveDir);
                File.Copy(src, Path.Combine(saveDir, cfgName), overwrite: true);
            }
        }
    }
}
