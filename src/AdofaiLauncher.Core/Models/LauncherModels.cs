namespace AdofaiLauncher.Core.Models;

public static class SchemaVersions
{
    public const int CurrentSettings = 1;
    public const int CurrentModsMetadata = 1;
    public const int CurrentMapsMetadata = 1;
    public const int CurrentInstances = 1;
    public const int CurrentBackup = 1;
    public const int CurrentVersions = 1;
}

public static class GameVersionIds
{
    public const string DefaultPublic = "default-public";
}

public sealed class LauncherSettings
{
    public const string DefaultUpdateRepositoryUrl = "https://github.com/zzansalt/AdofaiLauncher";

    public int SchemaVersion { get; set; } = SchemaVersions.CurrentSettings;
    public string GamePath { get; set; } = string.Empty;
    public string? ActiveInstanceId { get; set; }
    public string ModCatalogUrl { get; set; } = string.Empty;
    public string TufApiBaseUrl { get; set; } = "https://api.tuforums.com/v2/database/levels";
    public string UpdateRepositoryUrl { get; set; } = DefaultUpdateRepositoryUrl;
    public string MapLaunchArgumentsTemplate { get; set; } = string.Empty;
    public string VersionsDirectory { get; set; } = string.Empty;
    public bool IsDarkTheme { get; set; } = false;
    public string Language { get; set; } = "en";
    public string LastSeenAppVersion { get; set; } = string.Empty;
    public DevEnvironmentConfig Dev { get; set; } = new();
}

public sealed class DevEnvironmentConfig
{
    public string ProjectPath { get; set; } = string.Empty;
    public string BuildCommand { get; set; } = "dotnet build -c Debug";
    public string DeployOutputPath { get; set; } = string.Empty;
    public string TargetModFolderName { get; set; } = string.Empty;
    public string LaunchArguments { get; set; } = string.Empty;
    public bool AutoRestartOnBuild { get; set; } = true;
}

public sealed record DownloadProgress(
    string OperationName,
    long BytesReceived,
    long? TotalBytes,
    string StatusMessage,
    bool IsError = false)
{
    public double Percentage => TotalBytes is > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes.Value * 100.0, 0.0, 100.0)
        : 0.0;

    public bool IsIndeterminate => TotalBytes is null or <= 0;
}

public sealed record OperationResult(bool Success, string Message, string? ErrorDetail = null)
{
    public static OperationResult Ok(string message) => new(true, message);
    public static OperationResult Fail(string message, string? detail = null) => new(false, message, detail);
}

public sealed record OperationResult<T>(bool Success, T? Data, string Message, string? ErrorDetail = null)
{
    public static OperationResult<T> Ok(T data, string message) => new(true, data, message);
    public static OperationResult<T> Fail(string message, string? detail = null) => new(false, default, message, detail);
}

public sealed record GamePathValidationResult(
    bool IsValid,
    string NormalizedPath,
    string? ExecutablePath,
    string? DataDirectoryPath,
    string Message);

public enum ModLoaderState
{
    NotInstalled,
    Installed,
    Partial
}

public sealed record ModLoaderStatus(
    ModLoaderState State,
    string? InstalledVersion,
    string ModsDirectoryPath,
    string Message);

public sealed record UmmReleaseInfo(
    string Version,
    string DownloadUrl,
    string HtmlUrl);

public static class VersionComparer
{
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var trimmed = raw.Trim();
        if (trimmed is "-" or "unknown" or "unspecified" or "custom" or "cached")
            return string.Empty;

        return trimmed.TrimStart('v', 'V');
    }

    public static bool IsNewerVersion(string? installedRaw, string? candidateRaw)
    {
        var installed = Normalize(installedRaw);
        var candidate = Normalize(candidateRaw);
        if (string.IsNullOrEmpty(installed) || string.IsNullOrEmpty(candidate))
            return false;

        if (string.Equals(installed, candidate, StringComparison.OrdinalIgnoreCase))
            return false;

        var (instNums, instPre) = ParseNumericAndPreRelease(installed);
        var (candNums, candPre) = ParseNumericAndPreRelease(candidate);
        if (instNums.Count == 0 || candNums.Count == 0)
            return false;

        var maxLen = Math.Max(instNums.Count, candNums.Count);
        for (var i = 0; i < maxLen; i++)
        {
            var a = i < instNums.Count ? instNums[i] : 0;
            var b = i < candNums.Count ? candNums[i] : 0;
            if (b != a)
                return b > a;
        }

        // Same numeric version: stable beats pre-release; never offer pre-release over stable.
        if (!string.IsNullOrEmpty(instPre) && string.IsNullOrEmpty(candPre))
            return true;
        if (string.IsNullOrEmpty(instPre) && !string.IsNullOrEmpty(candPre))
            return false;

        return string.Compare(candPre, instPre, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static (List<int> Numbers, string PreRelease) ParseNumericAndPreRelease(string value)
    {
        var splitIdx = value.IndexOfAny(['-', ' ', '+']);
        var numericPart = splitIdx >= 0 ? value[..splitIdx] : value;
        var suffix = splitIdx >= 0 ? value[splitIdx..].TrimStart('-', ' ', '+') : string.Empty;

        var numbers = new List<int>();
        foreach (var part in numericPart.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, out var n) && n >= 0)
                numbers.Add(n);
            else
                break;
        }

        return (numbers, suffix);
    }
}

public sealed class ModCatalogItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string ProjectUrl { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string Description { get; set; } = string.Empty;
    public string FullDescription { get; set; } = string.Empty;
    public int DownloadCount { get; set; }
    public int Likes { get; set; }
    public bool IsPinned { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public List<string> Tags { get; set; } = [];
    public bool HasSourceUrl => !string.IsNullOrWhiteSpace(SourceUrl) && SourceUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
}

public sealed record ModReleaseAsset(
    string Name,
    string DownloadUrl,
    long SizeBytes,
    bool IsRecommended = false)
{
    public string SizeDisplay => SizeBytes switch
    {
        <= 0 => string.Empty,
        < 1024 => $"{SizeBytes} B",
        < 1024 * 1024 => $"{SizeBytes / 1024.0:F1} KB",
        _ => $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
    };
}

public sealed class ModCatalogDocument
{
    public int SchemaVersion { get; set; } = 1;
    public List<ModCatalogItem> Mods { get; set; } = [];
}

public sealed class InstalledModRecord
{
    public string Id { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public DateTimeOffset InstalledAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ModsMetadataDocument
{
    public int SchemaVersion { get; set; } = SchemaVersions.CurrentModsMetadata;
    public List<InstalledModRecord> Mods { get; set; } = [];
}

public sealed class InstalledModView
{
    public string Id { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public bool IsManagedByLauncher { get; set; }
    public string? AvailableUpdateVersion { get; set; }
    public bool HasUpdate => !string.IsNullOrWhiteSpace(AvailableUpdateVersion);
    public ModCatalogItem? CatalogEntry { get; set; }
}

public sealed class TufSearchFilter
{
    public string Query { get; set; } = string.Empty;
    public string Difficulty { get; set; } = string.Empty;
    public string MinDifficulty { get; set; } = string.Empty;
    public string MaxDifficulty { get; set; } = string.Empty;
    public string SortBy { get; set; } = "LIKES_DESC";
    public int Limit { get; set; } = 20;
    public int Offset { get; set; } = 0;
}

public sealed class TufSearchPage
{
    public IReadOnlyList<TufMapItem> Items { get; init; } = [];
    public int TotalCount { get; init; }
    public bool HasMore { get; init; }
}

public sealed class TufMapItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Difficulty { get; set; } = string.Empty;
    public string SourceName { get; set; } = "TUF";
    public string SourceUrl { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string VideoUrl { get; set; } = string.Empty;
    public int DownloadCount { get; set; }
    public int Likes { get; set; }
    public int Clears { get; set; }
    public double Bpm { get; set; }
    public int TileCount { get; set; }
    public double LengthMs { get; set; }
}

public sealed class TufLeaderboardEntry
{
    public int Rank { get; init; }
    public string PlayerName { get; init; } = string.Empty;
    public string Country { get; init; } = string.Empty;
    public double Accuracy { get; init; }
    public double Score { get; init; }
    public double Speed { get; init; } = 1.0;
    public string VideoUrl { get; init; } = string.Empty;
    public string Flags { get; init; } = string.Empty;

    public string AccuracyDisplay => Accuracy > 0 ? $"{Accuracy * 100.0:0.00}%" : "-";
    public string SpeedDisplay => Speed > 0 ? $"{Speed:0.##}x" : "1x";
    public string ScoreDisplay => Score > 0 ? $"{Score:N1}" : "-";
    public bool HasVideo => !string.IsNullOrWhiteSpace(VideoUrl);
}

public sealed class TufMapDetail
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string Difficulty { get; init; } = string.Empty;
    public string SourceUrl { get; init; } = string.Empty;
    public string WorkshopUrl { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public string VideoUrl { get; init; } = string.Empty;
    public string VideoThumbnailUrl { get; init; } = string.Empty;
    public double Bpm { get; init; }
    public int TileCount { get; init; }
    public double LengthMs { get; init; }
    public int Clears { get; init; }
    public int Likes { get; init; }
    public int DownloadCount { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<TufLeaderboardEntry> Leaderboard { get; init; } = [];
}

public sealed class InstalledMapRecord
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Difficulty { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public bool IsFavorite { get; set; }
    public string FolderName { get; set; } = string.Empty;
    public string RelativeEntryFile { get; set; } = string.Empty;
    public DateTimeOffset InstalledAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class MapsMetadataDocument
{
    public int SchemaVersion { get; set; } = SchemaVersions.CurrentMapsMetadata;
    public List<InstalledMapRecord> Maps { get; set; } = [];
}

public sealed record MapChartFile(
    string RelativePath,
    string FileName,
    string SongTitle,
    string Author,
    bool IsPrimary);

public sealed record PendingMapLaunch(
    string Path,
    string Title,
    DateTimeOffset RequestedAtUtc);

public sealed class InstanceSummary
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class InstancesIndexDocument
{
    public int SchemaVersion { get; set; } = SchemaVersions.CurrentInstances;
    public List<InstanceSummary> Instances { get; set; } = [];
}

public sealed class InstanceModEntry
{
    public string ModId { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class InstanceConfig
{
    public int SchemaVersion { get; set; } = SchemaVersions.CurrentInstances;
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string GameVersionId { get; set; } = GameVersionIds.DefaultPublic;
    public bool EnableUmm { get; set; } = true;
    public string LaunchArguments { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public List<InstanceModEntry> Mods { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public string GameVersionDisplay { get; set; } = string.Empty;
}

public sealed class GameVersionRecord
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string BranchName { get; set; } = "public";
    public bool IsDefaultPublic { get; set; }
    public bool IsPrivateBranch { get; set; }
    public bool IsLocalCustom { get; set; }
    public string InstallPath { get; set; } = string.Empty;
    public string BuildId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTimeOffset? AddedAtUtc { get; set; }
}

public sealed class GameVersionsDocument
{
    public int SchemaVersion { get; set; } = SchemaVersions.CurrentVersions;
    public List<GameVersionRecord> Versions { get; set; } = [];
}

public sealed class SteamBranchPresetDefinition
{
    public string Name { get; set; } = string.Empty;
    public string DescriptionEn { get; set; } = string.Empty;
    public string DescriptionKo { get; set; } = string.Empty;
    public string BetaPassword { get; set; } = string.Empty;
}

public sealed record SteamBranchInfo(
    string Name,
    string BuildId,
    string Description,
    bool PasswordRequired,
    string? PresetBetaPassword = null)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Description)
        ? (string.IsNullOrWhiteSpace(BuildId) ? Name : $"{Name} (build {BuildId})")
        : $"{Name} — {Description}";

    public override string ToString() => DisplayLabel;
}

public sealed class BackupManifest
{
    public int SchemaVersion { get; set; } = SchemaVersions.CurrentBackup;
    public string AppVersion { get; set; } = "1.0.0";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<string> IncludedSections { get; set; } = [];
    public Dictionary<string, string> FileHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record BuildRunResult(bool Success, int ExitCode, string Output, string Message);

public enum ReleaseNoteBlockKind
{
    Heading,
    Bullet,
    Text,
    Image
}

public sealed record ReleaseNoteBlock(
    ReleaseNoteBlockKind Kind,
    string Text,
    string? ImageUrl = null)
{
    public bool IsHeading => Kind == ReleaseNoteBlockKind.Heading;
    public bool IsBullet => Kind == ReleaseNoteBlockKind.Bullet;
    public bool IsText => Kind == ReleaseNoteBlockKind.Text;
    public bool IsImage => Kind == ReleaseNoteBlockKind.Image && !string.IsNullOrWhiteSpace(ImageUrl);
}

public sealed class GitHubReleaseNotes
{
    public string TagName { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string HtmlUrl { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAtUtc { get; init; }
    public string RawBody { get; init; } = string.Empty;
    public IReadOnlyList<ReleaseNoteBlock> Blocks { get; init; } = [];
    public IReadOnlyList<string> SummaryLines { get; init; } = [];
}
