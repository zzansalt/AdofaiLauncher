using System.Diagnostics;
using System.Text.RegularExpressions;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed partial class GameVersionService
{
    public const int AdofaiSteamAppId = 977950;
    public const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    private readonly LauncherPaths _paths;
    private readonly GamePathService _gamePathService;
    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;

    public GameVersionService(
        LauncherPaths paths,
        GamePathService gamePathService,
        HttpClient httpClient,
        FileLogger logger)
    {
        _paths = paths;
        _gamePathService = gamePathService;
        _httpClient = httpClient;
        _logger = logger;
    }

    public static IReadOnlyList<SteamBranchInfo> GetDefaultPublicBranches() =>
    [
        new("public", string.Empty, CoreStrings.T("Default public release", "기본 공개 버전"), false),
        new("beta", string.Empty, CoreStrings.T("Public beta testing branch", "공개 베타 테스트 브랜치"), false),
        new("older", string.Empty, CoreStrings.T("Previous stable version", "이전 안정 버전"), false),
        new("older-2.9.8", string.Empty, CoreStrings.T("Legacy v2.9.8 compatibility branch", "구버전 2.9.8 호환 브랜치"), false)
    ];

    public GameVersionsDocument LoadDocument() =>
        JsonStore.LoadOrDefault(
            _paths.VersionsMetadataFile,
            SchemaVersions.CurrentVersions,
            d => d.SchemaVersion,
            () => new GameVersionsDocument());

    public void SaveDocument(GameVersionsDocument document)
    {
        document.SchemaVersion = SchemaVersions.CurrentVersions;
        Directory.CreateDirectory(_paths.VersionsDirectory);
        JsonStore.SaveAtomic(_paths.VersionsMetadataFile, document);
    }

    public IReadOnlyList<GameVersionRecord> GetAvailableVersions(string defaultGamePath)
    {
        var manifest = ReadAppManifestMetadata(defaultGamePath);
        var defaultRecord = new GameVersionRecord
        {
            Id = GameVersionIds.DefaultPublic,
            DisplayName = CoreStrings.T("Default (Public)", "기본 공개 버전 (public)"),
            BranchName = string.IsNullOrWhiteSpace(manifest.BetaKey) ? "public" : manifest.BetaKey,
            IsDefaultPublic = true,
            IsPrivateBranch = false,
            IsLocalCustom = false,
            InstallPath = defaultGamePath,
            BuildId = manifest.BuildId,
            Description = CoreStrings.T("Uses the main Steam ADOFAI path", "기본 Steam 얼불춤 경로 사용")
        };

        var doc = LoadDocument();
        var list = new List<GameVersionRecord> { defaultRecord };
        foreach (var item in doc.Versions.OrderBy(v => v.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            if (item.Id.Equals(GameVersionIds.DefaultPublic, StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(item);
        }

        return list;
    }

    public OperationResult<string> ResolveInstanceGamePath(InstanceConfig? instance, string defaultGamePath)
    {
        var versionId = instance?.GameVersionId;
        if (string.IsNullOrWhiteSpace(versionId) ||
            versionId.Equals(GameVersionIds.DefaultPublic, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult<string>.Ok(defaultGamePath, CoreStrings.T("Using default public version.", "기본 공개 버전을 사용합니다."));
        }

        var doc = LoadDocument();
        var version = doc.Versions.FirstOrDefault(v => v.Id.Equals(versionId, StringComparison.OrdinalIgnoreCase));
        if (version is null)
        {
            return OperationResult<string>.Fail(CoreStrings.T(
                $"Assigned game version '{versionId}' was not found. Re-select a version in Instances.",
                $"인스턴스에 지정된 게임 버전('{versionId}')을 찾을 수 없습니다. 인스턴스 관리에서 버전을 다시 선택해 주세요."));
        }

        var validation = _gamePathService.ValidateGamePath(version.InstallPath);
        if (!validation.IsValid)
        {
            return OperationResult<string>.Fail(CoreStrings.T(
                $"Game version '{version.DisplayName}' folder is missing or invalid: {version.InstallPath}",
                $"게임 버전 '{version.DisplayName}' 폴더가 없거나 유효하지 않습니다: {version.InstallPath}"));
        }

        return OperationResult<string>.Ok(validation.NormalizedPath, version.DisplayName);
    }

    public async Task<OperationResult> EnsureSteamCmdAsync(
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (File.Exists(_paths.SteamCmdExePath))
            return OperationResult.Ok(CoreStrings.T("SteamCMD is ready.", "SteamCMD가 준비되어 있습니다."));

        var opName = CoreStrings.T("Download SteamCMD", "SteamCMD 다운로드");
        var stagingDir = Path.Combine(_paths.TempDirectory, $"steamcmd-{Guid.NewGuid():N}");
        var tempZip = Path.Combine(stagingDir, "steamcmd.zip");

        try
        {
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(_paths.SteamCmdDirectory);

            await HttpDownloadHelper.DownloadFileAsync(_httpClient, SteamCmdDownloadUrl, tempZip, opName, progress, cancellationToken);
            progress?.Report(new DownloadProgress(opName, 0, null, CoreStrings.T("Extracting SteamCMD...", "SteamCMD 압축 해제 중...")));
            ZipSafety.ExtractZipSafely(tempZip, _paths.SteamCmdDirectory);

            if (!File.Exists(_paths.SteamCmdExePath))
                return OperationResult.Fail(CoreStrings.T("steamcmd.exe was not found in the downloaded archive.", "다운로드한 패키지에서 steamcmd.exe를 찾을 수 없습니다."));

            _logger.Info("Versions", CoreStrings.T("Installed SteamCMD tool.", "SteamCMD 도구를 설치했습니다."));
            return OperationResult.Ok(CoreStrings.T("SteamCMD downloaded.", "SteamCMD를 준비했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Versions", CoreStrings.T("Failed to download SteamCMD.", "SteamCMD 다운로드 실패"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to download SteamCMD.", "SteamCMD 다운로드에 실패했습니다."), ex.Message);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    public async Task<OperationResult<IReadOnlyList<SteamBranchInfo>>> QueryPublicBranchesAsync(
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var ensure = await EnsureSteamCmdAsync(progress, cancellationToken);
        if (!ensure.Success)
            return OperationResult<IReadOnlyList<SteamBranchInfo>>.Fail(ensure.Message, ensure.ErrorDetail);

        var opName = CoreStrings.T("Steam Branches", "Steam 브랜치 조회");
        progress?.Report(new DownloadProgress(opName, 0, null, CoreStrings.T("Querying ADOFAI branches from Steam...", "Steam에서 ADOFAI 공개 브랜치 조회 중...")));

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _paths.SteamCmdExePath,
                WorkingDirectory = _paths.SteamCmdDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("+login");
            psi.ArgumentList.Add("anonymous");
            psi.ArgumentList.Add("+app_info_update");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("+app_info_print");
            psi.ArgumentList.Add(AdofaiSteamAppId.ToString());
            psi.ArgumentList.Add("+quit");

            using var process = Process.Start(psi);
            if (process is null)
                return OperationResult<IReadOnlyList<SteamBranchInfo>>.Fail(CoreStrings.T("Failed to start SteamCMD.", "SteamCMD를 실행할 수 없습니다."));

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var output = await stdoutTask;
            _ = await stderrTask;

            var branches = ParseSteamBranchesFromAppInfo(output);
            if (branches.Count == 0)
            {
                var fallback = GetDefaultPublicBranches();
                return OperationResult<IReadOnlyList<SteamBranchInfo>>.Ok(
                    fallback,
                    CoreStrings.T("Loaded default ADOFAI branch list.", "기본 ADOFAI 브랜치 목록을 불러왔습니다."));
            }

            _logger.Info("Versions", CoreStrings.T($"Fetched {branches.Count} Steam branches for AppID {AdofaiSteamAppId}.", $"Steam에서 ADOFAI 브랜치 {branches.Count}개를 조회했습니다."));
            return OperationResult<IReadOnlyList<SteamBranchInfo>>.Ok(
                branches,
                CoreStrings.T($"Loaded {branches.Count} Steam branches.", $"Steam 브랜치 {branches.Count}개를 불러왔습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Versions", CoreStrings.T("Failed to query Steam branches.", "Steam 브랜치 조회 실패"), ex);
            return OperationResult<IReadOnlyList<SteamBranchInfo>>.Fail(CoreStrings.T("Failed to query Steam branches.", "Steam 브랜치 조회에 실패했습니다."), ex.Message);
        }
    }

    public async Task<OperationResult<GameVersionRecord>> DownloadSteamBranchAsync(
        string branchName,
        string steamUsername,
        string? betaPassword = null,
        bool isPrivateBranch = false,
        string? displayName = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var trimmedBranch = branchName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedBranch) || !SafeBranchNameRegex().IsMatch(trimmedBranch))
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Enter a valid Steam branch name (letters, numbers, ., _, -).", "유효한 Steam 브랜치 이름을 입력해 주세요 (영문, 숫자, ., _, -)."));

        var trimmedUser = steamUsername?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedUser) || trimmedUser.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Enter your Steam account username to download ADOFAI via SteamCMD.", "SteamCMD로 ADOFAI를 다운로드하려면 Steam 계정 아이디를 입력해 주세요."));

        var trimmedPassword = betaPassword?.Trim() ?? string.Empty;
        if (isPrivateBranch && string.IsNullOrWhiteSpace(trimmedPassword))
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Enter the private beta access code for this branch.", "비공개 베타 브랜치의 액세스 코드를 입력해 주세요."));

        if (trimmedPassword.Any(c => c == '"' || c == '\r' || c == '\n'))
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Beta access code contains invalid characters.", "베타 액세스 코드에 허용되지 않는 문자가 포함되어 있습니다."));

        var ensure = await EnsureSteamCmdAsync(progress, cancellationToken);
        if (!ensure.Success)
            return OperationResult<GameVersionRecord>.Fail(ensure.Message, ensure.ErrorDetail);

        var prefix = isPrivateBranch ? "private" : "steam";
        var versionId = $"{prefix}-{LauncherPaths.SanitizeSegment(trimmedBranch)}";
        var installDir = _paths.GetVersionInstallPath(versionId);
        Directory.CreateDirectory(installDir);

        var opName = CoreStrings.T($"Download ADOFAI ({trimmedBranch})", $"ADOFAI 버전 다운로드 ({trimmedBranch})");
        progress?.Report(new DownloadProgress(
            opName,
            0,
            null,
            CoreStrings.T("Complete Steam login/Guard in the SteamCMD window...", "열린 SteamCMD 창에서 Steam 로그인 및 다운로드를 완료해 주세요...")));

        try
        {
            // Launch Valve's official steamcmd.exe interactively so password & Steam Guard stay strictly inside SteamCMD.
            var psi = new ProcessStartInfo
            {
                FileName = _paths.SteamCmdExePath,
                WorkingDirectory = _paths.SteamCmdDirectory,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            psi.ArgumentList.Add("+force_install_dir");
            psi.ArgumentList.Add(installDir);
            psi.ArgumentList.Add("+login");
            psi.ArgumentList.Add(trimmedUser);
            psi.ArgumentList.Add("+app_update");
            psi.ArgumentList.Add(AdofaiSteamAppId.ToString());

            if (!trimmedBranch.Equals("public", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("-beta");
                psi.ArgumentList.Add(trimmedBranch);
                if (!string.IsNullOrWhiteSpace(trimmedPassword))
                {
                    psi.ArgumentList.Add("-betapassword");
                    psi.ArgumentList.Add(trimmedPassword);
                }
            }

            psi.ArgumentList.Add("validate");
            psi.ArgumentList.Add("+quit");

            _logger.Info("Versions", CoreStrings.T(
                $"Starting SteamCMD download for branch '{trimmedBranch}' (private={isPrivateBranch}) into {installDir}.",
                $"SteamCMD 버전 다운로드 시작: 브랜치 '{trimmedBranch}' (비공개={isPrivateBranch})"));

            using var process = Process.Start(psi);
            if (process is null)
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Failed to launch SteamCMD window.", "SteamCMD 창을 실행할 수 없습니다."));

            await process.WaitForExitAsync(cancellationToken);

            var validation = _gamePathService.ValidateGamePath(installDir);
            if (!validation.IsValid)
            {
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T(
                    $"SteamCMD finished (exit code {process.ExitCode}), but ADOFAI files were not downloaded. Check your Steam login, branch name, or beta code.",
                    $"SteamCMD가 종료되었지만(코드 {process.ExitCode}) ADOFAI 파일이 확인되지 않았습니다. Steam 로그인, 브랜치 이름 또는 비공개 베타 코드를 확인해 주세요."));
            }

            // Ensure steam_appid.txt exists so Steamworks initializes cleanly when launching outside steamapps/common.
            var steamAppIdFile = Path.Combine(validation.NormalizedPath, "steam_appid.txt");
            if (!File.Exists(steamAppIdFile))
                File.WriteAllText(steamAppIdFile, AdofaiSteamAppId.ToString());

            var manifest = ReadAppManifestMetadata(validation.NormalizedPath);
            var label = string.IsNullOrWhiteSpace(displayName)
                ? (isPrivateBranch
                    ? CoreStrings.T($"{trimmedBranch} (Private)", $"{trimmedBranch} (비공개)")
                    : trimmedBranch)
                : displayName.Trim();

            var record = new GameVersionRecord
            {
                Id = versionId,
                DisplayName = label,
                BranchName = trimmedBranch,
                IsDefaultPublic = false,
                IsPrivateBranch = isPrivateBranch,
                IsLocalCustom = false,
                InstallPath = validation.NormalizedPath,
                BuildId = manifest.BuildId,
                Description = isPrivateBranch
                    ? CoreStrings.T("Private Steam beta branch", "Steam 비공개 베타 브랜치")
                    : CoreStrings.T("Steam branch download", "Steam 브랜치 다운로드"),
                AddedAtUtc = DateTimeOffset.UtcNow
            };

            var doc = LoadDocument();
            doc.Versions.RemoveAll(v => v.Id.Equals(record.Id, StringComparison.OrdinalIgnoreCase));
            doc.Versions.Add(record);
            SaveDocument(doc);

            _logger.Info("Versions", CoreStrings.T($"Downloaded game version '{record.DisplayName}' (branch: {trimmedBranch}, build: {record.BuildId}).", $"게임 버전 '{record.DisplayName}' 다운로드 완료 (브랜치: {trimmedBranch})"));
            return OperationResult<GameVersionRecord>.Ok(record, CoreStrings.T($"Ready: game version '{record.DisplayName}'.", $"게임 버전 '{record.DisplayName}' 준비가 완료되었습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Versions", CoreStrings.T($"SteamCMD download failed for branch '{trimmedBranch}'.", $"브랜치 '{trimmedBranch}' 다운로드 실패"), ex);
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Failed to download game version via SteamCMD.", "SteamCMD 게임 버전 다운로드에 실패했습니다."), ex.Message);
        }
    }

    public OperationResult<GameVersionRecord> RegisterLocalVersion(
        string folderPath,
        string? displayName = null,
        string? branchName = null,
        bool isPrivate = false)
    {
        var validation = _gamePathService.ValidateGamePath(folderPath);
        if (!validation.IsValid)
            return OperationResult<GameVersionRecord>.Fail(validation.Message);

        var manifest = ReadAppManifestMetadata(validation.NormalizedPath);
        var resolvedBranch = string.IsNullOrWhiteSpace(branchName)
            ? (string.IsNullOrWhiteSpace(manifest.BetaKey) ? "local" : manifest.BetaKey)
            : branchName.Trim();
        var folderLabel = Path.GetFileName(validation.NormalizedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? (string.IsNullOrWhiteSpace(folderLabel) ? resolvedBranch : folderLabel)
            : displayName.Trim();

        var doc = LoadDocument();
        var existingByPath = doc.Versions.FirstOrDefault(v =>
            v.InstallPath.Equals(validation.NormalizedPath, StringComparison.OrdinalIgnoreCase));

        var record = new GameVersionRecord
        {
            Id = existingByPath?.Id ?? $"local-{LauncherPaths.SanitizeSegment(resolvedName)}-{Guid.NewGuid().ToString("N")[..6]}",
            DisplayName = resolvedName,
            BranchName = resolvedBranch,
            IsDefaultPublic = false,
            IsPrivateBranch = isPrivate,
            IsLocalCustom = true,
            InstallPath = validation.NormalizedPath,
            BuildId = manifest.BuildId,
            Description = isPrivate
                ? CoreStrings.T("Local private game folder", "로컬 비공개 버전 폴더")
                : CoreStrings.T("Local game folder", "로컬 게임 버전 폴더"),
            AddedAtUtc = DateTimeOffset.UtcNow
        };

        doc.Versions.RemoveAll(v => v.Id.Equals(record.Id, StringComparison.OrdinalIgnoreCase));
        doc.Versions.Add(record);
        SaveDocument(doc);

        _logger.Info("Versions", CoreStrings.T($"Registered local game version: {record.DisplayName} ({record.InstallPath})", $"로컬 게임 버전 등록 완료: {record.DisplayName}"));
        return OperationResult<GameVersionRecord>.Ok(record, CoreStrings.T($"Registered '{record.DisplayName}'.", $"'{record.DisplayName}' 버전을 등록했습니다."));
    }

    public OperationResult DeleteVersion(string versionId, bool isGameRunning)
    {
        if (string.IsNullOrWhiteSpace(versionId) ||
            versionId.Equals(GameVersionIds.DefaultPublic, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(CoreStrings.T("The default public version cannot be removed.", "기본 공개 버전은 삭제할 수 없습니다."));
        }

        if (isGameRunning)
            return OperationResult.Fail(CoreStrings.T("Cannot remove a game version while the game is running.", "게임이 실행 중일 때는 버전을 삭제할 수 없습니다."));

        var doc = LoadDocument();
        var target = doc.Versions.FirstOrDefault(v => v.Id.Equals(versionId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return OperationResult.Fail(CoreStrings.T("Game version not found.", "삭제할 게임 버전을 찾을 수 없습니다."));

        try
        {
            // Only delete files we downloaded inside our own versions directory; never delete user-owned external folders.
            if (!target.IsLocalCustom && !string.IsNullOrWhiteSpace(target.InstallPath))
            {
                var fullVersionsRoot = Path.GetFullPath(_paths.VersionsDirectory);
                if (!fullVersionsRoot.EndsWith(Path.DirectorySeparatorChar))
                    fullVersionsRoot += Path.DirectorySeparatorChar;

                var fullTarget = Path.GetFullPath(target.InstallPath);
                if (fullTarget.StartsWith(fullVersionsRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(fullTarget))
                    Directory.Delete(fullTarget, recursive: true);
            }

            doc.Versions.Remove(target);
            SaveDocument(doc);

            _logger.Info("Versions", CoreStrings.T($"Removed game version: {target.DisplayName} ({target.Id})", $"게임 버전 제거 완료: {target.DisplayName}"));
            return OperationResult.Ok(target.IsLocalCustom
                ? CoreStrings.T($"Unlinked '{target.DisplayName}' (folder kept on disk).", $"'{target.DisplayName}' 연결을 해제했습니다 (폴더는 유지됨).")
                : CoreStrings.T($"Deleted game version '{target.DisplayName}'.", $"'{target.DisplayName}' 게임 버전을 삭제했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Versions", CoreStrings.T($"Failed to remove game version: {versionId}", $"게임 버전 제거 실패: {versionId}"), ex);
            return OperationResult.Fail(CoreStrings.T("Failed to remove game version.", "게임 버전 제거 중 오류가 발생했습니다."), ex.Message);
        }
    }

    public static IReadOnlyList<SteamBranchInfo> ParseSteamBranchesFromAppInfo(string appInfoOutput)
    {
        if (string.IsNullOrWhiteSpace(appInfoOutput))
            return [];

        var branchesMarker = Regex.Match(appInfoOutput, "\"branches\"\\s*\\{", RegexOptions.IgnoreCase);
        if (!branchesMarker.Success)
            return [];

        var startIndex = branchesMarker.Index + branchesMarker.Length;
        var depth = 1;
        var endIndex = startIndex;
        for (var i = startIndex; i < appInfoOutput.Length && depth > 0; i++)
        {
            if (appInfoOutput[i] == '{') depth++;
            else if (appInfoOutput[i] == '}') depth--;
            endIndex = i;
        }

        if (depth != 0 || endIndex <= startIndex)
            return [];

        var branchesBody = appInfoOutput[startIndex..endIndex];
        var results = new List<SteamBranchInfo>();
        var pos = 0;

        while (pos < branchesBody.Length)
        {
            var headerMatch = VdfBlockHeaderRegex().Match(branchesBody, pos);
            if (!headerMatch.Success)
                break;

            var branchName = headerMatch.Groups[1].Value.Trim();
            var blockStart = headerMatch.Index + headerMatch.Length;
            var bDepth = 1;
            var blockEnd = blockStart;
            for (var i = blockStart; i < branchesBody.Length && bDepth > 0; i++)
            {
                if (branchesBody[i] == '{') bDepth++;
                else if (branchesBody[i] == '}') bDepth--;
                blockEnd = i;
            }

            if (bDepth != 0)
                break;

            var blockContent = branchesBody[blockStart..blockEnd];
            var buildId = ExtractVdfValue(blockContent, "buildid");
            var description = ExtractVdfValue(blockContent, "description");
            var pwdRequired = ExtractVdfValue(blockContent, "pwdrequired") == "1";

            if (!string.IsNullOrWhiteSpace(branchName) &&
                !results.Any(r => r.Name.Equals(branchName, StringComparison.OrdinalIgnoreCase)))
            {
                results.Add(new SteamBranchInfo(branchName, buildId, description, pwdRequired));
            }

            pos = blockEnd + 1;
        }

        return results
            .OrderByDescending(b => b.Name.Equals("public", StringComparison.OrdinalIgnoreCase))
            .ThenBy(b => b.PasswordRequired)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static (string BuildId, string BetaKey) ReadAppManifestMetadata(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
            return (string.Empty, string.Empty);

        try
        {
            var fullGamePath = Path.GetFullPath(gamePath.Trim());
            var candidatePaths = new List<string>
            {
                Path.Combine(fullGamePath, "steamapps", $"appmanifest_{AdofaiSteamAppId}.acf")
            };

            var parent = Directory.GetParent(fullGamePath);
            var grandParent = parent?.Parent;
            if (grandParent is not null)
                candidatePaths.Add(Path.Combine(grandParent.FullName, $"appmanifest_{AdofaiSteamAppId}.acf"));

            foreach (var acf in candidatePaths)
            {
                if (!File.Exists(acf))
                    continue;

                var text = File.ReadAllText(acf);
                var buildId = ExtractVdfValue(text, "buildid");
                var betaKey = ExtractVdfValue(text, "BetaKey");
                return (buildId, betaKey);
            }
        }
        catch
        {
            // Manifest inspection is informational only.
        }

        return (string.Empty, string.Empty);
    }

    private static string ExtractVdfValue(string vdfBlock, string key)
    {
        var match = Regex.Match(vdfBlock, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex SafeBranchNameRegex();

    [GeneratedRegex("\"([^\"]+)\"\\s*\\{")]
    private static partial Regex VdfBlockHeaderRegex();
}
