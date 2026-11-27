using System.Text.Json;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.Core.Providers;

public interface ITufMapProvider
{
    Task<OperationResult<IReadOnlyList<TufMapItem>>> SearchMapsAsync(
        TufSearchFilter filter,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default);

    Task<OperationResult<TufSearchPage>> SearchMapsPageAsync(
        TufSearchFilter filter,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default);
}

public sealed class TufApiMapProvider : ITufMapProvider
{
    public const string DefaultBaseUrl = "https://api.tuforums.com/v2/database/levels";
    private readonly HttpClient _httpClient;

    public TufApiMapProvider(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<OperationResult<IReadOnlyList<TufMapItem>>> SearchMapsAsync(
        TufSearchFilter filter,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        var page = await SearchMapsPageAsync(filter, baseUrlOverride, cancellationToken);
        return page.Success && page.Data is not null
            ? OperationResult<IReadOnlyList<TufMapItem>>.Ok(page.Data.Items, page.Message)
            : OperationResult<IReadOnlyList<TufMapItem>>.Fail(page.Message, page.ErrorDetail);
    }

    public async Task<OperationResult<TufSearchPage>> SearchMapsPageAsync(
        TufSearchFilter filter,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        var baseUrl = string.IsNullOrWhiteSpace(baseUrlOverride) ? DefaultBaseUrl : baseUrlOverride.Trim();

        try
        {
            if (File.Exists(baseUrl))
            {
                var localJson = await File.ReadAllTextAsync(baseUrl, cancellationToken);
                var parsedLocal = ParseLevelsResponse(localJson);
                var filtered = ApplyClientFilters(parsedLocal.Items, filter, out var totalFiltered);
                var hasMoreLocal = filter.Offset + filtered.Count < totalFiltered;
                return OperationResult<TufSearchPage>.Ok(
                    new TufSearchPage { Items = filtered, TotalCount = totalFiltered, HasMore = hasMoreLocal },
                    CoreStrings.T($"Found {filtered.Count} TUF maps.", $"TUF 맵 {filtered.Count}개를 찾았습니다."));
            }

            var url = BuildRequestUrl(baseUrl, filter);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/0.1");
            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            resp.EnsureSuccessStatusCode();

            var json = await resp.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseLevelsResponse(json);

            return OperationResult<TufSearchPage>.Ok(
                new TufSearchPage
                {
                    Items = parsed.Items,
                    TotalCount = parsed.TotalCount ?? parsed.Items.Count,
                    HasMore = parsed.HasMore ?? (filter.Limit > 0 && parsed.Items.Count >= filter.Limit)
                },
                CoreStrings.T($"Loaded {parsed.Items.Count} TUF maps.", $"TUF 맵 {parsed.Items.Count}개를 불러왔습니다."));
        }
        catch (Exception ex)
        {
            return OperationResult<TufSearchPage>.Fail(
                CoreStrings.T("TUF map search failed. Check your network or TUF API URL.", "TUF 맵 검색에 실패했습니다. 네트워크 상태 또는 TUF API 주소를 확인해 주세요."),
                ex.Message);
        }
    }

    public static string BuildRequestUrl(string baseUrl, TufSearchFilter filter)
    {
        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(filter.Query))
            queryParts.Add($"query={Uri.EscapeDataString(filter.Query.Trim())}");

        var pguRange = BuildPguRangeParam(filter);
        if (!string.IsNullOrWhiteSpace(pguRange))
            queryParts.Add($"pguRange={Uri.EscapeDataString(pguRange)}");

        if (!string.IsNullOrWhiteSpace(filter.SortBy))
            queryParts.Add($"sort={Uri.EscapeDataString(filter.SortBy.Trim())}");

        if (filter.Limit > 0)
            queryParts.Add($"limit={filter.Limit}");

        if (filter.Offset > 0)
            queryParts.Add($"offset={filter.Offset}");

        if (queryParts.Count == 0)
            return baseUrl;

        var sep = baseUrl.Contains('?') ? "&" : "?";
        return baseUrl + sep + string.Join("&", queryParts);
    }

    private static string BuildPguRangeParam(TufSearchFilter filter)
    {
        var min = filter.MinDifficulty?.Trim() ?? string.Empty;
        var max = filter.MaxDifficulty?.Trim() ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(min) || !string.IsNullOrWhiteSpace(max))
        {
            var resolvedMin = string.IsNullOrWhiteSpace(min) ? "P1" : min;
            var resolvedMax = string.IsNullOrWhiteSpace(max) ? "U20" : max;
            return $"{resolvedMin},{resolvedMax}";
        }

        if (!string.IsNullOrWhiteSpace(filter.Difficulty) &&
            !filter.Difficulty.Equals("전체", StringComparison.OrdinalIgnoreCase) &&
            !filter.Difficulty.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var d = filter.Difficulty.Trim().ToUpperInvariant();
            return d.Length == 1 ? $"{d}1,{d}20" : $"{d},{d}";
        }

        return string.Empty;
    }

    public static List<TufMapItem> ParseLevelsJson(string json) => ParseLevelsResponse(json).Items;

    private static (List<TufMapItem> Items, int? TotalCount, bool? HasMore) ParseLevelsResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        int? total = null;
        bool? hasMore = null;
        JsonElement arrayEl;

        if (root.ValueKind == JsonValueKind.Array)
        {
            arrayEl = root;
        }
        else
        {
            if (root.TryGetProperty("total", out var totalEl) && totalEl.ValueKind == JsonValueKind.Number && totalEl.TryGetInt32(out var t))
                total = t;
            if (root.TryGetProperty("hasMore", out var moreEl) && (moreEl.ValueKind == JsonValueKind.True || moreEl.ValueKind == JsonValueKind.False))
                hasMore = moreEl.GetBoolean();

            if (root.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array)
                arrayEl = r;
            else if (root.TryGetProperty("levels", out var l) && l.ValueKind == JsonValueKind.Array)
                arrayEl = l;
            else if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array)
                arrayEl = d;
            else
                throw new InvalidDataException(CoreStrings.T("Level list array not found in TUF API response.", "TUF API 응답에서 레벨 목록 배열을 찾을 수 없습니다."));
        }

        var list = new List<TufMapItem>();
        foreach (var el in arrayEl.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;

            var id = ReadString(el, "id", "levelId");
            if (string.IsNullOrWhiteSpace(id))
                continue;

            var title = ReadString(el, "song", "title", "name");
            var artist = ReadString(el, "artist", "songArtist");
            var author = ReadString(el, "creator", "charter", "author", "team");
            if (string.IsNullOrWhiteSpace(author))
                author = ReadFirstCreditCreator(el);

            var difficulty = ReadString(el, "difficulty", "diff", "pguDiff", "rating");
            var downloadUrl = ReadString(el, "dlLink", "downloadUrl", "download", "fileUrl");
            var sourceUrl = ReadString(el, "sourceUrl", "url");
            if (string.IsNullOrWhiteSpace(sourceUrl))
                sourceUrl = $"https://tuforums.com/levels/{id}";

            list.Add(new TufMapItem
            {
                Id = id,
                Title = string.IsNullOrWhiteSpace(title) ? $"Level #{id}" : title,
                Artist = string.IsNullOrWhiteSpace(artist) ? "-" : artist,
                Author = string.IsNullOrWhiteSpace(author) ? CoreStrings.T("Unknown", "알 수 없음") : author,
                Difficulty = string.IsNullOrWhiteSpace(difficulty) ? "-" : difficulty,
                SourceName = "TUF",
                SourceUrl = sourceUrl,
                DownloadUrl = downloadUrl,
                DownloadCount = ReadInt(el, "downloadCount", "downloads"),
                Likes = ReadInt(el, "likes", "stars")
            });
        }

        return (list, total, hasMore);
    }

    private static List<TufMapItem> ApplyClientFilters(List<TufMapItem> items, TufSearchFilter filter, out int totalMatched)
    {
        IEnumerable<TufMapItem> query = items;

        if (!string.IsNullOrWhiteSpace(filter.Query))
        {
            var q = filter.Query.Trim();
            query = query.Where(m =>
                m.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(filter.MinDifficulty) || !string.IsNullOrWhiteSpace(filter.MaxDifficulty))
        {
            var minRank = ParsePguRank(filter.MinDifficulty) ?? 1;
            var maxRank = ParsePguRank(filter.MaxDifficulty) ?? 60;
            query = query.Where(m =>
            {
                var rank = ParsePguRank(m.Difficulty);
                return rank is not null && rank.Value >= minRank && rank.Value <= maxRank;
            });
        }
        else if (!string.IsNullOrWhiteSpace(filter.Difficulty) &&
            !filter.Difficulty.Equals("전체", StringComparison.OrdinalIgnoreCase) &&
            !filter.Difficulty.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var diff = filter.Difficulty.Trim();
            query = diff.Length == 1
                ? query.Where(m => m.Difficulty.StartsWith(diff, StringComparison.OrdinalIgnoreCase))
                : query.Where(m => m.Difficulty.Equals(diff, StringComparison.OrdinalIgnoreCase));
        }

        query = filter.SortBy?.ToUpperInvariant() switch
        {
            "TITLE" => query.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase),
            "DIFF_ASC" => query.OrderBy(m => ParsePguRank(m.Difficulty) ?? 999),
            "DIFF_DESC" => query.OrderByDescending(m => ParsePguRank(m.Difficulty) ?? -1),
            "AUTHOR" => query.OrderBy(m => m.Author, StringComparer.OrdinalIgnoreCase),
            _ => query
        };

        var matched = query.ToList();
        totalMatched = matched.Count;

        IEnumerable<TufMapItem> paged = matched;
        if (filter.Offset > 0)
            paged = paged.Skip(filter.Offset);
        if (filter.Limit > 0)
            paged = paged.Take(filter.Limit);

        return paged.ToList();
    }

    public static int? ParsePguRank(string? difficulty)
    {
        if (string.IsNullOrWhiteSpace(difficulty))
            return null;

        var d = difficulty.Trim().ToUpperInvariant();
        if (d.Length < 2)
            return null;

        var offset = d[0] switch
        {
            'P' => 0,
            'G' => 20,
            'U' => 40,
            _ => -1
        };
        if (offset < 0)
            return null;

        var digits = new string(d[1..].TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) && n is >= 1 and <= 20 ? offset + n : null;
    }

    private static string ReadFirstCreditCreator(JsonElement obj)
    {
        if (!obj.TryGetProperty("levelCredits", out var credits) || credits.ValueKind != JsonValueKind.Array)
            return string.Empty;

        foreach (var credit in credits.EnumerateArray())
        {
            if (credit.ValueKind == JsonValueKind.Object &&
                credit.TryGetProperty("creator", out var creator) &&
                creator.ValueKind == JsonValueKind.Object &&
                creator.TryGetProperty("name", out var nameEl) &&
                nameEl.ValueKind == JsonValueKind.String)
            {
                var name = nameEl.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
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

                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var val))
                    return val;
                if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out var parsed))
                    return parsed;
            }
        }

        return 0;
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
                    JsonValueKind.Object when prop.Value.TryGetProperty("name", out var nested) => nested.GetString() ?? string.Empty,
                    _ => string.Empty
                };
            }
        }

        return string.Empty;
    }
}
