using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public sealed record FilenameSuffixBackfillResult(
    int CheckedMovies,
    int UpdatedMovies,
    int TagsAdded,
    int MergedDuplicateCategories,
    string Message);

public sealed record UpgradeTagReconciliationResult(
    int CleanedIssue59,
    int RestoredSubtitles,
    int CleanedLegacyCensored);

public sealed record FileEditionInfo(
    string? EditionLabel,
    int PriorityRank,
    bool IsUncensored,
    bool IsCracked,
    bool HasSubtitle,
    bool IsCensored);

public sealed class FilenameSuffixTagService
{
    public const string SubtitleTag = "字幕";
    public const string SubtitleCategory = "其他";
    public const string UncensoredTag = "无码";
    public const string UncensoredCategory = "马赛克";
    public const string CrackedTag = "AI-破解";
    public const string CrackedCategory = "马赛克";
    public const string CensoredTag = "有码";
    public const string CensoredCategory = "马赛克";
    internal const string Issue59CleanupDoneKey = "tagBackfill.issue59GenreCleanupDone.v1";
    internal const string V375UpgradeReconcileDoneKey = "tagBackfill.v375SubtitleHealAndCensoredCleanupDone.v1";
    internal const string V375CommercialCensoredReconcileDoneKey = "tagBackfill.v375CommercialCensoredReconcileDone.v1";

    internal static readonly string[] SubtitleCustomTagNormalizedNames =
        ["字幕", "中字", "中文字幕", "中文", "简中", "繁中", "subtitle", "sub"];

    internal static readonly string SubtitleCustomTagSqlInList =
        string.Join(",", SubtitleCustomTagNormalizedNames.Select(name => $"'{name}'"));

    internal static bool IsSubtitleCustomTag(string? tagName) =>
        (tagName?.Trim().ToLowerInvariant() ?? string.Empty) is "字幕" or "中字" or "中文字幕" or "中文" or "简中" or "繁中" or "subtitle" or "sub";

    internal static bool IsUncensoredCustomTag(string? tagName) =>
        (tagName?.Trim().ToLowerInvariant() ?? string.Empty) is "无码" or "無碼" or "无码流出" or "無碼流出" or "原片无码" or "原片無碼" or "无修正" or "無修正" or "步兵" or "uncensored";

    internal static bool IsCrackedCustomTag(string? tagName) =>
        (tagName?.Trim().ToLowerInvariant() ?? string.Empty) is "ai-破解" or "ai破解" or "破解" or "无码破解" or "無碼破解" or "破解无码" or "破解無碼" or "去码" or "去碼" or "cracked" or "restored" or "ai-restored" or "ai restored";

    internal static bool IsCensoredCustomTag(string? tagName) =>
        (tagName?.Trim().ToLowerInvariant() ?? string.Empty) is "有码" or "有碼" or "骑兵" or "騎兵" or "censored";

    internal static bool IsEditionOrSubtitleCustomTag(string? tagName) =>
        IsSubtitleCustomTag(tagName) || IsUncensoredCustomTag(tagName) || IsCrackedCustomTag(tagName) || IsCensoredCustomTag(tagName);

    internal static bool HasFileLevelSubtitleIndicator(string? filePathOrName, string? parentFolderName = null) =>
        DetectFileEditionCore(
            filePathOrName,
            parentFolderName,
            isStandardScraped: false,
            movieCode: null,
            genres: null,
            checkSidecarSubtitles: false,
            sidecarScanCache: null,
            normalizedLibraryRoots: null,
            customTags: null).HasSubtitle;

    private static readonly HashSet<string> RatingTagNames = new(
        ["五星", "四星", "三星", "二星", "一星"],
        StringComparer.Ordinal);

    private static readonly HashSet<string> StatusBadgeTagNames = new(
        ["已收藏", "我的收藏", "新加入"],
        StringComparer.Ordinal);

    // Strip compound "cracked uncensored" / "de-mosaic" phrases before testing native uncensored keywords
    // so AI-cracked files ("无码破解", "去码", "_restored") are never misclassified as native uncensored ("无码").
    private static readonly Regex StripCrackedPhrasesBeforeUncensoredPattern = new(
        @"(?:AI[-_. ]?破解|无码破解|無碼破解|破解无码|破解無碼|去码|去碼|AI[-_. ]?RESTORED)|(?<![A-Z0-9])(?:CRACKED|HACKED|DECODED|RESTORED)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex GlobalCrackedPattern = new(
        @"(?:AI[-_. ]?破解|无码破解|無碼破解|破解无码|破解無碼|破解|去码|去碼|AI[-_. ]?RESTORED)|(?<![A-Z0-9])(?:CRACKED|HACKED|DECODED|RESTORED)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex GlobalSubtitlePattern = new(
        @"(?:中文字幕|中字|简中|繁中|硬字幕|内封字幕|外挂字幕)|(?<![A-Z0-9])(?:SUBBED|CHINESE[-_. ]?SUB)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    // Native uncensored / leaked uncensored (never matches 去码/破解 phrases).
    private static readonly Regex GlobalUncensoredPattern = new(
        @"(?:原片无码|原片無碼|无码流出|無碼流出|无码|無碼|无修正|無修正|流出|步兵)|(?<![A-Z0-9])(?:UNCENSORED|UNCUT|LEAKED|DECENSORED)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex GlobalCensoredPattern = new(
        @"(?:有码|有碼|骑兵|騎兵)|(?<![A-Z0-9])(?:CENSORED)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex IntrinsicUncensoredCodePattern = new(
        @"(?<![A-Z0-9])(?:FC2[-_. ]*(?:PPV)?[-_. ]*\d+|1PONDO|CARIB(?:BEANCOM)?|TOKYO[-_. ]?HOT|HEYZO|10MUSUME|PACOPACOMAMA|MESUBUTA|GACHINCO|H4610|H0930|C0930|1000GIRI|KIN8)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    // High-confidence Japanese commercial censored studios / makers & code prefixes (single source of truth).
    // Unknown / indie studios, Western / domestic releases, and Local / Folder / Cinema libraries stay untagged (false).
    private static readonly HashSet<string> CommercialCensoredCodePrefixes = new(
        [
            // S1 NO.1 STYLE
            "SSIS", "SSNI", "SONE", "SNIS", "SOE",
            // IdeaPocket
            "IPX", "IPZZ", "IPZ", "IPTD", "IPSD", "IPIT",
            // MOODYZ
            "MIDV", "MIDE", "MIRD", "MIAA", "MIAB", "MIAD", "MIMK", "MIFD", "MIZD", "MIGD", "MIXS",
            // Madonna
            "JUQ", "JUL", "JUY", "JUX", "JUR", "JUSD", "ROE", "JUC",
            // Prestige
            "ABP", "ABW", "ABPF", "ABS", "ABF", "BGN", "CHN", "EDD", "EHM", "MGT", "SGA", "TRE",
            // SOD / SOD Create
            "STARS", "START", "SDDE", "SDNM", "SDJS", "SDAB", "SDMM", "SDMF", "SDMU", "SDMT", "KMHRS", "MSFH", "SILK",
            // Attackers
            "ATID", "ADN", "SHKD", "RBD", "RBK", "SSPD",
            // Faleno / DAHLIA
            "FSDSS", "FNS", "DLDSS", "FLNS", "MFL",
            // E-BODY
            "EBOD", "EBWH", "EYAN",
            // kawaii*
            "CAWD", "KAWD", "KWBD",
            // Fitch
            "JUFE", "JUFN", "JUFD",
            // PREMIUM
            "PRED", "PPPD", "PPPE", "PJD", "PGD", "PRTD",
            // Wanz Factory
            "WAAA", "WANZ",
            // Honnaka (本中)
            "HMN", "HNDS", "HND",
            // DAS (ダスッ！)
            "DASD", "DASS",
            // ROOKIE / OPPAI / Tameike Goro (溜池ゴロー) / Muku (無垢)
            "RKI", "PPBD", "MEYD", "MUDR",
            // Mousouzoku / KMP / V&R / DANDY / Major DMM commercial labels
            "BLK", "CJOD", "ROYD", "VEC", "VENX", "VENU", "NSFS", "NKKD", "DVAJ", "DVMM",
            "HUNTB", "HUNTC", "HUNTA", "RCTD", "DANDY", "VDD", "GVH", "REAL", "AARM", "ALDN",
            "MOND", "NACR", "NASH", "CEMD", "KUSE", "SQTE", "MXGS", "SABA",
            // Major DMM/FANZA commercial VR lines
            "3DSVR", "DSVR", "VRTM", "SAVR", "SIVR", "KBVR", "KAVR", "IPVR", "JUVR", "MIVR", "PRVR", "FSVR", "WAVR",
        ],
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] CommercialCensoredStudioKeywords =
    [
        "S1 NO.1", "S1", "エスワン",
        "MOODYZ", "ムーディーズ",
        "IDEA POCKET", "IDEAPOCKET", "アイデアポケット",
        "MADONNA", "マドンナ",
        "PRESTIGE", "プレステージ",
        "SOD CREATE", "SODクリエイト", "ソフト・オン・デマンド", "SOD",
        "ATTACKERS", "アタッカーズ",
        "FALENO", "ファレノ", "DAHLIA",
        "E-BODY", "EBODY",
        "KAWAII*", "KAWAII", "カワイイ",
        "FITCH", "フィッチ",
        "PREMIUM", "プレミアム",
        "WANZ FACTORY", "WANZ", "ワンズファクトリー",
        "HONNAKA", "本中", "ホンナカ",
        "DAS!", "ダスッ", "DAS",
        "ROOKIE", "ルーキー",
        "OPPAI", "オッパイ",
        "TAMEIKE GORO", "溜池ゴロー",
        "MOUSOUZOKU", "妄想族",
        "MUKU", "無垢",
        "KMP", "ケイ・エム・プロデュース",
        "DANDY", "NATURAL HIGH", "ROCKET", "MAXING", "MAX-A", "ALICE JAPAN",
    ];

    private static readonly string[] CommercialCensoredSourceKeywords =
    [
        "FANZA", "DMM", "MGSTAGE", "MGS",
    ];

    private static readonly Regex LeadingCommercialCodePrefixPattern = new(
        @"^(?:3DSVR|[A-Z]{2,6})(?=[-_ ]?\d{2,6}(?:$|[^0-9]))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    private static bool MatchesKeywordSafe(string text, string keyword)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(keyword)) return false;
        if (keyword.Length <= 3 && keyword.All(ch => ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9'))) {
            int idx = text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0) {
                bool leftOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
                int end = idx + keyword.Length;
                bool rightOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
                if (leftOk && rightOk) return true;
                idx = text.IndexOf(keyword, idx + 1, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }
        return text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? ExtractCommercialCodePrefix(string? movieCode)
    {
        if (string.IsNullOrWhiteSpace(movieCode)) return null;
        string trimmed = movieCode.Trim().ToUpperInvariant();
        Match m = LeadingCommercialCodePrefixPattern.Match(trimmed);
        return m.Success ? m.Value : null;
    }

    /// <summary>
    /// Single source of truth for high-confidence Japanese commercial censored classification.
    /// Applies ONLY to Standard libraries (never Local / Folder / Cinema / Public) and never overrides
    /// intrinsic uncensored studios (14 built-in codes), filename suffixes, or user manual tags.
    /// </summary>
    public static bool IsHighConfidenceCommercialCensored(
        string? movieCode,
        IEnumerable<string>? studios,
        IEnumerable<string>? externalProviders,
        bool isStandardLibrary,
        bool isScraped)
    {
        if (!isStandardLibrary) return false;

        string code = movieCode?.Trim() ?? string.Empty;
        if (code.Length > 0 && IntrinsicUncensoredCodePattern.IsMatch(code))
            return false;

        // (a) Inherent major Japanese commercial studio code prefix (e.g. SSIS-001, MIDV-123, IPZZ-456)
        string? prefix = ExtractCommercialCodePrefix(code);
        if (!string.IsNullOrWhiteSpace(prefix) && CommercialCensoredCodePrefixes.Contains(prefix))
            return true;

        // (b) Scraped DMM / FANZA / MGS external source or verified major commercial censored studio
        if (!isScraped) return false;

        if (externalProviders is not null) {
            foreach (string provider in externalProviders) {
                if (string.IsNullOrWhiteSpace(provider)) continue;
                if (CommercialCensoredSourceKeywords.Any(k => MatchesKeywordSafe(provider.Trim(), k)))
                    return true;
            }
        }

        if (studios is not null) {
            foreach (string studio in studios) {
                if (string.IsNullOrWhiteSpace(studio)) continue;
                if (CommercialCensoredStudioKeywords.Any(k => MatchesKeywordSafe(studio.Trim(), k)))
                    return true;
            }
        }

        return false;
    }

    // Short ASCII suffix tokens are ONLY checked in the tail AFTER the movie code
    // preventing false positives on prefixes like C-2237 or U-123, and requiring digits
    // before C/U/CH/UC not to be part of an alphanumeric hex/hash token (e.g. "a1b2c3d49c").
    private static readonly Regex TailBothUcPattern = new(
        @"(?:^|(?<=(?:^|[^A-Za-z0-9])\d+)|[-_. \[\]【】()（）+])(?:UC|CU)(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex TailSubtitlePattern = new(
        @"(?:^|(?<=(?:^|[^A-Za-z0-9])\d+)|[-_. \[\]【】()（）+])(?:CH|CHS|CHT|SUB)(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])|(?:(?:^|[-_. \[\]【】()（）+]|(?<=(?:^|[^A-Za-z0-9])\d+))(?<![A-Za-z]\s+)C|[\[\【\(（]C[\]\】\)）])(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])(?!\s*(?:カップ|罩杯|cup(?![A-Za-z])))",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex TailUncensoredPattern = new(
        @"(?:^|(?<=(?:^|[^A-Za-z0-9])\d+)|[-_. \[\]【】()（）+])(?:UN|UNC|LEAK|WM)(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])|(?:(?:^|[-_.+]|(?<=(?:^|[^A-Za-z0-9])\d+))(?<![A-Za-z]\s+)U|[\[\【\(（]U[\]\】\)）])(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])(?!-(?!(?:C|CH|CHS|CHT|SUB|UC|CU|UN|UNC|LEAK|WM|HD|FHD|UHD|SD|4K|2K|8K|VR|AI|CD|PART|DISC|RESTORED|LTX|UMR|PJ)(?=$|[^A-Z0-9]))[A-Za-z]{2,})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex CodecSpanNoisePattern = new(
        @"^(?:c?h\.?26[45]|x26[45]|hevc\d*|av1\d*|mp4\d*|aac\d*|ac3\d*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex TailCodecStripPattern = new(
        @"(?<![A-Z0-9])(?:c?h\.?26[45]|x26[45]|hevc)(?![A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex TailCrackedPattern = new(
        @"(?:^|[-_. \[\]【】()（）+])(?:LTX(?:MAX)?|LXT|UMR|PJ|RESTORED)(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])|(?<=[0-9A-Za-z])LTX(?:MAX)?(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])|(?<=\p{IsCJKUnifiedIdeographs})LTX(?:MAX)?(?=$|[-_. \[\]【】()（）+]|[^A-Z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));

    private static readonly Regex CodeSpanPattern = new(
        @"(?i)(?<![A-Z0-9])(?:FC2[\s._-]*(?:PPV[\s._-]*)?\d{5,9}|(?:\d{2,4})?[A-Z]{2,12}[-_. ]+(?:[A-Z]\d{2,4}|\d{2,12})|(?:\d{2,4})?[A-Z]{2,12}\d{3,6})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    // High-confidence 1:1 objective scraped genre -> existing user custom tag mapping.
    // Never auto-creates new tags, and never touches subjective taste or rating tags.
    internal static readonly IReadOnlyDictionary<string, HashSet<string>> ObjectiveGenreToCustomTagMap =
        new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase) {
            ["白虎"] = new(["白虎", "パイパン", "無毛", "无毛"], StringComparer.OrdinalIgnoreCase),
            ["多人"] = new(["多人", "3P・4P", "3P", "4P", "3P/4P", "乱交", "亂交", "複数プレイ", "ハーレム", "群交"], StringComparer.OrdinalIgnoreCase),
            ["按摩"] = new(["按摩", "マッサージ", "エステ", "オイルマッサージ", "精油按摩", "回春マッサージ"], StringComparer.OrdinalIgnoreCase),
            ["丝袜"] = new(["丝袜", "絲襪", "パンスト", "ストッキング", "タイツ", "ニーハイ", "黒パンスト", "网袜", "網襪"], StringComparer.OrdinalIgnoreCase),
            ["紧身裤"] = new(["紧身裤", "緊身褲", "レギンス", "スパッツ", "瑜伽裤", "瑜伽褲"], StringComparer.OrdinalIgnoreCase),
            ["制服"] = new(["制服", "セーラー服", "女子校生", "OL", "看護師", "ナース", "スチュワーデス", "キャビンアテンダント", "メイド", "女仆", "空姐", "护士", "水手服", "校服"], StringComparer.OrdinalIgnoreCase),
            ["剧情"] = new(["剧情", "劇情", "ドラマ", "ストーリー"], StringComparer.OrdinalIgnoreCase),
            ["自慰"] = new(["自慰", "オナニー", "マスターベーション"], StringComparer.OrdinalIgnoreCase),
            ["强制"] = new(["强制", "強制", "強姦", "レイプ", "陵辱", "監禁", "拘束"], StringComparer.OrdinalIgnoreCase),
            ["国产"] = new(["国产", "國產", "中国", "中國", "麻豆", "果冻", "國產AV"], StringComparer.OrdinalIgnoreCase),
            ["外国"] = new(["外国", "外國", "欧美", "歐美", "洋物", "白人", "黒人"], StringComparer.OrdinalIgnoreCase),
            ["换脸AI"] = new(["换脸", "換臉", "AI换脸", "AI換臉", "DEEPFAKE", "AI换脸"], StringComparer.OrdinalIgnoreCase),
            ["不露脸"] = new(["不露脸", "不露臉", "顔出しNG", "覆面", "マスク"], StringComparer.OrdinalIgnoreCase),
        };

    private static readonly ConcurrentDictionary<string, bool> TableExistsCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<(string Tag, string Category)> DetectTags(string? filePathOrName, string? parentFolderName = null)
    {
        FileEditionInfo edition = DetectFileEdition(filePathOrName, parentFolderName, isStandardScraped: false);
        var tags = new List<(string Tag, string Category)>();
        if (edition.HasSubtitle) tags.Add((SubtitleTag, SubtitleCategory));
        if (edition.IsUncensored) tags.Add((UncensoredTag, UncensoredCategory));
        if (edition.IsCracked) tags.Add((CrackedTag, CrackedCategory));
        if (edition.IsCensored && !edition.IsUncensored && !edition.IsCracked) tags.Add((CensoredTag, CensoredCategory));
        return tags;
    }

    public static FileEditionInfo DetectFileEdition(
        string? filePathOrName,
        string? parentFolderName = null,
        bool isStandardScraped = false,
        string? movieCode = null,
        IEnumerable<string>? genres = null,
        bool checkSidecarSubtitles = true,
        IEnumerable<string>? customTags = null) =>
        DetectFileEditionCore(filePathOrName, parentFolderName, isStandardScraped, movieCode, genres, checkSidecarSubtitles, sidecarScanCache: null, normalizedLibraryRoots: null, customTags: customTags);

    internal static FileEditionInfo DetectFileEditionCached(
        string? filePathOrName,
        string? parentFolderName,
        string? movieCode,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache,
        IReadOnlySet<string>? normalizedLibraryRoots,
        bool checkSidecarSubtitles = true) =>
        DetectFileEditionCore(filePathOrName, parentFolderName, isStandardScraped: false, movieCode, genres: null, checkSidecarSubtitles, sidecarScanCache, normalizedLibraryRoots, customTags: null);

    private static FileEditionInfo DetectFileEditionCore(
        string? filePathOrName,
        string? parentFolderName,
        bool isStandardScraped,
        string? movieCode,
        IEnumerable<string>? genres,
        bool checkSidecarSubtitles,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache,
        IReadOnlySet<string>? normalizedLibraryRoots = null,
        IEnumerable<string>? customTags = null,
        bool commercialCensoredHint = false)
    {
        bool hasSubtitle = false;
        bool isUncensored = false;
        bool isCracked = false;
        bool isCensored = false;

        void MergeSignal(FileSignals signal)
        {
            hasSubtitle |= signal.HasSubtitle;
            isCracked |= signal.IsCracked;
            isUncensored |= signal.IsUncensored;
            isCensored |= signal.IsCensored;
        }

        string stem = ExtractStem(filePathOrName);
        if (stem.Length > 0)
            MergeSignal(AnalyzeText(stem));

        if (!string.IsNullOrWhiteSpace(parentFolderName)) {
            string folder = parentFolderName.Trim();
            if (folder.Length > 0 && !folder.Equals(stem, StringComparison.OrdinalIgnoreCase))
                MergeSignal(AnalyzeText(folder));
        }

        if (checkSidecarSubtitles && !hasSubtitle && HasSidecarSubtitleFile(filePathOrName, movieCode, normalizedLibraryRoots, sidecarScanCache))
            hasSubtitle = true;

        bool fileHasOwnEditionSignal = isUncensored || isCracked || isCensored;

        // User-managed custom tags may carry explicit manual edition/subtitle intent
        // (only passed for single-file movies so sibling files never cross-contaminate).
        if (customTags is not null) {
            foreach (string raw in customTags) {
                string tag = raw?.Trim() ?? string.Empty;
                if (tag.Length == 0) continue;
                if (IsSubtitleCustomTag(tag)) hasSubtitle = true;
                if (!fileHasOwnEditionSignal) {
                    if (IsCrackedCustomTag(tag)) isCracked = true;
                    else if (IsUncensoredCustomTag(tag)) isUncensored = true;
                    if (IsCensoredCustomTag(tag)) isCensored = true;
                }
            }
        }

        // Scraped movie-level genres (the legacy optional `genres` parameter) are intentionally ignored:
        // custom edition/subtitle tags and per-file editions must NEVER be inferred from scraped site Genres.
        _ = genres;
        _ = isStandardScraped;

        if (!string.IsNullOrWhiteSpace(movieCode) && IntrinsicUncensoredCodePattern.IsMatch(movieCode))
            isUncensored = true;
        else if (!string.IsNullOrWhiteSpace(filePathOrName) && IntrinsicUncensoredCodePattern.IsMatch(filePathOrName))
            isUncensored = true;

        // Apply high-confidence Japanese commercial censored hint ONLY when the file has no uncensored/cracked signal.
        // Uncertain files (unknown/indie studios, unconfirmed local clips) still stay untagged (null).
        if (!isUncensored && !isCracked && !isCensored && commercialCensoredHint)
            isCensored = true;

        // Within a single file, native uncensored and AI-cracked always take precedence over censored tokens/hints.
        if (isUncensored || isCracked)
            isCensored = false;

        int priority = isUncensored ? 300
            : isCracked ? 200
            : isCensored ? 100
            : 0;
        if (hasSubtitle) priority += 10;

        string? baseEdition = isUncensored ? UncensoredTag
            : isCracked ? CrackedTag
            : isCensored ? CensoredTag
            : null;
        string? editionLabel = baseEdition is null
            ? (hasSubtitle ? SubtitleTag : null)
            : (hasSubtitle ? $"{baseEdition} · {SubtitleTag}" : baseEdition);

        return new(editionLabel, priority, isUncensored, isCracked, hasSubtitle, isCensored);
    }

    private readonly record struct FileSignals(bool HasSubtitle, bool IsUncensored, bool IsCracked, bool IsCensored);

    private static FileSignals AnalyzeText(string text)
    {
        bool hasSubtitle = GlobalSubtitlePattern.IsMatch(text);
        bool isCracked = GlobalCrackedPattern.IsMatch(text);
        string textForUncensored = StripCrackedPhrasesBeforeUncensoredPattern.Replace(text, " ");
        bool isUncensored = GlobalUncensoredPattern.IsMatch(textForUncensored);
        bool isCensored = GlobalCensoredPattern.IsMatch(text);

        string tail = string.Empty;
        MatchCollection codeMatches = CodeSpanPattern.Matches(text);
        if (codeMatches.Count > 0) {
            Match? chosen = null;
            for (int i = codeMatches.Count - 1; i >= 0; i--) {
                Match candidate = codeMatches[i];
                if (CodecSpanNoisePattern.IsMatch(candidate.Value)) continue;
                if (candidate.Index > 0 && text[candidate.Index - 1] == '.') continue;
                chosen = candidate;
                break;
            }
            chosen ??= codeMatches.Cast<Match>().LastOrDefault(m => !CodecSpanNoisePattern.IsMatch(m.Value));
            if (chosen is not null)
                tail = text[(chosen.Index + chosen.Length)..];
        }

        if (tail.Length > 0) {
            int plusIndex = tail.IndexOf('+');
            string asciiTail = plusIndex >= 0 ? tail[..plusIndex] : tail;
            asciiTail = TailCodecStripPattern.Replace(asciiTail, " ");

            if (TailBothUcPattern.IsMatch(asciiTail)) {
                isUncensored = true;
                hasSubtitle = true;
            }
            if (TailSubtitlePattern.IsMatch(asciiTail)) hasSubtitle = true;
            if (TailUncensoredPattern.IsMatch(asciiTail)) isUncensored = true;
            if (TailCrackedPattern.IsMatch(asciiTail)) isCracked = true;
        }

        return new(hasSubtitle, isUncensored, isCracked, isCensored);
    }

    internal static bool HasSidecarSubtitleFile(string? filePath) =>
        VideoSubtitleService.HasMatchingSidecarSubtitle(filePath, null, null, null);

    private static bool HasSidecarSubtitleFile(
        string? filePath,
        string? movieCode,
        IReadOnlySet<string>? normalizedLibraryRoots,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache) =>
        VideoSubtitleService.HasMatchingSidecarSubtitle(filePath, movieCode, normalizedLibraryRoots, sidecarScanCache);

    public static async Task<int> ApplyForMovieAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        string? primaryFile,
        string? parentFolderName = null,
        CancellationToken cancellationToken = default,
        bool inferStandardScrapedCensored = false) =>
        await ApplyForMovieCoreAsync(connection, transaction, movieId, primaryFile, parentFolderName, cancellationToken, inferStandardScrapedCensored, sidecarScanCache: null, normalizedLibraryRoots: null);

    internal static Task<int> ApplyForMovieCachedAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        string? primaryFile,
        string? parentFolderName,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache,
        IReadOnlySet<string>? normalizedLibraryRoots,
        string? mediaStorageRoot,
        CancellationToken cancellationToken = default) =>
        ApplyForMovieCoreAsync(connection, transaction, movieId, primaryFile, parentFolderName, cancellationToken, inferStandardScrapedCensored: false, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot);

    private static async Task<int> ApplyForMovieCoreAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        string? primaryFile,
        string? parentFolderName,
        CancellationToken cancellationToken,
        bool inferStandardScrapedCensored,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache,
        IReadOnlySet<string>? normalizedLibraryRoots = null,
        string? mediaStorageRoot = null)
    {
        if (movieId <= 0) return 0;
        if (!await TableExistsAsync(connection, transaction, "Tags", cancellationToken)
            || !await TableExistsAsync(connection, transaction, "MovieTags", cancellationToken))
            return 0;

        bool hasTagCategories = await TableExistsAsync(connection, transaction, "TagCategories", cancellationToken);
        bool hasTagSortCache = await TableExistsAsync(connection, transaction, "TagSortCache", cancellationToken);
        bool hasExclusions = await TableExistsAsync(connection, transaction, "MovieTagExclusions", cancellationToken);

        var (movieCode, isScraped, isStandardLibrary, isPublicOrCinema, studios, externalProviders) = await ReadMovieScopeAsync(connection, transaction, movieId, cancellationToken);
        if (isPublicOrCinema) return 0;
        _ = inferStandardScrapedCensored;
        bool isCommercialCensored = IsHighConfidenceCommercialCensored(movieCode, studios, externalProviders, isStandardLibrary, isScraped);
        IReadOnlySet<string> effectiveLibRoots = normalizedLibraryRoots ?? await ReadNormalizedLibraryRootDirsAsync(connection, transaction, cancellationToken);
        var files = await ReadMovieVideoFilesAsync(connection, transaction, movieId, cancellationToken);
        HashSet<long>? cloudSubtitleFileIds = files.Any(f => f.IsCloudStorage)
            ? await ReadCloudSubtitleMediaFileIdsAsync(connection, transaction, movieId, cancellationToken)
            : null;

        bool anySubtitle = false;
        bool anyUncensored = false;
        bool anyCracked = false;
        bool anyExplicitCensored = false;

        if (files.Count > 0) {
            foreach (var file in files) {
                string pathOrName = string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath;
                string? folder = ExtractDedicatedFolderHint(file.FilePath) ?? parentFolderName;
                FileEditionInfo ed = DetectFileEditionCore(pathOrName, folder, isStandardScraped: false, movieCode, genres: null,
                    checkSidecarSubtitles: !file.IsCloudStorage, sidecarScanCache, effectiveLibRoots);
                bool hasCloudSub = file.IsCloudStorage && cloudSubtitleFileIds is not null && cloudSubtitleFileIds.Contains(file.Id);
                anySubtitle |= ed.HasSubtitle || hasCloudSub;
                anyUncensored |= ed.IsUncensored;
                anyCracked |= ed.IsCracked;
                anyExplicitCensored |= ed.IsCensored;
            }
        } else if (!string.IsNullOrWhiteSpace(primaryFile)) {
            FileEditionInfo ed = DetectFileEditionCore(primaryFile, parentFolderName, isStandardScraped: false, movieCode, genres: null,
                checkSidecarSubtitles: true, sidecarScanCache, effectiveLibRoots);
            anySubtitle |= ed.HasSubtitle;
            anyUncensored |= ed.IsUncensored;
            anyCracked |= ed.IsCracked;
            anyExplicitCensored |= ed.IsCensored;
        }

        // Check existing movie tags so we do not add "有码" if user/backfill already marked 无码 / 无修正 / 破解 / AI-破解 etc.
        HashSet<string> existingTagNames = await ReadExistingTagNamesAsync(connection, transaction, movieId, cancellationToken);
        bool movieHasUncensoredOrCracked = anyUncensored || anyCracked
            || existingTagNames.Any(tag => IsUncensoredCustomTag(tag) || IsCrackedCustomTag(tag));

        // Tag "有码" when explicitly indicated by filename/folder OR high-confidence Japanese commercial censored
        // (strictly mutually exclusive with uncensored / AI-cracked filenames, 14 uncensored studios, and user manual tags).
        bool movieIsCensored = !movieHasUncensoredOrCracked && (anyExplicitCensored || isCommercialCensored);

        var detected = new List<(string Tag, string Category)>(4);
        if (!anySubtitle)
        {
            long dbSubRows = await ScalarLongAsync(connection, transaction,
                "SELECT COUNT(*) FROM MediaFiles WHERE MovieId=$m AND MediaType='Subtitle' AND COALESCE(ExistsState,'')<>'Missing'",
                cancellationToken, ("$m", movieId));
            if (dbSubRows > 0)
            {
                anySubtitle = true;
            }
            else
            {
                string? resolvedRoot = mediaStorageRoot ?? await ReadMediaStorageRootAsync(connection, transaction, cancellationToken);
                if (HasManagedSubtitleFile(resolvedRoot, movieId, movieCode))
                    anySubtitle = true;
            }
        }
        if (anySubtitle) detected.Add((SubtitleTag, SubtitleCategory));
        if (anyUncensored) detected.Add((UncensoredTag, UncensoredCategory));
        if (anyCracked) detected.Add((CrackedTag, CrackedCategory));
        if (movieIsCensored) detected.Add((CensoredTag, CensoredCategory));

        // Collect existing tagIds to assign: created/upgraded edition tags + objective existing custom tags.
        var excludedTagIds = hasExclusions
            ? await ReadExcludedTagIdsAsync(connection, transaction, movieId, cancellationToken)
            : [];

        string at = DateTimeOffset.UtcNow.ToString("O");
        int inserted = 0;
        var touchedTagIds = new List<long>(detected.Count + 4);

        foreach ((string tagName, string categoryName) in detected) {
            if (RatingTagNames.Contains(tagName) || StatusBadgeTagNames.Contains(tagName)) continue;
            long? categoryId = hasTagCategories
                ? await EnsureCategoryAsync(connection, transaction, categoryName, at, cancellationToken)
                : null;
            long tagId = await EnsureCustomTagAsync(connection, transaction, tagName, categoryId, at, cancellationToken);
            if (excludedTagIds.Contains(tagId)) continue;
            int affected = await ExecuteNonQueryAsync(connection, transaction,
                "INSERT OR IGNORE INTO MovieTags(MovieId,TagId,CreatedAt) VALUES($movie,$tag,$at)",
                cancellationToken, ("$movie", movieId), ("$tag", tagId), ("$at", at));
            if (affected > 0) {
                inserted += affected;
                touchedTagIds.Add(tagId);
            }
        }

        if (hasTagSortCache && touchedTagIds.Count > 0) {
            foreach (long tagId in touchedTagIds.Distinct()) {
                await ExecuteNonQueryAsync(connection, transaction,
                    "DELETE FROM TagSortCache WHERE TagId=$tag",
                    cancellationToken, ("$tag", tagId));
            }
        }

        return inserted;
    }

    /// <summary>Reconciles MediaFiles.Edition and chooses the highest-priority primary edition
    /// (无码 > AI-破解 > 有码, subtitle tie-breaker) unless locked by MovieManualEdits.</summary>
    public static async Task<bool> ReconcileMovieEditionsAndPrimaryAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        CancellationToken cancellationToken = default) =>
        await ReconcileMovieEditionsAndPrimaryCoreAsync(connection, transaction, movieId, cancellationToken, sidecarScanCache: null, normalizedLibraryRoots: null);

    internal static Task<bool> ReconcileMovieEditionsAndPrimaryCachedAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache,
        IReadOnlySet<string>? normalizedLibraryRoots,
        string? mediaStorageRoot,
        CancellationToken cancellationToken = default) =>
        ReconcileMovieEditionsAndPrimaryCoreAsync(connection, transaction, movieId, cancellationToken, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot);

    private static async Task<bool> ReconcileMovieEditionsAndPrimaryCoreAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        CancellationToken cancellationToken,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan>? sidecarScanCache,
        IReadOnlySet<string>? normalizedLibraryRoots = null,
        string? mediaStorageRoot = null,
        HashSet<long>? hardcodedSubtitleMovieIds = null)
    {
        if (movieId <= 0) return false;
        if (!await ColumnExistsAsync(connection, transaction, "MediaFiles", "Edition", cancellationToken)) return false;

        var (movieCode, isScraped, isStandardLibrary, isPublicOrCinema, studios, externalProviders) = await ReadMovieScopeAsync(connection, transaction, movieId, cancellationToken);
        if (isPublicOrCinema) return false;
        bool isCommercialCensored = IsHighConfidenceCommercialCensored(movieCode, studios, externalProviders, isStandardLibrary, isScraped);
        IReadOnlySet<string> effectiveLibRoots = normalizedLibraryRoots ?? await ReadNormalizedLibraryRootDirsAsync(connection, transaction, cancellationToken);
        var files = await ReadMovieVideoFilesAsync(connection, transaction, movieId, cancellationToken);
        if (files.Count == 0) return false;

        HashSet<long>? cloudSubtitleFileIds = files.Any(f => f.IsCloudStorage)
            ? await ReadCloudSubtitleMediaFileIdsAsync(connection, transaction, movieId, cancellationToken)
            : null;
        bool isSingleFile = files.Count == 1;
        bool isHardcodedMarked = isSingleFile && (
            hardcodedSubtitleMovieIds is not null
                ? hardcodedSubtitleMovieIds.Contains(movieId)
                : (await MetadataHealthRules.ReadHardcodedSubtitleMovieIdsAsync(connection, cancellationToken, transaction as SqliteTransaction)).Contains(movieId));
        bool hasManagedSub = false;
        bool hasDbSubtitleRow = false;
        if (isSingleFile) {
            hasDbSubtitleRow = await ScalarLongAsync(connection, transaction,
                "SELECT COUNT(*) FROM MediaFiles WHERE MovieId=$m AND MediaType='Subtitle' AND COALESCE(ExistsState,'')<>'Missing'",
                cancellationToken, ("$m", movieId)) > 0;
            if (!hasDbSubtitleRow) {
                string? resolvedRoot = mediaStorageRoot ?? await ReadMediaStorageRootAsync(connection, transaction, cancellationToken);
                hasManagedSub = HasManagedSubtitleFile(resolvedRoot, movieId, movieCode);
            }
        }

        // Only apply movie-level manual custom edition/subtitle tags when the movie has a single video file;
        // multi-file movies keep strictly per-file editions so sibling files never cross-contaminate.
        List<string>? singleFileCustomTags = null;
        if (isSingleFile && await TableExistsAsync(connection, transaction, "MovieTags", cancellationToken)
            && await TableExistsAsync(connection, transaction, "Tags", cancellationToken)) {
            HashSet<string> existingTagNames = await ReadExistingTagNamesAsync(connection, transaction, movieId, cancellationToken);
            foreach (string tagName in existingTagNames) {
                if (IsEditionOrSubtitleCustomTag(tagName))
                    (singleFileCustomTags ??= []).Add(tagName);
            }
        }

        string at = DateTimeOffset.UtcNow.ToString("O");
        bool changed = false;
        foreach (var file in files) {
            string pathOrName = string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath;
            string? folder = ExtractDedicatedFolderHint(file.FilePath);
            FileEditionInfo ed = DetectFileEditionCore(
                pathOrName,
                folder,
                isStandardScraped: false,
                movieCode,
                genres: null,
                checkSidecarSubtitles: !file.IsCloudStorage,
                sidecarScanCache,
                effectiveLibRoots,
                customTags: singleFileCustomTags,
                commercialCensoredHint: isCommercialCensored);
            bool fileHasExternalSub = (file.IsCloudStorage && cloudSubtitleFileIds is not null && cloudSubtitleFileIds.Contains(file.Id))
                || (isSingleFile && (hasManagedSub || hasDbSubtitleRow || isHardcodedMarked));
            string? finalEditionLabel = ed.EditionLabel;
            if (fileHasExternalSub && !ed.HasSubtitle) {
                finalEditionLabel = string.IsNullOrWhiteSpace(ed.EditionLabel)
                    ? SubtitleTag
                    : $"{ed.EditionLabel} · {SubtitleTag}";
            }
            if (!string.Equals(file.Edition ?? string.Empty, finalEditionLabel ?? string.Empty, StringComparison.Ordinal)) {
                await ExecuteNonQueryAsync(connection, transaction,
                    "UPDATE MediaFiles SET Edition=$ed, UpdatedAt=$at WHERE Id=$id",
                    cancellationToken, ("$ed", finalEditionLabel), ("$at", at), ("$id", file.Id));
                changed = true;
            }
        }

        // Preserve whichever valid file is already primary (first-imported wins unless user manually changes it).
        // Only elect the earliest registered valid file when no valid primary currently exists.
        if (files.Count > 0 && !files.Any(f => f.IsPrimary)) {
            MovieVideoFile earliest = files
                .OrderBy(f => string.IsNullOrEmpty(f.CreatedAt) ? "9999" : f.CreatedAt, StringComparer.Ordinal)
                .ThenBy(f => f.Id)
                .First();
            await ExecuteNonQueryAsync(connection, transaction,
                "UPDATE MediaFiles SET IsPrimary=CASE WHEN Id=$id THEN 1 ELSE 0 END, UpdatedAt=$at WHERE MovieId=$movie AND MediaType='Video'",
                cancellationToken, ("$id", earliest.Id), ("$at", at), ("$movie", movieId));
            changed = true;
        }
        return changed;
    }

    public static async Task<FilenameSuffixBackfillResult> BackfillAllMoviesAsync(
        string databasePath,
        long? libraryId = null,
        CancellationToken cancellationToken = default,
        bool background = false)
    {
        await using var connection = new SqliteConnection(SqliteQueryHelpers.BuildConnectionString(databasePath, SqliteOpenMode.ReadWrite));
        await connection.OpenAsync(cancellationToken);
        if (background)
            await SqlitePriority.ConfigureConnectionAsync(connection, SqliteOpenMode.ReadWrite, cancellationToken);
        else
            await SqlitePriority.ConfigureForegroundConnectionAsync(connection, SqliteOpenMode.ReadWrite, cancellationToken);

        int mergedCategories = await ReconcileLegacyMosaicCategoriesAsync(connection, cancellationToken);
        var sidecarScanCache = new Dictionary<string, VideoSubtitleService.BatchDirectoryScan>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        IReadOnlySet<string> normalizedLibraryRoots = await ReadNormalizedLibraryRootDirsAsync(connection, null, cancellationToken);
        string? mediaStorageRoot = await ReadMediaStorageRootAsync(connection, null, cancellationToken);
        HashSet<long> hardcodedSubtitleMovieIds = await MetadataHealthRules.ReadHardcodedSubtitleMovieIdsAsync(connection, cancellationToken);
        UpgradeTagReconciliationResult upgradeReconcile = await RunOneTimeUpgradeTagReconciliationCoreAsync(
            connection, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds, background, cancellationToken);
        int cleanedLegacyIssue59 = upgradeReconcile.CleanedIssue59;
        int cleanedLegacyCensored = upgradeReconcile.CleanedLegacyCensored;
        int restoredSubtitles = upgradeReconcile.RestoredSubtitles;

        bool hasIsTmdb = await ColumnExistsAsync(connection, null, "Libraries", "IsTmdbMovie", cancellationToken);
        bool hasIsPublic = await ColumnExistsAsync(connection, null, "Libraries", "IsPublicSpace", cancellationToken);
        string cinemaFilter = (hasIsTmdb ? " AND COALESCE(l.IsTmdbMovie,0)=0" : string.Empty)
            + (hasIsPublic ? " AND COALESCE(l.IsPublicSpace,0)=0" : string.Empty);

        var movieIds = new List<long>();
        await using (SqliteCommand read = connection.CreateCommand()) {
            read.CommandText = $"""
                SELECT DISTINCT f.MovieId
                  FROM MediaFiles f
                  JOIN Libraries l ON l.Id=f.LibraryId
                 WHERE f.MediaType='Video'
                   AND f.MovieId IS NOT NULL
                   AND COALESCE(f.ExistsState,'')<>'Missing'
                   AND l.IsEnabled=1
                   {cinemaFilter}
                   AND ($library IS NULL OR f.LibraryId=$library)
                 ORDER BY f.MovieId
                """;
            read.Parameters.AddWithValueSafe("$library", libraryId.HasValue ? libraryId.Value : DBNull.Value);
            await using SqliteDataReader reader = await read.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                if (!reader.IsDBNull(0)) movieIds.Add(reader.GetInt64(0));
        }

        int checkedMovies = 0;
        int updatedMovies = 0;
        int tagsAdded = restoredSubtitles;
        int editionChanges = 0;

        foreach (long movieId in movieIds) {
            cancellationToken.ThrowIfCancellationRequested();
            if (background) {
                await SqlitePriority.WaitForBackgroundTurnAsync(cancellationToken);
                if (checkedMovies > 0 && checkedMovies % 32 == 0)
                    await Task.Yield();
            }
            checkedMovies++;

            (bool editionUpdated, int movieAdded) = await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using var tx = await connection.BeginTransactionAsync(ct);
                bool ed = await ReconcileMovieEditionsAndPrimaryCoreAsync(connection, tx, movieId, ct, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds);
                int added = await ApplyForMovieCoreAsync(connection, tx, movieId, null, null, ct, inferStandardScrapedCensored: false, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot);
                await tx.CommitAsync(ct);
                return (ed, added);
            }, cancellationToken, maxAttempts: 4);

            if (editionUpdated) editionChanges++;
            if (movieAdded > 0 || editionUpdated) updatedMovies++;
            tagsAdded += movieAdded;
        }

        if (tagsAdded > 0 || mergedCategories > 0 || editionChanges > 0 || cleanedLegacyIssue59 > 0 || cleanedLegacyCensored > 0) {
            LibraryCacheVersion.BumpMetadata(databasePath);
        }

        return new(
            checkedMovies,
            updatedMovies,
            tagsAdded,
            mergedCategories,
            $"已检查 {checkedMovies} 部影片，为 {updatedMovies} 部影片补打 {tagsAdded} 个自定义标签"
            + (cleanedLegacyIssue59 > 0 ? $"（已精准清理 {cleanedLegacyIssue59} 条旧版来源标签误标）" : string.Empty)
            + (cleanedLegacyCensored > 0 ? $"（已清理 {cleanedLegacyCensored} 条历史默认「有码」标签）" : string.Empty)
            + (editionChanges > 0 ? $"（更新 {editionChanges} 部版本标识）" : string.Empty)
            + (mergedCategories > 0 ? $"，并合并 {mergedCategories} 个重复分类。" : "。"));
    }

    public static async Task<UpgradeTagReconciliationResult> RunOneTimeUpgradeTagReconciliationAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            return new(0, 0, 0);
        await using var connection = new SqliteConnection(SqliteQueryHelpers.BuildConnectionString(databasePath, SqliteOpenMode.ReadWrite));
        await connection.OpenAsync(cancellationToken);
        await SqlitePriority.ConfigureConnectionAsync(connection, SqliteOpenMode.ReadWrite, cancellationToken);

        var sidecarScanCache = new Dictionary<string, VideoSubtitleService.BatchDirectoryScan>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        IReadOnlySet<string> normalizedLibraryRoots = await ReadNormalizedLibraryRootDirsAsync(connection, null, cancellationToken);
        string? mediaStorageRoot = await ReadMediaStorageRootAsync(connection, null, cancellationToken);
        HashSet<long> hardcodedSubtitleMovieIds = await MetadataHealthRules.ReadHardcodedSubtitleMovieIdsAsync(connection, cancellationToken);

        UpgradeTagReconciliationResult result = await RunOneTimeUpgradeTagReconciliationCoreAsync(
            connection, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds, background: true, cancellationToken);

        if (result.CleanedIssue59 > 0 || result.RestoredSubtitles > 0 || result.CleanedLegacyCensored > 0) {
            LibraryCacheVersion.BumpMetadata(databasePath);
        }
        return result;
    }

    private static async Task<UpgradeTagReconciliationResult> RunOneTimeUpgradeTagReconciliationCoreAsync(
        SqliteConnection connection,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan> sidecarScanCache,
        IReadOnlySet<string> normalizedLibraryRoots,
        string? mediaStorageRoot,
        HashSet<long> hardcodedSubtitleMovieIds,
        bool background,
        CancellationToken cancellationToken)
    {
        int cleanedIssue59 = await CleanupLegacyIssue59PollutedTagsOnceAsync(
            connection, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds, cancellationToken);

        if (!await TableExistsAsync(connection, null, "AppSettings", cancellationToken)
            || !await TableExistsAsync(connection, null, "MovieTags", cancellationToken)
            || !await TableExistsAsync(connection, null, "Tags", cancellationToken)
            || !await TableExistsAsync(connection, null, "MediaFiles", cancellationToken))
            return new(cleanedIssue59, 0, 0);

        bool v375MainDone = false;
        await using (SqliteCommand doneCmd = connection.CreateCommand()) {
            doneCmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$k LIMIT 1";
            doneCmd.Parameters.AddWithValueSafe("$k", V375UpgradeReconcileDoneKey);
            string? raw = Convert.ToString(await doneCmd.ExecuteScalarAsync(cancellationToken));
            v375MainDone = !string.IsNullOrWhiteSpace(raw) && raw.Trim().Trim('"').Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        if (v375MainDone) {
            await ReconcileCommercialCensoredOnceAsync(
                connection, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds, background, cancellationToken);
            return new(cleanedIssue59, 0, 0);
        }

        bool hasTagCategories = await TableExistsAsync(connection, null, "TagCategories", cancellationToken);
        bool hasTagSortCache = await TableExistsAsync(connection, null, "TagSortCache", cancellationToken);
        bool hasExclusions = await TableExistsAsync(connection, null, "MovieTagExclusions", cancellationToken);
        bool hasAvailability = await ColumnExistsAsync(connection, null, "Libraries", "AvailabilityStatus", cancellationToken);
        bool hasIsTmdb = await ColumnExistsAsync(connection, null, "Libraries", "IsTmdbMovie", cancellationToken);
        bool hasIsPublic = await ColumnExistsAsync(connection, null, "Libraries", "IsPublicSpace", cancellationToken);
        string cinemaFilter = (hasIsTmdb ? " AND COALESCE(l.IsTmdbMovie,0)=0" : string.Empty)
            + (hasIsPublic ? " AND COALESCE(l.IsPublicSpace,0)=0" : string.Empty);
        string onlineLibExpr = hasAvailability ? "COALESCE(l.AvailabilityStatus,'Online')='Online'" : "1=1";

        // 1. Heal real subtitle tags (managed / sidecar / cloud / DB subtitle / -C / hardcoded) that may have been missed or stripped on NAS.
        var moviesToRestoreSubtitle = new List<long>();
        bool anyUnverifiableOffline = false;
        long existingSubtitleTagId = await ScalarLongAsync(connection, null,
            "SELECT COALESCE(MAX(Id),0) FROM Tags WHERE Name=$name AND Source IN ('User','LegacyLabel')",
            cancellationToken, ("$name", SubtitleTag));

        var subtitleCheckIds = new List<(long MovieId, string? Code)>();
        await using (SqliteCommand q = connection.CreateCommand()) {
            q.CommandText = $"""
                SELECT DISTINCT m.Id, m.Code
                  FROM Movies m
                  JOIN MediaFiles f ON f.MovieId=m.Id AND f.MediaType='Video' AND COALESCE(f.ExistsState,'')<>'Missing'
                  JOIN Libraries l ON l.Id=f.LibraryId AND COALESCE(l.IsEnabled,1)=1
                 WHERE 1=1{cinemaFilter}
                   AND ($subTagId = 0 OR NOT EXISTS(SELECT 1 FROM MovieTags mt WHERE mt.MovieId=m.Id AND mt.TagId=$subTagId))
                 ORDER BY m.Id
                """;
            q.Parameters.AddWithValueSafe("$subTagId", existingSubtitleTagId);
            await using SqliteDataReader r = await q.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                subtitleCheckIds.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
        }

        int checkedRestore = 0;
        foreach ((long mId, string? code) in subtitleCheckIds) {
            cancellationToken.ThrowIfCancellationRequested();
            if (background && ++checkedRestore % 64 == 0) {
                await SqlitePriority.WaitForBackgroundTurnAsync(cancellationToken);
                await Task.Yield();
            }

            bool hasRealSub = hardcodedSubtitleMovieIds.Contains(mId)
                || HasManagedSubtitleFile(mediaStorageRoot, mId, code);
            if (!hasRealSub) {
                long dbSubRows = await ScalarLongAsync(connection, null,
                    "SELECT COUNT(*) FROM MediaFiles WHERE MovieId=$m AND MediaType='Subtitle' AND COALESCE(ExistsState,'')<>'Missing'",
                    cancellationToken, ("$m", mId));
                if (dbSubRows > 0) hasRealSub = true;
            }
            if (!hasRealSub) {
                HashSet<long> cloudSubs = await ReadCloudSubtitleMediaFileIdsAsync(connection, null, mId, cancellationToken);
                if (cloudSubs.Count > 0) hasRealSub = true;
            }
            if (!hasRealSub) {
                var files = await ReadMovieVideoFilesAsync(connection, null, mId, cancellationToken);
                foreach (var file in files) {
                    string pathOrName = string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath;
                    string? folder = ExtractDedicatedFolderHint(file.FilePath);
                    if (!file.IsCloudStorage) {
                        long isOnline = await ScalarLongAsync(connection, null,
                            $"SELECT COUNT(*) FROM MediaFiles f JOIN Libraries l ON l.Id=f.LibraryId WHERE f.Id=$fid AND {onlineLibExpr}",
                            cancellationToken, ("$fid", file.Id));
                        string? dir = null;
                        try { dir = Path.GetDirectoryName(file.FilePath); } catch { }
                        if (isOnline == 0 || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) {
                            anyUnverifiableOffline = true;
                        }
                    }
                    FileEditionInfo ed = DetectFileEditionCore(
                        pathOrName, folder, false, code, null,
                        checkSidecarSubtitles: !file.IsCloudStorage, sidecarScanCache, normalizedLibraryRoots);
                    if (ed.HasSubtitle) {
                        hasRealSub = true;
                        break;
                    }
                }
            }
            if (hasRealSub)
                moviesToRestoreSubtitle.Add(mId);
        }

        // 2. Precision one-time cleanup of historical default "有码" tags when filename/folder has no explicit censored indicator.
        long censoredTagId = await ScalarLongAsync(connection, null,
            "SELECT COALESCE(MAX(Id),0) FROM Tags WHERE Name=$name AND Source IN ('User','LegacyLabel')",
            cancellationToken, ("$name", CensoredTag));
        var legacyCensoredRemovals = new List<long>();
        if (censoredTagId > 0) {
            var censoredCandidates = new List<(long MovieId, string? Code)>();
            await using (SqliteCommand q = connection.CreateCommand()) {
                q.CommandText = """
                    SELECT DISTINCT mt.MovieId, m.Code
                      FROM MovieTags mt
                      JOIN Movies m ON m.Id = mt.MovieId
                     WHERE mt.TagId = $tagId
                     ORDER BY mt.MovieId
                    """;
                q.Parameters.AddWithValueSafe("$tagId", censoredTagId);
                await using SqliteDataReader r = await q.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                    censoredCandidates.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
            }

            foreach ((long mId, string? code) in censoredCandidates) {
                cancellationToken.ThrowIfCancellationRequested();
                // Protect movies where the user manually edited/locked Tags or matched high-confidence commercial censored.
                if (await IsFieldManuallyLockedAsync(connection, null, mId, "Tags", cancellationToken))
                    continue;
                var (_, isScraped, isStandardLibrary, isPublicOrCinema, studios, externalProviders) =
                    await ReadMovieScopeAsync(connection, null, mId, cancellationToken);
                if (isPublicOrCinema) continue;
                var files = await ReadMovieVideoFilesAsync(connection, null, mId, cancellationToken);
                if (files.Count == 0) continue;
                bool hasExplicitCensored = files.Any(file =>
                    DetectFileEditionCore(
                        string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath,
                        ExtractDedicatedFolderHint(file.FilePath),
                        false, code, null, checkSidecarSubtitles: false, sidecarScanCache, normalizedLibraryRoots).IsCensored);
                bool hasUncOrCracked = files.Any(file => {
                    FileEditionInfo ed = DetectFileEditionCore(
                        string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath,
                        ExtractDedicatedFolderHint(file.FilePath),
                        false, code, null, checkSidecarSubtitles: false, sidecarScanCache, normalizedLibraryRoots);
                    return ed.IsUncensored || ed.IsCracked;
                });
                bool isCommercialCensored = !hasUncOrCracked
                    && IsHighConfidenceCommercialCensored(code, studios, externalProviders, isStandardLibrary, isScraped);
                if (!hasExplicitCensored && !isCommercialCensored)
                    legacyCensoredRemovals.Add(mId);
            }
        }

        int restoredSubtitles = 0;
        int cleanedCensored = 0;
        string at = DateTimeOffset.UtcNow.ToString("O");
        await SqliteBusyRetry.ExecuteAsync(async ct => {
            await using var tx = await connection.BeginTransactionAsync(ct);
            var touchedReconcileMovies = new HashSet<long>();
            long? resolvedSubTagId = existingSubtitleTagId > 0 ? existingSubtitleTagId : null;

            if (moviesToRestoreSubtitle.Count > 0) {
                long? subCatId = hasTagCategories
                    ? await EnsureCategoryAsync(connection, tx, SubtitleCategory, at, ct)
                    : null;
                long subTagId = await EnsureCustomTagAsync(connection, tx, SubtitleTag, subCatId, at, ct);
                resolvedSubTagId = subTagId;
                foreach (long mId in moviesToRestoreSubtitle) {
                    if (hasExclusions) {
                        HashSet<long> excluded = await ReadExcludedTagIdsAsync(connection, tx, mId, ct);
                        if (excluded.Contains(subTagId)) continue;
                    }
                    int added = await ExecuteNonQueryAsync(connection, tx,
                        "INSERT OR IGNORE INTO MovieTags(MovieId,TagId,CreatedAt) VALUES($m,$t,$at)",
                        ct, ("$m", mId), ("$t", subTagId), ("$at", at));
                    if (added > 0) {
                        restoredSubtitles += added;
                        touchedReconcileMovies.Add(mId);
                    }
                }
            }

            if (legacyCensoredRemovals.Count > 0 && censoredTagId > 0) {
                foreach (long mId in legacyCensoredRemovals) {
                    int del = await ExecuteNonQueryAsync(connection, tx,
                        "DELETE FROM MovieTags WHERE MovieId=$m AND TagId=$t",
                        ct, ("$m", mId), ("$t", censoredTagId));
                    if (del > 0) {
                        cleanedCensored += del;
                        touchedReconcileMovies.Add(mId);
                    }
                }
            }

            if (hasTagSortCache) {
                if (restoredSubtitles > 0 && resolvedSubTagId.HasValue)
                    await ExecuteNonQueryAsync(connection, tx, "DELETE FROM TagSortCache WHERE TagId=$t", ct, ("$t", resolvedSubTagId.Value));
                if (cleanedCensored > 0 && censoredTagId > 0)
                    await ExecuteNonQueryAsync(connection, tx, "DELETE FROM TagSortCache WHERE TagId=$t", ct, ("$t", censoredTagId));
            }

            foreach (long mId in touchedReconcileMovies) {
                await ReconcileMovieEditionsAndPrimaryCoreAsync(
                    connection, tx, mId, ct, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds);
            }

            if (!anyUnverifiableOffline) {
                await ExecuteNonQueryAsync(connection, tx, """
                    INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                    VALUES($k, 'true', 'boolean', $at)
                    ON CONFLICT(Key) DO UPDATE SET ValueJson='true', ValueType='boolean', UpdatedAt=excluded.UpdatedAt
                    """, ct, ("$k", V375UpgradeReconcileDoneKey), ("$at", at));
            }

            await tx.CommitAsync(ct);
        }, cancellationToken, maxAttempts: 4);

        await ReconcileCommercialCensoredOnceAsync(
            connection, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds, background, cancellationToken);

        return new(cleanedIssue59, restoredSubtitles, cleanedCensored);
    }

    /// <summary>
    /// One-time reconciliation that applies high-confidence Japanese commercial censored ("有码") tags
    /// for Standard-library movies while strictly honoring filename/manual uncensored/AI-cracked exclusions
    /// and MovieTagExclusions (never re-tagging user-deleted "有码").
    /// </summary>
    private static async Task<int> ReconcileCommercialCensoredOnceAsync(
        SqliteConnection connection,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan> sidecarScanCache,
        IReadOnlySet<string> normalizedLibraryRoots,
        string? mediaStorageRoot,
        HashSet<long> hardcodedSubtitleMovieIds,
        bool background,
        CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(connection, null, "AppSettings", cancellationToken)
            || !await TableExistsAsync(connection, null, "MovieTags", cancellationToken)
            || !await TableExistsAsync(connection, null, "Tags", cancellationToken)
            || !await TableExistsAsync(connection, null, "MediaFiles", cancellationToken))
            return 0;

        await using (SqliteCommand doneCmd = connection.CreateCommand()) {
            doneCmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$k LIMIT 1";
            doneCmd.Parameters.AddWithValueSafe("$k", V375CommercialCensoredReconcileDoneKey);
            string? raw = Convert.ToString(await doneCmd.ExecuteScalarAsync(cancellationToken));
            if (!string.IsNullOrWhiteSpace(raw) && raw.Trim().Trim('"').Equals("true", StringComparison.OrdinalIgnoreCase))
                return 0;
        }

        bool hasTagCategories = await TableExistsAsync(connection, null, "TagCategories", cancellationToken);
        bool hasTagSortCache = await TableExistsAsync(connection, null, "TagSortCache", cancellationToken);
        bool hasExclusions = await TableExistsAsync(connection, null, "MovieTagExclusions", cancellationToken);
        bool hasLibType = await ColumnExistsAsync(connection, null, "Libraries", "LibraryType", cancellationToken);
        bool hasIsFolder = await ColumnExistsAsync(connection, null, "Libraries", "IsFolder", cancellationToken);
        bool hasIsTmdb = await ColumnExistsAsync(connection, null, "Libraries", "IsTmdbMovie", cancellationToken);
        bool hasIsPublic = await ColumnExistsAsync(connection, null, "Libraries", "IsPublicSpace", cancellationToken);
        string standardFilter = (hasLibType ? " AND LOWER(COALESCE(l.LibraryType,'Standard'))='standard'" : string.Empty)
            + (hasIsFolder ? " AND COALESCE(l.IsFolder,0)=0" : string.Empty)
            + (hasIsTmdb ? " AND COALESCE(l.IsTmdbMovie,0)=0" : string.Empty)
            + (hasIsPublic ? " AND COALESCE(l.IsPublicSpace,0)=0" : string.Empty);

        var candidateIds = new List<long>();
        await using (SqliteCommand q = connection.CreateCommand()) {
            q.CommandText = $"""
                SELECT DISTINCT m.Id
                  FROM Movies m
                  JOIN MediaFiles f ON f.MovieId=m.Id AND f.MediaType='Video' AND COALESCE(f.ExistsState,'')<>'Missing'
                  JOIN Libraries l ON l.Id=f.LibraryId AND COALESCE(l.IsEnabled,1)=1
                 WHERE 1=1{standardFilter}
                 ORDER BY m.Id
                """;
            await using SqliteDataReader r = await q.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                candidateIds.Add(r.GetInt64(0));
        }

        var moviesToTagCensored = new List<long>();
        int checkedCount = 0;
        foreach (long mId in candidateIds) {
            cancellationToken.ThrowIfCancellationRequested();
            if (background && ++checkedCount % 64 == 0) {
                await SqlitePriority.WaitForBackgroundTurnAsync(cancellationToken);
                await Task.Yield();
            }
            var (code, isScraped, isStandardLibrary, isPublicOrCinema, studios, externalProviders) =
                await ReadMovieScopeAsync(connection, null, mId, cancellationToken);
            if (isPublicOrCinema || !isStandardLibrary) continue;
            if (!IsHighConfidenceCommercialCensored(code, studios, externalProviders, isStandardLibrary, isScraped))
                continue;

            HashSet<string> existingTagNames = await ReadExistingTagNamesAsync(connection, null, mId, cancellationToken);
            if (existingTagNames.Any(tag => IsUncensoredCustomTag(tag) || IsCrackedCustomTag(tag) || IsCensoredCustomTag(tag)))
                continue;

            var files = await ReadMovieVideoFilesAsync(connection, null, mId, cancellationToken);
            bool anyUncOrCrackedFile = files.Any(file => {
                FileEditionInfo ed = DetectFileEditionCore(
                    string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath,
                    ExtractDedicatedFolderHint(file.FilePath),
                    false, code, null, checkSidecarSubtitles: false, sidecarScanCache, normalizedLibraryRoots);
                return ed.IsUncensored || ed.IsCracked;
            });
            if (anyUncOrCrackedFile) continue;

            moviesToTagCensored.Add(mId);
        }

        int addedCount = 0;
        string at = DateTimeOffset.UtcNow.ToString("O");
        await SqliteBusyRetry.ExecuteAsync(async ct => {
            await using var tx = await connection.BeginTransactionAsync(ct);
            long? resolvedCensoredTagId = null;
            var touchedMovies = new HashSet<long>();

            if (moviesToTagCensored.Count > 0) {
                long? catId = hasTagCategories
                    ? await EnsureCategoryAsync(connection, tx, CensoredCategory, at, ct)
                    : null;
                long censoredId = await EnsureCustomTagAsync(connection, tx, CensoredTag, catId, at, ct);
                resolvedCensoredTagId = censoredId;
                foreach (long mId in moviesToTagCensored) {
                    if (hasExclusions) {
                        HashSet<long> excluded = await ReadExcludedTagIdsAsync(connection, tx, mId, ct);
                        if (excluded.Contains(censoredId)) continue;
                    }
                    int added = await ExecuteNonQueryAsync(connection, tx,
                        "INSERT OR IGNORE INTO MovieTags(MovieId,TagId,CreatedAt) VALUES($m,$t,$at)",
                        ct, ("$m", mId), ("$t", censoredId), ("$at", at));
                    if (added > 0) {
                        addedCount += added;
                        touchedMovies.Add(mId);
                    }
                }
            }

            if (hasTagSortCache && addedCount > 0 && resolvedCensoredTagId.HasValue) {
                await ExecuteNonQueryAsync(connection, tx, "DELETE FROM TagSortCache WHERE TagId=$t", ct, ("$t", resolvedCensoredTagId.Value));
            }

            foreach (long mId in touchedMovies) {
                await ReconcileMovieEditionsAndPrimaryCoreAsync(
                    connection, tx, mId, ct, sidecarScanCache, normalizedLibraryRoots, mediaStorageRoot, hardcodedSubtitleMovieIds);
            }

            await ExecuteNonQueryAsync(connection, tx, """
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES($k, 'true', 'boolean', $at)
                ON CONFLICT(Key) DO UPDATE SET ValueJson='true', ValueType='boolean', UpdatedAt=excluded.UpdatedAt
                """, ct, ("$k", V375CommercialCensoredReconcileDoneKey), ("$at", at));

            await tx.CommitAsync(ct);
        }, cancellationToken, maxAttempts: 4);

        return addedCount;
    }

    /// <summary>
    /// One-time precision cleanup for legacy Issue #59 pollution: removes exact auto-created
    /// MovieTags('字幕') / MovieTags('AI-破解') ONLY when a movie has a matching scraped Genre,
    /// zero file/sidecar/managed/cloud/hardcoded evidence, and online verifiable storage.
    /// Marks AppSettings upon completion so future manual user tags are never touched.
    /// </summary>
    internal static async Task<int> CleanupLegacyIssue59PollutedTagsOnceAsync(
        SqliteConnection connection,
        Dictionary<string, VideoSubtitleService.BatchDirectoryScan> sidecarScanCache,
        IReadOnlySet<string> normalizedLibraryRoots,
        string? mediaStorageRoot,
        HashSet<long> hardcodedSubtitleMovieIds,
        CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(connection, null, "AppSettings", cancellationToken)
            || !await TableExistsAsync(connection, null, "MovieTags", cancellationToken)
            || !await TableExistsAsync(connection, null, "Tags", cancellationToken)
            || !await TableExistsAsync(connection, null, "MovieGenres", cancellationToken)
            || !await TableExistsAsync(connection, null, "Genres", cancellationToken))
            return 0;

        await using (SqliteCommand doneCmd = connection.CreateCommand()) {
            doneCmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$k LIMIT 1";
            doneCmd.Parameters.AddWithValueSafe("$k", Issue59CleanupDoneKey);
            string? raw = Convert.ToString(await doneCmd.ExecuteScalarAsync(cancellationToken));
            if (!string.IsNullOrWhiteSpace(raw) && raw.Trim().Trim('"').Equals("true", StringComparison.OrdinalIgnoreCase))
                return 0;
        }

        long subtitleTagId = await ScalarLongAsync(connection, null,
            "SELECT COALESCE(MAX(Id),0) FROM Tags WHERE Name=$name AND Source IN ('User','LegacyLabel')",
            cancellationToken, ("$name", SubtitleTag));
        long crackedTagId = await ScalarLongAsync(connection, null,
            "SELECT COALESCE(MAX(Id),0) FROM Tags WHERE Name=$name AND Source IN ('User','LegacyLabel')",
            cancellationToken, ("$name", CrackedTag));

        var subtitleCandidates = new List<(long MovieId, string? Code)>();
        var crackedCandidates = new List<(long MovieId, string? Code)>();
        bool hasAvailability = await ColumnExistsAsync(connection, null, "Libraries", "AvailabilityStatus", cancellationToken);
        string onlineLibExpr = hasAvailability ? "COALESCE(l.AvailabilityStatus,'Online')='Online'" : "1=1";

        if (subtitleTagId > 0) {
            await using SqliteCommand q = connection.CreateCommand();
            q.CommandText = $"""
                SELECT DISTINCT mt.MovieId, m.Code
                  FROM MovieTags mt
                  JOIN Movies m ON m.Id = mt.MovieId
                  JOIN MovieGenres mg ON mg.MovieId = mt.MovieId
                  JOIN Genres g ON g.Id = mg.GenreId
                 WHERE mt.TagId = $tagId
                   AND LOWER(TRIM(COALESCE(g.Name,''))) IN ({SubtitleCustomTagSqlInList})
                """;
            q.Parameters.AddWithValueSafe("$tagId", subtitleTagId);
            await using SqliteDataReader r = await q.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                subtitleCandidates.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
        }

        if (crackedTagId > 0) {
            await using SqliteCommand q = connection.CreateCommand();
            q.CommandText = """
                SELECT DISTINCT mt.MovieId, m.Code, TRIM(COALESCE(g.Name,''))
                  FROM MovieTags mt
                  JOIN Movies m ON m.Id = mt.MovieId
                  JOIN MovieGenres mg ON mg.MovieId = mt.MovieId
                  JOIN Genres g ON g.Id = mg.GenreId
                 WHERE mt.TagId = $tagId
                """;
            q.Parameters.AddWithValueSafe("$tagId", crackedTagId);
            var seenCracked = new HashSet<long>();
            await using SqliteDataReader r = await q.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken)) {
                long mId = r.GetInt64(0);
                string gName = r.IsDBNull(2) ? string.Empty : r.GetString(2);
                if (IsCrackedCustomTag(gName) && seenCracked.Add(mId))
                    crackedCandidates.Add((mId, r.IsDBNull(1) ? null : r.GetString(1)));
            }
        }

        var subtitleRemovals = new List<long>();
        bool anyUnverifiableOffline = false;
        foreach ((long mId, string? code) in subtitleCandidates) {
            if (hardcodedSubtitleMovieIds.Contains(mId)) continue;
            if (HasManagedSubtitleFile(mediaStorageRoot, mId, code)) continue;
            long dbSubRows = await ScalarLongAsync(connection, null,
                "SELECT COUNT(*) FROM MediaFiles WHERE MovieId=$m AND MediaType='Subtitle' AND COALESCE(ExistsState,'')<>'Missing'",
                cancellationToken, ("$m", mId));
            if (dbSubRows > 0) continue;
            HashSet<long> cloudSubs = await ReadCloudSubtitleMediaFileIdsAsync(connection, null, mId, cancellationToken);
            if (cloudSubs.Count > 0) continue;

            var files = await ReadMovieVideoFilesAsync(connection, null, mId, cancellationToken);
            if (files.Count == 0) continue;
            bool hasOfflineUnverifiableLocal = false;
            bool hasRealSub = false;
            foreach (var file in files) {
                string pathOrName = string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath;
                string? folder = ExtractDedicatedFolderHint(file.FilePath);
                if (!file.IsCloudStorage) {
                    long isOnline = await ScalarLongAsync(connection, null,
                        $"SELECT COUNT(*) FROM MediaFiles f JOIN Libraries l ON l.Id=f.LibraryId WHERE f.Id=$fid AND {onlineLibExpr}",
                        cancellationToken, ("$fid", file.Id));
                    string? dir = null;
                    try { dir = Path.GetDirectoryName(file.FilePath); } catch { }
                    if (isOnline == 0 || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) {
                        hasOfflineUnverifiableLocal = true;
                        break;
                    }
                }
                FileEditionInfo ed = DetectFileEditionCore(pathOrName, folder, false, code, null,
                    checkSidecarSubtitles: !file.IsCloudStorage, sidecarScanCache, normalizedLibraryRoots);
                if (ed.HasSubtitle) {
                    hasRealSub = true;
                    break;
                }
            }
            if (hasOfflineUnverifiableLocal) {
                anyUnverifiableOffline = true;
                continue;
            }
            if (!hasRealSub)
                subtitleRemovals.Add(mId);
        }

        var crackedRemovals = new List<long>();
        foreach ((long mId, string? code) in crackedCandidates) {
            var files = await ReadMovieVideoFilesAsync(connection, null, mId, cancellationToken);
            if (files.Count == 0) continue;
            bool hasRealCracked = files.Any(file =>
                DetectFileEditionCore(
                    string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath,
                    ExtractDedicatedFolderHint(file.FilePath),
                    false, code, null, checkSidecarSubtitles: false, sidecarScanCache, normalizedLibraryRoots).IsCracked);
            if (!hasRealCracked)
                crackedRemovals.Add(mId);
        }

        int removed = 0;
        bool hasTagSortCache = await TableExistsAsync(connection, null, "TagSortCache", cancellationToken);
        await SqliteBusyRetry.ExecuteAsync(async ct => {
            await using var tx = await connection.BeginTransactionAsync(ct);
            foreach (long mId in subtitleRemovals) {
                removed += await ExecuteNonQueryAsync(connection, tx,
                    "DELETE FROM MovieTags WHERE MovieId=$m AND TagId=$t",
                    ct, ("$m", mId), ("$t", subtitleTagId));
            }
            foreach (long mId in crackedRemovals) {
                removed += await ExecuteNonQueryAsync(connection, tx,
                    "DELETE FROM MovieTags WHERE MovieId=$m AND TagId=$t",
                    ct, ("$m", mId), ("$t", crackedTagId));
            }
            if (hasTagSortCache) {
                if (subtitleRemovals.Count > 0 && subtitleTagId > 0)
                    await ExecuteNonQueryAsync(connection, tx, "DELETE FROM TagSortCache WHERE TagId=$t", ct, ("$t", subtitleTagId));
                if (crackedRemovals.Count > 0 && crackedTagId > 0)
                    await ExecuteNonQueryAsync(connection, tx, "DELETE FROM TagSortCache WHERE TagId=$t", ct, ("$t", crackedTagId));
            }
            if (!anyUnverifiableOffline) {
                await ExecuteNonQueryAsync(connection, tx, """
                    INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                    VALUES($k, 'true', 'boolean', $at)
                    ON CONFLICT(Key) DO UPDATE SET ValueJson='true', ValueType='boolean', UpdatedAt=excluded.UpdatedAt
                    """, ct, ("$k", Issue59CleanupDoneKey), ("$at", DateTimeOffset.UtcNow.ToString("O")));
            }
            await tx.CommitAsync(ct);
        }, cancellationToken, maxAttempts: 4);

        return removed;
    }

    internal static async Task<bool> MovieHasRealFileOrExternalSubtitleAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        long movieId,
        CancellationToken cancellationToken)
    {
        if (movieId <= 0) return false;
        long dbSubRows = await ScalarLongAsync(connection, transaction,
            "SELECT COUNT(*) FROM MediaFiles WHERE MovieId=$m AND MediaType='Subtitle' AND COALESCE(ExistsState,'')<>'Missing'",
            cancellationToken, ("$m", movieId));
        if (dbSubRows > 0) return true;
        HashSet<long> cloudSubs = await ReadCloudSubtitleMediaFileIdsAsync(connection, transaction, movieId, cancellationToken);
        if (cloudSubs.Count > 0) return true;

        var (movieCode, _, _, _, _, _) = await ReadMovieScopeAsync(connection, transaction, movieId, cancellationToken);
        string? storageRoot = await ReadMediaStorageRootAsync(connection, transaction, cancellationToken);
        if (HasManagedSubtitleFile(storageRoot, movieId, movieCode)) return true;

        IReadOnlySet<string> normalizedLibraryRoots = await ReadNormalizedLibraryRootDirsAsync(connection, transaction, cancellationToken);
        var files = await ReadMovieVideoFilesAsync(connection, transaction, movieId, cancellationToken);
        foreach (var file in files) {
            string pathOrName = string.IsNullOrWhiteSpace(file.FilePath) ? file.FileName : file.FilePath;
            string? folder = ExtractDedicatedFolderHint(file.FilePath);
            if (DetectFileEditionCore(pathOrName, folder, false, movieCode, null, !file.IsCloudStorage, null, normalizedLibraryRoots).HasSubtitle)
                return true;
        }
        return false;
    }

    private static bool HasManagedSubtitleFile(string? mediaStorageRoot, long movieId, string? movieCode) =>
        VideoSubtitleService.DirectoryHasManagedSubtitleFile(mediaStorageRoot, movieId, movieCode);

    internal static async Task<IReadOnlySet<string>> ReadNormalizedLibraryRootDirsAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        CancellationToken token)
    {
        var roots = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            if (!await TableExistsAsync(connection, transaction, "LibraryFolders", token))
                return roots;
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = transaction as SqliteTransaction;
            cmd.CommandText = "SELECT FolderPath FROM LibraryFolders WHERE COALESCE(IsEnabled, 1) = 1 AND trim(COALESCE(FolderPath, '')) <> ''";
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                string? norm = VideoSubtitleService.NormalizeSubtitleDirectoryPath(reader.GetString(0));
                if (!string.IsNullOrWhiteSpace(norm)) roots.Add(norm);
            }
        }
        catch { }
        return roots;
    }

    internal static async Task<string?> ReadMediaStorageRootAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction? transaction,
        CancellationToken token)
    {
        string configuredRoot = string.Empty;
        try
        {
            if (await TableExistsAsync(connection, transaction, "AppSettings", token))
            {
                await using SqliteCommand cmd = connection.CreateCommand();
                cmd.Transaction = transaction as SqliteTransaction;
                cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key='mediaStorage.rootPath' LIMIT 1";
                object? raw = await cmd.ExecuteScalarAsync(token);
                if (raw is string rawJson && !string.IsNullOrWhiteSpace(rawJson))
                {
                    string? parsed = null;
                    try { parsed = System.Text.Json.JsonSerializer.Deserialize<string>(rawJson); }
                    catch { parsed = rawJson.Trim().Trim('"'); }
                    if (!string.IsNullOrWhiteSpace(parsed)) configuredRoot = parsed.Trim();
                }
            }
        }
        catch { }
        string? envOverride = Environment.GetEnvironmentVariable("LMM_IMAGE_ROOT");
        string? dbPath = string.IsNullOrWhiteSpace(connection.DataSource) ? null : connection.DataSource;
        string defaultRoot = SettingsDefaults.MediaStorageForEnvironment(AppContext.BaseDirectory, dbPath).RootPath;
        return MediaStoragePathResolver.ResolveEffectiveRoot(configuredRoot, envOverride, defaultRoot);
    }

    private sealed record MovieVideoFile(long Id, string FilePath, string FileName, int? PartIndex, string? Edition, bool IsPrimary, string CreatedAt = "", bool IsCloudStorage = false);

    private static async Task<(string? Code, bool IsScraped, bool IsStandardLibrary, bool IsPublicOrCinema, IReadOnlyList<string> Studios, IReadOnlyList<string> ExternalProviders)> ReadMovieScopeAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, long movieId, CancellationToken token)
    {
        bool hasLibType = await ColumnExistsAsync(c, tx, "Libraries", "LibraryType", token);
        bool hasIsFolder = await ColumnExistsAsync(c, tx, "Libraries", "IsFolder", token);
        bool hasIsTmdb = await ColumnExistsAsync(c, tx, "Libraries", "IsTmdbMovie", token);
        bool hasIsPublic = await ColumnExistsAsync(c, tx, "Libraries", "IsPublicSpace", token);
        string libTypeExpr = hasLibType ? "COALESCE(l.LibraryType,'Standard')" : "'Standard'";
        string folderExpr = hasIsFolder ? "COALESCE(l.IsFolder,0)" : "0";
        string tmdbExpr = hasIsTmdb ? "COALESCE(l.IsTmdbMovie,0)" : "0";
        string publicExpr = hasIsPublic ? "COALESCE(l.IsPublicSpace,0)" : "0";
        string? code;
        bool scraped;
        bool isStandard;
        bool isPublicOrCinema;
        await using (SqliteCommand cmd = c.CreateCommand()) {
            cmd.Transaction = tx as SqliteTransaction;
            cmd.CommandText = $"""
                SELECT m.Code, COALESCE(m.IsScraped,0), l.Id, {libTypeExpr}, {folderExpr}, {tmdbExpr}, {publicExpr}
                  FROM Movies m
                  LEFT JOIN MediaFiles f ON f.MovieId=m.Id AND f.MediaType='Video' AND COALESCE(f.ExistsState,'')<>'Missing'
                  LEFT JOIN Libraries l ON l.Id=f.LibraryId
                 WHERE m.Id=$id
                 ORDER BY f.IsPrimary DESC, f.Id
                 LIMIT 1
                """;
            cmd.Parameters.AddWithValueSafe("$id", movieId);
            await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) return (null, false, false, false, [], []);
            code = r.IsDBNull(0) ? null : r.GetString(0);
            scraped = r.GetInt64(1) != 0;
            bool hasLibrary = !r.IsDBNull(2);
            string libType = r.GetString(3);
            bool isFolder = r.GetInt64(4) != 0;
            isPublicOrCinema = r.GetInt64(5) != 0 || r.GetInt64(6) != 0;
            isStandard = hasLibrary && !isFolder && !isPublicOrCinema && libType.Equals("Standard", StringComparison.OrdinalIgnoreCase);
        }

        List<string>? studios = null;
        List<string>? externalProviders = null;
        if (isStandard && scraped) {
            if (await TableExistsAsync(c, tx, "MovieStudios", token) && await TableExistsAsync(c, tx, "Studios", token)) {
                await using SqliteCommand scmd = c.CreateCommand();
                scmd.Transaction = tx as SqliteTransaction;
                scmd.CommandText = "SELECT s.Name FROM MovieStudios ms JOIN Studios s ON s.Id=ms.StudioId WHERE ms.MovieId=$id AND trim(COALESCE(s.Name,''))<>''";
                scmd.Parameters.AddWithValueSafe("$id", movieId);
                await using SqliteDataReader sr = await scmd.ExecuteReaderAsync(token);
                while (await sr.ReadAsync(token))
                    (studios ??= []).Add(sr.GetString(0).Trim());
            }
            if (await TableExistsAsync(c, tx, "ExternalIds", token)) {
                await using SqliteCommand ecmd = c.CreateCommand();
                ecmd.Transaction = tx as SqliteTransaction;
                ecmd.CommandText = "SELECT DISTINCT Provider FROM ExternalIds WHERE EntityType='Movie' AND EntityId=$id AND trim(COALESCE(Provider,''))<>''";
                ecmd.Parameters.AddWithValueSafe("$id", movieId);
                await using SqliteDataReader er = await ecmd.ExecuteReaderAsync(token);
                while (await er.ReadAsync(token))
                    (externalProviders ??= []).Add(er.GetString(0).Trim());
            }
        }
        return (code, scraped, isStandard, isPublicOrCinema, (IReadOnlyList<string>?)studios ?? [], (IReadOnlyList<string>?)externalProviders ?? []);
    }

    private static async Task<List<MovieVideoFile>> ReadMovieVideoFilesAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, long movieId, CancellationToken token)
    {
        bool hasPartIndex = await ColumnExistsAsync(c, tx, "MediaFiles", "PartIndex", token);
        bool hasEdition = await ColumnExistsAsync(c, tx, "MediaFiles", "Edition", token);
        bool hasStorageType = await TableExistsAsync(c, tx, "Libraries", token)
            && await ColumnExistsAsync(c, tx, "Libraries", "StorageType", token);
        string partExpr = hasPartIndex ? "f.PartIndex" : "NULL";
        string editionExpr = hasEdition ? "f.Edition" : "NULL";
        string storageExpr = hasStorageType ? "COALESCE(l.StorageType,'local')" : "'local'";
        string joinLibraries = hasStorageType ? "LEFT JOIN Libraries l ON l.Id=f.LibraryId" : "";
        var files = new List<MovieVideoFile>();
        await using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx as SqliteTransaction;
        cmd.CommandText = $"""
            SELECT f.Id, COALESCE(f.FilePath,''), COALESCE(f.FileName,''), {partExpr}, {editionExpr}, COALESCE(f.IsPrimary,0), COALESCE(f.CreatedAt,''), {storageExpr}
              FROM MediaFiles f
              {joinLibraries}
             WHERE f.MovieId=$id AND f.MediaType='Video' AND COALESCE(f.ExistsState,'')<>'Missing'
             ORDER BY f.IsPrimary DESC, f.Id
            """;
        cmd.Parameters.AddWithValueSafe("$id", movieId);
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token)) {
            string storage = r.IsDBNull(7) ? "local" : r.GetString(7);
            bool isCloud = CloudLibraryPolicy.IsCloud(storage);
            files.Add(new(
                r.GetInt64(0),
                r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : Convert.ToInt32(r.GetInt64(3)),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.GetInt64(5) == 1,
                r.GetString(6),
                isCloud));
        }
        return files;
    }

    private static async Task<HashSet<long>> ReadCloudSubtitleMediaFileIdsAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, long movieId, CancellationToken token)
    {
        var ids = new HashSet<long>();
        if (!await TableExistsAsync(c, tx, "CloudSubtitleFiles", token))
            return ids;
        await using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx as SqliteTransaction;
        cmd.CommandText = "SELECT DISTINCT MediaFileId FROM CloudSubtitleFiles WHERE MovieId=$id";
        cmd.Parameters.AddWithValueSafe("$id", movieId);
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token)) {
            if (!r.IsDBNull(0)) ids.Add(r.GetInt64(0));
        }
        return ids;
    }

    private static async Task<HashSet<string>> ReadExistingTagNamesAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, long movieId, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx as SqliteTransaction;
        cmd.CommandText = "SELECT t.Name FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=$id";
        cmd.Parameters.AddWithValueSafe("$id", movieId);
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token)) if (!r.IsDBNull(0)) names.Add(r.GetString(0).Trim());
        return names;
    }

    private static Task<HashSet<long>> ReadExcludedTagIdsAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, long movieId, CancellationToken token) =>
        MovieManualEditLocks.ReadExcludedTagIdsAsync(c, tx, movieId, token);

    private static async Task<bool> IsFieldManuallyLockedAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, long movieId, string fieldName, CancellationToken token)
    {
        HashSet<string> locked = await MovieManualEditLocks.ReadLockedFieldsAsync(c, tx, movieId, token);
        return MovieManualEditLocks.IsLocked(locked, fieldName);
    }

    internal static async Task<int> ReconcileLegacyMosaicCategoriesAsync(string databasePath, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath)) return 0;
        await using var connection = new SqliteConnection(SqliteQueryHelpers.BuildConnectionString(databasePath, SqliteOpenMode.ReadWrite));
        await connection.OpenAsync(token);
        await SqlitePriority.ConfigureForegroundConnectionAsync(connection, SqliteOpenMode.ReadWrite, token);
        return await ReconcileLegacyMosaicCategoriesAsync(connection, token);
    }

    internal static async Task<int> ReconcileLegacyMosaicCategoriesAsync(SqliteConnection connection, CancellationToken token)
    {
        if (!await TableExistsAsync(connection, null, "TagCategories", token)) return 0;

        // Clean up the historical personal seed category "8888" from migration 0029 ONLY when it is
        // completely empty (zero assigned tags), preserving any user-populated tags untouched.
        if (await TableExistsAsync(connection, null, "Tags", token)
            && await ColumnExistsAsync(connection, null, "Tags", "CategoryId", token)) {
            await ExecuteNonQueryAsync(connection, null, """
                DELETE FROM TagCategories
                 WHERE IsSystem = 0
                   AND (Name = '8888' OR NormalizedName = '8888')
                   AND NOT EXISTS (SELECT 1 FROM Tags t WHERE t.CategoryId = TagCategories.Id)
                """, token);
        }

        // Also rescue any non-rating custom tags accidentally assigned to the locked system "评分" category.
        if (await TableExistsAsync(connection, null, "Tags", token)
            && await ColumnExistsAsync(connection, null, "Tags", "CategoryId", token)) {
            long misplacedCount = await ScalarLongAsync(connection, null, """
                SELECT COUNT(*)
                  FROM Tags t
                  JOIN TagCategories c ON c.Id = t.CategoryId
                 WHERE c.IsSystem = 1
                   AND t.Source IN ('User','LegacyLabel','NFO')
                   AND t.Name NOT IN ('五星','四星','三星','二星','一星')
                """, token);
            if (misplacedCount > 0) {
                string rescueAt = DateTimeOffset.UtcNow.ToString("O");
                await using var rescueTx = await connection.BeginTransactionAsync(token);
                long fallbackCatId = await EnsureCategoryAsync(connection, rescueTx, SubtitleCategory, rescueAt, token);
                await ExecuteNonQueryAsync(connection, rescueTx, """
                    UPDATE Tags
                       SET CategoryId = $cat, UpdatedAt = $at
                     WHERE CategoryId IN (SELECT Id FROM TagCategories WHERE IsSystem = 1)
                       AND Source IN ('User','LegacyLabel','NFO')
                       AND Name NOT IN ('五星','四星','三星','二星','一星')
                    """, token, ("$cat", fallbackCatId), ("$at", rescueAt));
                await rescueTx.CommitAsync(token);
            }
        }

        var legacyIds = new List<long>();
        await using (SqliteCommand q = connection.CreateCommand()) {
            q.CommandText = """
                SELECT Id
                  FROM TagCategories
                 WHERE Name IN ('骑兵 / 步兵','骑兵/步兵')
                    OR NormalizedName IN ('骑兵 / 步兵','骑兵/步兵')
                 ORDER BY CASE WHEN Name='骑兵 / 步兵' THEN 0 ELSE 1 END, SortOrder, Id
                """;
            await using SqliteDataReader r = await q.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) legacyIds.Add(r.GetInt64(0));
        }
        if (legacyIds.Count == 0) return 0;

        long existingMosaicId = await ScalarLongAsync(connection, null,
            "SELECT COALESCE(MAX(Id),0) FROM TagCategories WHERE NormalizedName='马赛克' COLLATE NOCASE OR Name='马赛克' COLLATE NOCASE", token);
        string at = DateTimeOffset.UtcNow.ToString("O");

        await using var tx = await connection.BeginTransactionAsync(token);
        long targetId = existingMosaicId > 0 ? existingMosaicId : legacyIds[0];
        if (existingMosaicId <= 0) {
            await ExecuteNonQueryAsync(connection, tx,
                "UPDATE TagCategories SET Name='马赛克', NormalizedName='马赛克', UpdatedAt=$at WHERE Id=$target",
                token, ("$at", at), ("$target", targetId));
        }

        foreach (long legacyId in legacyIds) {
            if (legacyId == targetId) continue;
            await ExecuteNonQueryAsync(connection, tx,
                "UPDATE Tags SET CategoryId=$target, UpdatedAt=$at WHERE CategoryId=$legacy",
                token, ("$target", targetId), ("$at", at), ("$legacy", legacyId));
            await ExecuteNonQueryAsync(connection, tx,
                "DELETE FROM TagCategories WHERE Id=$legacy",
                token, ("$legacy", legacyId));
        }
        await tx.CommitAsync(token);
        return legacyIds.Count;
    }

    private static async Task<long> EnsureCategoryAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, string categoryName, string at, CancellationToken token)
    {
        string normalized = Normalize(categoryName);
        string compact = Regex.Replace(normalized, @"\s+", "");
        long existing = await ScalarLongAsync(c, tx,
            "SELECT COALESCE(MAX(Id),0) FROM TagCategories WHERE NormalizedName=$name COLLATE NOCASE OR replace(NormalizedName,' ','')=$compact COLLATE NOCASE",
            token, ("$name", normalized), ("$compact", compact));
        if (existing > 0) return existing;
        return await ScalarLongAsync(c, tx,
            "INSERT INTO TagCategories(Name,NormalizedName,SortOrder,IsSystem,CreatedAt,UpdatedAt) VALUES($name,$normalized,COALESCE((SELECT MAX(SortOrder)+1 FROM TagCategories),0),0,$at,$at); SELECT last_insert_rowid();",
            token, ("$name", categoryName), ("$normalized", normalized), ("$at", at));
    }

    private static async Task<long> EnsureCustomTagAsync(
        SqliteConnection c, System.Data.Common.DbTransaction? tx, string tagName, long? categoryId, string at, CancellationToken token)
    {
        bool hasCategoryColumn = categoryId.HasValue && await ColumnExistsAsync(c, tx, "Tags", "CategoryId", token);
        string normalized = Normalize(tagName);
        await using (SqliteCommand check = c.CreateCommand()) {
            check.Transaction = tx as SqliteTransaction;
            check.CommandText = hasCategoryColumn
                ? "SELECT Id, COALESCE(Source,''), CategoryId FROM Tags WHERE NormalizedName=$name COLLATE NOCASE OR Name=$raw COLLATE NOCASE ORDER BY CASE WHEN Source IN ('User','LegacyLabel') THEN 0 ELSE 1 END, Id LIMIT 1"
                : "SELECT Id, COALESCE(Source,''), NULL FROM Tags WHERE NormalizedName=$name COLLATE NOCASE OR Name=$raw COLLATE NOCASE ORDER BY CASE WHEN Source IN ('User','LegacyLabel') THEN 0 ELSE 1 END, Id LIMIT 1";
            check.Parameters.AddWithValueSafe("$name", normalized);
            check.Parameters.AddWithValueSafe("$raw", tagName);
            await using SqliteDataReader reader = await check.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token)) {
                long id = reader.GetInt64(0);
                string source = reader.GetString(1);
                bool missingCategory = hasCategoryColumn && reader.IsDBNull(2);
                await reader.DisposeAsync();
                if (!source.Equals("User", StringComparison.OrdinalIgnoreCase) && !source.Equals("LegacyLabel", StringComparison.OrdinalIgnoreCase)) {
                    if (hasCategoryColumn) {
                        await ExecuteNonQueryAsync(c, tx,
                            "UPDATE Tags SET Source='User', CategoryId=COALESCE(CategoryId,$category), UpdatedAt=$at WHERE Id=$id",
                            token, ("$category", categoryId!.Value), ("$at", at), ("$id", id));
                    } else {
                        await ExecuteNonQueryAsync(c, tx,
                            "UPDATE Tags SET Source='User', UpdatedAt=$at WHERE Id=$id",
                            token, ("$at", at), ("$id", id));
                    }
                } else if (missingCategory) {
                    await ExecuteNonQueryAsync(c, tx,
                        "UPDATE Tags SET CategoryId=$category, UpdatedAt=$at WHERE Id=$id",
                        token, ("$category", categoryId!.Value), ("$at", at), ("$id", id));
                }
                return id;
            }
        }
        return hasCategoryColumn
            ? await ScalarLongAsync(c, tx,
                "INSERT INTO Tags(Name,NormalizedName,Source,CategoryId,CreatedAt,UpdatedAt) VALUES($name,$normalized,'User',$category,$at,$at); SELECT last_insert_rowid();",
                token, ("$name", tagName), ("$normalized", normalized),
                ("$category", categoryId!.Value), ("$at", at))
            : await ScalarLongAsync(c, tx,
                "INSERT INTO Tags(Name,NormalizedName,Source,CreatedAt,UpdatedAt) VALUES($name,$normalized,'User',$at,$at); SELECT last_insert_rowid();",
                token, ("$name", tagName), ("$normalized", normalized), ("$at", at));
    }

    internal static string? ExtractDedicatedFolderHint(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        string normalized = filePath.Replace('\\', '/').TrimEnd('/');
        int lastSlash = normalized.LastIndexOf('/');
        if (lastSlash <= 0) return null;
        string parentPath = normalized[..lastSlash];
        int prevSlash = parentPath.LastIndexOf('/');
        string folderName = prevSlash >= 0 ? parentPath[(prevSlash + 1)..] : parentPath;
        if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith("media-roots", StringComparison.OrdinalIgnoreCase))
            return null;
        if (GlobalSubtitlePattern.IsMatch(folderName) || GlobalUncensoredPattern.IsMatch(folderName)
            || GlobalCrackedPattern.IsMatch(folderName) || GlobalCensoredPattern.IsMatch(folderName)
            || CodeSpanPattern.IsMatch(folderName))
            return folderName;
        return null;
    }

    private static string ExtractStem(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : MediaFileExtensions.StripKnownExtension(value);

    private static string Normalize(string value) =>
        string.Join(' ', (value ?? string.Empty).Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    private static async Task<bool> TableExistsAsync(SqliteConnection c, System.Data.Common.DbTransaction? tx, string table, CancellationToken token)
    {
        string key = $"{c.DataSource}|{table}";
        if (TableExistsCache.TryGetValue(key, out bool cached) && cached) return true;
        bool exists = await SqlitePriority.TableExistsAsync(c, table, token, tx as SqliteTransaction);
        if (exists) TableExistsCache[key] = true;
        return exists;
    }

    private static async Task<bool> ColumnExistsAsync(SqliteConnection c, System.Data.Common.DbTransaction? tx, string table, string column, CancellationToken token)
    {
        string key = $"{c.DataSource}|{table}.{column}";
        if (TableExistsCache.TryGetValue(key, out bool cached) && cached) return true;
        bool exists = await SqlitePriority.ColumnExistsAsync(c, table, column, token, tx as SqliteTransaction);
        if (exists) TableExistsCache[key] = true;
        return exists;
    }

    private static async Task<int> ExecuteNonQueryAsync(SqliteConnection c, System.Data.Common.DbTransaction? tx, string sql, CancellationToken token, params (string, object?)[] parameters)
    {
        await using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx as SqliteTransaction;
        cmd.CommandText = sql;
        foreach ((string k, object? v) in parameters) cmd.Parameters.AddWithValueSafe(k, v ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(token);
    }

    private static async Task<long> ScalarLongAsync(SqliteConnection c, System.Data.Common.DbTransaction? tx, string sql, CancellationToken token, params (string, object?)[] parameters)
    {
        await using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx as SqliteTransaction;
        cmd.CommandText = sql;
        foreach ((string k, object? v) in parameters) cmd.Parameters.AddWithValueSafe(k, v ?? DBNull.Value);
        object? raw = await cmd.ExecuteScalarAsync(token);
        return raw is null or DBNull ? 0L : Convert.ToInt64(raw);
    }
}
