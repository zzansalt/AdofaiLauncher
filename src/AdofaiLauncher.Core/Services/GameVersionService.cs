using System.Diagnostics;
using System.Text.Json;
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
    private readonly string? _presetsJsonPath;

    public GameVersionService(
        LauncherPaths paths,
        GamePathService gamePathService,
        HttpClient httpClient,
        FileLogger logger,
        string? presetsJsonPath = null)
    {
        _paths = paths;
        _gamePathService = gamePathService;
        _httpClient = httpClient;
        _logger = logger;
        _presetsJsonPath = presetsJsonPath;
    }

    public IReadOnlyList<SteamBranchInfo> GetPresetTournamentBranches() =>
        LoadPresetBranches(_presetsJsonPath);

    public IReadOnlyList<SteamBranchInfo> GetDefaultBranches() =>
    [
        new("public", string.Empty, CoreStrings.T("Default public release", "기본 공개 버전"), false),
        new("beta", string.Empty, CoreStrings.T("Public beta testing branch", "공개 베타 테스트 브랜치"), false),
        new("older", string.Empty, CoreStrings.T("Previous stable version", "이전 안정 버전"), false),
        new("older-2.9.8", string.Empty, CoreStrings.T("Legacy v2.9.8 compatibility branch", "구버전 2.9.8 호환 브랜치"), false),
        ..GetPresetTournamentBranches()
    ];

    public static IReadOnlyList<SteamBranchInfo> LoadPresetBranches(string? presetsJsonPath = null)
    {
        if (!string.IsNullOrWhiteSpace(presetsJsonPath) && File.Exists(presetsJsonPath))
        {
            try
            {
                var defs = JsonSerializer.Deserialize<List<SteamBranchPresetDefinition>>(
                    File.ReadAllText(presetsJsonPath),
                    JsonStore.Options);
                if (defs is not null)
                {
                    var loaded = defs
                        .Where(d => !string.IsNullOrWhiteSpace(d.Name))
                        .Select(d => new SteamBranchInfo(
                            d.Name.Trim(),
                            string.Empty,
                            CoreStrings.T(
                                string.IsNullOrWhiteSpace(d.DescriptionEn) ? d.Name.Trim() : d.DescriptionEn.Trim(),
                                string.IsNullOrWhiteSpace(d.DescriptionKo) ? d.DescriptionEn.Trim() : d.DescriptionKo.Trim()),
                            PasswordRequired: !string.IsNullOrWhiteSpace(d.BetaPassword),
                            PresetBetaPassword: string.IsNullOrWhiteSpace(d.BetaPassword) ? null : d.BetaPassword.Trim()))
                        .ToList();

                    if (loaded.Count > 0)
                        return loaded;
                }
            }
            catch
            {
                // Fall back to built-in tournament presets if the JSON file is unreadable.
            }
        }

        return
        [
            new("awc2027", string.Empty, CoreStrings.T("AWC 2027 Tournament", "AWC 2027 대회용"), true, "towardthetower")
        ];
    }

    public static IReadOnlyList<SteamBranchInfo> GetDefaultPublicBranches() =>
    [
        new("public", string.Empty, CoreStrings.T("Default public release", "기본 공개 버전"), false),
        new("beta", string.Empty, CoreStrings.T("Public beta testing branch", "공개 베타 테스트 브랜치"), false),
        new("older", string.Empty, CoreStrings.T("Previous stable version", "이전 안정 버전"), false),
        new("older-2.9.8", string.Empty, CoreStrings.T("Legacy v2.9.8 compatibility branch", "구버전 2.9.8 호환 브랜치"), false),
        ..LoadPresetBranches()
    ];

    public static IReadOnlyList<SteamBranchInfo> MergePresetBranches(
        IReadOnlyList<SteamBranchInfo> fetched,
        IReadOnlyList<SteamBranchInfo>? presets = null)
    {
        var merged = fetched.ToList();
        foreach (var preset in presets ?? LoadPresetBranches())
        {
            var idx = merged.FindIndex(b => b.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                var live = merged[idx];
                merged[idx] = live with
                {
                    Description = string.IsNullOrWhiteSpace(live.Description) ? preset.Description : live.Description,
                    PresetBetaPassword = preset.PresetBetaPassword
                };
            }
            else
            {
                merged.Add(preset);
            }
        }

        return merged;
    }

    public string ResolveVersionsRootDirectory(string? customVersionsRoot = null)
    {
        if (string.IsNullOrWhiteSpace(customVersionsRoot))
            return _paths.VersionsDirectory;

        try
        {
            return Path.GetFullPath(customVersionsRoot.Trim());
        }
        catch
        {
            return _paths.VersionsDirectory;
        }
    }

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

            var itemManifest = ReadAppManifestMetadata(item.InstallPath);
            if (!string.IsNullOrWhiteSpace(itemManifest.BuildId))
                item.BuildId = itemManifest.BuildId;
            if (!string.IsNullOrWhiteSpace(itemManifest.Description))
                item.Description = itemManifest.Description;
            if (!string.IsNullOrWhiteSpace(itemManifest.BetaKey) && !item.IsLocalCustom)
                item.BranchName = itemManifest.BetaKey;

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

    public string? FindExistingSteamCmdExePath()
    {
        var candidates = new List<string>();

        var envPath = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                candidates.Add(Path.Combine(dir, "steamcmd.exe"));
            }
        }

        candidates.Add(@"C:\steamcmd\steamcmd.exe");
        candidates.Add(@"D:\steamcmd\steamcmd.exe");
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "SteamCMD", "steamcmd.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamCMD", "steamcmd.exe"));
        candidates.Add(_paths.SteamCmdExePath);

        foreach (var candidate in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }

    public string? DetectSteamAccountName(string? gamePath = null)
    {
        // 1. Check existing SteamCMD's cached account name first (if already logged in there).
        var steamCmdExe = FindExistingSteamCmdExePath();
        if (!string.IsNullOrWhiteSpace(steamCmdExe))
        {
            var steamCmdConfig = Path.Combine(Path.GetDirectoryName(steamCmdExe)!, "config", "config.vdf");
            var cachedFromSteamCmd = ParseSteamCmdCachedAccount(steamCmdConfig);
            if (!string.IsNullOrWhiteSpace(cachedFromSteamCmd))
                return cachedFromSteamCmd;
        }

        // 2. Fall back to Steam client's loginusers.vdf (account name only; passwords are never stored there).
        var loginUsersCandidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "config", "loginusers.vdf"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam", "config", "loginusers.vdf")
        };

        if (!string.IsNullOrWhiteSpace(gamePath))
        {
            try
            {
                var steamRoot = Directory.GetParent(Path.GetFullPath(gamePath))?.Parent?.Parent;
                if (steamRoot is not null)
                    loginUsersCandidates.Insert(0, Path.Combine(steamRoot.FullName, "config", "loginusers.vdf"));
            }
            catch { }
        }

        foreach (var path in loginUsersCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var account = ParseSteamLoginUsersAccount(path);
            if (!string.IsNullOrWhiteSpace(account))
                return account;
        }

        return null;
    }

    public async Task<OperationResult<string>> EnsureSteamCmdAsync(
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var existing = FindExistingSteamCmdExePath();
        if (!string.IsNullOrWhiteSpace(existing))
            return OperationResult<string>.Ok(existing, CoreStrings.T("SteamCMD is ready.", "SteamCMD가 준비되어 있습니다."));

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
                return OperationResult<string>.Fail(CoreStrings.T("steamcmd.exe was not found in the downloaded archive.", "다운로드한 패키지에서 steamcmd.exe를 찾을 수 없습니다."));

            _logger.Info("Versions", CoreStrings.T("Installed SteamCMD tool.", "SteamCMD 도구를 설치했습니다."));
            return OperationResult<string>.Ok(_paths.SteamCmdExePath, CoreStrings.T("SteamCMD downloaded.", "SteamCMD를 준비했습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Versions", CoreStrings.T("Failed to download SteamCMD.", "SteamCMD 다운로드 실패"), ex);
            return OperationResult<string>.Fail(CoreStrings.T("Failed to download SteamCMD.", "SteamCMD 다운로드에 실패했습니다."), ex.Message);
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
        if (!ensure.Success || string.IsNullOrWhiteSpace(ensure.Data))
            return OperationResult<IReadOnlyList<SteamBranchInfo>>.Fail(ensure.Message, ensure.ErrorDetail);

        var opName = CoreStrings.T("Steam Branches", "Steam 브랜치 조회");
        progress?.Report(new DownloadProgress(opName, 0, null, CoreStrings.T("Querying ADOFAI branches from Steam...", "Steam에서 ADOFAI 공개 브랜치 조회 중...")));

        try
        {
            var steamCmdExe = ensure.Data;
            var psi = new ProcessStartInfo
            {
                FileName = steamCmdExe,
                WorkingDirectory = Path.GetDirectoryName(steamCmdExe) ?? _paths.SteamCmdDirectory,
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

            var parsed = ParseSteamBranchesFromAppInfo(output);
            if (parsed.Count == 0)
            {
                var fallback = GetDefaultBranches();
                return OperationResult<IReadOnlyList<SteamBranchInfo>>.Ok(
                    fallback,
                    CoreStrings.T("Loaded default ADOFAI branch list.", "기본 ADOFAI 브랜치 목록을 불러왔습니다."));
            }

            var branches = MergePresetBranches(parsed, GetPresetTournamentBranches());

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
        string? branchName,
        string steamUsername,
        string? betaPassword = null,
        bool isPrivateBranch = false,
        string? displayName = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? customVersionsRoot = null,
        Action<string>? onConsoleOutput = null,
        Action<Action<string>?>? onInputSinkReady = null)
    {
        var trimmedBranch = branchName?.Trim() ?? string.Empty;
        var trimmedPassword = betaPassword?.Trim() ?? string.Empty;

        if (!isPrivateBranch)
        {
            if (string.IsNullOrWhiteSpace(trimmedBranch) || !SafeBranchNameRegex().IsMatch(trimmedBranch))
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Select or enter a valid Steam branch name.", "유효한 Steam 브랜치 이름을 선택하거나 입력해 주세요."));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(trimmedPassword))
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Enter the private beta access code.", "비공개 베타 액세스 코드를 입력해 주세요."));

            if (!string.IsNullOrWhiteSpace(trimmedBranch) && !SafeBranchNameRegex().IsMatch(trimmedBranch))
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Private branch name contains invalid characters.", "비공개 브랜치 이름에 허용되지 않는 문자가 포함되어 있습니다."));
        }

        if (trimmedPassword.Any(c => c == '"' || c == '\r' || c == '\n'))
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Beta access code contains invalid characters.", "베타 액세스 코드에 허용되지 않는 문자가 포함되어 있습니다."));

        var trimmedUser = steamUsername?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedUser) || trimmedUser.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("Enter your Steam account username to download ADOFAI via SteamCMD.", "SteamCMD로 ADOFAI를 다운로드하려면 Steam 계정 아이디를 입력해 주세요."));

        var ensure = await EnsureSteamCmdAsync(progress, cancellationToken);
        if (!ensure.Success || string.IsNullOrWhiteSpace(ensure.Data))
            return OperationResult<GameVersionRecord>.Fail(ensure.Message, ensure.ErrorDetail);

        var steamCmdExe = ensure.Data;
        var candidateBranches = new List<string>();
        if (!string.IsNullOrWhiteSpace(trimmedBranch))
        {
            candidateBranches.Add(trimmedBranch);
        }
        else if (isPrivateBranch)
        {
            var presetMatch = GetPresetTournamentBranches().FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.PresetBetaPassword) &&
                p.PresetBetaPassword.Equals(trimmedPassword, StringComparison.Ordinal));
            if (presetMatch is not null)
            {
                candidateBranches.Add(presetMatch.Name);
            }
            else
            {
                // Discover password-protected branch names from Steam app info so users only need the beta access code.
                var branchQuery = await QueryPublicBranchesAsync(progress, cancellationToken);
                if (branchQuery.Success && branchQuery.Data is not null)
                {
                    candidateBranches.AddRange(branchQuery.Data
                        .Where(b => b.PasswordRequired && !string.IsNullOrWhiteSpace(b.Name) && SafeBranchNameRegex().IsMatch(b.Name))
                        .Select(b => b.Name));
                }
            }

            if (candidateBranches.Count == 0)
            {
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T(
                    "Steam hides ADOFAI's private branch names (privatebranches=1), so this access code could not be matched automatically. Enter both the branch name and beta access code.",
                    "Steam이 ADOFAI 비공개 브랜치 이름을 숨기고 있어(privatebranches=1) 액세스 코드만으로 자동 매칭되지 않았습니다. 브랜치 이름과 베타 액세스 코드를 함께 입력해 주세요."));
            }
        }

        var idSegment = !string.IsNullOrWhiteSpace(trimmedBranch)
            ? LauncherPaths.SanitizeSegment(trimmedBranch)
            : ComputeShortCodeHash(trimmedPassword);
        var versionId = $"{(isPrivateBranch ? "private" : "steam")}-{idSegment}";
        var versionsRoot = ResolveVersionsRootDirectory(customVersionsRoot);
        Directory.CreateDirectory(versionsRoot);
        var installDir = Path.Combine(versionsRoot, LauncherPaths.SanitizeSegment(versionId));
        var existedBefore = _gamePathService.ValidateGamePath(installDir).IsValid;
        Directory.CreateDirectory(installDir);

        var opLabel = !string.IsNullOrWhiteSpace(trimmedBranch) ? trimmedBranch : CoreStrings.T("Private Beta", "비공개 베타");
        var opName = CoreStrings.T($"Download ADOFAI ({opLabel})", $"ADOFAI 버전 다운로드 ({opLabel})");
        progress?.Report(new DownloadProgress(
            opName,
            0,
            null,
            CoreStrings.T("Running SteamCMD inside launcher...", "런처 내부 콘솔에서 SteamCMD 실행 중...")));

        try
        {
            var args = new List<string>
            {
                "+force_install_dir", installDir,
                "+login", trimmedUser
            };

            foreach (var candidateBranch in candidateBranches)
            {
                args.Add("+app_update");
                args.Add(AdofaiSteamAppId.ToString());

                if (!candidateBranch.Equals("public", StringComparison.OrdinalIgnoreCase))
                {
                    args.Add("-beta");
                    args.Add(candidateBranch);
                    if (!string.IsNullOrWhiteSpace(trimmedPassword))
                    {
                        args.Add("-betapassword");
                        args.Add(trimmedPassword);
                    }
                }

                args.Add("validate");
            }

            args.Add("+quit");

            _logger.Info("Versions", CoreStrings.T(
                $"Starting embedded SteamCMD download using '{steamCmdExe}' (candidates={candidateBranches.Count}, private={isPrivateBranch}) into {installDir}.",
                $"내장 SteamCMD 버전 다운로드 시작 (후보 브랜치 {candidateBranches.Count}개, 비공개={isPrivateBranch})"));

            int exitCode;
            using (var conPty = new ConPtyProcess())
            {
                conPty.OutputReceived += chunk =>
                {
                    onConsoleOutput?.Invoke(chunk);
                    var pct = ConPtyProcess.TryParseSteamCmdProgressPercent(chunk);
                    if (pct.HasValue)
                    {
                        progress?.Report(new DownloadProgress(
                            opName,
                            (long)(pct.Value * 100),
                            10000,
                            CoreStrings.T($"Downloading via SteamCMD ({pct.Value:0.0}%)", $"SteamCMD 다운로드 중 ({pct.Value:0.0}%)")));
                    }
                };

                onInputSinkReady?.Invoke(conPty.SendInputLine);
                try
                {
                    exitCode = await conPty.RunAsync(
                        steamCmdExe,
                        args,
                        Path.GetDirectoryName(steamCmdExe) ?? _paths.SteamCmdDirectory,
                        cancellationToken);
                }
                finally
                {
                    onInputSinkReady?.Invoke(null);
                }
            }

            if (cancellationToken.IsCancellationRequested)
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("SteamCMD download was cancelled.", "SteamCMD 다운로드가 취소되었습니다."));

            var validation = _gamePathService.ValidateGamePath(installDir);
            if (!validation.IsValid)
            {
                return OperationResult<GameVersionRecord>.Fail(CoreStrings.T(
                    $"SteamCMD finished (exit code {exitCode}), but ADOFAI files were not downloaded. Check the embedded SteamCMD log, login, or beta access code.",
                    $"SteamCMD가 종료되었지만(코드 {exitCode}) ADOFAI 파일이 확인되지 않았습니다. 아래 SteamCMD 콘솔 출력과 로그인 또는 비공개 베타 코드를 확인해 주세요."));
            }

            var manifest = ReadAppManifestMetadata(validation.NormalizedPath);
            var expectedBranch = candidateBranches.Count == 1 ? candidateBranches[0] : trimmedBranch;
            var branchCheck = ValidateDownloadedBranch(expectedBranch, isPrivateBranch, manifest.BetaKey);
            if (!branchCheck.Success)
            {
                if (!existedBefore)
                    TryDeleteDirectory(installDir);
                return OperationResult<GameVersionRecord>.Fail(branchCheck.Message, branchCheck.ErrorDetail);
            }

            // Ensure steam_appid.txt exists so Steamworks initializes cleanly when launching outside steamapps/common.
            var steamAppIdFile = Path.Combine(validation.NormalizedPath, "steam_appid.txt");
            if (!File.Exists(steamAppIdFile))
                File.WriteAllText(steamAppIdFile, AdofaiSteamAppId.ToString());

            var resolvedBranchName = !string.IsNullOrWhiteSpace(manifest.BetaKey)
                ? manifest.BetaKey
                : (!string.IsNullOrWhiteSpace(expectedBranch) ? expectedBranch : "public");

            var label = string.IsNullOrWhiteSpace(displayName)
                ? (isPrivateBranch
                    ? CoreStrings.T($"{resolvedBranchName} (Private)", $"{resolvedBranchName} (비공개)")
                    : resolvedBranchName)
                : displayName.Trim();

            var resolvedDescription = !string.IsNullOrWhiteSpace(manifest.Description)
                ? manifest.Description
                : (isPrivateBranch
                    ? CoreStrings.T("Private Steam beta branch", "Steam 비공개 베타 브랜치")
                    : CoreStrings.T("Steam branch download", "Steam 브랜치 다운로드"));

            var record = new GameVersionRecord
            {
                Id = versionId,
                DisplayName = label,
                BranchName = resolvedBranchName,
                IsDefaultPublic = false,
                IsPrivateBranch = isPrivateBranch,
                IsLocalCustom = false,
                InstallPath = validation.NormalizedPath,
                BuildId = manifest.BuildId,
                Description = resolvedDescription,
                AddedAtUtc = DateTimeOffset.UtcNow
            };

            var doc = LoadDocument();
            doc.Versions.RemoveAll(v => v.Id.Equals(record.Id, StringComparison.OrdinalIgnoreCase));
            doc.Versions.Add(record);
            SaveDocument(doc);

            _logger.Info("Versions", CoreStrings.T($"Downloaded game version '{record.DisplayName}' (branch: {resolvedBranchName}, build: {record.BuildId}).", $"게임 버전 '{record.DisplayName}' 다운로드 완료 (브랜치: {resolvedBranchName})"));
            return OperationResult<GameVersionRecord>.Ok(record, CoreStrings.T($"Ready: game version '{record.DisplayName}'.", $"게임 버전 '{record.DisplayName}' 준비가 완료되었습니다."));
        }
        catch (OperationCanceledException)
        {
            return OperationResult<GameVersionRecord>.Fail(CoreStrings.T("SteamCMD download was cancelled.", "SteamCMD 다운로드가 취소되었습니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Versions", CoreStrings.T($"SteamCMD download failed for '{opLabel}'.", $"버전 '{opLabel}' 다운로드 실패"), ex);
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

    public OperationResult DeleteVersion(string versionId, bool isGameRunning, string? customVersionsRoot = null)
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
            // Only delete folders we downloaded under the default or configured versions directory; never delete external local folders.
            if (!target.IsLocalCustom && !string.IsNullOrWhiteSpace(target.InstallPath))
            {
                var fullTarget = Path.GetFullPath(target.InstallPath);
                var allowedRoots = new[] { _paths.VersionsDirectory, ResolveVersionsRootDirectory(customVersionsRoot) }
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(r =>
                    {
                        var full = Path.GetFullPath(r);
                        return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
                    });

                if (allowedRoots.Any(root => fullTarget.StartsWith(root, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(fullTarget))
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

    public static OperationResult ValidateDownloadedBranch(string? requestedBranch, bool isPrivateBranch, string actualBetaKey)
    {
        var expectsNonPublic = isPrivateBranch ||
            (!string.IsNullOrWhiteSpace(requestedBranch) && !requestedBranch.Equals("public", StringComparison.OrdinalIgnoreCase));

        if (!expectsNonPublic)
            return OperationResult.Ok("public");

        if (string.IsNullOrWhiteSpace(actualBetaKey))
        {
            var expectedLabel = string.IsNullOrWhiteSpace(requestedBranch)
                ? CoreStrings.T("private branch", "비공개 브랜치")
                : requestedBranch;
            return OperationResult.Fail(CoreStrings.T(
                $"SteamCMD fell back to the default 'public' build instead of '{expectedLabel}'. Check the branch name and beta access code.",
                $"요청한 '{expectedLabel}' 대신 기본 공개 버전(public)이 다운로드되어 취소했습니다. 브랜치 이름과 비공개 베타 액세스 코드를 정확히 확인해 주세요."));
        }

        if (!string.IsNullOrWhiteSpace(requestedBranch) &&
            !actualBetaKey.Equals(requestedBranch, StringComparison.OrdinalIgnoreCase))
        {
            return OperationResult.Fail(CoreStrings.T(
                $"Requested branch '{requestedBranch}', but SteamCMD downloaded '{actualBetaKey}'.",
                $"요청한 브랜치는 '{requestedBranch}'이지만 실제로는 '{actualBetaKey}' 버전이 다운로드되었습니다. 브랜치 이름과 코드를 확인해 주세요."));
        }

        return OperationResult.Ok(actualBetaKey);
    }

    public static (string BuildId, string BetaKey, string Description) ReadAppManifestMetadata(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
            return (string.Empty, string.Empty, string.Empty);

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
                var description = string.Empty;

                var parsedBranches = ParseSteamBranchesFromAppInfo(text);
                if (parsedBranches.Count > 0)
                {
                    var matched = !string.IsNullOrWhiteSpace(betaKey)
                        ? parsedBranches.FirstOrDefault(b => b.Name.Equals(betaKey, StringComparison.OrdinalIgnoreCase))
                        : parsedBranches.FirstOrDefault();
                    if (matched is not null)
                        description = matched.Description;
                }

                if (string.IsNullOrWhiteSpace(description))
                    description = ExtractVdfValue(text, "description");

                return (buildId, betaKey, description);
            }
        }
        catch
        {
            // Manifest inspection is informational only.
        }

        return (string.Empty, string.Empty, string.Empty);
    }

    public static string? ParseSteamLoginUsersAccount(string loginUsersVdfPath)
    {
        if (!File.Exists(loginUsersVdfPath))
            return null;

        try
        {
            var text = File.ReadAllText(loginUsersVdfPath);
            string? fallbackAccount = null;
            var matches = Regex.Matches(text, "\"\\d{10,}\"\\s*\\{([^}]*)\\}");
            foreach (Match m in matches)
            {
                var body = m.Groups[1].Value;
                var account = ExtractVdfValue(body, "AccountName");
                if (string.IsNullOrWhiteSpace(account))
                    continue;

                fallbackAccount ??= account;
                if (ExtractVdfValue(body, "MostRecent") == "1")
                    return account;
            }

            return fallbackAccount;
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseSteamCmdCachedAccount(string configVdfPath)
    {
        if (!File.Exists(configVdfPath))
            return null;

        try
        {
            var text = File.ReadAllText(configVdfPath);
            var accountsBlock = Regex.Match(text, "\"Accounts\"\\s*\\{", RegexOptions.IgnoreCase);
            if (!accountsBlock.Success)
                return null;

            var start = accountsBlock.Index + accountsBlock.Length;
            var firstAccount = VdfBlockHeaderRegex().Match(text, start);
            return firstAccount.Success ? firstAccount.Groups[1].Value.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeShortCodeHash(string code)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code));
        return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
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
