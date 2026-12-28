using System.Text.Json;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class ModService
{
    public const string ManagedMarkerFile = ".adofai-launcher-managed";
    public const string BridgeModId = "AdofaiLauncherBridge";

    private readonly GamePathService _gamePathService;
    private readonly LauncherPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;

    public ModService(GamePathService gamePathService, LauncherPaths paths, HttpClient httpClient, FileLogger logger)
    {
        _gamePathService = gamePathService;
        _paths = paths;
        _httpClient = httpClient;
        _logger = logger;
    }

    public ModsMetadataDocument LoadMetadata() =>
        JsonStore.LoadOrDefault(
            _paths.ModsMetadataFile,
            SchemaVersions.CurrentModsMetadata,
            m => m.SchemaVersion,
            () => new ModsMetadataDocument());

    public void SaveMetadata(ModsMetadataDocument document)
    {
        document.SchemaVersion = SchemaVersions.CurrentModsMetadata;
        JsonStore.SaveAtomic(_paths.ModsMetadataFile, document);
    }

    public OperationResult<IReadOnlyList<InstalledModView>> GetInstalledMods(
        string gamePath,
        IReadOnlyList<ModCatalogItem>? catalog = null)
    {
        var validation = _gamePathService.ValidateGamePath(gamePath);
        var metadata = LoadMetadata();
        var enabledStates = validation.IsValid && validation.DataDirectoryPath is not null
            ? UmmParamsStore.ReadEnabledStates(validation.DataDirectoryPath)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var modsDir = validation.IsValid ? Path.Combine(validation.NormalizedPath, "Mods") : string.Empty;
        var catalogList = catalog ?? [];
        var catalogById = catalogList
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var catalogByNormalizedKey = catalogList
            .Select(c => (Key: NormalizeLookupKey(c.Name), Item: c))
            .Where(x => x.Key.Length > 0)
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Item, StringComparer.OrdinalIgnoreCase);
        var trackedById = metadata.Mods
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        ModCatalogItem? MatchCatalog(string id, string? displayName)
        {
            if (catalogById.TryGetValue(id, out var exact))
                return exact;
            var idKey = NormalizeLookupKey(id);
            if (idKey.Length > 0 && catalogByNormalizedKey.TryGetValue(idKey, out var byIdNorm))
                return byIdNorm;
            var nameKey = NormalizeLookupKey(displayName);
            if (nameKey.Length > 0 && catalogByNormalizedKey.TryGetValue(nameKey, out var byNameNorm))
                return byNameNorm;
            return null;
        }

        static string? ComputeUpdateVersion(string installedVersion, ModCatalogItem? catalogItem)
        {
            if (catalogItem is null)
                return null;
            return VersionComparer.IsNewerVersion(installedVersion, catalogItem.Version)
                ? VersionComparer.Normalize(catalogItem.Version)
                : null;
        }

        var results = new List<InstalledModView>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(modsDir) && Directory.Exists(modsDir))
        {
            foreach (var dir in Directory.GetDirectories(modsDir))
            {
                var infoPath = FindInfoJson(dir);
                var folderName = Path.GetFileName(dir);
                var info = infoPath is not null ? ReadUmmModInfo(infoPath) : null;
                var id = !string.IsNullOrWhiteSpace(info?.Id) ? info.Id : folderName;

                if (!seenIds.Add(id))
                    continue;

                trackedById.TryGetValue(id, out var tracked);
                var catalogItem = MatchCatalog(id, FirstNonEmpty(info?.DisplayName, tracked?.DisplayName));

                var rawInstalledVersion = !string.IsNullOrWhiteSpace(info?.Version)
                    ? info.Version
                    : (tracked?.Version ?? "unknown");
                var normalizedInstalled = VersionComparer.Normalize(rawInstalledVersion);
                var installedVersion = string.IsNullOrEmpty(normalizedInstalled) ? rawInstalledVersion.Trim() : normalizedInstalled;

                var isManaged = tracked is not null || File.Exists(Path.Combine(dir, ManagedMarkerFile));
                var author = FirstNonEmpty(tracked?.Author, info?.Author, catalogItem?.Author, CoreStrings.T("Unknown", "알 수 없음"));
                var sourceName = FirstNonEmpty(tracked?.SourceName, catalogItem?.SourceName, CoreStrings.T("Local", "로컬 설치"));
                var sourceUrl = FirstNonEmpty(tracked?.SourceUrl, catalogItem?.SourceUrl, info?.HomePage, info?.Repository, string.Empty);

                var updateVersion = ComputeUpdateVersion(installedVersion, catalogItem);

                results.Add(new InstalledModView
                {
                    Id = id,
                    FolderName = folderName,
                    DisplayName = FirstNonEmpty(info?.DisplayName, tracked?.DisplayName, catalogItem?.Name, id),
                    Version = installedVersion,
                    Author = author,
                    SourceName = sourceName,
                    SourceUrl = sourceUrl,
                    IsEnabled = enabledStates.TryGetValue(id, out var enabled) ? enabled : true,
                    IsManagedByLauncher = isManaged,
                    AvailableUpdateVersion = updateVersion,
                    CatalogEntry = catalogItem
                });
            }
        }

        // Also include launcher-managed mods stored in the shared mod store (e.g. inactive in the current instance or version)
        // so installed mods never disappear when switching instances or uninstalling UMM.
        foreach (var tracked in metadata.Mods)
        {
            if (!seenIds.Add(tracked.Id))
                continue;

            var storePath = _paths.GetModStorePath(tracked.Id);
            if (!Directory.Exists(storePath))
                continue;

            var catalogItem = MatchCatalog(tracked.Id, tracked.DisplayName);
            var rawInstalledVersion = string.IsNullOrWhiteSpace(tracked.Version) ? "unknown" : tracked.Version;
            var normalizedInstalled = VersionComparer.Normalize(rawInstalledVersion);
            var installedVersion = string.IsNullOrEmpty(normalizedInstalled) ? rawInstalledVersion.Trim() : normalizedInstalled;
            var updateVersion = ComputeUpdateVersion(installedVersion, catalogItem);

            results.Add(new InstalledModView
            {
                Id = tracked.Id,
                FolderName = string.IsNullOrWhiteSpace(tracked.FolderName) ? LauncherPaths.SanitizeSegment(tracked.Id) : tracked.FolderName,
                DisplayName = FirstNonEmpty(tracked.DisplayName, catalogItem?.Name, tracked.Id),
                Version = installedVersion,
                Author = FirstNonEmpty(tracked.Author, catalogItem?.Author, CoreStrings.T("Unknown", "알 수 없음")),
                SourceName = FirstNonEmpty(tracked.SourceName, catalogItem?.SourceName, CoreStrings.T("Local", "로컬 설치")),
                SourceUrl = FirstNonEmpty(tracked.SourceUrl, catalogItem?.SourceUrl, string.Empty),
                IsEnabled = false,
                IsManagedByLauncher = true,
                AvailableUpdateVersion = updateVersion,
                CatalogEntry = catalogItem
            });
        }

        return OperationResult<IReadOnlyList<InstalledModView>>.Ok(
            results.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            CoreStrings.T($"Found {results.Count} installed mods.", $"설치된 모드 {results.Count}개를 확인했습니다."));
    }

    public Task<OperationResult<IReadOnlyList<InstalledModRecord>>> InstallModAsync(
        string gamePath,
        ModCatalogItem item,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? downloadUrlOverride = null)
        => InstallOrUpdateCoreAsync(gamePath, item, isUpdate: false, isGameRunning, progress, cancellationToken, downloadUrlOverride: downloadUrlOverride);

    public Task<OperationResult<IReadOnlyList<InstalledModRecord>>> UpdateModAsync(
        string gamePath,
        ModCatalogItem item,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? downloadUrlOverride = null)
        => InstallOrUpdateCoreAsync(gamePath, item, isUpdate: true, isGameRunning, progress, cancellationToken, downloadUrlOverride: downloadUrlOverride);

    public Task<OperationResult<IReadOnlyList<InstalledModRecord>>> InstallFromZipAsync(
        string gamePath,
        string zipPath,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return Task.FromResult(OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(
                CoreStrings.T("Selected mod ZIP file was not found.", "선택한 모드 ZIP 파일을 찾을 수 없습니다.")));

        var fallbackName = Path.GetFileNameWithoutExtension(zipPath);
        var item = new ModCatalogItem
        {
            Id = fallbackName,
            Name = fallbackName,
            Version = "1.0.0",
            Author = string.Empty,
            SourceName = CoreStrings.T("External ZIP", "외부 ZIP"),
            SourceUrl = zipPath,
            DownloadUrl = zipPath
        };

        return InstallOrUpdateCoreAsync(gamePath, item, isUpdate: false, isGameRunning, progress, cancellationToken, allowOverwriteExisting: true);
    }

    public bool IsBridgeModInstalled(string gamePath)
    {
        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid)
            return false;

        var dir = Path.Combine(validation.NormalizedPath, "Mods", BridgeModId);
        return File.Exists(Path.Combine(dir, "AdofaiLauncherBridge.dll")) &&
               File.Exists(Path.Combine(dir, "Info.json"));
    }

    public OperationResult<InstalledModRecord> InstallBridgeMod(
        string gamePath,
        string bridgeAssetsDirectory,
        bool isGameRunning)
    {
        var alreadyInstalled = IsBridgeModInstalled(gamePath);
        if (isGameRunning && alreadyInstalled)
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Cannot reinstall Map Bridge mod while the game is running.", "게임이 실행 중일 때는 이미 설치된 맵 연동 모드를 덮어쓸 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<InstalledModRecord>.Fail(validation.Message);

        var dllSource = Path.Combine(bridgeAssetsDirectory, "AdofaiLauncherBridge.dll");
        var infoSource = Path.Combine(bridgeAssetsDirectory, "Info.json");
        if (!File.Exists(dllSource) || !File.Exists(infoSource))
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Bundled Map Bridge file (AdofaiLauncherBridge.dll) was not found.", "런처에 내장된 맵 연동 모드 파일(AdofaiLauncherBridge.dll)을 찾을 수 없습니다."));

        try
        {
            var storePath = _paths.GetModStorePath(BridgeModId);
            Directory.CreateDirectory(storePath);
            File.Copy(dllSource, Path.Combine(storePath, "AdofaiLauncherBridge.dll"), overwrite: true);
            File.Copy(infoSource, Path.Combine(storePath, "Info.json"), overwrite: true);

            var gameModsDir = Path.Combine(validation.NormalizedPath, "Mods");
            var targetDir = Path.Combine(gameModsDir, BridgeModId);
            Directory.CreateDirectory(targetDir);
            File.Copy(dllSource, Path.Combine(targetDir, "AdofaiLauncherBridge.dll"), overwrite: true);
            File.Copy(infoSource, Path.Combine(targetDir, "Info.json"), overwrite: true);
            File.WriteAllText(Path.Combine(targetDir, ManagedMarkerFile), BridgeModId);

            var record = new InstalledModRecord
            {
                Id = BridgeModId,
                FolderName = BridgeModId,
                DisplayName = "AdofaiLauncher Map Bridge",
                Version = "1.0.0",
                Author = "AdofaiLauncher",
                SourceName = CoreStrings.T("Built-in", "AdofaiLauncher 내장"),
                SourceUrl = string.Empty,
                DownloadUrl = string.Empty,
                InstalledAtUtc = DateTimeOffset.UtcNow
            };

            var metadata = LoadMetadata();
            metadata.Mods.RemoveAll(m => m.Id.Equals(BridgeModId, StringComparison.OrdinalIgnoreCase));
            metadata.Mods.Add(record);
            SaveMetadata(metadata);

            UmmParamsStore.WriteEnabledState(validation.DataDirectoryPath, BridgeModId, true);
            _logger.Info("Mods", CoreStrings.T("Installed AdofaiLauncherBridge map mod.", "맵 바로 실행 연동 모드(AdofaiLauncherBridge)를 설치했습니다."));
            var okMessage = isGameRunning
                ? CoreStrings.T("Installed Map Bridge mod. Restart ADOFAI once to activate it.", "맵 연동 모드를 설치했습니다. 적용하려면 얼불춤을 한 번 재시작해 주세요.")
                : CoreStrings.T("Installed AdofaiLauncher Map Bridge mod.", "맵 바로 실행 연동 모드를 설치했습니다.");
            return OperationResult<InstalledModRecord>.Ok(record, okMessage);
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T("Failed to install Map Bridge mod", "맵 연동 모드 설치 실패"), ex);
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Failed to install Map Bridge mod.", "맵 연동 모드 설치에 실패했습니다."), ex.Message);
        }
    }

    private async Task<OperationResult<IReadOnlyList<InstalledModRecord>>> InstallOrUpdateCoreAsync(
        string gamePath,
        ModCatalogItem item,
        bool isUpdate,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        bool allowOverwriteExisting = false,
        string? downloadUrlOverride = null)
    {
        if (isGameRunning)
            return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(CoreStrings.T("Cannot install or update mods while the game is running.", "게임이 실행 중일 때는 모드를 설치하거나 업데이트할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(validation.Message);

        var effectiveUrl = string.IsNullOrWhiteSpace(downloadUrlOverride) ? item.DownloadUrl : downloadUrlOverride.Trim();
        if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(effectiveUrl))
            return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(CoreStrings.T("Mod ID or download URL is empty.", "모드 ID 또는 다운로드 주소가 비어 있습니다."));

        var metadata = LoadMetadata();
        var gameModsDir = Path.Combine(validation.NormalizedPath, "Mods");
        if (!allowOverwriteExisting)
        {
            var existingRecord = metadata.Mods.FirstOrDefault(m => m.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
            var existingFolder = existingRecord is not null
                ? Path.Combine(gameModsDir, existingRecord.FolderName)
                : Path.Combine(gameModsDir, LauncherPaths.SanitizeSegment(item.Id));

            var alreadyInstalled = existingRecord is not null || Directory.Exists(existingFolder);
            if (!isUpdate && alreadyInstalled)
                return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(CoreStrings.T($"'{item.Name}' is already installed. Use Update instead.", $"'{item.Name}' 모드는 이미 설치되어 있습니다. 업데이트 기능을 사용해 주세요."));

            if (isUpdate && !alreadyInstalled)
                return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(CoreStrings.T($"'{item.Name}' is not installed and cannot be updated.", $"'{item.Name}' 모드가 설치되어 있지 않아 업데이트할 수 없습니다."));
        }

        var operationName = isUpdate
            ? CoreStrings.T($"Update Mod: {item.Name}", $"모드 업데이트: {item.Name}")
            : CoreStrings.T($"Install Mod: {item.Name}", $"모드 설치: {item.Name}");
        var stagingDir = Path.Combine(_paths.TempDirectory, $"mod-{Guid.NewGuid():N}");
        var tempZip = Path.Combine(stagingDir, "mod.zip");
        var extractDir = Path.Combine(stagingDir, "extracted");

        try
        {
            Directory.CreateDirectory(stagingDir);

            if (File.Exists(effectiveUrl))
            {
                File.Copy(effectiveUrl, tempZip, overwrite: true);
                progress?.Report(new DownloadProgress(operationName, 1, 1, CoreStrings.T("Local package verified", "로컬 패키지 확인 완료")));
            }
            else
            {
                var resolvedUrl = string.IsNullOrWhiteSpace(downloadUrlOverride)
                    ? await ResolveDownloadUrlAsync(effectiveUrl, cancellationToken)
                    : effectiveUrl;
                await HttpDownloadHelper.DownloadFileAsync(_httpClient, resolvedUrl, tempZip, operationName, progress, cancellationToken);
            }

            progress?.Report(new DownloadProgress(operationName, 0, null, CoreStrings.T("Validating and extracting ZIP...", "ZIP 검증 및 압축 해제 중...")));
            ZipSafety.ExtractZipSafely(tempZip, extractDir);

            var modRoots = DiscoverModRoots(extractDir);
            if (modRoots.Count == 0)
                return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(CoreStrings.T("Info.json was not found in the UMM mod package.", "UMM 모드 패키지에서 Info.json을 찾을 수 없습니다."));

            var installedRecords = new List<InstalledModRecord>(modRoots.Count);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var isMultiModArchive = modRoots.Count > 1;
            Directory.CreateDirectory(gameModsDir);

            foreach (var (modContentRoot, infoJsonPath) in modRoots)
            {
                var info = ReadUmmModInfo(infoJsonPath);
                var folderFallback = isMultiModArchive ? Path.GetFileName(modContentRoot) : item.Id;
                var resolvedId = FirstNonEmpty(info?.Id, folderFallback, item.Id);
                if (!seenIds.Add(resolvedId))
                    continue;

                var folderName = LauncherPaths.SanitizeSegment(resolvedId);
                var targetGameModDir = Path.Combine(gameModsDir, folderName);
                var modAlreadyExisted = Directory.Exists(targetGameModDir);

                // Preserve user config files when updating or overwriting an existing mod folder.
                var preservedConfigs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                if ((isUpdate || allowOverwriteExisting || modAlreadyExisted) && modAlreadyExisted)
                {
                    foreach (var cfgName in new[] { "Settings.xml", "Config.json", "settings.json" })
                    {
                        var cfgPath = Path.Combine(targetGameModDir, cfgName);
                        if (File.Exists(cfgPath))
                            preservedConfigs[cfgName] = await File.ReadAllBytesAsync(cfgPath, cancellationToken);
                    }
                }

                // 1. Update shared mod store first (single canonical binary store).
                var storePath = _paths.GetModStorePath(resolvedId);
                var storeStaging = $"{storePath}.{Guid.NewGuid():N}.staging";
                ZipSafety.CopyDirectory(modContentRoot, storeStaging);
                if (Directory.Exists(storePath))
                    Directory.Delete(storePath, recursive: true);
                Directory.Move(storeStaging, storePath);

                // 2. Deploy into game's Mods folder with launcher-managed marker.
                if (Directory.Exists(targetGameModDir))
                    Directory.Delete(targetGameModDir, recursive: true);
                ZipSafety.CopyDirectory(storePath, targetGameModDir);
                File.WriteAllText(Path.Combine(targetGameModDir, ManagedMarkerFile), resolvedId);

                foreach (var (cfgName, bytes) in preservedConfigs)
                    await File.WriteAllBytesAsync(Path.Combine(targetGameModDir, cfgName), bytes, cancellationToken);

                var record = new InstalledModRecord
                {
                    Id = resolvedId,
                    FolderName = folderName,
                    DisplayName = isMultiModArchive
                        ? FirstNonEmpty(info?.DisplayName, resolvedId)
                        : FirstNonEmpty(info?.DisplayName, item.Name, resolvedId),
                    Version = FirstNonEmpty(info?.Version, item.Version, "1.0.0"),
                    Author = isMultiModArchive
                        ? FirstNonEmpty(info?.Author, item.Author, CoreStrings.T("Unknown", "알 수 없음"))
                        : FirstNonEmpty(item.Author, info?.Author, CoreStrings.T("Unknown", "알 수 없음")),
                    SourceName = FirstNonEmpty(item.SourceName, "Catalog"),
                    SourceUrl = isMultiModArchive
                        ? FirstNonEmpty(info?.HomePage, info?.Repository, item.SourceUrl, string.Empty)
                        : FirstNonEmpty(item.SourceUrl, info?.HomePage, info?.Repository, string.Empty),
                    DownloadUrl = item.DownloadUrl,
                    InstalledAtUtc = DateTimeOffset.UtcNow
                };

                metadata.Mods.RemoveAll(m => m.Id.Equals(resolvedId, StringComparison.OrdinalIgnoreCase)
                                          || (!isMultiModArchive && m.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase)));
                metadata.Mods.Add(record);

                if (!isUpdate && !modAlreadyExisted)
                    UmmParamsStore.WriteEnabledState(validation.DataDirectoryPath, resolvedId, true);

                installedRecords.Add(record);
                _logger.Info("Mods", CoreStrings.T(
                    $"{(isUpdate ? "Updated" : "Installed")} mod: {record.DisplayName} v{record.Version} (Author: {record.Author}, Source: {record.SourceName})",
                    $"{operationName} 완료: {record.DisplayName} v{record.Version} (제작자: {record.Author}, 배포처: {record.SourceName})"));
            }

            SaveMetadata(metadata);

            if (installedRecords.Count == 1)
            {
                var single = installedRecords[0];
                return OperationResult<IReadOnlyList<InstalledModRecord>>.Ok(installedRecords, CoreStrings.T(
                    $"{(isUpdate ? "Updated" : "Installed")} {single.DisplayName} v{single.Version}.",
                    $"{single.DisplayName} v{single.Version} {(isUpdate ? "업데이트" : "설치")} 완료"));
            }

            var joinedNames = string.Join(", ", installedRecords.Select(r => r.DisplayName));
            return OperationResult<IReadOnlyList<InstalledModRecord>>.Ok(installedRecords, CoreStrings.T(
                $"{(isUpdate ? "Updated" : "Installed")} {installedRecords.Count} mods ({joinedNames}).",
                $"모드 {installedRecords.Count}개 {(isUpdate ? "업데이트" : "설치")} 완료 ({joinedNames})"));
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T($"{operationName} failed", $"{operationName} 실패"), ex);
            progress?.Report(new DownloadProgress(operationName, 0, null, $"Error: {ex.Message}", IsError: true));
            return OperationResult<IReadOnlyList<InstalledModRecord>>.Fail(CoreStrings.T($"{operationName} failed.", $"{operationName}에 실패했습니다."), ex.Message);
        }
        finally
        {
            ZipSafety.TryDeleteDirectory(stagingDir);
        }
    }

    public OperationResult SetModEnabled(string gamePath, string modId, bool enabled, bool isGameRunning)
    {
        if (isGameRunning)
            return OperationResult.Fail(CoreStrings.T("Cannot toggle mods while the game is running.", "게임이 실행 중일 때는 모드 활성화 상태를 변경할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult.Fail(validation.Message);

        try
        {
            if (enabled)
            {
                var metadata = LoadMetadata();
                var tracked = metadata.Mods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
                var folderName = tracked?.FolderName ?? LauncherPaths.SanitizeSegment(modId);
                var gameModDir = Path.Combine(validation.NormalizedPath, "Mods", folderName);
                var storePath = _paths.GetModStorePath(modId);
                if (!Directory.Exists(gameModDir) && Directory.Exists(storePath))
                {
                    Directory.CreateDirectory(Path.Combine(validation.NormalizedPath, "Mods"));
                    ZipSafety.CopyDirectory(storePath, gameModDir);
                    File.WriteAllText(Path.Combine(gameModDir, ManagedMarkerFile), modId);
                }
            }

            UmmParamsStore.WriteEnabledState(validation.DataDirectoryPath, modId, enabled);
            _logger.Info("Mods", CoreStrings.T(
                $"Mod state updated: {modId} -> {(enabled ? "Enabled" : "Disabled")}",
                $"모드 상태 변경: {modId} -> {(enabled ? "활성화" : "비활성화")}"));
            return OperationResult.Ok(CoreStrings.T(
                $"{(enabled ? "Enabled" : "Disabled")} '{modId}'.",
                $"'{modId}' 모드를 {(enabled ? "활성화" : "비활성화")}했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T($"Failed to toggle mod: {modId}", $"모드 상태 변경 실패: {modId}"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to update mod state.", "모드 상태 변경에 실패했습니다."), ex.Message);
        }
    }

    public OperationResult DeleteMod(string gamePath, string modId, bool isGameRunning)
    {
        if (isGameRunning)
            return OperationResult.Fail(CoreStrings.T("Cannot delete mods while the game is running.", "게임이 실행 중일 때는 모드를 삭제할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid)
            return OperationResult.Fail(validation.Message);

        var metadata = LoadMetadata();
        var record = metadata.Mods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        var modsDir = Path.Combine(validation.NormalizedPath, "Mods");
        var folderName = record?.FolderName ?? LauncherPaths.SanitizeSegment(modId);
        var gameModDir = Path.Combine(modsDir, folderName);

        if (!Directory.Exists(gameModDir) && Directory.Exists(modsDir))
        {
            foreach (var dir in Directory.GetDirectories(modsDir))
            {
                var markerFile = Path.Combine(dir, ManagedMarkerFile);
                if (File.Exists(markerFile) && File.ReadAllText(markerFile).Trim().Equals(modId, StringComparison.OrdinalIgnoreCase))
                {
                    gameModDir = dir;
                    break;
                }

                var infoPath = FindInfoJson(dir);
                var info = infoPath is not null ? ReadUmmModInfo(infoPath) : null;
                if (!string.IsNullOrWhiteSpace(info?.Id) && info.Id.Equals(modId, StringComparison.OrdinalIgnoreCase))
                {
                    gameModDir = dir;
                    break;
                }
            }
        }

        var hasMarker = File.Exists(Path.Combine(gameModDir, ManagedMarkerFile));

        if (record is null && !hasMarker)
            return OperationResult.Fail(CoreStrings.T(
                $"'{modId}' is not tracked by AdofaiLauncher and cannot be deleted safely.",
                $"'{modId}'은(는) 런처가 추적하는 모드가 아니므로 안전을 위해 삭제할 수 없습니다."));

        try
        {
            if (Directory.Exists(gameModDir))
                Directory.Delete(gameModDir, recursive: true);

            var storePath = _paths.GetModStorePath(modId);
            if (Directory.Exists(storePath))
                Directory.Delete(storePath, recursive: true);

            metadata.Mods.RemoveAll(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            SaveMetadata(metadata);

            _logger.Info("Mods", CoreStrings.T($"Deleted tracked mod: {modId}", $"추적 모드 삭제 완료: {modId} (원본 게임 파일 보존)"));
            return OperationResult.Ok(CoreStrings.T($"Deleted '{record?.DisplayName ?? modId}'.", $"'{record?.DisplayName ?? modId}' 모드를 삭제했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T($"Failed to delete mod: {modId}", $"모드 삭제 실패: {modId}"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to delete mod.", "모드 삭제 중 오류가 발생했습니다."), ex.Message);
        }
    }

    public OperationResult ResetAllMods(string gamePath, bool isGameRunning)
    {
        if (isGameRunning)
            return OperationResult.Fail(CoreStrings.T("Cannot reset mods while the game is running.", "게임이 실행 중일 때는 모드를 초기화할 수 없습니다."));

        try
        {
            var removedCount = 0;
            var validation = _gamePathService.ValidateGamePath(gamePath);
            if (validation.IsValid)
            {
                var modsDir = Path.Combine(validation.NormalizedPath, "Mods");
                if (Directory.Exists(modsDir))
                {
                    foreach (var dir in Directory.GetDirectories(modsDir))
                    {
                        Directory.Delete(dir, recursive: true);
                        removedCount++;
                    }

                    foreach (var file in Directory.GetFiles(modsDir))
                        File.Delete(file);
                }

                if (validation.DataDirectoryPath is not null)
                    UmmParamsStore.ClearAllModStates(validation.DataDirectoryPath);
            }

            ZipSafety.ClearDirectoryContents(_paths.ModStoreDirectory);

            var metadata = LoadMetadata();
            var trackedCount = metadata.Mods.Count;
            SaveMetadata(new ModsMetadataDocument());

            var total = Math.Max(removedCount, trackedCount);
            _logger.Info("Mods", CoreStrings.T($"Reset all installed mods ({total} removed).", $"설치된 모드 전체 초기화 완료 ({total}개 제거)"));
            return OperationResult.Ok(CoreStrings.T(
                "All installed mods have been reset.",
                "설치된 모드를 모두 초기화했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T("Failed to reset installed mods.", "설치된 모드 초기화 실패"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to reset installed mods.", "모드 초기화 중 오류가 발생했습니다."), ex.Message);
        }
    }

    private static List<(string RootDir, string InfoJsonPath)> DiscoverModRoots(string extractDir)
    {
        var roots = FindTopLevelInfoJsonRoots(extractDir);
        if (roots.Count > 0)
            return roots;

        // Support a bundle ZIP that contains one or more nested mod ZIP files (1 level deep).
        var nestedZips = Directory.GetFiles(extractDir, "*.zip", SearchOption.AllDirectories)
            .Where(f => !ZipSafety.IsMacOsMetadataPath(extractDir, f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (nestedZips.Count == 0)
            return roots;

        var nestedBase = Path.Combine(extractDir, "__nested_mods");
        var idx = 0;
        foreach (var nestedZip in nestedZips)
        {
            var subOut = Path.Combine(nestedBase, $"pack-{idx++}");
            ZipSafety.ExtractZipSafely(nestedZip, subOut);
            roots.AddRange(FindTopLevelInfoJsonRoots(subOut));
        }

        return roots;
    }

    private static List<(string RootDir, string InfoJsonPath)> FindTopLevelInfoJsonRoots(string baseDir)
    {
        var candidates = Directory.GetFiles(baseDir, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Equals("Info.json", StringComparison.OrdinalIgnoreCase))
            .Where(f => !ZipSafety.IsMacOsMetadataPath(baseDir, f))
            .Select(f => (RootDir: Path.GetFullPath(Path.GetDirectoryName(f)!), InfoJsonPath: f))
            .OrderBy(x => x.RootDir.Length)
            .ThenBy(x => x.RootDir, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var accepted = new List<(string RootDir, string InfoJsonPath)>();
        foreach (var candidate in candidates)
        {
            var isInsideAccepted = accepted.Any(a =>
            {
                var prefix = a.RootDir.EndsWith(Path.DirectorySeparatorChar)
                    ? a.RootDir
                    : a.RootDir + Path.DirectorySeparatorChar;
                return candidate.RootDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || candidate.RootDir.Equals(a.RootDir, StringComparison.OrdinalIgnoreCase);
            });

            if (!isInsideAccepted)
                accepted.Add(candidate);
        }

        return accepted;
    }

    private static string? FindInfoJson(string modDirectory)
    {
        var exact = Path.Combine(modDirectory, "Info.json");
        if (File.Exists(exact))
            return exact;

        var lower = Path.Combine(modDirectory, "info.json");
        return File.Exists(lower) ? lower : null;
    }

    private static UmmModInfo? ReadUmmModInfo(string infoJsonPath)
    {
        try
        {
            return JsonSerializer.Deserialize<UmmModInfo>(File.ReadAllText(infoJsonPath), JsonStore.Options);
        }
        catch
        {
            return null;
        }
    }

    public static string? TryBuildGitHubReleaseApiUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return null;

        var parts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 5 &&
            parts[2].Equals("releases", StringComparison.OrdinalIgnoreCase) &&
            (parts[3].Equals("tag", StringComparison.OrdinalIgnoreCase) ||
             parts[3].Equals("download", StringComparison.OrdinalIgnoreCase)))
        {
            return $"https://api.github.com/repos/{parts[0]}/{parts[1]}/releases/tags/{parts[4]}";
        }

        if (parts.Length == 4 &&
            parts[2].Equals("releases", StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://api.github.com/repos/{parts[0]}/{parts[1]}/releases/latest";
        }

        if (parts.Length == 3 &&
            parts[2].Equals("releases", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://api.github.com/repos/{parts[0]}/{parts[1]}/releases/latest";
        }

        return null;
    }

    public async Task<IReadOnlyList<ModReleaseAsset>> GetReleaseZipAssetsAsync(
        string rawUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return [];

        var apiUrl = TryBuildGitHubReleaseApiUrl(rawUrl);
        if (apiUrl is null)
            return [];

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return [];

            return ParseReleaseZipAssets(await resp.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    public static IReadOnlyList<ModReleaseAsset> ParseReleaseZipAssets(string releaseJson)
    {
        if (string.IsNullOrWhiteSpace(releaseJson))
            return [];

        using var doc = JsonDocument.Parse(releaseJson);
        if (!doc.RootElement.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            return [];

        var raw = new List<(string Name, string Url, long Size, int Score)>();
        foreach (var asset in assetsEl.EnumerateArray())
        {
            if (!asset.TryGetProperty("browser_download_url", out var dl) || dl.ValueKind != JsonValueKind.String)
                continue;

            var url = dl.GetString();
            if (string.IsNullOrWhiteSpace(url) || !url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                continue;

            var name = asset.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileName(new Uri(url).AbsolutePath);

            var size = asset.TryGetProperty("size", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Number && sizeEl.TryGetInt64(out var parsedSize)
                ? parsedSize
                : 0L;

            raw.Add((name, url, size, ScoreWindowsAsset(name)));
        }

        if (raw.Count == 0)
            return [];

        var ordered = raw
            .OrderByDescending(a => a.Score)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var topScore = ordered[0].Score;
        var hasDistinctWinner = topScore > 0 || (topScore == 0 && ordered.Any(a => a.Score < 0));

        return ordered
            .Select((a, idx) => new ModReleaseAsset(a.Name, a.Url, a.Size, IsRecommended: hasDistinctWinner && idx == 0))
            .ToList();
    }

    private static int ScoreWindowsAsset(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var tokens = stem.Split(['.', '-', '_', ' ', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries);
        var hasWindows = false;
        foreach (var token in tokens)
        {
            if (token.Equals("osx", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("macos", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("mac", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("darwin", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("linux", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("ubuntu", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("android", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("ios", StringComparison.OrdinalIgnoreCase))
            {
                return -10;
            }

            if (token.Equals("win", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("win32", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("win64", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("windows", StringComparison.OrdinalIgnoreCase))
            {
                hasWindows = true;
            }
        }

        return hasWindows ? 10 : 0;
    }

    private async Task<string> ResolveDownloadUrlAsync(string rawUrl, CancellationToken cancellationToken)
    {
        var assets = await GetReleaseZipAssetsAsync(rawUrl, cancellationToken);
        return assets.Count > 0 ? assets[0].DownloadUrl : rawUrl;
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

    private static string NormalizeLookupKey(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : new string(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private sealed class UmmModInfo
    {
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public string? Author { get; set; }
        public string? Version { get; set; }
        public string? HomePage { get; set; }
        public string? Repository { get; set; }
    }
}
