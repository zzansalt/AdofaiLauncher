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

    Task<OperationResult<TufMapDetail>> GetMapDetailAsync(
        string levelId,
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
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
            using var resp = await _httpClient.SendAsync(req, cancellationToken);
            resp.EnsureSuccessStatusCode();

            var json = await resp.Content.ReadAsStringAsync(cancellationToken);
            var parsed = ParseLevelsResponse(json);
            var items = filter.SortBy.Equals("DOWNLOADS_DESC", StringComparison.OrdinalIgnoreCase)
                ? parsed.Items.OrderByDescending(m => m.DownloadCount).ThenByDescending(m => m.Likes).ToList()
                : parsed.Items;

            return OperationResult<TufSearchPage>.Ok(
                new TufSearchPage
                {
                    Items = items,
                    TotalCount = parsed.TotalCount ?? items.Count,
                    HasMore = parsed.HasMore ?? (filter.Limit > 0 && items.Count >= filter.Limit)
                },
                CoreStrings.T($"Loaded {items.Count} TUF maps.", $"TUF 맵 {items.Count}개를 불러왔습니다."));
        }
        catch (Exception ex)
        {
            return OperationResult<TufSearchPage>.Fail(
                CoreStrings.T("TUF map search failed. Check your network or TUF API URL.", "TUF 맵 검색에 실패했습니다. 네트워크 상태 또는 TUF API 주소를 확인해 주세요."),
                ex.Message);
        }
    }

    public async Task<OperationResult<TufMapDetail>> GetMapDetailAsync(
        string levelId,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(levelId))
            return OperationResult<TufMapDetail>.Fail(CoreStrings.T("Invalid TUF map ID.", "유효하지 않은 TUF 맵 ID입니다."));

        var levelsBase = (string.IsNullOrWhiteSpace(baseUrlOverride) ? DefaultBaseUrl : baseUrlOverride.Trim()).TrimEnd('/');
        if (File.Exists(levelsBase))
            return OperationResult<TufMapDetail>.Fail(CoreStrings.T("Details are unavailable for local catalog files.", "로컬 파일 소스에서는 상세 조회를 지원하지 않습니다."));

        var cleanId = Uri.EscapeDataString(levelId.Trim());
        var levelUrl = $"{levelsBase}/{cleanId}";
        var passesBase = levelsBase.EndsWith("/levels", StringComparison.OrdinalIgnoreCase)
            ? levelsBase[..^"/levels".Length] + "/passes"
            : "https://api.tuforums.com/v2/database/passes";
        var passesUrl = $"{passesBase}/level/{cleanId}";

        try
        {
            var levelTask = FetchStringSafeAsync(levelUrl, cancellationToken);
            var passesTask = FetchStringSafeAsync(passesUrl, cancellationToken);
            await Task.WhenAll(levelTask, passesTask);

            var levelJson = levelTask.Result;
            if (string.IsNullOrWhiteSpace(levelJson))
                return OperationResult<TufMapDetail>.Fail(CoreStrings.T("Failed to load TUF map details.", "TUF 맵 상세 정보를 불러오지 못했습니다."));

            var detail = ParseLevelDetailJson(levelJson, passesTask.Result);
            return OperationResult<TufMapDetail>.Ok(detail, CoreStrings.T("Loaded TUF map details.", "TUF 맵 상세 정보를 불러왔습니다."));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OperationResult<TufMapDetail>.Fail(
                CoreStrings.T("Failed to load TUF map details.", "TUF 맵 상세 정보를 불러오지 못했습니다."),
                ex.Message);
        }
    }

    private async Task<string?> FetchStringSafeAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("AdofaiLauncher/1.0");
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

    public static string BuildRequestUrl(string baseUrl, TufSearchFilter filter)
    {
        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(filter.Query))
            queryParts.Add($"query={Uri.EscapeDataString(filter.Query.Trim())}");

        var pguRange = BuildPguRangeParam(filter);
        if (!string.IsNullOrWhiteSpace(pguRange))
            queryParts.Add($"pguRange={Uri.EscapeDataString(pguRange)}");

        if (!string.IsNullOrWhiteSpace(filter.SortBy))
        {
            // shortcut: TUF v2 API has no native downloadCount sort; fetch via LIKES_DESC and sort page by DownloadCount.
            var apiSort = filter.SortBy.Trim().Equals("DOWNLOADS_DESC", StringComparison.OrdinalIgnoreCase)
                ? "LIKES_DESC"
                : filter.SortBy.Trim();
            queryParts.Add($"sort={Uri.EscapeDataString(apiSort)}");
        }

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
                VideoUrl = ReadString(el, "videoLink", "videoUrl"),
                DownloadCount = ReadInt(el, "downloadCount", "downloads"),
                Likes = ReadInt(el, "likes", "stars"),
                Clears = ReadInt(el, "clears", "uniqueClears"),
                Bpm = ReadDouble(el, "bpm"),
                TileCount = ReadInt(el, "tilecount", "tileCount"),
                LengthMs = ReadDouble(el, "levelLengthInMs")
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
            "DOWNLOADS_DESC" => query.OrderByDescending(m => m.DownloadCount).ThenByDescending(m => m.Likes),
            "LIKES_DESC" => query.OrderByDescending(m => m.Likes).ThenByDescending(m => m.DownloadCount),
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

    public static TufMapDetail ParseLevelDetailJson(string levelJson, string? passesJson = null, int maxLeaderboard = 15)
    {
        using var doc = JsonDocument.Parse(levelJson);
        var root = doc.RootElement;
        var el = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("level", out var lvl) && lvl.ValueKind == JsonValueKind.Object
            ? lvl
            : root;

        var id = ReadString(el, "id", "levelId");
        var title = ReadString(el, "song", "title", "name");
        var artist = ReadString(el, "artist", "songArtist");
        var author = ReadAllCreditCreators(el);
        if (string.IsNullOrWhiteSpace(author))
            author = ReadString(el, "creator", "charter", "author", "team");
        var difficulty = ReadString(el, "difficulty", "diff", "pguDiff", "rating");
        var videoUrl = ReadString(el, "videoLink", "videoUrl");
        var sourceUrl = ReadString(el, "sourceUrl", "url");
        if (string.IsNullOrWhiteSpace(sourceUrl) && !string.IsNullOrWhiteSpace(id))
            sourceUrl = $"https://tuforums.com/levels/{id}";

        var tags = new List<string>();
        if (el.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in tagsEl.EnumerateArray())
            {
                var name = t.ValueKind == JsonValueKind.String ? t.GetString() : ReadString(t, "name");
                if (!string.IsNullOrWhiteSpace(name) && !tags.Contains(name, StringComparer.OrdinalIgnoreCase))
                    tags.Add(name);
                if (tags.Count >= 8)
                    break;
            }
        }

        var leaderboard = string.IsNullOrWhiteSpace(passesJson)
            ? (IReadOnlyList<TufLeaderboardEntry>)[]
            : ParseLeaderboardJson(passesJson, maxLeaderboard);

        return new TufMapDetail
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(title) ? $"Level #{id}" : title,
            Artist = string.IsNullOrWhiteSpace(artist) ? "-" : artist,
            Author = string.IsNullOrWhiteSpace(author) ? CoreStrings.T("Unknown", "알 수 없음") : author,
            Difficulty = string.IsNullOrWhiteSpace(difficulty) ? "-" : difficulty,
            SourceUrl = sourceUrl,
            WorkshopUrl = ReadString(el, "workshopLink"),
            DownloadUrl = ReadString(el, "dlLink", "downloadUrl", "download", "fileUrl"),
            VideoUrl = videoUrl,
            VideoThumbnailUrl = BuildYouTubeThumbnailUrl(videoUrl),
            Bpm = ReadDouble(el, "bpm"),
            TileCount = ReadInt(el, "tilecount", "tileCount"),
            LengthMs = ReadDouble(el, "levelLengthInMs"),
            Clears = ReadInt(el, "clears", "uniqueClears"),
            Likes = ReadInt(el, "likes", "stars"),
            DownloadCount = ReadInt(el, "downloadCount", "downloads"),
            Tags = tags,
            Leaderboard = leaderboard
        };
    }

    public static List<TufLeaderboardEntry> ParseLeaderboardJson(string passesJson, int maxEntries = 15)
    {
        using var doc = JsonDocument.Parse(passesJson);
        var root = doc.RootElement;
        JsonElement arrayEl;
        if (root.ValueKind == JsonValueKind.Array)
            arrayEl = root;
        else if (root.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array)
            arrayEl = r;
        else if (root.TryGetProperty("passes", out var p) && p.ValueKind == JsonValueKind.Array)
            arrayEl = p;
        else
            return [];

        var raw = new List<(string Player, string Country, double Acc, double Score, double Speed, string Video, string Flags)>();
        foreach (var item in arrayEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            if (ReadBool(item, "isDeleted") || ReadBool(item, "isHidden"))
                continue;

            var playerName = string.Empty;
            var country = string.Empty;
            if (item.TryGetProperty("player", out var playerEl) && playerEl.ValueKind == JsonValueKind.Object)
            {
                playerName = ReadString(playerEl, "name");
                country = ReadString(playerEl, "country");
            }
            if (string.IsNullOrWhiteSpace(playerName))
                playerName = CoreStrings.T("Unknown", "알 수 없음");

            var acc = ReadDouble(item, "accuracy");
            if (acc <= 0 && item.TryGetProperty("judgements", out var jEl) && jEl.ValueKind == JsonValueKind.Object)
                acc = ReadDouble(jEl, "accuracy");
            if (acc > 1.0 && acc <= 100.0)
                acc /= 100.0;

            var score = ReadDouble(item, "scoreV2", "score");
            var speed = ReadDouble(item, "speed");
            if (speed <= 0) speed = 1.0;

            var flags = new List<string>();
            if (ReadBool(item, "isWorldsFirst")) flags.Add("WF");
            if (ReadBool(item, "is16K")) flags.Add("16K");
            else if (ReadBool(item, "is12K")) flags.Add("12K");
            if (ReadBool(item, "isNoHoldTap")) flags.Add("NHT");

            raw.Add((playerName, country.ToUpperInvariant(), acc, score, speed, ReadString(item, "videoLink"), string.Join(" ", flags)));
        }

        return raw
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Acc)
            .Take(maxEntries)
            .Select((x, idx) => new TufLeaderboardEntry
            {
                Rank = idx + 1,
                PlayerName = x.Player,
                Country = x.Country,
                Accuracy = x.Acc,
                Score = x.Score,
                Speed = x.Speed,
                VideoUrl = x.Video,
                Flags = x.Flags
            })
            .ToList();
    }

    public static string ExtractYouTubeVideoId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return string.Empty;

        var host = uri.Host.ToLowerInvariant();
        if (host is "youtu.be" or "www.youtu.be")
        {
            var seg = uri.AbsolutePath.Trim('/').Split('/')[0];
            return seg.Length == 11 ? seg : string.Empty;
        }

        if (host.Contains("youtube.com"))
        {
            var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in query)
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2 && kv[0].Equals("v", StringComparison.OrdinalIgnoreCase))
                {
                    var id = Uri.UnescapeDataString(kv[1]);
                    if (id.Length == 11) return id;
                }
            }

            var pathParts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (pathParts.Length >= 2 && pathParts[0] is "shorts" or "embed" or "live" && pathParts[1].Length == 11)
                return pathParts[1];
        }

        return string.Empty;
    }

    public static string BuildYouTubeThumbnailUrl(string? videoUrl)
    {
        var id = ExtractYouTubeVideoId(videoUrl);
        return string.IsNullOrEmpty(id) ? string.Empty : $"https://img.youtube.com/vi/{id}/hqdefault.jpg";
    }

    private static string ReadAllCreditCreators(JsonElement obj)
    {
        if (!obj.TryGetProperty("levelCredits", out var credits) || credits.ValueKind != JsonValueKind.Array)
            return string.Empty;

        var names = new List<string>();
        foreach (var credit in credits.EnumerateArray())
        {
            if (credit.ValueKind == JsonValueKind.Object &&
                credit.TryGetProperty("creator", out var creator) &&
                creator.ValueKind == JsonValueKind.Object &&
                creator.TryGetProperty("name", out var nameEl) &&
                nameEl.ValueKind == JsonValueKind.String)
            {
                var name = nameEl.GetString();
                if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    names.Add(name);
            }
        }

        return string.Join(", ", names);
    }

    private static double ReadDouble(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var val))
                    return val;
                if (prop.Value.ValueKind == JsonValueKind.String && double.TryParse(prop.Value.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                    return parsed;
            }
        }

        return 0;
    }

    private static bool ReadBool(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return prop.Value.ValueKind == JsonValueKind.True;
        }

        return false;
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
