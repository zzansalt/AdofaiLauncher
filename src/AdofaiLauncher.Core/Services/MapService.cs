using System.Text.Json;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class MapService
{
    private readonly LauncherPaths _paths;
    private readonly GameProcessService _gameProcessService;
    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;

    public MapService(LauncherPaths paths, GameProcessService gameProcessService, HttpClient httpClient, FileLogger logger)
    {
        _paths = paths;
        _gameProcessService = gameProcessService;
        _httpClient = httpClient;
        _logger = logger;
    }

    public MapsMetadataDocument LoadMetadata() =>
        JsonStore.LoadOrDefault(
            _paths.MapsMetadataFile,
            SchemaVersions.CurrentMapsMetadata,
            m => m.SchemaVersion,
            () => new MapsMetadataDocument());

    public void SaveMetadata(MapsMetadataDocument document)
    {
        document.SchemaVersion = SchemaVersions.CurrentMapsMetadata;
        JsonStore.SaveAtomic(_paths.MapsMetadataFile, document);
    }

    public IReadOnlyList<InstalledMapRecord> GetInstalledMaps(string? query = null, bool favoritesOnly = false)
    {
        var metadata = LoadMetadata();
        IEnumerable<InstalledMapRecord> maps = metadata.Maps;

        if (favoritesOnly)
            maps = maps.Where(m => m.IsFavorite);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            maps = maps.Where(m =>
                m.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.SourceName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return maps
            .OrderByDescending(m => m.IsFavorite)
            .ThenByDescending(m => m.InstalledAtUtc)
            .ToList();
    }

    public async Task<OperationResult<InstalledMapRecord>> InstallFromTufAsync(
        TufMapItem item,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(item.Id))
            return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T("TUF map ID is empty.", "TUF 맵 ID가 비어 있습니다."));

        if (string.IsNullOrWhiteSpace(item.DownloadUrl))
            return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T($"Download URL is not available for '{item.Title}'.", $"'{item.Title}' 맵의 다운로드 주소가 제공되지 않았습니다."));

        var metadata = LoadMetadata();
        if (metadata.Maps.Any(m => m.Id.Equals($"tuf-{item.Id}", StringComparison.OrdinalIgnoreCase)))
            return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T($"'{item.Title}' is already installed.", $"'{item.Title}' 맵은 이미 설치되어 있습니다."));

        var operationName = CoreStrings.T($"Download TUF Map: {item.Title}", $"TUF 맵 다운로드: {item.Title}");
        var stagingDir = Path.Combine(_paths.TempDirectory, $"map-{Guid.NewGuid():N}");
        var tempZip = Path.Combine(stagingDir, "map.zip");

        try
        {
            Directory.CreateDirectory(stagingDir);

            if (File.Exists(item.DownloadUrl))
            {
                File.Copy(item.DownloadUrl, tempZip, overwrite: true);
                progress?.Report(new DownloadProgress(operationName, 1, 1, CoreStrings.T("Local ZIP verified", "로컬 ZIP 확인 완료")));
            }
            else
            {
                await HttpDownloadHelper.DownloadFileAsync(_httpClient, item.DownloadUrl, tempZip, operationName, progress, cancellationToken);
            }

            return InstallFromValidatedZipInternal(
                tempZip,
                mapId: $"tuf-{item.Id}",
                fallbackTitle: item.Title,
                fallbackArtist: item.Artist,
                fallbackAuthor: item.Author,
                difficulty: item.Difficulty,
                sourceName: string.IsNullOrWhiteSpace(item.SourceName) ? "The Universal Forums (TUF)" : item.SourceName,
                sourceUrl: item.SourceUrl,
                progress: progress);
        }
        catch (Exception ex)
        {
            _logger.Error("Maps", CoreStrings.T($"Failed to install TUF map: {item.Title}", $"TUF 맵 설치 실패: {item.Title}"), ex);
            progress?.Report(new DownloadProgress(operationName, 0, null, CoreStrings.T($"Error: {ex.Message}", $"오류: {ex.Message}"), IsError: true));
            return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T("Failed to download or install TUF map.", "TUF 맵 다운로드 또는 설치에 실패했습니다."), ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public OperationResult<InstalledMapRecord> ImportExternalZip(
        string zipPath,
        string? customTitle = null,
        string? customAuthor = null,
        IProgress<DownloadProgress>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T("Selected map archive file was not found.", "선택한 외부 맵 파일(.zip/.adozip)을 찾을 수 없습니다."));

        var fileTitle = string.IsNullOrWhiteSpace(customTitle)
            ? Path.GetFileNameWithoutExtension(zipPath)
            : customTitle.Trim();

        var ext = Path.GetExtension(zipPath);
        var isAdozip = ext.Equals(".adozip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".adofaizip", StringComparison.OrdinalIgnoreCase);

        var id = $"zip-{LauncherPaths.SanitizeSegment(fileTitle)}-{Guid.NewGuid().ToString("N")[..6]}";
        return InstallFromValidatedZipInternal(
            zipPath,
            mapId: id,
            fallbackTitle: fileTitle,
            fallbackArtist: string.Empty,
            fallbackAuthor: string.IsNullOrWhiteSpace(customAuthor) ? string.Empty : customAuthor.Trim(),
            difficulty: "-",
            sourceName: isAdozip
                ? CoreStrings.T("External ADOZIP", "외부 ADOZIP")
                : CoreStrings.T("External ZIP", "외부 ZIP"),
            sourceUrl: zipPath,
            progress: progress);
    }

    private OperationResult<InstalledMapRecord> InstallFromValidatedZipInternal(
        string zipPath,
        string mapId,
        string fallbackTitle,
        string fallbackArtist,
        string fallbackAuthor,
        string difficulty,
        string sourceName,
        string sourceUrl,
        IProgress<DownloadProgress>? progress)
    {
        var stagingExtract = Path.Combine(_paths.TempDirectory, $"map-ext-{Guid.NewGuid():N}");
        try
        {
            progress?.Report(new DownloadProgress(CoreStrings.T($"Install Map: {fallbackTitle}", $"맵 설치: {fallbackTitle}"), 0, null, CoreStrings.T("Validating and extracting archive...", "맵 아카이브 검증 및 압축 해제 중...")));
            ZipSafety.ExtractZipSafely(zipPath, stagingExtract);

            var adofaiFiles = FindAdofaiFiles(stagingExtract);
            if (adofaiFiles.Length == 0)
            {
                // Support archives that wrap a single .adozip / .adofaizip / .zip chart package inside (1 level deep).
                var nestedArchive = Directory.GetFiles(stagingExtract, "*", SearchOption.AllDirectories)
                    .Where(f => !IsMacOsMetadataPath(stagingExtract, f))
                    .FirstOrDefault(IsSupportedMapArchiveFile);

                if (nestedArchive is not null)
                {
                    var nestedTarget = Path.Combine(stagingExtract, "__nested_chart");
                    ZipSafety.ExtractZipSafely(nestedArchive, nestedTarget);
                    File.Delete(nestedArchive);
                    adofaiFiles = FindAdofaiFiles(stagingExtract);
                }
            }

            if (adofaiFiles.Length == 0)
                return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T("No .adofai chart file was found inside the map archive.", "맵 파일(.zip/.adozip) 안에 얼불춤 맵(.adofai) 파일이 포함되어 있지 않습니다."));

            var entryFile = adofaiFiles.FirstOrDefault(f => Path.GetFileName(f).Equals("main.adofai", StringComparison.OrdinalIgnoreCase))
                ?? adofaiFiles[0];

            var parsedMeta = TryReadAdofaiHeader(entryFile);
            var folderName = LauncherPaths.SanitizeSegment(mapId);
            var targetDir = _paths.GetMapStorePath(folderName);
            if (Directory.Exists(targetDir))
                return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T($"A map folder with the same name ({folderName}) is already installed.", $"이미 동일한 맵 폴더({folderName})가 설치되어 있습니다."));

            ZipSafety.CopyDirectory(stagingExtract, targetDir);
            var relativeEntry = Path.GetRelativePath(stagingExtract, entryFile);

            var record = new InstalledMapRecord
            {
                Id = mapId,
                Title = FirstNonEmpty(fallbackTitle, parsedMeta.Song, Path.GetFileNameWithoutExtension(entryFile)),
                Artist = FirstNonEmpty(fallbackArtist, parsedMeta.Artist),
                Author = FirstNonEmpty(fallbackAuthor, parsedMeta.Author, CoreStrings.T("Unknown", "알 수 없음")),
                Difficulty = string.IsNullOrWhiteSpace(difficulty) ? "-" : difficulty,
                SourceName = sourceName,
                SourceUrl = sourceUrl,
                IsFavorite = false,
                FolderName = folderName,
                RelativeEntryFile = relativeEntry,
                InstalledAtUtc = DateTimeOffset.UtcNow
            };

            var metadata = LoadMetadata();
            metadata.Maps.RemoveAll(m => m.Id.Equals(mapId, StringComparison.OrdinalIgnoreCase));
            metadata.Maps.Add(record);
            SaveMetadata(metadata);

            progress?.Report(new DownloadProgress(CoreStrings.T($"Install Map: {record.Title}", $"맵 설치: {record.Title}"), 1, 1, CoreStrings.T("Installed", "설치 완료")));
            _logger.Info("Maps", CoreStrings.T($"Installed map: {record.Title} (Author: {record.Author}, Source: {record.SourceName})", $"맵 설치 완료: {record.Title} (제작자: {record.Author}, 배포처: {record.SourceName})"));
            return OperationResult<InstalledMapRecord>.Ok(record, CoreStrings.T($"Installed '{record.Title}'.", $"'{record.Title}' 맵을 설치했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Maps", CoreStrings.T($"Failed to install map: {fallbackTitle}", $"맵 설치 실패: {fallbackTitle}"), ex);
            return OperationResult<InstalledMapRecord>.Fail(CoreStrings.T("Corrupted or unsafe map ZIP archive.", "손상되었거나 안전하지 않은 맵 ZIP 파일입니다."), ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingExtract);
        }
    }

    public OperationResult<bool> ToggleFavorite(string mapId)
    {
        var metadata = LoadMetadata();
        var map = metadata.Maps.FirstOrDefault(m => m.Id.Equals(mapId, StringComparison.OrdinalIgnoreCase));
        if (map is null)
            return OperationResult<bool>.Fail(CoreStrings.T("Selected map was not found.", "선택한 맵을 찾을 수 없습니다."));

        map.IsFavorite = !map.IsFavorite;
        SaveMetadata(metadata);
        _logger.Info("Maps", CoreStrings.T($"Map favorite updated: {map.Title} -> {map.IsFavorite}", $"맵 즐겨찾기 변경: {map.Title} -> {map.IsFavorite}"));
        return OperationResult<bool>.Ok(map.IsFavorite, map.IsFavorite
            ? CoreStrings.T("Added to favorites.", "즐겨찾기에 추가했습니다.")
            : CoreStrings.T("Removed from favorites.", "즐겨찾기에서 해제했습니다."));
    }

    public OperationResult DeleteMap(string mapId)
    {
        var metadata = LoadMetadata();
        var map = metadata.Maps.FirstOrDefault(m => m.Id.Equals(mapId, StringComparison.OrdinalIgnoreCase));
        if (map is null)
            return OperationResult.Fail(CoreStrings.T("Map to delete was not found.", "삭제할 맵을 찾을 수 없습니다."));

        var mapDir = _paths.GetMapStorePath(map.FolderName);
        if (Directory.Exists(mapDir))
            Directory.Delete(mapDir, recursive: true);

        metadata.Maps.Remove(map);
        SaveMetadata(metadata);
        _logger.Info("Maps", CoreStrings.T($"Deleted map: {map.Title}", $"맵 삭제 완료: {map.Title}"));
        return OperationResult.Ok(CoreStrings.T($"Deleted '{map.Title}'.", $"'{map.Title}' 맵을 삭제했습니다."));
    }

    public OperationResult ResetAllMaps()
    {
        try
        {
            var metadata = LoadMetadata();
            var count = metadata.Maps.Count;

            if (Directory.Exists(_paths.MapStoreDirectory))
            {
                foreach (var dir in Directory.GetDirectories(_paths.MapStoreDirectory))
                    Directory.Delete(dir, recursive: true);
                foreach (var file in Directory.GetFiles(_paths.MapStoreDirectory))
                    File.Delete(file);
            }
            Directory.CreateDirectory(_paths.MapStoreDirectory);

            if (File.Exists(_paths.PendingMapLaunchFile))
                File.Delete(_paths.PendingMapLaunchFile);

            SaveMetadata(new MapsMetadataDocument());
            _logger.Info("Maps", CoreStrings.T($"Reset all installed maps ({count} removed).", $"설치된 맵 전체 초기화 완료 ({count}개 제거)"));
            return OperationResult.Ok(CoreStrings.T(
                "All installed maps have been reset.",
                "설치된 맵을 모두 초기화했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Maps", CoreStrings.T("Failed to reset installed maps.", "설치된 맵 초기화 실패"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to reset installed maps.", "맵 초기화 중 오류가 발생했습니다."), ex.Message);
        }
    }

    public string GetMapEntryFullPath(InstalledMapRecord map) =>
        Path.Combine(_paths.GetMapStorePath(map.FolderName), map.RelativeEntryFile);

    public IReadOnlyList<MapChartFile> GetMapChartFiles(InstalledMapRecord map)
    {
        var mapDir = _paths.GetMapStorePath(map.FolderName);
        if (!Directory.Exists(mapDir))
            return [];

        var files = FindAdofaiFiles(mapDir)
            .Select(fullPath =>
            {
                var rel = Path.GetRelativePath(mapDir, fullPath);
                var fileName = Path.GetFileName(fullPath);
                var meta = TryReadAdofaiHeader(fullPath);
                var isPrimary = fileName.Equals("main.adofai", StringComparison.OrdinalIgnoreCase) ||
                                rel.Equals(map.RelativeEntryFile, StringComparison.OrdinalIgnoreCase);
                return new MapChartFile(rel, fileName, meta.Song, meta.Author, isPrimary);
            })
            .OrderByDescending(f => f.FileName.Equals("main.adofai", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(f => f.IsPrimary)
            .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return files;
    }

    public OperationResult<string> LaunchMap(
        string mapId,
        string gamePath,
        string? launchArgumentsTemplate = null,
        string? selectedRelativeChartFile = null,
        bool bridgeInstalled = false)
    {
        var metadata = LoadMetadata();
        var map = metadata.Maps.FirstOrDefault(m => m.Id.Equals(mapId, StringComparison.OrdinalIgnoreCase));
        if (map is null)
            return OperationResult<string>.Fail(CoreStrings.T("Map to launch was not found.", "실행할 맵을 찾을 수 없습니다."));

        var mapDir = Path.GetFullPath(_paths.GetMapStorePath(map.FolderName));
        var chosenRelative = string.IsNullOrWhiteSpace(selectedRelativeChartFile)
            ? map.RelativeEntryFile
            : selectedRelativeChartFile;

        var entryFullPath = Path.GetFullPath(Path.Combine(mapDir, chosenRelative));
        var rootWithSep = mapDir.EndsWith(Path.DirectorySeparatorChar) ? mapDir : mapDir + Path.DirectorySeparatorChar;
        if (!entryFullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(entryFullPath))
            return OperationResult<string>.Fail(CoreStrings.T($"Chart file does not exist: {chosenRelative}", $"맵 파일이 존재하지 않습니다: {chosenRelative}"));

        // Write pending map launch request so AdofaiLauncherBridge opens the chosen .adofai directly inside ADOFAI.
        JsonStore.SaveAtomic(_paths.PendingMapLaunchFile, new PendingMapLaunch(entryFullPath, map.Title, DateTimeOffset.UtcNow));

        var fileName = Path.GetFileName(entryFullPath);
        if (_gameProcessService.IsGameRunning)
        {
            if (bridgeInstalled)
            {
                _logger.Info("Maps", CoreStrings.T($"Sent map to running ADOFAI: {map.Title} ({fileName})", $"실행 중인 게임으로 맵 열기 요청 전송: {map.Title} ({fileName})"));
                return OperationResult<string>.Ok(entryFullPath, CoreStrings.T(
                    $"Opening '{map.Title}' ({fileName}) in running ADOFAI.",
                    $"'{map.Title}' ({fileName})을(를) 실행 중인 얼불춤에서 바로 엽니다."));
            }

            return OperationResult<string>.Fail(CoreStrings.T(
                "Game is already running. Install Map Bridge mod to open maps directly while running.",
                "게임이 이미 실행 중입니다. 실행 중인 게임에서 맵을 바로 열려면 '맵 연동 모드'를 설치해 주세요."));
        }

        var args = string.IsNullOrWhiteSpace(launchArgumentsTemplate)
            ? string.Empty
            : launchArgumentsTemplate.Replace("{path}", entryFullPath, StringComparison.OrdinalIgnoreCase);

        var env = new Dictionary<string, string>
        {
            ["ADOFAI_LAUNCHER_MAP_PATH"] = entryFullPath,
            ["ADOFAI_LAUNCHER_MAP_TITLE"] = map.Title
        };

        var launchResult = _gameProcessService.LaunchGame(gamePath, args, env);
        if (!launchResult.Success)
            return OperationResult<string>.Fail(launchResult.Message, launchResult.ErrorDetail);

        _logger.Info("Maps", CoreStrings.T($"Launching map: {map.Title} ({entryFullPath})", $"맵 실행 요청: {map.Title} ({entryFullPath})"));
        var msg = bridgeInstalled
            ? CoreStrings.T($"Launched ADOFAI with '{map.Title}' ({fileName}).", $"'{map.Title}' ({fileName}) 맵으로 얼불춤을 실행했습니다.")
            : CoreStrings.T($"Launched ADOFAI with '{map.Title}' ({fileName}). Install Map Bridge for auto-open.", $"'{map.Title}' ({fileName}) 맵으로 얼불춤을 실행했습니다 (자동 열기를 위해 맵 연동 모드 설치 권장).");
        return OperationResult<string>.Ok(entryFullPath, msg);
    }

    private static string[] FindAdofaiFiles(string rootDir) =>
        Directory.GetFiles(rootDir, "*.adofai", SearchOption.AllDirectories)
            .Where(f => !IsMacOsMetadataPath(rootDir, f))
            .ToArray();

    private static bool IsSupportedMapArchiveFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".adozip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".adofaizip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMacOsMetadataPath(string rootDir, string filePath)
    {
        var relative = Path.GetRelativePath(rootDir, filePath);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(s => s.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) || s.StartsWith("._", StringComparison.Ordinal));
    }

    private static (string Song, string Artist, string Author) TryReadAdofaiHeader(string adofaiPath)
    {
        try
        {
            var text = File.ReadAllText(adofaiPath);
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });

            if (doc.RootElement.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
            {
                var song = settings.TryGetProperty("song", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                var artist = settings.TryGetProperty("artist", out var ar) && ar.ValueKind == JsonValueKind.String ? ar.GetString() ?? "" : "";
                var author = settings.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.String ? au.GetString() ?? "" : "";
                return (song, artist, author);
            }
        }
        catch
        {
            // Non-standard .adofai JSON should not block import.
        }

        return (string.Empty, string.Empty, string.Empty);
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
}
