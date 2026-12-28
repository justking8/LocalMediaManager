using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalMediaManager.Bridge;

public sealed record CinemaTitleParseResult(
    string QueryTitle,
    string? AlternateEnglishTitle,
    int? Year,
    string? ExplicitDoubanId);

public static class CinemaMovieTitleParser
{
    private static readonly Regex ExplicitDoubanIdRegex = new(
        @"[\{\[\(]\s*douban(?:id)?\s*[:=\-]\s*(\d{5,12})\s*[\}\]\)]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ExplicitLegacyIdRegex = new(
        @"[\{\[\(]\s*(?:tmdb|imdb)(?:id)?\s*[:=\-]\s*[A-Za-z0-9]{2,14}\s*[\}\]\)]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BracketedYearRegex = new(
        @"[\(\[\{（【]\s*((?:19|20)\d{2})\s*[\)\]\}）】]",
        RegexOptions.Compiled);

    private static readonly Regex TechnicalCutoffRegex = new(
        @"(?i)(?:^|[\s._\-\[\(\{（【])(2160p|1080p|1080i|720p|576p|480p|4k|uhd|bluray|blu[\-\s]?ray|bdrip|brrip|web[\-\.]?dl|webrip|hdrip|dvdrip|remux|hevc|x265|h[\.\s]?265|x264|h[\.\s]?264|avc|av1|10bit|8bit|hdr10\+?|hdr|dolby[\.\s]?vision|dovi|dv|dts[\-\.]?hd|dts|truehd|atmos|ddp?\d[\.\d]*|aac\d?[\.\d]*|ac3|eac3|flac|proper|repack|internal|imax|extended|unrated|directors?[\.\s]?cut|theatrical|criterion|中英双字|中英字幕|双语字幕|特效字幕|简繁字幕|中文字幕|中字|国粤双语|国英双语|国语|粤语|双语|未删减|导演剪辑版|加长版|重制版|蓝光|高码)(?=$|[\s._\-\]\)\}）】])",
        RegexOptions.Compiled);

    private static readonly Regex StandaloneYearRegex = new(
        @"(?:^|[\s._\-])((?:19|20)\d{2})(?=$|[\s._\-])",
        RegexOptions.Compiled);

    private static readonly Regex TrailingReleaseGroupRegex = new(
        @"\s*-\s*[A-Za-z0-9]{2,16}$",
        RegexOptions.Compiled);

    private static readonly Regex EmptyBracketsRegex = new(
        @"[\(\[\{（【]\s*[\)\]\}）】]",
        RegexOptions.Compiled);

    private static readonly Regex NoiseBracketRegex = new(
        @"[\[\(（【][^\]\)）】]{1,40}(?:4k|uhd|1080p|720p|2160p|bluray|web|remux|hdr|hevc|x265|x264|中字|双字|国语|粤语|字幕|高码|蓝光|压制|未删减)[^\]\)）】]{0,30}[\]\)）】]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CjkThenEnglishRegex = new(
        @"^([\p{IsCJKUnifiedIdeographs}0-9：:·\-—《》！？!?\s]{2,40})\s+([A-Za-z][A-Za-z0-9'\-:,&\s]{2,})$",
        RegexOptions.Compiled);

    private static readonly Regex EnglishThenCjkRegex = new(
        @"^([A-Za-z][A-Za-z0-9'\-:,&\s]{2,50})\s+([\p{IsCJKUnifiedIdeographs}0-9：:·\-—《》！？!?\s]{2,40})$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> GenericFileNames = new(StringComparer.OrdinalIgnoreCase) {
        "movie", "video", "film", "main", "feature", "index", "disc1", "disc2", "cd1", "cd2", "part1", "part2", "bdmv",
    };

    public static CinemaTitleParseResult ParseFileName(string? fileNameOrPath, string? parentDirName = null)
    {
        string raw = (fileNameOrPath ?? string.Empty).Trim();
        string explicitSource = string.IsNullOrWhiteSpace(parentDirName) ? raw : $"{raw} {parentDirName}";
        string? explicitDoubanId = ExtractExplicitDoubanId(explicitSource);

        string baseName = ExtractBaseName(raw);
        CinemaTitleParseResult parsed = ParseSingleName(baseName, explicitDoubanId);

        if (!string.IsNullOrWhiteSpace(parentDirName) && ShouldFallbackToParent(parsed.QueryTitle))
        {
            CinemaTitleParseResult parentParsed = ParseSingleName(parentDirName.Trim(), explicitDoubanId);
            if (!string.IsNullOrWhiteSpace(parentParsed.QueryTitle))
                return parentParsed with { Year = parentParsed.Year ?? parsed.Year };
        }
        if (parsed.Year is null && !string.IsNullOrWhiteSpace(parentDirName))
        {
            CinemaTitleParseResult parentParsed = ParseSingleName(parentDirName.Trim(), explicitDoubanId);
            if (parentParsed.Year is not null)
                parsed = parsed with { Year = parentParsed.Year };
        }
        return parsed;
    }

    private static string? ExtractExplicitDoubanId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        Match m = ExplicitDoubanIdRegex.Match(text);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static string ExtractBaseName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string normalized = value.Replace('\\', '/');
        int lastSlash = normalized.LastIndexOf('/');
        string file = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
        int lastDot = file.LastIndexOf('.');
        if (lastDot > 0)
        {
            string ext = file[(lastDot + 1)..];
            if (ext.Length is >= 2 and <= 5 && ext.All(char.IsLetterOrDigit))
                file = file[..lastDot];
        }
        return file.Trim();
    }

    private static bool ShouldFallbackToParent(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        string compact = title.Replace(" ", "", StringComparison.Ordinal).Trim();
        if (compact.Length <= 1) return true;
        if (GenericFileNames.Contains(compact)) return true;
        if (compact.All(char.IsDigit) && compact.Length >= 5) return true;
        return false;
    }

    private static CinemaTitleParseResult ParseSingleName(string raw, string? explicitDoubanId)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new(string.Empty, null, null, explicitDoubanId);

        string working = ExplicitDoubanIdRegex.Replace(raw, " ");
        working = ExplicitLegacyIdRegex.Replace(working, " ");
        working = NoiseBracketRegex.Replace(working, " ");

        int? year = null;
        int currentMaxYear = DateTime.UtcNow.Year + 2;

        // 1. Prefer an explicit bracketed year like "(2014)" or "[1994]" when preceded by a title.
        MatchCollection bracketYears = BracketedYearRegex.Matches(working);
        for (int i = bracketYears.Count - 1; i >= 0; i--)
        {
            Match m = bracketYears[i];
            if (int.TryParse(m.Groups[1].Value, out int y) && y >= 1900 && y <= currentMaxYear)
            {
                string before = working[..m.Index].Trim(' ', '.', '_', '-', '[', '(', '{', '（', '【');
                if (!string.IsNullOrWhiteSpace(before))
                {
                    year = y;
                    working = working[..m.Index];
                    break;
                }
            }
        }

        // 2. Cut everything from the first technical token onward (1080p, BluRay, x265, 中字, etc.).
        Match tech = TechnicalCutoffRegex.Match(working);
        if (tech.Success && tech.Index > 0)
        {
            string candidatePrefix = working[..tech.Index].Trim();
            if (!string.IsNullOrWhiteSpace(candidatePrefix))
                working = candidatePrefix;
        }

        // 3. If no bracketed year yet, look for a trailing or embedded release year preceded by a title.
        if (year is null)
        {
            MatchCollection years = StandaloneYearRegex.Matches(working);
            for (int i = years.Count - 1; i >= 0; i--)
            {
                Match m = years[i];
                if (int.TryParse(m.Groups[1].Value, out int y) && y >= 1900 && y <= currentMaxYear)
                {
                    string before = working[..m.Index].Trim(' ', '.', '_', '-', '[', '(', '{');
                    if (!string.IsNullOrWhiteSpace(before))
                    {
                        year = y;
                        working = working[..m.Index];
                        break;
                    }
                }
            }
        }

        // 4. Clean separators and trailing release group tags.
        working = EmptyBracketsRegex.Replace(working, " ");
        working = working.Replace('.', ' ').Replace('_', ' ');
        working = Regex.Replace(working, @"\s+", " ").Trim(' ', '-', '·', '—', '[', ']', '(', ')', '（', '）', '【', '】');
        working = TrailingReleaseGroupRegex.Replace(working, string.Empty).Trim(' ', '-', '·');

        (string queryTitle, string? altEnglish) = SplitBilingualTitle(working);
        return new(queryTitle, altEnglish, year, explicitDoubanId);
    }

    private static (string QueryTitle, string? AlternateEnglish) SplitBilingualTitle(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (string.Empty, null);

        Match cjkFirst = CjkThenEnglishRegex.Match(text);
        if (cjkFirst.Success)
        {
            string cjk = cjkFirst.Groups[1].Value.Trim(' ', '《', '》', '-');
            string eng = cjkFirst.Groups[2].Value.Trim(' ', '-');
            if (cjk.Length >= 2) return (cjk, eng.Length >= 2 ? eng : null);
        }

        Match engFirst = EnglishThenCjkRegex.Match(text);
        if (engFirst.Success)
        {
            string eng = engFirst.Groups[1].Value.Trim(' ', '-');
            string cjk = engFirst.Groups[2].Value.Trim(' ', '《', '》', '-');
            if (cjk.Length >= 2) return (cjk, eng.Length >= 2 ? eng : null);
        }

        bool hasCjk = text.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF);
        bool hasLatin = text.Any(ch => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'));
        return (text, !hasCjk && hasLatin ? text : null);
    }
}

public sealed class DoubanMovieProvider(HttpMessageHandler? testHandler = null)
{
    public const string ProviderName = "Douban";
    public const string DefaultReferer = "https://movie.douban.com/";
    private const string DesktopUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string MobileUserAgent = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";
    private const int DefaultTimeoutSeconds = 20;
    private const int MaxCastCount = 12;
    private const int MaxPreviewStillCount = 5;
    private static readonly TimeSpan PoliteRequestInterval = TimeSpan.FromMilliseconds(1200);
    private static readonly SemaphoreSlim RateLimitGate = new(1, 1);
    private static DateTimeOffset lastRequestUtc = DateTimeOffset.MinValue;

    private static readonly Regex IsoDateRegex = new(@"(\d{4}-\d{2}-\d{2})", RegexOptions.Compiled);
    private static readonly Regex DurationMinutesRegex = new(@"(\d{1,4})\s*(?:分钟|min)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<IReadOnlyList<MetadataSearchResult>> SearchMoviesAsync(
        string query,
        string? alternateEnglishTitle,
        int? year,
        ProviderNetworkSettingsDto network,
        CancellationToken cancellationToken)
    {
        string primary = (query ?? string.Empty).Trim();
        string? secondary = string.IsNullOrWhiteSpace(alternateEnglishTitle)
            || alternateEnglishTitle.Trim().Equals(primary, StringComparison.OrdinalIgnoreCase)
            ? null
            : alternateEnglishTitle.Trim();

        if (string.IsNullOrWhiteSpace(primary) && string.IsNullOrWhiteSpace(secondary))
            return [];

        using HttpClient client = CreateDirectClient();
        List<MetadataSearchResult> results = await SearchOneTermAsync(client, primary, year, cancellationToken);
        if (results.Count == 0 && secondary is not null)
            results = await SearchOneTermAsync(client, secondary, year, cancellationToken);
        return results;
    }

    public async Task<ProviderMetadata?> FetchMovieDetailAsync(
        string doubanId,
        ProviderNetworkSettingsDto network,
        CancellationToken cancellationToken)
    {
        string id = (doubanId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(id) || !id.All(char.IsDigit))
            return null;

        using HttpClient client = CreateDirectClient();
        string mobileReferer = $"https://m.douban.com/movie/subject/{id}/";
        string detailUrl = $"https://m.douban.com/rexxar/api/v2/movie/{id}";
        using JsonDocument? detailDoc = await GetJsonAsync(client, detailUrl, MobileUserAgent, mobileReferer, cancellationToken, notFoundAsNull: true);
        if (detailDoc is null) return null;

        JsonElement root = detailDoc.RootElement;
        string rawJson = root.GetRawText();
        string? title = ReadString(root, "title");
        string? originalTitle = ReadString(root, "original_title");
        if (string.Equals(title, originalTitle, StringComparison.OrdinalIgnoreCase))
            originalTitle = null;
        string? intro = ReadString(root, "intro");
        string? yearText = ReadString(root, "year");
        string? releaseDate = ExtractReleaseDate(root, yearText);
        int? durationSeconds = ExtractDurationSeconds(root);
        decimal? rating = ExtractRating(root);
        List<string> genres = ReadStringArray(root, "genres");
        string? country = ReadStringArray(root, "countries").FirstOrDefault();

        string? director = null;
        if (root.TryGetProperty("directors", out JsonElement dirEl) && dirEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement d in dirEl.EnumerateArray())
            {
                string? name = ReadString(d, "name");
                if (!string.IsNullOrWhiteSpace(name)) { director = name; break; }
            }
        }

        var fallbackActorNames = new List<string>();
        if (root.TryGetProperty("actors", out JsonElement actEl) && actEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement a in actEl.EnumerateArray())
            {
                if (fallbackActorNames.Count >= MaxCastCount) break;
                string? name = ReadString(a, "name");
                if (!string.IsNullOrWhiteSpace(name) && !fallbackActorNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    fallbackActorNames.Add(name);
            }
        }

        var imagesList = new List<MetadataImage>();
        var fallbackImages = new List<MetadataImage>();
        string? rawPoster = ReadNestedString(root, "pic", "large")
            ?? ReadString(root, "cover_url")
            ?? ReadNestedString(root, "pic", "normal");
        if (!string.IsNullOrWhiteSpace(rawPoster))
        {
            string hdPoster = UpgradeDoubanPosterUrl(rawPoster);
            imagesList.Add(new MetadataImage("Poster", hdPoster, ProviderName));
            if (!string.Equals(hdPoster, rawPoster, StringComparison.Ordinal))
                fallbackImages.Add(new MetadataImage("Poster", rawPoster, ProviderName));
        }

        // Best-effort credits: gives top cast + high-res celebrity avatars.
        var actorNames = new List<string>();
        var actorImages = new List<ActorImageMetadata>();
        try
        {
            string creditsUrl = $"https://m.douban.com/rexxar/api/v2/movie/{id}/credits";
            using JsonDocument? creditsDoc = await GetJsonAsync(client, creditsUrl, MobileUserAgent, mobileReferer, cancellationToken, notFoundAsNull: true);
            if (creditsDoc is not null
                && creditsDoc.RootElement.TryGetProperty("items", out JsonElement itemsEl)
                && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement person in itemsEl.EnumerateArray())
                {
                    string? category = ReadString(person, "category");
                    string? name = ReadString(person, "name");
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    if (string.IsNullOrWhiteSpace(director)
                        && (string.Equals(category, "导演", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(category, "Director", StringComparison.OrdinalIgnoreCase)))
                    {
                        director = name;
                        continue;
                    }

                    bool isActor = string.Equals(category, "演员", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(category, "配音", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(category, "Actor", StringComparison.OrdinalIgnoreCase);
                    if (!isActor || actorNames.Count >= MaxCastCount) continue;
                    if (actorNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    actorNames.Add(name);

                    string? avatarUrl = ReadNestedString(person, "avatar", "large")
                        ?? ReadNestedString(person, "avatar", "normal")
                        ?? ReadString(person, "cover_url");
                    if (!string.IsNullOrWhiteSpace(avatarUrl) && !IsDefaultDoubanAvatar(avatarUrl))
                        actorImages.Add(new ActorImageMetadata(name, avatarUrl, ProviderName));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { /* Credits enrichment is best-effort. */ }

        if (actorNames.Count == 0 && fallbackActorNames.Count > 0)
            actorNames.AddRange(fallbackActorNames);

        // Best-effort movie stills: first as Fanart, remaining up to 5 as Preview.
        try
        {
            string photosUrl = $"https://m.douban.com/rexxar/api/v2/movie/{id}/photos?count={MaxPreviewStillCount + 1}";
            using JsonDocument? photosDoc = await GetJsonAsync(client, photosUrl, MobileUserAgent, mobileReferer, cancellationToken, notFoundAsNull: true);
            if (photosDoc is not null
                && photosDoc.RootElement.TryGetProperty("photos", out JsonElement photosEl)
                && photosEl.ValueKind == JsonValueKind.Array)
            {
                bool hasFanart = false;
                int previewCount = 0;
                foreach (JsonElement photo in photosEl.EnumerateArray())
                {
                    string? stillUrl = null;
                    if (photo.TryGetProperty("image", out JsonElement imgObj) && imgObj.ValueKind == JsonValueKind.Object)
                    {
                        stillUrl = ReadNestedString(imgObj, "large", "url")
                            ?? ReadNestedString(imgObj, "normal", "url");
                    }
                    if (string.IsNullOrWhiteSpace(stillUrl)) continue;
                    if (!hasFanart)
                    {
                        imagesList.Add(new MetadataImage("Fanart", stillUrl, ProviderName));
                        hasFanart = true;
                    }
                    else if (previewCount < MaxPreviewStillCount)
                    {
                        imagesList.Add(new MetadataImage("Preview", stillUrl, ProviderName));
                        previewCount++;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { /* Stills enrichment is best-effort. */ }

        return ProviderMetadataEvidence.Attach(new ProviderMetadata(
            Provider: ProviderName,
            ExternalId: id,
            Code: string.Empty,
            Title: title ?? originalTitle,
            Description: intro,
            Director: director,
            Studio: null,
            Publisher: null,
            Series: null,
            DurationSeconds: durationSeconds,
            ReleaseDate: releaseDate,
            WebUrl: $"https://movie.douban.com/subject/{id}/",
            Genres: genres,
            Actors: actorNames,
            Images: imagesList,
            Rating: rating,
            OriginalTitle: originalTitle,
            Country: country,
            ActorImages: actorImages,
            FallbackImages: fallbackImages.Count > 0 ? fallbackImages : null), ProviderName, rawJson, 0.95);
    }

    private async Task<List<MetadataSearchResult>> SearchOneTermAsync(
        HttpClient client,
        string term,
        int? year,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(term)) return [];

        List<MetadataSearchResult> suggestResults = [];
        try
        {
            string suggestUrl = $"https://movie.douban.com/j/subject_suggest?q={Uri.EscapeDataString(term)}";
            using JsonDocument? doc = await GetJsonAsync(client, suggestUrl, DesktopUserAgent, DefaultReferer, cancellationToken, notFoundAsNull: true);
            if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    string? type = ReadString(item, "type");
                    if (string.Equals(type, "celebrity", StringComparison.OrdinalIgnoreCase)) continue;
                    string? id = ReadString(item, "id");
                    if (string.IsNullOrWhiteSpace(id) || !id.All(char.IsDigit)) continue;
                    string? title = ReadString(item, "title");
                    string? subTitle = ReadString(item, "sub_title");
                    string? itemYear = ReadString(item, "year");
                    string? img = ReadString(item, "img");
                    string displayTitle = !string.IsNullOrWhiteSpace(title)
                        && !string.IsNullOrWhiteSpace(subTitle)
                        && !title.Equals(subTitle, StringComparison.OrdinalIgnoreCase)
                        ? $"{title} ({subTitle})"
                        : (title ?? subTitle ?? $"豆瓣 #{id}");
                    string codeLabel = !string.IsNullOrWhiteSpace(itemYear) ? $"豆瓣 #{id} · {itemYear}" : $"豆瓣 #{id}";
                    suggestResults.Add(new MetadataSearchResult(
                        Provider: ProviderName,
                        ExternalId: id,
                        Code: codeLabel,
                        Title: displayTitle,
                        ReleaseDate: itemYear,
                        CoverUrl: img,
                        Source: ProviderName));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            // Fall through to Rexxar mobile search below.
        }

        if (suggestResults.Count > 0)
            return SortByYearPreference(suggestResults, year);

        // Secondary Douban endpoint: mobile Rexxar movie search.
        string rexxarUrl = $"https://m.douban.com/rexxar/api/v2/search/subjects?type=movie&q={Uri.EscapeDataString(term)}";
        using JsonDocument? rexxarDoc = await GetJsonAsync(client, rexxarUrl, MobileUserAgent, "https://m.douban.com/search/", cancellationToken, notFoundAsNull: true);
        var rexxarResults = new List<MetadataSearchResult>();
        if (rexxarDoc is not null
            && rexxarDoc.RootElement.TryGetProperty("subjects", out JsonElement subjectsEl)
            && subjectsEl.ValueKind == JsonValueKind.Object
            && subjectsEl.TryGetProperty("items", out JsonElement itemsEl)
            && itemsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement wrapper in itemsEl.EnumerateArray())
            {
                if (!wrapper.TryGetProperty("target", out JsonElement target) || target.ValueKind != JsonValueKind.Object)
                    continue;
                string? targetType = ReadString(wrapper, "target_type");
                if (!string.IsNullOrWhiteSpace(targetType)
                    && !targetType.Equals("movie", StringComparison.OrdinalIgnoreCase)
                    && !targetType.Equals("tv", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? id = ReadString(target, "id") ?? ReadString(wrapper, "target_id");
                if (string.IsNullOrWhiteSpace(id) || !id.All(char.IsDigit)) continue;
                string? title = ReadString(target, "title");
                string? itemYear = ReadString(target, "year");
                string? coverUrl = ReadString(target, "cover_url");
                string codeLabel = !string.IsNullOrWhiteSpace(itemYear) ? $"豆瓣 #{id} · {itemYear}" : $"豆瓣 #{id}";
                rexxarResults.Add(new MetadataSearchResult(
                    Provider: ProviderName,
                    ExternalId: id,
                    Code: codeLabel,
                    Title: title ?? $"豆瓣 #{id}",
                    ReleaseDate: itemYear,
                    CoverUrl: coverUrl,
                    Source: ProviderName));
                if (rexxarResults.Count >= 12) break;
            }
        }
        return SortByYearPreference(rexxarResults, year);
    }

    private static List<MetadataSearchResult> SortByYearPreference(List<MetadataSearchResult> list, int? year)
    {
        if (!year.HasValue || list.Count <= 1) return list;
        string targetYear = year.Value.ToString(CultureInfo.InvariantCulture);
        return list
            .OrderByDescending(item => item.ReleaseDate is not null && item.ReleaseDate.StartsWith(targetYear, StringComparison.Ordinal))
            .ToList();
    }

    private HttpClient CreateDirectClient()
    {
        HttpClient client = testHandler is not null
            ? new HttpClient(testHandler, disposeHandler: false)
            : ProviderHttpClients.Create(DefaultTimeoutSeconds, new ProviderNetworkSettingsDto("Direct", ""));
        client.Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds);
        return client;
    }

    private async Task<JsonDocument?> GetJsonAsync(
        HttpClient client,
        string url,
        string userAgent,
        string referer,
        CancellationToken cancellationToken,
        bool notFoundAsNull = false)
    {
        if (testHandler is null)
        {
            await RateLimitGate.WaitAsync(cancellationToken);
            try
            {
                TimeSpan elapsed = DateTimeOffset.UtcNow - lastRequestUtc;
                if (elapsed < PoliteRequestInterval)
                    await Task.Delay(PoliteRequestInterval - elapsed, cancellationToken);
                lastRequestUtc = DateTimeOffset.UtcNow;
            }
            finally
            {
                RateLimitGate.Release();
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.TryParseAdd(userAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Referrer = new Uri(referer);
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");

        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound && notFoundAsNull) return null;
        if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
            throw new HttpRequestException($"豆瓣接口触发访问频控（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"豆瓣请求失败：HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static string UpgradeDoubanPosterUrl(string url) =>
        url.Replace("/s_ratio_poster/", "/l_ratio_poster/", StringComparison.OrdinalIgnoreCase)
           .Replace("/m_ratio_poster/", "/l_ratio_poster/", StringComparison.OrdinalIgnoreCase);

    private static bool IsDefaultDoubanAvatar(string url) =>
        url.Contains("celebrity-default", StringComparison.OrdinalIgnoreCase)
        || url.Contains("user_normal", StringComparison.OrdinalIgnoreCase)
        || url.Contains("default-medium", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractReleaseDate(JsonElement root, string? yearFallback)
    {
        if (root.TryGetProperty("pubdate", out JsonElement pubEl) && pubEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in pubEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String) continue;
                string? raw = entry.GetString();
                if (string.IsNullOrWhiteSpace(raw)) continue;
                Match m = IsoDateRegex.Match(raw);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        return !string.IsNullOrWhiteSpace(yearFallback) ? yearFallback : null;
    }

    private static int? ExtractDurationSeconds(JsonElement root)
    {
        if (root.TryGetProperty("durations", out JsonElement durEl) && durEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in durEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String) continue;
                string? raw = entry.GetString();
                if (string.IsNullOrWhiteSpace(raw)) continue;
                Match m = DurationMinutesRegex.Match(raw);
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins) && mins > 0)
                    return mins * 60;
            }
        }
        return null;
    }

    private static decimal? ExtractRating(JsonElement root)
    {
        if (root.TryGetProperty("rating", out JsonElement ratingObj)
            && ratingObj.ValueKind == JsonValueKind.Object
            && ratingObj.TryGetProperty("value", out JsonElement valEl)
            && valEl.ValueKind == JsonValueKind.Number
            && valEl.TryGetDecimal(out decimal val)
            && val is > 0m and <= 10m)
        {
            return Math.Round(val, 1, MidpointRounding.AwayFromZero);
        }
        return null;
    }

    private static List<string> ReadStringArray(JsonElement root, string prop)
    {
        var list = new List<string>();
        if (!root.TryGetProperty(prop, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            string? value = item.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(value) && !list.Contains(value, StringComparer.OrdinalIgnoreCase))
                list.Add(value);
        }
        return list;
    }

    private static string? ReadNestedString(JsonElement root, string objProp, string childProp) =>
        root.TryGetProperty(objProp, out JsonElement obj) && obj.ValueKind == JsonValueKind.Object
            ? ReadString(obj, childProp)
            : null;

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(val.GetString()) ? null : val.GetString()!.Trim())
            : null;
}

public sealed class AppleItunesMovieProvider(IHttpClientFactory? clients = null, HttpMessageHandler? testHandler = null)
{
    public const string ProviderName = "iTunes";
    private const int DefaultTimeoutSeconds = 20;

    public async Task<IReadOnlyList<MetadataSearchResult>> SearchMoviesAsync(
        string query,
        string? alternateEnglishTitle,
        int? year,
        ProviderNetworkSettingsDto network,
        CancellationToken cancellationToken)
    {
        // Apple iTunes Store US matches English movie titles far better; fall back to primary query if needed.
        var terms = new List<string>();
        if (!string.IsNullOrWhiteSpace(alternateEnglishTitle))
            terms.Add(alternateEnglishTitle.Trim());
        if (!string.IsNullOrWhiteSpace(query)
            && !terms.Contains(query.Trim(), StringComparer.OrdinalIgnoreCase))
            terms.Add(query.Trim());

        if (terms.Count == 0) return [];

        using HttpClient client = CreateClient(network);
        foreach (string term in terms)
        {
            // Note: Omit `media=movie` (Apple deprecated that filter on search API) and filter `kind == "feature-movie"`.
            string url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&country=us&limit=15";
            using JsonDocument? doc = await GetJsonAsync(client, url, cancellationToken);
            if (doc is null
                || !doc.RootElement.TryGetProperty("results", out JsonElement resultsEl)
                || resultsEl.ValueKind != JsonValueKind.Array)
                continue;

            var hits = new List<MetadataSearchResult>();
            foreach (JsonElement item in resultsEl.EnumerateArray())
            {
                if (!string.Equals(ReadString(item, "kind"), "feature-movie", StringComparison.OrdinalIgnoreCase))
                    continue;
                long trackId = ReadLong(item, "trackId") ?? 0;
                if (trackId <= 0) continue;
                string? title = ReadString(item, "trackName");
                if (string.IsNullOrWhiteSpace(title)) continue;
                string? releaseDate = NormalizeIsoDate(ReadString(item, "releaseDate"));
                string? releaseYear = releaseDate is { Length: >= 4 } ? releaseDate[..4] : null;
                string? artwork = UpgradeItunesArtwork(ReadString(item, "artworkUrl100"));
                string codeLabel = !string.IsNullOrWhiteSpace(releaseYear)
                    ? $"iTunes #{trackId} · {releaseYear}"
                    : $"iTunes #{trackId}";
                hits.Add(new MetadataSearchResult(
                    Provider: ProviderName,
                    ExternalId: trackId.ToString(CultureInfo.InvariantCulture),
                    Code: codeLabel,
                    Title: title,
                    ReleaseDate: releaseDate,
                    CoverUrl: artwork,
                    Source: ProviderName));
                if (hits.Count >= 10) break;
            }
            if (hits.Count > 0)
            {
                if (year.HasValue)
                {
                    string targetYear = year.Value.ToString(CultureInfo.InvariantCulture);
                    hits = hits
                        .OrderByDescending(x => x.ReleaseDate is not null && x.ReleaseDate.StartsWith(targetYear, StringComparison.Ordinal))
                        .ToList();
                }
                return hits;
            }
        }
        return [];
    }

    public async Task<ProviderMetadata?> FetchMovieDetailAsync(
        string trackId,
        ProviderNetworkSettingsDto network,
        CancellationToken cancellationToken)
    {
        string id = (trackId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(id) || !id.All(char.IsDigit))
            return null;

        using HttpClient client = CreateClient(network);
        string url = $"https://itunes.apple.com/lookup?id={Uri.EscapeDataString(id)}&country=us";
        using JsonDocument? doc = await GetJsonAsync(client, url, cancellationToken);
        if (doc is null
            || !doc.RootElement.TryGetProperty("results", out JsonElement resultsEl)
            || resultsEl.ValueKind != JsonValueKind.Array)
            return null;

        JsonElement? matched = null;
        foreach (JsonElement item in resultsEl.EnumerateArray())
        {
            if (string.Equals(ReadString(item, "kind"), "feature-movie", StringComparison.OrdinalIgnoreCase))
            {
                matched = item;
                break;
            }
            matched ??= item;
        }
        if (matched is null) return null;

        JsonElement root = matched.Value;
        string rawJson = root.GetRawText();
        string? title = ReadString(root, "trackName");
        string? description = ReadString(root, "longDescription") ?? ReadString(root, "shortDescription");
        string? director = ReadString(root, "artistName");
        string? genre = ReadString(root, "primaryGenreName");
        string? releaseDate = NormalizeIsoDate(ReadString(root, "releaseDate"));
        long? durationMs = ReadLong(root, "trackTimeMillis");
        int? durationSeconds = durationMs is > 0 ? (int)(durationMs.Value / 1000L) : null;
        string? country = ReadString(root, "country");
        string? webUrl = ReadString(root, "trackViewUrl");
        string? artwork = UpgradeItunesArtwork(ReadString(root, "artworkUrl100"));

        var genres = new List<string>();
        if (!string.IsNullOrWhiteSpace(genre)) genres.Add(genre);

        var images = new List<MetadataImage>();
        if (!string.IsNullOrWhiteSpace(artwork))
            images.Add(new MetadataImage("Poster", artwork, ProviderName));

        return ProviderMetadataEvidence.Attach(new ProviderMetadata(
            Provider: ProviderName,
            ExternalId: id,
            Code: string.Empty,
            Title: title,
            Description: description,
            Director: director,
            Studio: null,
            Publisher: null,
            Series: null,
            DurationSeconds: durationSeconds,
            ReleaseDate: releaseDate,
            WebUrl: webUrl,
            Genres: genres,
            Actors: [],
            Images: images,
            Rating: null,
            OriginalTitle: title,
            Country: country,
            ActorImages: null), ProviderName, rawJson, 0.85);
    }

    private HttpClient CreateClient(ProviderNetworkSettingsDto network)
    {
        HttpClient client;
        if (testHandler is not null)
        {
            client = new HttpClient(testHandler, disposeHandler: false);
        }
        else
        {
            ProviderNetworkSettingsDto effectiveNetwork = ProviderHttpClients.ForEndpoint("https://itunes.apple.com", network);
            client = clients is not null && effectiveNetwork.ProxyMode.Equals("System", StringComparison.OrdinalIgnoreCase)
                ? clients.CreateClient("iTunes")
                : ProviderHttpClients.Create(DefaultTimeoutSeconds, effectiveNetwork);
        }
        client.Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds);
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LocalMediaManager", ProductVersion.Current));
        return client;
    }

    private static async Task<JsonDocument?> GetJsonAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Apple iTunes 请求失败：HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static string? UpgradeItunesArtwork(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        return url.Replace("100x100bb", "600x900bb", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeIsoDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Length >= 10 ? value[..10] : value;
    }

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(val.GetString()) ? null : val.GetString()!.Trim())
            : null;

    private static long? ReadLong(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement val) && val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long v)
            ? v
            : null;
}

public sealed class CinemaMetadataService(
    DoubanMovieProvider douban,
    AppleItunesMovieProvider itunes)
{
    public async Task<(IReadOnlyList<MetadataSearchResult> Candidates, IReadOnlyList<string> Warnings)> SearchCandidatesAsync(
        string query,
        string? alternateEnglishTitle,
        int? year,
        string? preferredSource,
        ProviderNetworkSettingsDto network,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        bool onlyItunes = string.Equals(preferredSource, AppleItunesMovieProvider.ProviderName, StringComparison.OrdinalIgnoreCase);
        bool onlyDouban = string.Equals(preferredSource, DoubanMovieProvider.ProviderName, StringComparison.OrdinalIgnoreCase);

        if (onlyItunes)
        {
            IReadOnlyList<MetadataSearchResult> itunesOnly = await itunes.SearchMoviesAsync(query, alternateEnglishTitle, year, network, cancellationToken);
            return (itunesOnly, warnings);
        }

        IReadOnlyList<MetadataSearchResult> doubanHits = [];
        try
        {
            doubanHits = await douban.SearchMoviesAsync(query, alternateEnglishTitle, year, network, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            warnings.Add($"豆瓣搜索暂时不可用（{error.Message}）{(onlyDouban ? "。" : "，已自动切换到 Apple iTunes 兜底。")}");
        }

        if (onlyDouban || doubanHits.Count > 0)
            return (doubanHits, warnings);

        try
        {
            IReadOnlyList<MetadataSearchResult> itunesHits = await itunes.SearchMoviesAsync(query, alternateEnglishTitle, year, network, cancellationToken);
            if (itunesHits.Count > 0 && warnings.Count == 0)
                warnings.Add("豆瓣未命中匹配结果，已自动使用 Apple iTunes 兜底。");
            return (itunesHits, warnings);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            warnings.Add($"Apple iTunes 兜底搜索失败：{error.Message}");
            return ([], warnings);
        }
    }

    public Task<ProviderMetadata?> FetchDetailAsync(
        string source,
        string externalId,
        ProviderNetworkSettingsDto network,
        CancellationToken cancellationToken)
    {
        if (string.Equals(source, AppleItunesMovieProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
            return itunes.FetchMovieDetailAsync(externalId, network, cancellationToken);
        return douban.FetchMovieDetailAsync(externalId, network, cancellationToken);
    }

    public async Task<ProviderMetadata?> AutoResolveAndFetchAsync(
        string query,
        string? alternateEnglishTitle,
        int? year,
        string? explicitDoubanId,
        ProviderNetworkSettingsDto network,
        Func<string, CancellationToken, Task>? logInfo,
        Func<string, CancellationToken, Task>? logWarn,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(explicitDoubanId))
        {
            if (logInfo is not null)
                await logInfo($"从文件名/目录识别到显式豆瓣 ID：{explicitDoubanId}", cancellationToken);
            ProviderMetadata? explicitDetail = await douban.FetchMovieDetailAsync(explicitDoubanId, network, cancellationToken);
            if (explicitDetail is not null) return explicitDetail;
        }

        // 1. Primary: Douban direct (no API key required)
        try
        {
            IReadOnlyList<MetadataSearchResult> doubanMatches = await douban.SearchMoviesAsync(query, alternateEnglishTitle, year, network, cancellationToken);
            if (doubanMatches.Count > 0)
            {
                MetadataSearchResult best = PickBestMatch(doubanMatches, year);
                if (logInfo is not null)
                    await logInfo($"豆瓣匹配到电影：{best.Title}（ID={best.ExternalId}，年份={best.ReleaseDate ?? "未知"}）", cancellationToken);
                ProviderMetadata? detail = await douban.FetchMovieDetailAsync(best.ExternalId, network, cancellationToken);
                if (detail is not null) return detail;
            }
            else if (logWarn is not null)
            {
                await logWarn($"豆瓣未找到「{query}」，自动切换 Apple iTunes 兜底检索。", cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            if (logWarn is not null)
                await logWarn($"豆瓣直连暂时不可用（{error.Message}），自动切换 Apple iTunes 兜底。", cancellationToken);
        }

        // 2. Fallback: Apple iTunes Store (no API key required)
        IReadOnlyList<MetadataSearchResult> itunesMatches = await itunes.SearchMoviesAsync(query, alternateEnglishTitle, year, network, cancellationToken);
        if (itunesMatches.Count == 0) return null;
        MetadataSearchResult bestItunes = PickBestMatch(itunesMatches, year);
        if (logInfo is not null)
            await logInfo($"Apple iTunes 兜底匹配到电影：{bestItunes.Title}（ID={bestItunes.ExternalId}，上映={bestItunes.ReleaseDate ?? "未知"}）", cancellationToken);
        return await itunes.FetchMovieDetailAsync(bestItunes.ExternalId, network, cancellationToken);
    }

    private static MetadataSearchResult PickBestMatch(IReadOnlyList<MetadataSearchResult> matches, int? year)
    {
        if (!year.HasValue) return matches[0];
        string targetYear = year.Value.ToString(CultureInfo.InvariantCulture);
        return matches.FirstOrDefault(item => item.ReleaseDate is not null && item.ReleaseDate.StartsWith(targetYear, StringComparison.Ordinal))
            ?? matches[0];
    }
}
