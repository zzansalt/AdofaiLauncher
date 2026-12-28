using System.Diagnostics;
using System.Text.Json;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class ModLoaderService
{
    // Primary official UMM release API (newman55/unity-mod-manager); Dropbox kept as offline/rate-limit fallback.
    public const string OfficialGitHubLatestReleaseApiUrl = "https://api.github.com/repos/newman55/unity-mod-manager/releases/latest";
    public const string OfficialReleaseZipUrl = "https://www.dropbox.com/s/wz8x8e4onjdfdbm/UnityModManager.zip?dl=1";
    private const string ManifestFileName = "umm-launcher-manifest.json";

    private static readonly string[] RuntimeDllPrefixes =
    [
        "UnityModManager",
        "0Harmony",
        "dnlib",
        "Newtonsoft.Json",
        "Ionic.Zip"
    ];

    private readonly GamePathService _gamePathService;
    private readonly LauncherPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;

    public ModLoaderService(GamePathService gamePathService, LauncherPaths paths, HttpClient httpClient, FileLogger logger)
    {
        _gamePathService = gamePathService;
        _paths = paths;
        _httpClient = httpClient;
        _logger = logger;
    }

    public ModLoaderStatus GetStatus(string gamePath)
    {
        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return new ModLoaderStatus(ModLoaderState.NotInstalled, null, string.Empty, validation.Message);

        var winhttp = Path.Combine(validation.NormalizedPath, "winhttp.dll");
        var doorstop = Path.Combine(validation.NormalizedPath, "doorstop_config.ini");
        var ummDir = Path.Combine(validation.DataDirectoryPath, "Managed", "UnityModManager");
        var ummDll = Path.Combine(ummDir, "UnityModManager.dll");
        var modsDir = Path.Combine(validation.NormalizedPath, "Mods");

        var presentCount = (File.Exists(winhttp) ? 1 : 0)
                         + (File.Exists(doorstop) ? 1 : 0)
                         + (File.Exists(ummDll) ? 1 : 0);

        if (presentCount == 0)
            return new ModLoaderStatus(ModLoaderState.NotInstalled, null, modsDir,
                CoreStrings.T("UMM mod loader is not installed.", "UMM 모드 로더가 설치되어 있지 않습니다."));

        var version = ReadInstalledVersion(ummDir, ummDll);

        if (presentCount < 3)
            return new ModLoaderStatus(ModLoaderState.Partial, version, modsDir,
                CoreStrings.T("Some UMM loader files are missing. Reinstall or update UMM.", "UMM 로더 파일 일부가 누락되어 있습니다. 재설치 또는 업데이트가 필요합니다."));

        return new ModLoaderStatus(ModLoaderState.Installed, version ?? "unknown", modsDir,
            CoreStrings.T($"UMM mod loader installed (v{version ?? "unknown"})", $"UMM 모드 로더 설치됨 (v{version ?? "unknown"})"));
    }

    public async Task<OperationResult<ModLoaderStatus>> InstallOrUpdateAsync(
        string gamePath,
        bool isUpdate,
        bool isGameRunning,
        string? customPackageSource = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (isGameRunning)
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("Cannot install or update UMM while the game is running.", "게임이 실행 중일 때는 UMM 로더를 설치하거나 업데이트할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<ModLoaderStatus>.Fail(validation.Message);

        var currentStatus = GetStatus(validation.NormalizedPath);
        if (isUpdate && currentStatus.State == ModLoaderState.NotInstalled)
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("UMM is not installed. Please install it first.", "UMM 로더가 설치되어 있지 않습니다. 먼저 설치를 진행해 주세요."));

        var operationName = isUpdate
            ? CoreStrings.T("Update UMM Loader", "UMM 로더 업데이트")
            : CoreStrings.T("Install UMM Loader", "UMM 로더 설치");
        var stagingDir = Path.Combine(_paths.TempDirectory, $"umm-{Guid.NewGuid():N}");
        var tempZip = Path.Combine(stagingDir, "umm-package.zip");
        var extractDir = Path.Combine(stagingDir, "extracted");

        try
        {
            Directory.CreateDirectory(stagingDir);

            string? resolvedVersion = null;
            if (!string.IsNullOrWhiteSpace(customPackageSource) && File.Exists(customPackageSource))
            {
                File.Copy(customPackageSource, tempZip, overwrite: true);
                progress?.Report(new DownloadProgress(operationName, 1, 1, CoreStrings.T("Local UMM package verified", "로컬 UMM 패키지 확인 완료")));
            }
            else
            {
                var (downloadUrl, tagVersion) = await ResolveDownloadSourceAsync(customPackageSource, cancellationToken);
                resolvedVersion = tagVersion;
                await HttpDownloadHelper.DownloadFileAsync(_httpClient, downloadUrl, tempZip, operationName, progress, cancellationToken);
            }

            progress?.Report(new DownloadProgress(operationName, 0, null, CoreStrings.T("Validating and extracting UMM package...", "UMM 패키지 검증 및 압축 해제 중...")));
            ZipSafety.ExtractZipSafely(tempZip, extractDir);

            var ummDllSource = Directory.GetFiles(extractDir, "UnityModManager.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (ummDllSource is null)
                return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("UnityModManager.dll was not found in the package.", "패키지에서 UnityModManager.dll을 찾을 수 없습니다."));

            var winhttpSource = FindBestDoorstopProxy(extractDir);
            if (winhttpSource is null)
                return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("Doorstop proxy (winhttp.dll) was not found in the package.", "패키지에서 Doorstop 프록시(winhttp.dll)를 찾을 수 없습니다."));

            var ummManagedDir = Path.Combine(validation.DataDirectoryPath, "Managed", "UnityModManager");
            var modsDir = Path.Combine(validation.NormalizedPath, "Mods");
            Directory.CreateDirectory(ummManagedDir);
            Directory.CreateDirectory(modsDir);

            var installedRelativeFiles = new List<string>();
            var ummSourceDir = Path.GetDirectoryName(ummDllSource)!;

            // Copy runtime UMM DLLs (root DLLs first so root 0Harmony.dll wins over Harmony/2.2/0Harmony.dll,
            // while always overwriting older installed DLLs on update).
            var copiedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidateDlls = Directory.GetFiles(ummSourceDir, "*.dll", SearchOption.AllDirectories)
                .OrderBy(f => string.Equals(Path.GetDirectoryName(f), ummSourceDir, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var file in candidateDlls)
            {
                var fileName = Path.GetFileName(file);
                if (fileName.StartsWith("winhttp", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!RuntimeDllPrefixes.Any(prefix => fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!copiedFileNames.Add(fileName))
                    continue;

                var dest = Path.Combine(ummManagedDir, fileName);
                File.Copy(file, dest, overwrite: true);
                installedRelativeFiles.Add(Path.GetRelativePath(validation.NormalizedPath, dest));
            }

            // Configure Korean-safe UIFont so Korean mod UIs render cleanly while keeping official UnityModManager.dll unmodified.
            UmmParamsStore.EnsureDefaultUiFont(validation.DataDirectoryPath, "Malgun Gothic");

            // Write ADOFAI-specific Config.xml required by UnityModManager.dll at game startup.
            var configXmlSource = Directory.GetFiles(extractDir, "UnityModManagerConfig.xml", SearchOption.AllDirectories).FirstOrDefault();
            var gameConfigDest = Path.Combine(ummManagedDir, "Config.xml");
            var gameConfigXml = BuildAdofaiUmmConfigXml(configXmlSource);
            File.WriteAllText(gameConfigDest, gameConfigXml);
            installedRelativeFiles.Add(Path.GetRelativePath(validation.NormalizedPath, gameConfigDest));

            var winhttpDest = Path.Combine(validation.NormalizedPath, "winhttp.dll");
            File.Copy(winhttpSource, winhttpDest, overwrite: true);
            installedRelativeFiles.Add("winhttp.dll");

            var dataFolderName = Path.GetFileName(validation.DataDirectoryPath);
            var doorstopConfigDest = Path.Combine(validation.NormalizedPath, "doorstop_config.ini");
            var doorstopContent = BuildDoorstopConfig(dataFolderName);
            File.WriteAllText(doorstopConfigDest, doorstopContent);
            installedRelativeFiles.Add("doorstop_config.ini");

            var finalVersion = resolvedVersion ?? ReadFileVersion(Path.Combine(ummManagedDir, "UnityModManager.dll")) ?? "custom";
            var manifestPath = Path.Combine(ummManagedDir, ManifestFileName);
            installedRelativeFiles.Add(Path.GetRelativePath(validation.NormalizedPath, manifestPath));

            var manifest = new UmmLauncherManifest
            {
                Version = finalVersion,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                InstalledFiles = installedRelativeFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            };
            JsonStore.SaveAtomic(manifestPath, manifest);

            // Cache deployed UMM files in shared store so per-instance UMM toggling works instantly offline.
            CacheInstalledUmmFromGame(validation.NormalizedPath, validation.DataDirectoryPath, finalVersion);

            var newStatus = GetStatus(validation.NormalizedPath);
            _logger.Info("ModLoader", CoreStrings.T($"{operationName} complete: v{finalVersion}", $"{operationName} 완료: v{finalVersion}"));
            return OperationResult<ModLoaderStatus>.Ok(newStatus,
                CoreStrings.T($"{operationName} completed (v{finalVersion}).", $"{operationName}이(가) 완료되었습니다 (v{finalVersion})."));
        }
        catch (Exception ex)
        {
            _logger.Error("ModLoader", CoreStrings.T($"{operationName} failed", $"{operationName} 실패"), ex);
            progress?.Report(new DownloadProgress(operationName, 0, null, $"Error: {ex.Message}", IsError: true));
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T($"{operationName} failed.", $"{operationName}에 실패했습니다."), ex.Message);
        }
        finally
        {
            ZipSafety.TryDeleteDirectory(stagingDir);
        }
    }

    public OperationResult<ModLoaderStatus> Uninstall(string gamePath, bool isGameRunning)
    {
        if (isGameRunning)
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("Cannot uninstall UMM loader while the game is running.", "게임이 실행 중일 때는 UMM 로더를 제거할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<ModLoaderStatus>.Fail(validation.Message);

        var ummManagedDir = Path.Combine(validation.DataDirectoryPath, "Managed", "UnityModManager");
        var manifestPath = Path.Combine(ummManagedDir, ManifestFileName);

        try
        {
            if (File.Exists(manifestPath))
            {
                var manifest = JsonSerializer.Deserialize<UmmLauncherManifest>(File.ReadAllText(manifestPath), JsonStore.Options);
                if (manifest is not null)
                {
                    var fullGameRoot = Path.GetFullPath(validation.NormalizedPath) + Path.DirectorySeparatorChar;
                    foreach (var relPath in manifest.InstalledFiles)
                    {
                        var target = Path.GetFullPath(Path.Combine(validation.NormalizedPath, relPath));
                        if (target.StartsWith(fullGameRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                            File.Delete(target);
                    }
                }
            }
            else
            {
                // Fallback: remove only standard Doorstop & UMM files, preserving game files, Mods/, and Params.xml.
                var winhttp = Path.Combine(validation.NormalizedPath, "winhttp.dll");
                var doorstop = Path.Combine(validation.NormalizedPath, "doorstop_config.ini");
                if (File.Exists(winhttp)) File.Delete(winhttp);
                if (File.Exists(doorstop)) File.Delete(doorstop);
                if (Directory.Exists(ummManagedDir))
                {
                    foreach (var file in Directory.GetFiles(ummManagedDir))
                    {
                        var name = Path.GetFileName(file);
                        if (name.Equals("Params.xml", StringComparison.OrdinalIgnoreCase))
                            continue;
                        File.Delete(file);
                    }
                }
            }

            if (Directory.Exists(ummManagedDir) && !Directory.EnumerateFileSystemEntries(ummManagedDir).Any())
                Directory.Delete(ummManagedDir);

            var status = GetStatus(validation.NormalizedPath);
            _logger.Info("ModLoader", CoreStrings.T("Uninstalled UMM loader. Original game files and Mods folder preserved.", "UMM 모드 로더를 제거했습니다. 원본 게임 파일과 Mods 폴더는 보존되었습니다."));
            return OperationResult<ModLoaderStatus>.Ok(status, CoreStrings.T("Uninstalled UMM loader.", "UMM 모드 로더를 제거했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("ModLoader", CoreStrings.T("Failed to uninstall UMM loader", "UMM 로더 제거 실패"), ex);
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("Failed to uninstall UMM loader.", "UMM 로더 제거 중 오류가 발생했습니다."), ex.Message);
        }
    }

    public bool HasCachedUmmStore() =>
        File.Exists(Path.Combine(_paths.UmmStoreDirectory, "winhttp.dll")) &&
        File.Exists(Path.Combine(_paths.UmmStoreDirectory, "UnityModManager", "UnityModManager.dll"));

    public OperationResult<ModLoaderStatus> ApplyInstanceUmmState(string gamePath, bool enableUmm, bool isGameRunning)
    {
        if (isGameRunning)
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("Cannot change UMM state while the game is running.", "게임이 실행 중일 때는 UMM 상태를 변경할 수 없습니다."));

        var validation = _gamePathService.ValidateGamePath(gamePath);
        if (!validation.IsValid || validation.DataDirectoryPath is null)
            return OperationResult<ModLoaderStatus>.Fail(validation.Message);

        var current = GetStatus(validation.NormalizedPath);
        if (!enableUmm)
        {
            // Cache current UMM files into store before disabling so another instance with UMM ON can restore them instantly.
            if (current.State == ModLoaderState.Installed && !HasCachedUmmStore())
                CacheInstalledUmmFromGame(validation.NormalizedPath, validation.DataDirectoryPath);

            if (current.State == ModLoaderState.NotInstalled)
                return OperationResult<ModLoaderStatus>.Ok(current, CoreStrings.T("UMM disabled for this instance.", "이 인스턴스는 UMM 비활성화 상태입니다."));

            return Uninstall(validation.NormalizedPath, isGameRunning: false);
        }

        // Instance wants UMM enabled: deploy from shared store if missing or outdated relative to shared store.
        if (current.State == ModLoaderState.Installed)
        {
            if (!HasCachedUmmStore())
            {
                CacheInstalledUmmFromGame(validation.NormalizedPath, validation.DataDirectoryPath, current.InstalledVersion);
                return OperationResult<ModLoaderStatus>.Ok(current, CoreStrings.T("UMM is active.", "UMM이 활성화되어 있습니다."));
            }

            var cachedVersion = ReadCachedStoreUmmVersion();
            if (!VersionComparer.IsNewerVersion(current.InstalledVersion, cachedVersion))
                return OperationResult<ModLoaderStatus>.Ok(current, CoreStrings.T("UMM is active.", "UMM이 활성화되어 있습니다."));
        }

        if (!HasCachedUmmStore())
            return OperationResult<ModLoaderStatus>.Ok(current, CoreStrings.T("UMM is not yet installed. Install UMM in the Mods tab.", "UMM이 아직 설치되지 않았습니다. 모드 관리 탭에서 UMM을 설치해 주세요."));

        try
        {
            var storeRoot = _paths.UmmStoreDirectory;
            var storeUmmDir = Path.Combine(storeRoot, "UnityModManager");
            var targetUmmDir = Path.Combine(validation.DataDirectoryPath, "Managed", "UnityModManager");
            var modsDir = Path.Combine(validation.NormalizedPath, "Mods");
            Directory.CreateDirectory(targetUmmDir);
            Directory.CreateDirectory(modsDir);

            var installedRelativeFiles = new List<string>();
            foreach (var file in Directory.GetFiles(storeUmmDir))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("Params.xml", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var dest = Path.Combine(targetUmmDir, fileName);
                File.Copy(file, dest, overwrite: true);
                installedRelativeFiles.Add(Path.GetRelativePath(validation.NormalizedPath, dest));
            }

            UmmParamsStore.EnsureDefaultUiFont(validation.DataDirectoryPath, "Malgun Gothic");

            var winhttpDest = Path.Combine(validation.NormalizedPath, "winhttp.dll");
            File.Copy(Path.Combine(storeRoot, "winhttp.dll"), winhttpDest, overwrite: true);
            installedRelativeFiles.Add("winhttp.dll");

            var dataFolderName = Path.GetFileName(validation.DataDirectoryPath);
            var doorstopDest = Path.Combine(validation.NormalizedPath, "doorstop_config.ini");
            File.WriteAllText(doorstopDest, BuildDoorstopConfig(dataFolderName));
            installedRelativeFiles.Add("doorstop_config.ini");

            var version = ReadCachedStoreUmmVersion()
                          ?? ReadFileVersion(Path.Combine(targetUmmDir, "UnityModManager.dll"))
                          ?? "cached";
            var manifestPath = Path.Combine(targetUmmDir, ManifestFileName);
            installedRelativeFiles.Add(Path.GetRelativePath(validation.NormalizedPath, manifestPath));
            JsonStore.SaveAtomic(manifestPath, new UmmLauncherManifest
            {
                Version = version,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                InstalledFiles = installedRelativeFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            });

            var deployedStatus = GetStatus(validation.NormalizedPath);
            _logger.Info("ModLoader", CoreStrings.T($"Deployed UMM from store for instance (v{version}).", $"인스턴스용 UMM을 저장소에서 자동 적용했습니다 (v{version})."));
            return OperationResult<ModLoaderStatus>.Ok(deployedStatus, CoreStrings.T("Enabled UMM for this instance.", "이 인스턴스에 UMM을 적용했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("ModLoader", CoreStrings.T("Failed to deploy cached UMM.", "저장된 UMM 적용 실패"), ex);
            return OperationResult<ModLoaderStatus>.Fail(CoreStrings.T("Failed to deploy UMM for this instance.", "인스턴스용 UMM 적용에 실패했습니다."), ex.Message);
        }
    }

    private string? ReadCachedStoreUmmVersion()
    {
        var verFile = Path.Combine(_paths.UmmStoreDirectory, "version.txt");
        if (File.Exists(verFile))
        {
            try
            {
                var text = File.ReadAllText(verFile).Trim();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            catch { }
        }

        return ReadFileVersion(Path.Combine(_paths.UmmStoreDirectory, "UnityModManager", "UnityModManager.dll"));
    }

    private void CacheInstalledUmmFromGame(string gameRoot, string dataDir, string? versionOverride = null)
    {
        try
        {
            var storeRoot = _paths.UmmStoreDirectory;
            var storeUmmDir = Path.Combine(storeRoot, "UnityModManager");
            Directory.CreateDirectory(storeUmmDir);

            var winhttpSrc = Path.Combine(gameRoot, "winhttp.dll");
            if (File.Exists(winhttpSrc))
                File.Copy(winhttpSrc, Path.Combine(storeRoot, "winhttp.dll"), overwrite: true);

            var ummManagedDir = Path.Combine(dataDir, "Managed", "UnityModManager");
            if (Directory.Exists(ummManagedDir))
            {
                foreach (var file in Directory.GetFiles(ummManagedDir))
                {
                    var name = Path.GetFileName(file);
                    if (name.Equals("Params.xml", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    File.Copy(file, Path.Combine(storeUmmDir, name), overwrite: true);
                }
            }

            var ver = !string.IsNullOrWhiteSpace(versionOverride)
                ? versionOverride.Trim()
                : ReadInstalledVersion(ummManagedDir, Path.Combine(ummManagedDir, "UnityModManager.dll"));
            if (!string.IsNullOrWhiteSpace(ver))
                File.WriteAllText(Path.Combine(storeRoot, "version.txt"), ver);
        }
        catch { }
    }

    public async Task<UmmReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, OfficialGitHubLatestReleaseApiUrl);
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
            using var resp = await _httpClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            return ParseLatestReleaseJson(await resp.Content.ReadAsStringAsync(ct));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public static UmmReleaseInfo? ParseLatestReleaseJson(string releaseJson)
    {
        if (string.IsNullOrWhiteSpace(releaseJson))
            return null;

        using var doc = JsonDocument.Parse(releaseJson);
        var root = doc.RootElement;
        var tagName = root.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String
            ? VersionComparer.Normalize(tagEl.GetString())
            : string.Empty;
        var htmlUrl = root.TryGetProperty("html_url", out var htmlEl) && htmlEl.ValueKind == JsonValueKind.String
            ? htmlEl.GetString() ?? string.Empty
            : string.Empty;

        string? installerZipUrl = null;
        string? fallbackZipUrl = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                if (!asset.TryGetProperty("browser_download_url", out var dlEl) || dlEl.ValueKind != JsonValueKind.String)
                    continue;
                var url = dlEl.GetString();
                if (string.IsNullOrWhiteSpace(url) || !url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = asset.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString() ?? string.Empty
                    : string.Empty;
                if (name.Contains("UnityModManager", StringComparison.OrdinalIgnoreCase))
                {
                    installerZipUrl = url;
                    break;
                }

                fallbackZipUrl ??= url;
            }
        }

        var chosenUrl = installerZipUrl ?? fallbackZipUrl;
        if (string.IsNullOrWhiteSpace(tagName) || string.IsNullOrWhiteSpace(chosenUrl))
            return null;

        return new UmmReleaseInfo(tagName, chosenUrl, htmlUrl);
    }

    private async Task<(string Url, string? Version)> ResolveDownloadSourceAsync(string? customUrl, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(customUrl))
            return (customUrl.Trim(), null);

        var latest = await GetLatestReleaseAsync(ct);
        if (latest is not null)
            return (latest.DownloadUrl, latest.Version);

        return (OfficialReleaseZipUrl, null);
    }

    private static string? FindBestDoorstopProxy(string extractDir)
    {
        var x64Named = Directory.GetFiles(extractDir, "winhttp_x64.dll", SearchOption.AllDirectories).FirstOrDefault();
        if (x64Named is not null)
            return x64Named;

        var candidates = Directory.GetFiles(extractDir, "winhttp.dll", SearchOption.AllDirectories);
        if (candidates.Length == 0)
            return null;

        return candidates.FirstOrDefault(p => p.Contains("x64", StringComparison.OrdinalIgnoreCase))
            ?? candidates[0];
    }

    private static string BuildAdofaiUmmConfigXml(string? configCollectionXmlPath)
    {
        if (!string.IsNullOrWhiteSpace(configCollectionXmlPath) && File.Exists(configCollectionXmlPath))
        {
            try
            {
                var doc = System.Xml.Linq.XDocument.Load(configCollectionXmlPath);
                var gameInfo = doc.Descendants("GameInfo")
                    .FirstOrDefault(e => string.Equals(e.Attribute("Name")?.Value, "A Dance of Fire and Ice", StringComparison.OrdinalIgnoreCase));
                if (gameInfo is not null)
                {
                    var configEl = new System.Xml.Linq.XElement("Config", gameInfo.Attributes(), gameInfo.Elements());
                    return new System.Xml.Linq.XDocument(new System.Xml.Linq.XDeclaration("1.0", "utf-8", null), configEl).ToString();
                }
            }
            catch
            {
                // Fall back to standard ADOFAI config below.
            }
        }

        return """
               <?xml version="1.0" encoding="utf-8"?>
               <Config Name="A Dance of Fire and Ice">
                 <Folder>A Dance of Fire and Ice</Folder>
                 <ModsDirectory>Mods</ModsDirectory>
                 <ModInfo>Info.json</ModInfo>
                 <GameExe>A Dance of Fire and Ice.exe</GameExe>
                 <EntryPoint>[UnityEngine.CoreModule.dll]UnityEngine.MonoBehaviour.cctor:Before</EntryPoint>
                 <StartingPoint>[Assembly-CSharp.dll]ADOStartup.Startup:Before</StartingPoint>
                 <UIStartingPoint>[Assembly-CSharp.dll]ADOStartup.Startup:Before</UIStartingPoint>
               </Config>
               """;
    }

    private static string BuildDoorstopConfig(string dataFolderName) =>
        $"""
        [UnityDoorstop]
        enabled=true
        targetAssembly={dataFolderName}\Managed\UnityModManager\UnityModManager.dll

        [General]
        enabled=true
        target_assembly={dataFolderName}\Managed\UnityModManager\UnityModManager.dll
        """;

    private static string? ReadInstalledVersion(string ummDir, string ummDll)
    {
        var manifestPath = Path.Combine(ummDir, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<UmmLauncherManifest>(File.ReadAllText(manifestPath), JsonStore.Options);
                if (!string.IsNullOrWhiteSpace(manifest?.Version))
                    return manifest.Version;
            }
            catch { }
        }

        return ReadFileVersion(ummDll);
    }

    private static string? ReadFileVersion(string dllPath)
    {
        if (!File.Exists(dllPath))
            return null;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(dllPath);
            return string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion;
        }
        catch
        {
            return null;
        }
    }

    private sealed class UmmLauncherManifest
    {
        public string Version { get; set; } = string.Empty;
        public DateTimeOffset InstalledAtUtc { get; set; }
        public List<string> InstalledFiles { get; set; } = [];
    }
}
