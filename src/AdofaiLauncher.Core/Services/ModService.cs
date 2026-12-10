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
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<IReadOnlyList<InstalledModView>>.Fail(validation.Message);

        var metadata = LoadMetadata();
        var enabledStates = UmmParamsStore.ReadEnabledStates(validation.DataDirectoryPath);
        var modsDir = Path.Combine(validation.NormalizedPath, "Mods");
        var catalogById = (catalog ?? []).ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var trackedById = metadata.Mods.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

        var results = new List<InstalledModView>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(modsDir))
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
                catalogById.TryGetValue(id, out var catalogItem);

                var installedVersion = !string.IsNullOrWhiteSpace(info?.Version)
                    ? info.Version
                    : (tracked?.Version ?? "unknown");

                var isManaged = tracked is not null || File.Exists(Path.Combine(dir, ManagedMarkerFile));
                var author = FirstNonEmpty(tracked?.Author, info?.Author, catalogItem?.Author, CoreStrings.T("Unknown", "알 수 없음"));
                var sourceName = FirstNonEmpty(tracked?.SourceName, catalogItem?.SourceName, CoreStrings.T("Local", "로컬 설치"));
                var sourceUrl = FirstNonEmpty(tracked?.SourceUrl, catalogItem?.SourceUrl, info?.HomePage, info?.Repository, string.Empty);

                var updateVersion = catalogItem is not null &&
                    !string.IsNullOrWhiteSpace(catalogItem.Version) &&
                    !string.Equals(catalogItem.Version, installedVersion, StringComparison.OrdinalIgnoreCase)
                    ? catalogItem.Version
                    : null;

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

        return OperationResult<IReadOnlyList<InstalledModView>>.Ok(
            results.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            CoreStrings.T($"Found {results.Count} installed mods.", $"설치된 모드 {results.Count}개를 확인했습니다."));
    }

    public Task<OperationResult<InstalledModRecord>> InstallModAsync(
        string gamePath,
        ModCatalogItem item,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => InstallOrUpdateCoreAsync(gamePath, item, isUpdate: false, isGameRunning, progress, cancellationToken);

    public Task<OperationResult<InstalledModRecord>> UpdateModAsync(
        string gamePath,
        ModCatalogItem item,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => InstallOrUpdateCoreAsync(gamePath, item, isUpdate: true, isGameRunning, progress, cancellationToken);

    public async Task<OperationResult<InstalledModRecord>> InstallFromZipAsync(
        string gamePath,
        string zipPath,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Selected mod ZIP file was not found.", "선택한 모드 ZIP 파일을 찾을 수 없습니다."));

        var fallbackName = Path.GetFileNameWithoutExtension(zipPath);
        var stagingDir = Path.Combine(_paths.TempDirectory, $"mod-peek-{Guid.NewGuid():N}");
        try
        {
            ZipSafety.ExtractZipSafely(zipPath, stagingDir);
            var infoPath = Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("Info.json", StringComparison.OrdinalIgnoreCase));
            if (infoPath is null)
                return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Info.json was not found inside the UMM mod ZIP.", "UMM 모드 ZIP 안에 Info.json 파일이 없습니다."));

            var info = ReadUmmModInfo(infoPath);
            var modId = FirstNonEmpty(info?.Id, fallbackName);
            var item = new ModCatalogItem
            {
                Id = modId,
                Name = FirstNonEmpty(info?.DisplayName, modId),
                Version = FirstNonEmpty(info?.Version, "1.0.0"),
                Author = FirstNonEmpty(info?.Author, CoreStrings.T("Unknown", "알 수 없음")),
                SourceName = CoreStrings.T("External ZIP", "외부 ZIP"),
                SourceUrl = FirstNonEmpty(info?.HomePage, info?.Repository, zipPath),
                DownloadUrl = zipPath
            };

            var metadata = LoadMetadata();
            var alreadyExists = metadata.Mods.Any(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            return await InstallOrUpdateCoreAsync(gamePath, item, isUpdate: alreadyExists, isGameRunning, progress, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T($"External mod ZIP install failed: {zipPath}", $"외부 모드 ZIP 설치 실패: {zipPath}"), ex);
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Corrupted or unsafe mod ZIP archive.", "손상되었거나 안전하지 않은 모드 ZIP 파일입니다."), ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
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
        if (isGameRunning)
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Cannot install Map Bridge mod while the game is running.", "게임이 실행 중일 때는 맵 연동 모드를 설치할 수 없습니다."));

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
            return OperationResult<InstalledModRecord>.Ok(record, CoreStrings.T("Installed AdofaiLauncher Map Bridge mod.", "맵 바로 실행 연동 모드를 설치했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T("Failed to install Map Bridge mod", "맵 연동 모드 설치 실패"), ex);
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Failed to install Map Bridge mod.", "맵 연동 모드 설치에 실패했습니다."), ex.Message);
        }
    }

    private async Task<OperationResult<InstalledModRecord>> InstallOrUpdateCoreAsync(
        string gamePath,
        ModCatalogItem item,
        bool isUpdate,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (isGameRunning)
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Cannot install or update mods while the game is running.", "게임이 실행 중일 때는 모드를 설치하거나 업데이트할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<InstalledModRecord>.Fail(validation.Message);

        if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.DownloadUrl))
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Mod ID or download URL is empty.", "모드 ID 또는 다운로드 주소가 비어 있습니다."));

        var metadata = LoadMetadata();
        var existingRecord = metadata.Mods.FirstOrDefault(m => m.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
        var gameModsDir = Path.Combine(validation.NormalizedPath, "Mods");
        var existingFolder = existingRecord is not null
            ? Path.Combine(gameModsDir, existingRecord.FolderName)
            : Path.Combine(gameModsDir, LauncherPaths.SanitizeSegment(item.Id));

        var alreadyInstalled = existingRecord is not null || Directory.Exists(existingFolder);
        if (!isUpdate && alreadyInstalled)
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T($"'{item.Name}' is already installed. Use Update instead.", $"'{item.Name}' 모드는 이미 설치되어 있습니다. 업데이트 기능을 사용해 주세요."));

        if (isUpdate && !alreadyInstalled)
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T($"'{item.Name}' is not installed and cannot be updated.", $"'{item.Name}' 모드가 설치되어 있지 않아 업데이트할 수 없습니다."));

        var operationName = isUpdate
            ? CoreStrings.T($"Update Mod: {item.Name}", $"모드 업데이트: {item.Name}")
            : CoreStrings.T($"Install Mod: {item.Name}", $"모드 설치: {item.Name}");
        var stagingDir = Path.Combine(_paths.TempDirectory, $"mod-{Guid.NewGuid():N}");
        var tempZip = Path.Combine(stagingDir, "mod.zip");
        var extractDir = Path.Combine(stagingDir, "extracted");

        try
        {
            Directory.CreateDirectory(stagingDir);

            if (File.Exists(item.DownloadUrl))
            {
                File.Copy(item.DownloadUrl, tempZip, overwrite: true);
                progress?.Report(new DownloadProgress(operationName, 1, 1, CoreStrings.T("Local package verified", "로컬 패키지 확인 완료")));
            }
            else
            {
                var resolvedUrl = await ResolveDownloadUrlAsync(item.DownloadUrl, cancellationToken);
                await HttpDownloadHelper.DownloadFileAsync(_httpClient, resolvedUrl, tempZip, operationName, progress, cancellationToken);
            }

            progress?.Report(new DownloadProgress(operationName, 0, null, CoreStrings.T("Validating and extracting ZIP...", "ZIP 검증 및 압축 해제 중...")));
            ZipSafety.ExtractZipSafely(tempZip, extractDir);

            var infoJsonPath = Directory.GetFiles(extractDir, "*", SearchOption.AllDirectories)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("Info.json", StringComparison.OrdinalIgnoreCase));

            if (infoJsonPath is null)
                return OperationResult<InstalledModRecord>.Fail(CoreStrings.T("Info.json was not found in the UMM mod package.", "UMM 모드 패키지에서 Info.json을 찾을 수 없습니다."));

            var modContentRoot = Path.GetDirectoryName(infoJsonPath)!;
            var info = ReadUmmModInfo(infoJsonPath);
            var resolvedId = FirstNonEmpty(info?.Id, item.Id);
            var folderName = LauncherPaths.SanitizeSegment(resolvedId);

            // Preserve user config files during update.
            var preservedConfigs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var targetGameModDir = Path.Combine(gameModsDir, folderName);
            if (isUpdate && Directory.Exists(targetGameModDir))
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
            Directory.CreateDirectory(gameModsDir);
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
                DisplayName = FirstNonEmpty(info?.DisplayName, item.Name, resolvedId),
                Version = FirstNonEmpty(info?.Version, item.Version, "1.0.0"),
                Author = FirstNonEmpty(item.Author, info?.Author, CoreStrings.T("Unknown", "알 수 없음")),
                SourceName = FirstNonEmpty(item.SourceName, "Catalog"),
                SourceUrl = FirstNonEmpty(item.SourceUrl, info?.HomePage, info?.Repository, string.Empty),
                DownloadUrl = item.DownloadUrl,
                InstalledAtUtc = DateTimeOffset.UtcNow
            };

            metadata.Mods.RemoveAll(m => m.Id.Equals(resolvedId, StringComparison.OrdinalIgnoreCase)
                                      || m.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase));
            metadata.Mods.Add(record);
            SaveMetadata(metadata);

            if (!isUpdate)
                UmmParamsStore.WriteEnabledState(validation.DataDirectoryPath, resolvedId, true);

            _logger.Info("Mods", CoreStrings.T(
                $"{(isUpdate ? "Updated" : "Installed")} mod: {record.DisplayName} v{record.Version} (Author: {record.Author}, Source: {record.SourceName})",
                $"{operationName} 완료: {record.DisplayName} v{record.Version} (제작자: {record.Author}, 배포처: {record.SourceName})"));
            return OperationResult<InstalledModRecord>.Ok(record, CoreStrings.T(
                $"{(isUpdate ? "Updated" : "Installed")} {record.DisplayName} v{record.Version}.",
                $"{record.DisplayName} v{record.Version} {(isUpdate ? "업데이트" : "설치")} 완료"));
        }
        catch (Exception ex)
        {
            _logger.Error("Mods", CoreStrings.T($"{operationName} failed", $"{operationName} 실패"), ex);
            progress?.Report(new DownloadProgress(operationName, 0, null, $"Error: {ex.Message}", IsError: true));
            return OperationResult<InstalledModRecord>.Fail(CoreStrings.T($"{operationName} failed.", $"{operationName}에 실패했습니다."), ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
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
            parts[3].Equals("tag", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://api.github.com/repos/{parts[0]}/{parts[1]}/releases/tags/{parts[4]}";
        }

        if (parts.Length == 4 &&
            parts[2].Equals("releases", StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("latest", StringComparison.OrdinalIgnoreCase))
        {
            return $"https://api.github.com/repos/{parts[0]}/{parts[1]}/releases/latest";
        }

        return null;
    }

    private async Task<string> ResolveDownloadUrlAsync(string rawUrl, CancellationToken cancellationToken)
    {
        var apiUrl = TryBuildGitHubReleaseApiUrl(rawUrl);
        if (apiUrl is null)
            return rawUrl;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return rawUrl;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken));
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.TryGetProperty("browser_download_url", out var dl) && dl.ValueKind == JsonValueKind.String)
                    {
                        var candidate = dl.GetString();
                        if (!string.IsNullOrWhiteSpace(candidate) && candidate.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            return candidate;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Fall back to original URL if GitHub API lookup fails.
        }

        return rawUrl;
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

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
