using System.Text.RegularExpressions;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.Core.Services;

public sealed partial class GamePathService
{
    public const string PrimaryExecutableName = "A Dance of Fire and Ice.exe";
    public const string FallbackExecutableName = "ADOFAI.exe";
    public const string PrimaryDataFolderName = "A Dance of Fire and Ice_Data";

    private readonly Func<string?>? _steamRootProvider;
    private readonly FileLogger _logger;

    public GamePathService(FileLogger logger, Func<string?>? steamRootProvider = null)
    {
        _logger = logger;
        _steamRootProvider = steamRootProvider;
    }

    public GamePathValidationResult ValidateGamePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return new GamePathValidationResult(false, string.Empty, null, null,
                CoreStrings.T("Game path is not set.", "게임 경로가 지정되지 않았습니다."));

        string normalized;
        try
        {
            normalized = Path.GetFullPath(rawPath.Trim().Trim('"'));
        }
        catch (Exception ex)
        {
            return new GamePathValidationResult(
                false,
                rawPath.Trim(),
                null,
                null,
                CoreStrings.T($"Invalid game path format: {ex.Message}", $"잘못된 게임 경로 형식입니다: {ex.Message}"));
        }
        if (File.Exists(normalized) && normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            normalized = Path.GetDirectoryName(normalized) ?? normalized;

        if (!Directory.Exists(normalized))
            return new GamePathValidationResult(false, normalized, null, null,
                CoreStrings.T($"Directory does not exist: {normalized}", $"경로가 존재하지 않습니다: {normalized}"));

        var exePath = FindExecutable(normalized);
        if (exePath is null)
            return new GamePathValidationResult(
                false,
                normalized,
                null,
                null,
                CoreStrings.T($"Could not find '{PrimaryExecutableName}' in the selected folder.", $"선택한 폴더에서 '{PrimaryExecutableName}'을 찾을 수 없습니다."));

        var exeBaseName = Path.GetFileNameWithoutExtension(exePath);
        var dataDir = Path.Combine(normalized, $"{exeBaseName}_Data");
        if (!Directory.Exists(dataDir))
            dataDir = Path.Combine(normalized, PrimaryDataFolderName);

        if (!Directory.Exists(dataDir))
            return new GamePathValidationResult(
                false,
                normalized,
                exePath,
                null,
                CoreStrings.T($"Could not find Unity data folder ('{PrimaryDataFolderName}').", $"Unity 데이터 폴더('{PrimaryDataFolderName}')를 찾을 수 없습니다."));

        return new GamePathValidationResult(true, normalized, exePath, dataDir,
            CoreStrings.T("Valid ADOFAI game directory.", "유효한 얼불춤 게임 경로입니다."));
    }

    public GamePathValidationResult AutoDetectGamePath(IEnumerable<string>? extraCandidateRoots = null)
    {
        var candidates = new List<string>();
        var steamRoot = _steamRootProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(steamRoot))
            AddSteamLibraryCandidates(steamRoot, candidates);

        if (extraCandidateRoots is not null)
        {
            foreach (var root in extraCandidateRoots)
                AddSteamLibraryCandidates(root, candidates);
        }

        string[] defaultSteamRoots =
        [
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam",
            @"D:\Steam",
            @"D:\SteamLibrary",
            @"E:\SteamLibrary"
        ];

        foreach (var root in defaultSteamRoots)
            AddSteamLibraryCandidates(root, candidates);

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var validation = ValidateGamePath(candidate);
            if (validation.IsValid)
            {
                _logger.Info("GamePath", CoreStrings.T($"Auto-detected game path: {validation.NormalizedPath}", $"게임 경로 자동 탐색 성공: {validation.NormalizedPath}"));
                return validation;
            }
        }

        _logger.Warn("GamePath", CoreStrings.T("Failed to auto-detect game path.", "게임 경로 자동 탐색에 실패했습니다."));
        return new GamePathValidationResult(false, string.Empty, null, null,
            CoreStrings.T("Could not auto-detect ADOFAI. Please browse and select the game folder manually.", "설치된 얼불춤 게임 경로를 자동으로 찾지 못했습니다. 경로를 직접 지정해 주세요."));
    }

    public static IReadOnlyList<string> ParseSteamLibraryPaths(string vdfContent)
    {
        var result = new List<string>();
        foreach (Match match in VdfPathRegex().Matches(vdfContent))
        {
            var raw = match.Groups["path"].Value.Replace(@"\\", @"\");
            if (!string.IsNullOrWhiteSpace(raw))
                result.Add(raw);
        }

        return result;
    }

    private static void AddSteamLibraryCandidates(string root, List<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(root))
            return;

        candidates.Add(Path.Combine(root, "steamapps", "common", "A Dance of Fire and Ice"));
        candidates.Add(Path.Combine(root, "A Dance of Fire and Ice"));

        var vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath))
            return;

        try
        {
            var content = File.ReadAllText(vdfPath);
            foreach (var libPath in ParseSteamLibraryPaths(content))
                candidates.Add(Path.Combine(libPath, "steamapps", "common", "A Dance of Fire and Ice"));
        }
        catch
        {
            // Ignore unreadable VDF and continue probing remaining paths.
        }
    }

    private static string? FindExecutable(string directory)
    {
        var primary = Path.Combine(directory, PrimaryExecutableName);
        if (File.Exists(primary))
            return primary;

        var fallback = Path.Combine(directory, FallbackExecutableName);
        return File.Exists(fallback) ? fallback : null;
    }

    [GeneratedRegex("\"path\"\\s+\"(?<path>[^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();
}
