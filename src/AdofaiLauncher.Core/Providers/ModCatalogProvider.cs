using System.Text.Json;
using System.Text.RegularExpressions;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Providers;

public interface IModCatalogProvider
{
    string SourceName { get; }
    Task<OperationResult<IReadOnlyList<ModCatalogItem>>> FetchCatalogAsync(
        string? catalogUrlOverride = null,
        CancellationToken cancellationToken = default);
}

public sealed partial class JsonModCatalogProvider : IModCatalogProvider
{
    public const string DefaultTufModsUrl = "https://api.tuforums.com/v2/mods";
    private readonly HttpClient _httpClient;
    private readonly string _bundledCatalogPath;

    public JsonModCatalogProvider(HttpClient httpClient, string bundledCatalogPath)
    {
        _httpClient = httpClient;
        _bundledCatalogPath = bundledCatalogPath;
    }

    public string SourceName => "TUF Mods";

    public async Task<OperationResult<IReadOnlyList<ModCatalogItem>>> FetchCatalogAsync(
        string? catalogUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(catalogUrlOverride))
            {
                var trimmed = catalogUrlOverride.Trim();
                if (File.Exists(trimmed))
                {
                    var fileJson = await File.ReadAllTextAsync(trimmed, cancellationToken);
                    var items = ParseCatalogJson(fileJson);
                    return OperationResult<IReadOnlyList<ModCatalogItem>>.Ok(items,
                        CoreStrings.T($"Loaded {items.Count} mods from {trimmed}.", $"{trimmed}에서 {items.Count}개의 모드를 불러왔습니다."));
                }

                var remoteItems = await FetchFromRemoteUrlAsync(trimmed, cancellationToken);
                return OperationResult<IReadOnlyList<ModCatalogItem>>.Ok(remoteItems,
                    CoreStrings.T($"Loaded {remoteItems.Count} mods from {trimmed}.", $"{trimmed}에서 {remoteItems.Count}개의 모드를 불러왔습니다."));
            }

            // Default: fetch live TUF Mods catalog (https://tuforums.com/mods), falling back to bundled JSON if offline.
            try
            {
                var tufMods = await FetchFromRemoteUrlAsync(DefaultTufModsUrl, cancellationToken);
                if (tufMods.Count > 0)
                {
                    return OperationResult<IReadOnlyList<ModCatalogItem>>.Ok(tufMods,
                        CoreStrings.T($"Loaded {tufMods.Count} mods from TUF Mods.", $"TUF Mods에서 {tufMods.Count}개의 모드를 불러왔습니다."));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Fall back to bundled catalog when offline or TUF is unreachable.
            }

            if (File.Exists(_bundledCatalogPath))
            {
                var bundledJson = await File.ReadAllTextAsync(_bundledCatalogPath, cancellationToken);
                var fallback = ParseCatalogJson(bundledJson);
                return OperationResult<IReadOnlyList<ModCatalogItem>>.Ok(fallback,
                    CoreStrings.T($"Loaded {fallback.Count} mods from built-in catalog (offline fallback).", $"기본 내장 카탈로그에서 {fallback.Count}개의 모드를 불러왔습니다 (오프라인 폴백)."));
            }

            return OperationResult<IReadOnlyList<ModCatalogItem>>.Fail(
                CoreStrings.T("Could not load TUF Mods or bundled mod catalog.", "TUF Mods 또는 기본 모드 카탈로그를 불러올 수 없습니다."));
        }
        catch (Exception ex)
        {
            return OperationResult<IReadOnlyList<ModCatalogItem>>.Fail(
                CoreStrings.T("Failed to load mod catalog.", "모드 카탈로그를 불러오지 못했습니다."), ex.Message);
        }
    }

    private async Task<List<ModCatalogItem>> FetchFromRemoteUrlAsync(string baseUrl, CancellationToken cancellationToken)
    {
        var isTufModsApi = baseUrl.Contains("tuforums.com/v2/mods", StringComparison.OrdinalIgnoreCase);
        if (!isTufModsApi)
        {
            var json = await GetStringWithAgentAsync(baseUrl, cancellationToken);
            return ParseCatalogJson(json);
        }

        // TUF /v2/mods caps limit at 100 per page; page through up to 500 mods.
        var all = new List<ModCatalogItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const int pageLimit = 100;

        for (var offset = 0; offset < 500; offset += pageLimit)
        {
            var sep = baseUrl.Contains('?') ? "&" : "?";
            var pageUrl = $"{baseUrl}{sep}limit={pageLimit}&offset={offset}";
            var json = await GetStringWithAgentAsync(pageUrl, cancellationToken);
            var (items, hasMore) = ParseCatalogJsonWithPaging(json);

            foreach (var item in items)
            {
                if (seen.Add(item.Id))
                    all.Add(item);
            }

            if (!hasMore || items.Count == 0)
                break;
        }

        return all
            .OrderByDescending(m => m.IsPinned)
            .ThenByDescending(m => m.DownloadCount)
            .ThenByDescending(m => m.Likes)
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<string> GetStringWithAgentAsync(string url, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cancellationToken);
    }

    public static List<ModCatalogItem> ParseCatalogJson(string json) => ParseCatalogJsonWithPaging(json).Items;

    private static (List<ModCatalogItem> Items, bool HasMore) ParseCatalogJsonWithPaging(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var hasMore = root.ValueKind == JsonValueKind.Object &&
                      root.TryGetProperty("hasMore", out var hm) &&
                      hm.ValueKind == JsonValueKind.True;

        JsonElement arrayEl;
        if (root.ValueKind == JsonValueKind.Array)
            arrayEl = root;
        else if (root.TryGetProperty("mods", out var modsEl) && modsEl.ValueKind == JsonValueKind.Array)
            arrayEl = modsEl;
        else
            throw new InvalidDataException(CoreStrings.T("Invalid mod catalog JSON format.", "모드 카탈로그 JSON 형식이 올바르지 않습니다."));

        var results = new List<ModCatalogItem>();
        foreach (var el in arrayEl.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            var slug = ReadString(el, "slug");
            var id = !string.IsNullOrWhiteSpace(slug) ? slug : ReadString(el, "id");
            var name = ReadString(el, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                continue;

            var isTufEntry = !string.IsNullOrWhiteSpace(slug) || el.TryGetProperty("creatorUsername", out _);
            var rawVersion = ReadString(el, "version");
            var version = string.IsNullOrWhiteSpace(rawVersion) || rawVersion.Equals("unspecified", StringComparison.OrdinalIgnoreCase)
                ? "-"
                : rawVersion;

            var author = ReadString(el, "author", "creatorUsername");
            if (string.IsNullOrWhiteSpace(author))
                author = ReadNestedName(el, "postedBy");
            if (string.IsNullOrWhiteSpace(author))
                author = ReadFirstAssigneeName(el);
            if (string.IsNullOrWhiteSpace(author))
                author = CoreStrings.T("Unknown", "알 수 없음");

            var sourceName = ReadString(el, "sourceName");
            if (string.IsNullOrWhiteSpace(sourceName))
                sourceName = isTufEntry ? "TUF Mods" : "Catalog";

            var projectUrl = ReadString(el, "projectUrl");
            var sourceUrl = ReadString(el, "sourceUrl");
            if (string.IsNullOrWhiteSpace(sourceUrl) && !string.IsNullOrWhiteSpace(slug))
                sourceUrl = $"https://tuforums.com/mods/{Uri.EscapeDataString(slug)}";
            if (string.IsNullOrWhiteSpace(sourceUrl))
                sourceUrl = projectUrl;

            var rawDesc = ReadString(el, "description");
            var cleanDesc = isTufEntry ? CleanTufDescription(rawDesc) : rawDesc;
            var fullDesc = isTufEntry ? CleanTufFullDescription(rawDesc) : rawDesc;
            var imageUrl = ReadString(el, "imageUrl");
            DateTimeOffset? updatedAt = DateTimeOffset.TryParse(ReadString(el, "sourceUploadedAt", "updatedAt"), out var dt) ? dt : null;

            var tags = new List<string>();
            if (el.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tagsEl.EnumerateArray())
                {
                    var tagName = t.ValueKind == JsonValueKind.String ? t.GetString() : ReadString(t, "name");
                    if (!string.IsNullOrWhiteSpace(tagName) && !tags.Contains(tagName, StringComparer.OrdinalIgnoreCase))
                        tags.Add(tagName);
                }
            }

            results.Add(new ModCatalogItem
            {
                Id = id,
                Name = name,
                Version = version,
                Author = author,
                SourceName = sourceName,
                SourceUrl = sourceUrl,
                ProjectUrl = projectUrl,
                DownloadUrl = ReadString(el, "downloadUrl"),
                ImageUrl = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl,
                Description = cleanDesc,
                FullDescription = fullDesc,
                DownloadCount = ReadInt(el, "downloadCount"),
                Likes = ReadInt(el, "likes"),
                IsPinned = el.TryGetProperty("isPinned", out var pin) && pin.ValueKind == JsonValueKind.True,
                UpdatedAtUtc = updatedAt,
                Tags = tags
            });
        }

        return (results, hasMore);
    }

    public static string CleanTufDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var text = DiscordTokenRegex().Replace(raw, string.Empty);
        text = MarkdownLinkRegex().Replace(text, "$1");
        text = BareUrlRegex().Replace(text, string.Empty);
        text = MarkdownNoiseRegex().Replace(text, " ");
        text = WhitespaceRegex().Replace(text, " ").Trim();

        return text.Length <= 170 ? text : text[..167].TrimEnd() + "...";
    }

    public static string CleanTufFullDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var lines = raw.Replace("\r\n", "\n").Split('\n');
        var cleaned = new List<string>();
        foreach (var line in lines)
        {
            var s = DiscordTokenRegex().Replace(line, string.Empty);
            s = MarkdownLinkRegex().Replace(s, "$1");
            s = s.Replace("**", string.Empty).Replace("__", string.Empty).Trim();
            if (s.StartsWith("-# "))
                s = s[3..].Trim();
            else if (s.StartsWith("### "))
                s = s[4..].Trim();
            else if (s.StartsWith("## "))
                s = s[3..].Trim();
            else if (s.StartsWith("# "))
                s = s[2..].Trim();

            if (string.IsNullOrWhiteSpace(s))
            {
                if (cleaned.Count > 0 && cleaned[^1].Length > 0)
                    cleaned.Add(string.Empty);
                continue;
            }

            // Skip standalone raw image/discord CDN lines that add noise in plain text.
            if (s.StartsWith("https://media.discordapp.net/", StringComparison.OrdinalIgnoreCase) ||
                s.StartsWith("https://cdn.discordapp.com/", StringComparison.OrdinalIgnoreCase))
                continue;

            cleaned.Add(s);
        }

        return string.Join(Environment.NewLine, cleaned).Trim();
    }

    private static string ReadString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;

                return prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                    JsonValueKind.Number => prop.Value.GetRawText(),
                    _ => string.Empty
                };
            }
        }

        return string.Empty;
    }

    private static int ReadInt(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var v))
                    return v;
            }
        }

        return 0;
    }

    private static string ReadNestedName(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out var nested) && nested.ValueKind == JsonValueKind.Object)
            return ReadString(nested, "name", "username");
        return string.Empty;
    }

    private static string ReadFirstAssigneeName(JsonElement obj)
    {
        if (!obj.TryGetProperty("assignees", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return string.Empty;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                var n = ReadString(item, "name", "username");
                if (!string.IsNullOrWhiteSpace(n))
                    return n;
            }
        }

        return string.Empty;
    }

    [GeneratedRegex(@"<a?:[a-zA-Z0-9_]+:\d+>|<@!?\d+>|@#\d+")]
    private static partial Regex DiscordTokenRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^\)]+\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex BareUrlRegex();

    [GeneratedRegex(@"[*_~`#>-]+")]
    private static partial Regex MarkdownNoiseRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
