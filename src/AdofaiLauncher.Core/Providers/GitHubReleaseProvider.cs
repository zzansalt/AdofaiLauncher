using System.Text.Json;
using System.Text.RegularExpressions;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.Core.Providers;

public interface IGitHubReleaseProvider
{
    Task<OperationResult<GitHubReleaseNotes>> FetchReleaseNotesAsync(
        string repositoryUrl,
        string? version = null,
        CancellationToken cancellationToken = default);
}

public sealed partial class GitHubReleaseProvider : IGitHubReleaseProvider
{
    private readonly HttpClient _httpClient;

    public GitHubReleaseProvider(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<OperationResult<GitHubReleaseNotes>> FetchReleaseNotesAsync(
        string repositoryUrl,
        string? version = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveUrl = string.IsNullOrWhiteSpace(repositoryUrl)
            ? LauncherSettings.DefaultUpdateRepositoryUrl
            : repositoryUrl.Trim();

        if (!TryParseOwnerRepo(effectiveUrl, out var owner, out var repo))
            return OperationResult<GitHubReleaseNotes>.Fail(CoreStrings.T("Invalid GitHub repository URL.", "유효하지 않은 GitHub 저장소 URL입니다."));

        try
        {
            string? json = null;
            if (!string.IsNullOrWhiteSpace(version))
            {
                var cleanVer = version.Trim().TrimStart('v', 'V');
                var tagUrl = $"https://api.github.com/repos/{owner}/{repo}/releases/tags/v{Uri.EscapeDataString(cleanVer)}";
                json = await FetchJsonSafeAsync(tagUrl, cancellationToken);
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                var latestUrl = $"https://api.github.com/repos/{owner}/{repo}/releases/latest";
                json = await FetchJsonSafeAsync(latestUrl, cancellationToken);
            }

            if (string.IsNullOrWhiteSpace(json))
                return OperationResult<GitHubReleaseNotes>.Fail(CoreStrings.T("No published GitHub release found.", "게시된 GitHub 릴리즈를 찾을 수 없습니다."));

            var notes = ParseReleaseJson(json, effectiveUrl);
            return OperationResult<GitHubReleaseNotes>.Ok(notes, CoreStrings.T("Loaded release notes.", "릴리즈 노트를 불러왔습니다."));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OperationResult<GitHubReleaseNotes>.Fail(
                CoreStrings.T("Failed to load GitHub release notes.", "GitHub 릴리즈 노트를 불러오지 못했습니다."),
                ex.Message);
        }
    }

    public static bool TryParseOwnerRepo(string repositoryUrl, out string owner, out string repo)
    {
        owner = string.Empty;
        repo = string.Empty;
        if (!Uri.TryCreate(repositoryUrl.Trim(), UriKind.Absolute, out var uri) ||
            !uri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var parts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return false;

        owner = parts[0];
        repo = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        return !string.IsNullOrWhiteSpace(owner) && !string.IsNullOrWhiteSpace(repo);
    }

    public static GitHubReleaseNotes ParseReleaseJson(string json, string fallbackRepoUrl = LauncherSettings.DefaultUpdateRepositoryUrl)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tagName = ReadString(root, "tag_name");
        var version = tagName.TrimStart('v', 'V');
        var name = ReadString(root, "name");
        var body = ReadString(root, "body");
        var htmlUrl = ReadString(root, "html_url");
        if (string.IsNullOrWhiteSpace(htmlUrl))
            htmlUrl = string.IsNullOrWhiteSpace(tagName) ? $"{fallbackRepoUrl.TrimEnd('/')}/releases" : $"{fallbackRepoUrl.TrimEnd('/')}/releases/tag/{tagName}";

        DateTimeOffset? published = DateTimeOffset.TryParse(ReadString(root, "published_at"), out var dt) ? dt : null;
        var blocks = ParseMarkdownBlocks(body);
        var summary = BuildSummaryLines(blocks);

        return new GitHubReleaseNotes
        {
            TagName = tagName,
            Version = string.IsNullOrWhiteSpace(version) ? tagName : version,
            Title = string.IsNullOrWhiteSpace(name) ? $"AdofaiLauncher {tagName}" : name,
            HtmlUrl = htmlUrl,
            PublishedAtUtc = published,
            RawBody = body,
            Blocks = blocks,
            SummaryLines = summary
        };
    }

    public static List<ReleaseNoteBlock> ParseMarkdownBlocks(string? markdown)
    {
        var blocks = new List<ReleaseNoteBlock>();
        if (string.IsNullOrWhiteSpace(markdown))
            return blocks;

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                continue;

            // Extract any Markdown or HTML images on the line (preserving order).
            var lineWithoutImages = trimmed;
            var imageUrls = new List<(string Alt, string Url)>();

            foreach (Match m in MarkdownImageRegex().Matches(trimmed))
            {
                var alt = m.Groups["alt"].Value.Trim();
                var url = m.Groups["url"].Value.Trim();
                if (IsValidHttpUrl(url))
                    imageUrls.Add((alt, url));
            }
            lineWithoutImages = MarkdownImageRegex().Replace(lineWithoutImages, string.Empty);

            foreach (Match m in HtmlImageRegex().Matches(lineWithoutImages))
            {
                var url = m.Groups["url"].Value.Trim();
                if (IsValidHttpUrl(url))
                    imageUrls.Add((string.Empty, url));
            }
            lineWithoutImages = HtmlImageRegex().Replace(lineWithoutImages, string.Empty).Trim();

            if (!string.IsNullOrWhiteSpace(lineWithoutImages))
            {
                if (lineWithoutImages.StartsWith('#'))
                {
                    var heading = CleanInlineMarkdown(lineWithoutImages.TrimStart('#').Trim());
                    if (!string.IsNullOrWhiteSpace(heading))
                        blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Heading, heading));
                }
                else if (lineWithoutImages.StartsWith("- ") || lineWithoutImages.StartsWith("* ") || lineWithoutImages.StartsWith("• "))
                {
                    var bullet = CleanInlineMarkdown(lineWithoutImages[2..].Trim());
                    if (!string.IsNullOrWhiteSpace(bullet))
                        blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Bullet, bullet));
                }
                else if (lineWithoutImages != "---" && lineWithoutImages != "***")
                {
                    var text = CleanInlineMarkdown(lineWithoutImages);
                    if (!string.IsNullOrWhiteSpace(text))
                        blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Text, text));
                }
            }

            foreach (var (alt, url) in imageUrls)
                blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Image, alt, url));
        }

        return blocks;
    }

    private static List<string> BuildSummaryLines(IReadOnlyList<ReleaseNoteBlock> blocks)
    {
        var summary = new List<string>();
        foreach (var block in blocks)
        {
            if (block.Kind is ReleaseNoteBlockKind.Bullet or ReleaseNoteBlockKind.Text)
            {
                var line = block.Text.Trim();
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                summary.Add(line.Length <= 88 ? line : line[..85].TrimEnd() + "...");
                if (summary.Count >= 3)
                    break;
            }
        }

        return summary;
    }

    private static string CleanInlineMarkdown(string text)
    {
        var s = MarkdownLinkRegex().Replace(text, "$1");
        s = s.Replace("**", string.Empty).Replace("__", string.Empty).Replace("`", string.Empty);
        s = HtmlTagRegex().Replace(s, string.Empty);
        return MultiSpaceRegex().Replace(s, " ").Trim();
    }

    private static bool IsValidHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https";

    private async Task<string?> FetchJsonSafeAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return null;
            return await resp.Content.ReadAsStringAsync(cancellationToken);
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

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;

    [GeneratedRegex(@"!\[(?<alt>[^\]]*)\]\((?<url>https?://[^\s\)]+)\)")]
    private static partial Regex MarkdownImageRegex();

    [GeneratedRegex(@"<img\b[^>]*?\bsrc=[""'](?<url>https?://[^""']+)[""'][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlImageRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^\)]+\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
