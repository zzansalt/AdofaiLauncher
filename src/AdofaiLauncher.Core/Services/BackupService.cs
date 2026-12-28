using System.IO.Compression;
using System.Text.Json;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class BackupService
{
    private const string ManifestEntryName = "backup-manifest.json";

    private readonly LauncherPaths _paths;
    private readonly FileLogger _logger;

    public BackupService(LauncherPaths paths, FileLogger logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public async Task<OperationResult<BackupManifest>> ExportBackupAsync(
        string destinationZipPath,
        string appVersion = "1.0.0",
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
            return OperationResult<BackupManifest>.Fail(CoreStrings.T("Please choose a destination path for the backup ZIP.", "백업 ZIP 저장 경로를 지정해 주세요."));

        var opName = CoreStrings.T("Backup Export", "백업 내보내기");
        var fullDest = Path.GetFullPath(destinationZipPath);
        var tempZip = Path.Combine(_paths.TempDirectory, $"backup-{Guid.NewGuid():N}.zip");

        try
        {
            _paths.EnsureBaseDirectories();
            var filesToPack = CollectBackupFiles();
            var manifest = new BackupManifest
            {
                SchemaVersion = SchemaVersions.CurrentBackup,
                AppVersion = appVersion,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                IncludedSections = ["settings", "instances", "mods", "maps"],
                FileHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            };

            long totalFiles = filesToPack.Count;
            long processed = 0;

            using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var (relativeEntry, fullPath) in filesToPack)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    manifest.FileHashes[relativeEntry] = ZipSafety.ComputeFileSha256(fullPath);
                    archive.CreateEntryFromFile(fullPath, relativeEntry, CompressionLevel.Optimal);
                    processed++;
                    progress?.Report(new DownloadProgress(opName, processed, Math.Max(totalFiles, 1), CoreStrings.T($"Backing up ({processed}/{totalFiles})...", $"백업 중 ({processed}/{totalFiles})...")));
                }

                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                await using var stream = manifestEntry.Open();
                await JsonSerializer.SerializeAsync(stream, manifest, JsonStore.Options, cancellationToken);
            }

            var destDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(destDir))
                Directory.CreateDirectory(destDir);

            File.Move(tempZip, fullDest, overwrite: true);
            _logger.Info("Backup", CoreStrings.T($"Exported backup ZIP: {fullDest} ({filesToPack.Count} files)", $"백업 ZIP 생성 완료: {fullDest} ({filesToPack.Count}개 파일 포함)"));
            progress?.Report(new DownloadProgress(opName, 1, 1, CoreStrings.T("Backup complete", "백업 완료")));
            return OperationResult<BackupManifest>.Ok(manifest, CoreStrings.T($"Backup created ({filesToPack.Count} files).", $"백업 파일을 생성했습니다 ({filesToPack.Count}개 파일)."));
        }
        catch (Exception ex)
        {
            _logger.Error("Backup", CoreStrings.T("Backup export failed", "백업 생성 실패"), ex);
            return OperationResult<BackupManifest>.Fail(CoreStrings.T("Failed to create backup ZIP.", "백업 ZIP 생성에 실패했습니다."), ex.Message);
        }
        finally
        {
            if (File.Exists(tempZip))
                try { File.Delete(tempZip); } catch { }
        }
    }

    public OperationResult<BackupManifest> ValidateBackup(string sourceZipPath)
    {
        if (string.IsNullOrWhiteSpace(sourceZipPath) || !File.Exists(sourceZipPath))
            return OperationResult<BackupManifest>.Fail(CoreStrings.T("Backup ZIP file not found.", "백업 ZIP 파일을 찾을 수 없습니다."));

        try
        {
            using var archive = ZipFile.OpenRead(sourceZipPath);
            var dummyRoot = Path.GetFullPath(Path.Combine(_paths.TempDirectory, "validate")) + Path.DirectorySeparatorChar;
            ZipSafety.ValidateArchiveEntries(archive, dummyRoot);

            var manifestEntry = archive.GetEntry(ManifestEntryName);
            if (manifestEntry is null)
                return OperationResult<BackupManifest>.Fail(CoreStrings.T("Not a valid AdofaiLauncher backup (backup-manifest.json missing).", "유효한 AdofaiLauncher 백업이 아닙니다 (backup-manifest.json 누락)."));

            BackupManifest? manifest;
            using (var ms = manifestEntry.Open())
            {
                manifest = JsonSerializer.Deserialize<BackupManifest>(ms, JsonStore.Options);
            }

            if (manifest is null)
                return OperationResult<BackupManifest>.Fail(CoreStrings.T("Unable to read backup manifest.", "백업 매니페스트를 읽을 수 없습니다."));

            if (manifest.SchemaVersion <= 0 || manifest.SchemaVersion > SchemaVersions.CurrentBackup)
                return OperationResult<BackupManifest>.Fail(CoreStrings.T($"Unsupported backup format version ({manifest.SchemaVersion}).", $"지원하지 않는 백업 형식 버전({manifest.SchemaVersion})입니다."));

            foreach (var (relPath, expectedHash) in manifest.FileHashes)
            {
                var entry = archive.GetEntry(relPath);
                if (entry is null)
                    return OperationResult<BackupManifest>.Fail(CoreStrings.T($"Backup file is corrupted (missing entry: {relPath}).", $"백업 파일이 손상되었습니다 (항목 누락: {relPath})."));

                using var entryStream = entry.Open();
                var actualHash = ZipSafety.ComputeStreamSha256(entryStream);
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    return OperationResult<BackupManifest>.Fail(CoreStrings.T($"Backup integrity check failed (hash mismatch: {relPath}).", $"백업 무결성 검증 실패 (해시 불일치: {relPath})."));
            }

            return OperationResult<BackupManifest>.Ok(manifest, CoreStrings.T("Backup verification passed.", "백업 파일 검증을 통과했습니다."));
        }
        catch (Exception ex)
        {
            return OperationResult<BackupManifest>.Fail(CoreStrings.T("Corrupted or invalid backup ZIP file.", "손상되었거나 잘못된 백업 ZIP 파일입니다."), ex.Message);
        }
    }

    public Task<OperationResult> RestoreBackupAsync(
        string sourceZipPath,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => RestoreBackupCore(sourceZipPath, isGameRunning, progress, cancellationToken), cancellationToken);
    }

    private OperationResult RestoreBackupCore(
        string sourceZipPath,
        bool isGameRunning,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (isGameRunning)
            return OperationResult.Fail(CoreStrings.T("Cannot restore backup while the game is running.", "게임이 실행 중일 때는 백업을 복원할 수 없습니다."));

        var opName = CoreStrings.T("Backup Restore", "백업 복원");
        progress?.Report(new DownloadProgress(opName, 0, null, CoreStrings.T("Verifying backup integrity...", "백업 무결성 검증 중...")));

        var validation = ValidateBackup(sourceZipPath);
        if (!validation.Success || validation.Data is null)
        {
            _logger.Warn("Backup", CoreStrings.T($"Backup restore aborted (validation failed): {validation.Message}", $"백업 복원 중단(검증 실패): {validation.Message}"));
            return OperationResult.Fail(validation.Message, validation.ErrorDetail);
        }

        var stagingDir = Path.Combine(_paths.TempDirectory, $"restore-stage-{Guid.NewGuid():N}");
        var rollbackDir = Path.Combine(_paths.TempDirectory, $"restore-rollback-{Guid.NewGuid():N}");
        var movedToRollback = new List<(string OriginalPath, string RollbackPath, bool IsDirectory)>();
        var newlyPlaced = new List<(string TargetPath, bool IsDirectory)>();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new DownloadProgress(opName, 1, 3, CoreStrings.T("Extracting backup and validating schemas...", "임시 공간에 백업 압축 해제 및 스키마 검증 중...")));
            ZipSafety.ExtractZipSafely(sourceZipPath, stagingDir);

            // Validate extracted JSON files before mutating live data.
            ValidateStagedJsonSchemas(stagingDir);

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new DownloadProgress(opName, 2, 3, CoreStrings.T("Applying restored data atomically...", "데이터 원자적 교체 중...")));
            Directory.CreateDirectory(rollbackDir);
            _paths.EnsureBaseDirectories();

            string[] managedFiles = ["settings.json", "mods-metadata.json", "maps-metadata.json", Path.Combine("versions", "versions.json")];
            string[] managedDirs = ["instances", "store"];

            // Move current live files/dirs into rollback folder.
            foreach (var fileName in managedFiles)
            {
                var livePath = Path.Combine(_paths.DataRoot, fileName);
                if (File.Exists(livePath))
                {
                    var rbPath = Path.Combine(rollbackDir, fileName);
                    var rbDir = Path.GetDirectoryName(rbPath);
                    if (!string.IsNullOrEmpty(rbDir))
                        Directory.CreateDirectory(rbDir);
                    File.Move(livePath, rbPath, overwrite: true);
                    movedToRollback.Add((livePath, rbPath, false));
                }
            }

            foreach (var dirName in managedDirs)
            {
                var liveDir = Path.Combine(_paths.DataRoot, dirName);
                if (Directory.Exists(liveDir))
                {
                    var rbDir = Path.Combine(rollbackDir, dirName);
                    Directory.Move(liveDir, rbDir);
                    movedToRollback.Add((liveDir, rbDir, true));
                }
            }

            // Move validated staged files/dirs into live DataRoot.
            foreach (var fileName in managedFiles)
            {
                var stagedFile = Path.Combine(stagingDir, fileName);
                if (File.Exists(stagedFile))
                {
                    var livePath = Path.Combine(_paths.DataRoot, fileName);
                    var liveDir = Path.GetDirectoryName(livePath);
                    if (!string.IsNullOrEmpty(liveDir))
                        Directory.CreateDirectory(liveDir);
                    File.Move(stagedFile, livePath, overwrite: true);
                    newlyPlaced.Add((livePath, false));
                }
            }

            foreach (var dirName in managedDirs)
            {
                var stagedSubDir = Path.Combine(stagingDir, dirName);
                var liveDir = Path.Combine(_paths.DataRoot, dirName);
                if (Directory.Exists(stagedSubDir))
                {
                    Directory.Move(stagedSubDir, liveDir);
                    newlyPlaced.Add((liveDir, true));
                }
                else
                {
                    Directory.CreateDirectory(liveDir);
                    newlyPlaced.Add((liveDir, true));
                }
            }

            _paths.EnsureBaseDirectories();
            _logger.Info("Backup", CoreStrings.T($"Backup restored: {sourceZipPath}", $"백업 복원 완료: {sourceZipPath}"));
            progress?.Report(new DownloadProgress(opName, 3, 3, CoreStrings.T("Restore complete", "백업 복원 완료")));
            return OperationResult.Ok(CoreStrings.T("Backup restored successfully.", "백업을 성공적으로 복원했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Backup", CoreStrings.T("Backup restore failed - rolling back changes", "백업 복원 실패 - 기존 상태로 롤백합니다."), ex);

            // Rollback any newly placed paths and restore originals.
            foreach (var (targetPath, isDir) in newlyPlaced)
            {
                try
                {
                    if (isDir && Directory.Exists(targetPath)) Directory.Delete(targetPath, recursive: true);
                    else if (!isDir && File.Exists(targetPath)) File.Delete(targetPath);
                }
                catch { }
            }

            foreach (var (originalPath, rbPath, isDir) in movedToRollback)
            {
                try
                {
                    if (isDir && Directory.Exists(rbPath)) Directory.Move(rbPath, originalPath);
                    else if (!isDir && File.Exists(rbPath)) File.Move(rbPath, originalPath, overwrite: true);
                }
                catch { }
            }

            return OperationResult.Fail(CoreStrings.T("Backup restore failed. Your existing data was left unchanged.", "백업 복원에 실패하여 기존 데이터를 변경 없이 유지했습니다."), ex.Message);
        }
        finally
        {
            ZipSafety.TryDeleteDirectory(stagingDir);
            ZipSafety.TryDeleteDirectory(rollbackDir);
        }
    }

    private List<(string RelativeEntry, string FullPath)> CollectBackupFiles()
    {
        var items = new List<(string, string)>();

        void AddIfFile(string fullPath)
        {
            if (File.Exists(fullPath))
                items.Add((Path.GetRelativePath(_paths.DataRoot, fullPath).Replace('\\', '/'), fullPath));
        }

        void AddDirectoryRecursive(string dirPath)
        {
            if (!Directory.Exists(dirPath))
                return;

            foreach (var file in Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories))
                items.Add((Path.GetRelativePath(_paths.DataRoot, file).Replace('\\', '/'), file));
        }

        AddIfFile(_paths.SettingsFile);
        AddIfFile(_paths.ModsMetadataFile);
        AddIfFile(_paths.MapsMetadataFile);
        AddIfFile(_paths.VersionsMetadataFile);
        AddDirectoryRecursive(_paths.InstancesDirectory);
        AddDirectoryRecursive(_paths.ModStoreDirectory);
        AddDirectoryRecursive(_paths.MapStoreDirectory);
        AddDirectoryRecursive(_paths.UmmStoreDirectory);

        return items;
    }

    private static void ValidateStagedJsonSchemas(string stagingDir)
    {
        var settingsPath = Path.Combine(stagingDir, "settings.json");
        if (File.Exists(settingsPath))
            _ = JsonStore.LoadOrDefault(settingsPath, SchemaVersions.CurrentSettings, s => s.SchemaVersion, () => new LauncherSettings());

        var modsMetaPath = Path.Combine(stagingDir, "mods-metadata.json");
        if (File.Exists(modsMetaPath))
            _ = JsonStore.LoadOrDefault(modsMetaPath, SchemaVersions.CurrentModsMetadata, m => m.SchemaVersion, () => new ModsMetadataDocument());

        var mapsMetaPath = Path.Combine(stagingDir, "maps-metadata.json");
        if (File.Exists(mapsMetaPath))
            _ = JsonStore.LoadOrDefault(mapsMetaPath, SchemaVersions.CurrentMapsMetadata, m => m.SchemaVersion, () => new MapsMetadataDocument());

        var instancesIndexPath = Path.Combine(stagingDir, "instances", "instances.json");
        if (File.Exists(instancesIndexPath))
            _ = JsonStore.LoadOrDefault(instancesIndexPath, SchemaVersions.CurrentInstances, i => i.SchemaVersion, () => new InstancesIndexDocument());

        var versionsMetaPath = Path.Combine(stagingDir, "versions", "versions.json");
        if (File.Exists(versionsMetaPath))
            _ = JsonStore.LoadOrDefault(versionsMetaPath, SchemaVersions.CurrentVersions, v => v.SchemaVersion, () => new GameVersionsDocument());
    }
}
