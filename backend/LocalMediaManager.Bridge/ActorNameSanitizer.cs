using System.Text.RegularExpressions;

namespace LocalMediaManager.Bridge;

/// <summary>
/// Single source of truth for:
/// 1) Splitting parenthetical actor names such as "渚あいか（渚あいり）" / "神木彩（月雲よる）" into clean query terms;
/// 2) Detecting obvious web UI garbage strings scraped as actor names (e.g. "▼すべて表示する");
/// 3) Detecting amateur-video character persona descriptions (e.g. "さつきさん 27歳 結婚5年目 専業主婦")
///    so batch profile enrichment does not waste network calls on non-person labels.
/// </summary>
internal static class ActorNameSanitizer
{
    private static readonly Regex ParentheticalSegmentRegex = new(
        @"[（(]\s*([^（）()]+?)\s*[）)]",
        RegexOptions.Compiled);

    private static readonly Regex AliasSplitRegex = new(
        @"[,，/／、;；]+",
        RegexOptions.Compiled);

    private static readonly HashSet<string> ExactDirtyUiNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "すべて表示する", "すべて表示", "全て表示する", "全て表示", "もっと見る", "続きを読む",
        "閉じる", "折りたたむ", "一覧を見る", "詳細を見る", "出演者", "出演", "女優", "女優名",
        "キャスト", "スタッフ", "不明", "未知", "なし", "無し", "無名", "その他", "他",
        "画像を拡大する", "画像を拡大", "画像を縮小する", "画像を縮小", "拡大表示", "画像を表示",
        "画像を表示する", "サンプル画像", "出演者なし", "出演なし", "女優なし", "該当なし",
        "情報なし", "データなし", "登録なし", "覆面", "黒人",
        "unknown", "n/a", "na", "none", "null", "untitled", "-", "--", "---", "?", "？",
    };

    private static readonly Regex DirtyUiPatternRegex = new(
        @"^(?:[▼▲▶▷►▸▽△]+|(?:他|ほか)\s*\d+\s*名$|すべて表示|もっと見る|画像を(?:拡大|縮小)|<[a-z/!]|[\?？\*＊●○〇\-_=]+$|[A-Za-z]{2,6}-\d{2,5}$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Confirmed commercial AV stage names verified across JavBus / AVBase / gfriends / Wikipedia
    /// that intentionally contain words or suffixes otherwise used by amateur persona descriptions.
    /// </summary>
    private static readonly HashSet<string> KnownRealStageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "岡崎美女",
        "てんしちゃん",
        "マスクお姉さん",
        "りんごちゃん",
        "巨乳丸杏",
    };

    private static readonly Regex TrailingParentheticalRegex = new(
        @"^(.+?)\s*[（(]\s*([^（）()]+?)\s*[）)]$",
        RegexOptions.Compiled);

    private static readonly Regex InnerAgeOrMeasureRegex = new(
        @"(?:[0-9０-９]{2}\s*(?:歳|才|さい)?|年齢|[A-NＡ-Ｎ]\s*(?:カップ|cup|乳)|[0-9０-９]{3}\s*cm\b|[@＠])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AmateurPersonaRegex = new(
        @"(?:[0-9０-９]{2}\s*(?:歳|才|さい)|[0-9０-９]{1,2}\s*[?？]\s*(?:歳|才|さい)|[\(（]\s*[0-9０-９]{2}\s*[\)）]|年齢\s*[\(（]|[\(（]\s*仮名?\s*[\)）]|(?<=[\s　\)）0-9０-９])[@＠][^\s@＠]{1,20}|[0-9０-９]{3}\s*cm\b|[0-9０-９]{2,3}\s*%|(?<![A-Za-z])[A-NＡ-Ｎ]\s*(?:カップ|cup)(?![A-Za-z])|(?<![A-Za-z])[A-NＡ-Ｎ]乳|結婚\s*[0-9０-９]+\s*年目|●|〇〇生|秋〇原|〇カップ|専業主婦|看護師|バーテンダー|アパレル|雑誌編集|動物調教師|専門学生|古書店員|美容師|販売員|歯科衛生士|歯科助手|エレベーターガール|受付嬢|会社員|女教師|保母|保育士|事務員|女子大生|大学生|女子生徒|女子高生|女子校生|音大生|高三学妹|(?<![A-Za-z])(?:JD|JK|JC|OL|CA)(?![A-Za-z])|素人|人妻|若妻|(?:^新妻$|(?:淫乱|欲求不満|素人|美人|巨乳|爆乳|若|美|元|変態|ドスケベ)新妻|新妻(?:[\s　]|の|さん|ちゃん|[0-9０-９]))|幼妻|美少女|美小女|美女|美人|ドスケベ美女|エロギャル|純正大和撫子|色白少女|雰囲気の女の子|女優のたまご|美人トリマー|ファッションモデル|ラウンジ嬢|介護福祉士|豆腐屋|IT企業社長|テレビ局関係|アラサー|アラフォー|清楚系|清純系|清純可憐|小柄な|小柄ミニマム|小悪魔な|妹系|アイドルの妹|自称|欲求不満|雑魚マン|肉オナホ|マゾ雌|ジムのトレーナー|パイパン|ハメ潮|潮吹き|中出し|生ハメ|初撮り|ナンパ|(?<![ァ-ヶー])ビッチ|変態|お姉さん|ギャル|フリーター|カフェ店員|コンビニ店員|キャバ嬢|ネイリスト|ウェイトレス|インストラクター|公務員|銀行員|社長秘書|家庭教師|塾講師|栄養士|薬剤師|介護士|理学療法士|巨乳|爆乳|美乳|貧乳|ちっぱい|デカ尻|スレンダー|色白|黒髪|美魔女|熟女|セレブ|お嬢様|\S+(?:さん|ちゃん)\s+\S{2,}|[0-9０-９]{2,3}\s*分(?:コース)?|新規\s*[0-9０-９]{2,3}\s*分|(?<=[\s　])コース$|^[\u3400-\u4DBF\u4E00-\u9FFF々ぁ-んァ-ヶーA-Za-z〇○●]{1,7}(?:さん|ちゃん)(?:[\(（](?:仮名?)?[\)）]?)?$|^[ぁ-んァ-ヶー]{2,6}ちゃ$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CjkInternalSpaceRegex = new(
        @"([\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF々ー])\s+([\u3040-\u30FF\u3400-\u4DBF\u4E00-\u9FFF々ー])",
        RegexOptions.Compiled);

    private static readonly HashSet<string> GenericShortAliasTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "jk", "jd", "jc", "js", "ol", "av", "ca", "gv", "hd", "4k", "vr", "fc",
    };

    private static readonly Regex PureDigitsRegex = new(@"^\d+$", RegexOptions.Compiled);
    private static readonly Regex AgeTokenRegex = new(@"^\d{1,3}\s*(?:歳|才|さい)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AtLocationSuffixRegex = new(@"\s*[@＠][^\s@＠]+", RegexOptions.Compiled);

    /// <summary>
    /// Common short English/Romaji words that frequently appear in Western/uncoded video titles
    /// (e.g. "You" from ゆう, "Ai" from あい, "May", "Hot", "Her", "Love", "Pink", "Girl", "Step", "Sis")
    /// and must NEVER be used for uncoded movie auto-matching or alias-based actor hijacking.
    /// </summary>
    private static readonly HashSet<string> UnsafeEnglishCommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ai", "you", "your", "yours", "her", "hers", "she", "him", "his", "the", "and", "for", "are", "was", "were",
        "can", "will", "let", "get", "got", "has", "had", "have", "make", "makes", "made", "not", "but", "all", "any",
        "our", "out", "off", "now", "how", "who", "why", "yes", "one", "two", "too", "way", "day", "new", "old", "big",
        "hot", "wet", "raw", "red", "blue", "pink", "black", "white", "gold", "dark", "deep", "hard", "soft", "fast",
        "slow", "wild", "cute", "nice", "good", "best", "real", "true", "pure", "full", "free", "open", "high", "long",
        "cum", "sex", "ass", "tit", "tits", "pussy", "cock", "dick", "fuck", "suck", "lick", "ride", "anal", "oral",
        "mom", "mum", "dad", "sis", "bro", "step", "stepsis", "stepsister", "stepmom", "girl", "girls", "boy", "boys",
        "man", "men", "woman", "lady", "babe", "baby", "wife", "teen", "milf", "maid", "nurse", "boss", "star", "queen",
        "love", "kiss", "body", "tight", "sweet", "honey", "angel", "devil", "dream", "night", "party", "video", "movie",
        "clip", "part", "vol", "max", "min", "pro", "top", "sub", "dub", "unc", "ltx", "umr", "jav", "vip", "xxx", "cam",
        "fan", "pic", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec", "sun", "sky", "sea", "run", "fun", "win",
        "crazy", "enjoy", "stretch", "going", "where", "what", "when", "with", "from", "into", "over", "back", "down",
        "more", "most", "very", "just", "only", "here", "there", "this", "that", "they", "them", "then", "than", "like",
        "want", "need", "play", "home", "room", "pool", "bath", "club", "show", "live", "solo", "teen", "asia", "asian",
        "japan", "tokyo", "china", "korea", "taiwan", "local", "media", "folder", "files", "download", "downloads",
        "its", "own", "try", "see", "say", "age", "bad", "bar", "bed", "bit", "box", "bus", "car", "cat", "cup", "cut",
        "dog", "dry", "ear", "eat", "end", "eye", "far", "fat", "few", "fit", "fix", "fly", "god", "guy", "hat", "hit",
        "job", "joy", "key", "kid", "lap", "law", "lay", "leg", "lie", "lip", "lot", "low", "mad", "map", "mix", "net",
        "odd", "oil", "pad", "pay", "pen", "pet", "pie", "pig", "pin", "pit", "pop", "pot", "pub", "put", "rat", "rid",
        "rip", "rob", "rod", "row", "rub", "rug", "sad", "sat", "saw", "set", "shy", "sin", "sip", "sit", "six", "sob",
        "son", "sum", "tab", "tag", "tap", "tax", "tea", "ten", "tie", "tip", "toe", "ton", "toy", "tub", "use", "van",
        "war", "wax", "web", "wig", "wit", "yet", "zip", "zoo", "uhd", "fhd", "mp4", "mkv", "avi", "mov", "wmv",
    };

    public static bool IsDirtyUiActorName(string? value)
    {
        string trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0) return false;
        if (trimmed.Contains('<') || trimmed.Contains('>') || trimmed.Contains('\uFFFD')) return true;
        if (DirtyUiPatternRegex.IsMatch(trimmed)) return true;
        if (IsExactDoubledPhrase(trimmed)) return true;
        string stripped = trimmed.TrimStart('▼', '▲', '▶', '▷', '►', '▸', '▽', '△', '・', '•', ' ');
        return ExactDirtyUiNames.Contains(stripped);
    }

    private static bool IsExactDoubledPhrase(string trimmed)
    {
        if (trimmed.Length < 5) return false;
        // Catches exact doubled scrapes like "かすみ 28歳 Webデザイナー  かすみ 28歳 Webデザイナー".
        string normalized = Regex.Replace(trimmed, @"\s+", " ").Trim();
        int len = normalized.Length;
        if (len < 5 || len % 2 == 0) return false;
        int mid = len / 2;
        if (normalized[mid] != ' ') return false;
        ReadOnlySpan<char> left = normalized.AsSpan(0, mid);
        ReadOnlySpan<char> right = normalized.AsSpan(mid + 1);
        return left.Length >= 2 && left.Equals(right, StringComparison.OrdinalIgnoreCase);
    }

    private static bool RawIsAmateurPersonaName(string trimmed)
    {
        if (trimmed.Length == 0) return false;
        if (KnownRealStageNames.Contains(trimmed)) return false;
        if (AmateurPersonaRegex.IsMatch(trimmed)) return true;
        if (trimmed.Length >= 8 && (trimmed.Contains('！') || trimmed.Contains('!'))) return true;
        if (trimmed.Length >= 10 && (trimmed.Contains('/') || trimmed.Contains('／'))
            && Regex.IsMatch(trimmed, @"[0-9０-９]"))
            return true;
        return false;
    }

    /// <summary>
    /// Rescues real full-name actresses whose provider credit appends a parenthetical label/genre/provisional tag,
    /// e.g. "朝倉琴美(人妻斬り)", "青山愛 (熟女)", "相川真琴 ( 熟女倶楽部)", "空海(黒ギャル)", "永瀬双葉（仮）", "佐久間ルイ（自称）".
    /// Never rescues short kana handles or age/measurement persona strings like "まり(22)@新宿" or "れいちゃん(20歳)".
    /// </summary>
    public static bool TryStripParentheticalLabelForRealActor(string? value, out string baseName)
    {
        baseName = string.Empty;
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0) return false;
        Match m = TrailingParentheticalRegex.Match(trimmed);
        if (!m.Success) return false;
        string outer = m.Groups[1].Value.Trim();
        string inner = m.Groups[2].Value.Trim();
        if (outer.Length < 2 || inner.Length == 0) return false;
        if (IsDirtyUiActorName(outer) || RawIsAmateurPersonaName(outer)) return false;
        if (InnerAgeOrMeasureRegex.IsMatch(inner)) return false;

        bool isProvisional = inner is "仮" or "仮名" or "自称";
        bool hasHan = outer.Any(ch => ch is >= '\u3400' and <= '\u4DBF' || ch is >= '\u4E00' and <= '\u9FFF');
        if (!hasHan) return false;
        string canon = ActorCatalogService.CanonicalKey(outer);
        if (isProvisional ? canon.Length < 3 : canon.Length < 2) return false;
        if (ActorCatalogService.IsGenericOrPlaceholderActorToken(outer, canon)) return false;

        baseName = outer;
        return true;
    }

    /// <summary>
    /// Normalizes incoming scraped actor names by stripping persona/genre parenthetical labels from confirmed full names
    /// (e.g. "朝倉琴美(人妻斬り)" -> "朝倉琴美") while preserving genuine alias parentheticals like "美谷朱音（美谷朱里）".
    /// </summary>
    public static string NormalizeIncomingActorName(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0) return string.Empty;
        if (RawIsAmateurPersonaName(trimmed) && TryStripParentheticalLabelForRealActor(trimmed, out string baseName))
            return baseName;
        return trimmed;
    }

    public static bool IsAmateurPersonaName(string? value)
    {
        string trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0) return false;
        if (KnownRealStageNames.Contains(trimmed)) return false;
        if (TryStripParentheticalLabelForRealActor(trimmed, out _)) return false;
        return RawIsAmateurPersonaName(trimmed);
    }

    public static bool IsHonorificAmateurHandle(string? value)
    {
        string trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0 || KnownRealStageNames.Contains(trimmed)) return false;
        return Regex.IsMatch(trimmed, @"^(?:[\u3400-\u4DBF\u4E00-\u9FFF々ぁ-んァ-ヶーA-Za-z〇○●]{1,7}(?:さん|ちゃん)(?:[\(（](?:仮名?)?[\)）]?)?|[ぁ-んァ-ヶー]{2,6}ちゃ)$");
    }

    /// <summary>
    /// When an amateur-series credit appends さん/ちゃん to a full real kanji actress name
    /// (e.g. "美咲かんなさん" -> "美咲かんな", "七瀬かのんさん" -> "七瀬かのん"), extracts the safe full-name base
    /// so sync can link to an already-existing confirmed actress in DB without creating amateur buckets.
    /// Rejects short surnames/first names like "小林さん" ("小林" len 2) or "かんなさん" (pure kana).
    /// </summary>
    public static bool TryExtractHonorificBaseForKnownActor(string? value, out string baseName)
    {
        baseName = string.Empty;
        string trimmed = (value ?? string.Empty).Trim();
        if (!IsHonorificAmateurHandle(trimmed)) return false;
        string cleaned = Regex.Replace(trimmed, @"[\(（](?:仮名?)?[\)）]?$", string.Empty).Trim();
        string candidate;
        if (cleaned.EndsWith("さん", StringComparison.Ordinal)) candidate = cleaned[..^2].Trim();
        else if (cleaned.EndsWith("ちゃん", StringComparison.Ordinal)) candidate = cleaned[..^3].Trim();
        else return false;
        if (!IsKanjiFullActorName(candidate)) return false;
        baseName = candidate;
        return true;
    }

    public static bool IsGenericShortAliasToken(string? value)
    {
        string trimmed = (value ?? "").Trim();
        return trimmed.Length > 0 && GenericShortAliasTokens.Contains(trimmed);
    }

    public static bool HasExplicitMaleAlias(string? alias)
    {
        if (string.IsNullOrWhiteSpace(alias)) return false;
        foreach (string part in AliasSplitRegex.Split(alias)) {
            string token = part.Trim();
            if (token.Length == 0) continue;
            if (token.Equals("男優", StringComparison.OrdinalIgnoreCase)
                || token.Equals("AV男優", StringComparison.OrdinalIgnoreCase)
                || token.Equals("男优", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsMaleActor(object? gender, string? alias) =>
        IsMaleGenderValue(gender) || HasExplicitMaleAlias(alias);

    public static bool IsMaleGenderValue(object? raw)
    {
        if (raw is null or DBNull) return false;
        if (raw is int i) return i == 1;
        if (raw is long l) return l == 1;
        string text = Convert.ToString(raw)?.Trim() ?? "";
        return text is "1"
            || text.Equals("Male", StringComparison.OrdinalIgnoreCase)
            || text.Equals("M", StringComparison.OrdinalIgnoreCase)
            || text.Equals("男", StringComparison.OrdinalIgnoreCase)
            || text.Equals("男性", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ultra-short generic names that cannot uniquely identify one actress across databases
    /// (e.g. "あい", "爱", "あや", "りな", "Ai", "Yu", "You", "May").
    /// Explicitly excludes 3-letter non-stopword ASCII stage names (Nia/RUU/RIO/Aoi),
    /// &gt;=4-letter ASCII stage names (JULIA/RION/AIKA/miru), and &gt;=2-Han names (似鳥/小桃).
    /// </summary>
    public static bool IsUltraShortGenericName(string? raw, string? precomputedCanon = null)
    {
        string canon = precomputedCanon ?? ActorCatalogService.CanonicalKey(raw);
        if (canon.Length == 0) return true;
        bool hasHan = false;
        bool hasKana = false;
        foreach (char ch in raw ?? string.Empty) {
            if (ch is >= '\u3400' and <= '\u4DBF' || ch is >= '\u4E00' and <= '\u9FFF') hasHan = true;
            else if (ch is >= '\u3040' and <= '\u30FF') hasKana = true;
        }
        if (hasHan) return canon.Length <= 1;
        if (hasKana) return canon.Length <= 2;
        return canon.Length <= 2 || IsExplicitEnglishStopword(raw);
    }

    /// <summary>
    /// True for 1-3 character pure Kana given-name buckets without surnames, Han characters, or ASCII
    /// (e.g. "あい", "ゆい", "ナナ", "さら", "ほのか", "みさき", "みつき", "つぼみ").
    /// Amateur labels frequently reuse 2-3 kana first names across unrelated performers; these rows must
    /// NEVER hijack full-name actresses via alias matching and must reject multi-surname alias pollution.
    /// </summary>
    public static bool IsShortPureKanaName(string? raw, string? precomputedCanon = null)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0) return false;
        string canon = precomputedCanon ?? ActorCatalogService.CanonicalKey(trimmed);
        if (canon.Length is < 1 or > 3) return false;
        bool hasKana = false;
        foreach (char ch in trimmed) {
            if (ch is >= '\u3400' and <= '\u4DBF' || ch is >= '\u4E00' and <= '\u9FFF') return false;
            if (char.IsAsciiLetterOrDigit(ch)) return false;
            if (ch is >= '\u3040' and <= '\u30FF') hasKana = true;
        }
        if (!hasKana) return false;
        foreach (char ch in canon) {
            if (ch is not (>= '\u3040' and <= '\u30FF')) return false;
        }
        return true;
    }

    /// <summary>
    /// Counts disjoint leading-surname clusters among Han full-name aliases.
    /// Simplified/traditional or spelling variants of the same surname (e.g. "橋本ありな" &amp; "桥本有菜" sharing '本',
    /// or "伊東める" &amp; "伊藤梅尔" sharing '伊') collapse into 1 cluster, while unrelated surnames
    /// (e.g. "古川ほのか", "辻井ほのか", "桜わかな") form distinct clusters (&gt;= 2).
    /// </summary>
    public static int CountDisjointKanjiFullSurnames(IEnumerable<string>? aliases)
    {
        if (aliases is null) return 0;
        var prefixes = new List<string>();
        foreach (string alias in aliases) {
            if (!IsKanjiFullActorName(alias)) continue;
            string canon = ActorCatalogService.CanonicalKey(alias);
            if (canon.Length < 3) continue;
            string prefix = canon[..2];
            if (!prefixes.Contains(prefix, StringComparer.Ordinal))
                prefixes.Add(prefix);
        }
        if (prefixes.Count <= 1) return prefixes.Count;

        int n = prefixes.Count;
        int[] parent = Enumerable.Range(0, n).ToArray();
        int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        static bool SharesHanOrExact(string a, string b)
        {
            if (a == b) return true;
            foreach (char ca in a) {
                bool caHan = ca is >= '\u3400' and <= '\u4DBF' || ca is >= '\u4E00' and <= '\u9FFF';
                if (!caHan) continue;
                if (b.Contains(ca)) return true;
            }
            return false;
        }

        for (int i = 0; i < n; i++) {
            for (int j = i + 1; j < n; j++) {
                if (SharesHanOrExact(prefixes[i], prefixes[j])) {
                    int ri = Find(i);
                    int rj = Find(j);
                    if (ri != rj) parent[rj] = ri;
                }
            }
        }

        var roots = new HashSet<int>();
        for (int i = 0; i < n; i++) roots.Add(Find(i));
        return roots.Count;
    }

    /// <summary>
    /// True when the token contains at least one Han (CJK Ideograph) character and forms a full name
    /// (canonical length >= 3, e.g. 根尾あかり / 美園和花 / 太田さえこ / 小嶋亜美).
    /// Pure Kana readings (みそのわか) and pure Latin/Romaji variants (Misono Waka) return false,
    /// preventing Amane's 3-script aliases per real stage name from being miscounted as distinct people.
    /// </summary>
    public static bool IsKanjiFullActorName(string? raw, string? precomputedCanon = null)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0 || IsDirtyUiActorName(trimmed) || IsAmateurPersonaName(trimmed))
            return false;
        string canon = precomputedCanon ?? ActorCatalogService.CanonicalKey(trimmed);
        if (canon.Length < 3 || ActorCatalogService.IsGenericOrPlaceholderActorToken(trimmed, canon))
            return false;
        foreach (char ch in trimmed) {
            if (ch is >= '\u3400' and <= '\u4DBF' || ch is >= '\u4E00' and <= '\u9FFF')
                return true;
        }
        return false;
    }

    /// <summary>
    /// True ONLY when an ASCII token is explicitly listed in UnsafeEnglishCommonWords (e.g. "You", "May", "Her", "Hot"),
    /// without rejecting distinctive 3-letter stage names like "Nia", "RUU", "RIO", or "Aoi".
    /// </summary>
    public static bool IsExplicitEnglishStopword(string? raw)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0 || !trimmed.All(ch => ch < 128)) return false;
        string alphaOnly = Regex.Replace(trimmed, @"[^A-Za-z]+", "");
        if (alphaOnly.Length == 0) return false;
        return UnsafeEnglishCommonWords.Contains(trimmed)
            || UnsafeEnglishCommonWords.Contains(alphaOnly);
    }

    public static bool IsUnsafeEnglishCommonWord(string? raw)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length == 0) return true;
        if (!trimmed.All(ch => ch < 128)) return false;
        string alphaOnly = Regex.Replace(trimmed, @"[^A-Za-z]+", "");
        if (alphaOnly.Length < 4) return true;
        return UnsafeEnglishCommonWords.Contains(trimmed)
            || UnsafeEnglishCommonWords.Contains(alphaOnly);
    }

    /// <summary>
    /// True ONLY for a 3-letter pure ASCII alphabetic custom primary name that is NOT an English stopword
    /// (e.g. "Bob", "Mia", "Eva"). Only permitted inside explicit brackets ([Bob] / 【Bob】) or exact folder match —
    /// NEVER in free-text sentences and NEVER for scraped aliases.
    /// </summary>
    public static bool IsSafeShortAsciiPrimaryToken(string? raw)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length != 3) return false;
        if (!trimmed.All(char.IsAsciiLetter)) return false;
        if (IsDirtyUiActorName(trimmed) || IsAmateurPersonaName(trimmed)) return false;
        return !UnsafeEnglishCommonWords.Contains(trimmed)
            && !ActorCatalogService.IsGenericOrPlaceholderActorToken(trimmed, trimmed.ToLowerInvariant());
    }

    /// <summary>
    /// Strict safety guard for tokens used in uncoded/Western movie title &amp; folder matching.
    /// Blocks &lt;4-char ASCII, common English words (you/her/can/hot/may/love/...), punctuation-padded tokens,
    /// &lt;=2-char kana (あい), &lt;=1-char Han (爱), dirty UI names, and generic placeholders,
    /// while preserving valid 2-Han Chinese custom creator names (e.g. 小桃 / 糖心) and distinctive English/CJK names.
    /// </summary>
    public static bool IsSafeTokenForUncodedMatch(string? raw)
    {
        string trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length < 2) return false;
        if (IsDirtyUiActorName(trimmed) || IsAmateurPersonaName(trimmed)) return false;
        string canon = ActorCatalogService.CanonicalKey(trimmed);
        if (canon.Length < 2 || ActorCatalogService.IsGenericOrPlaceholderActorToken(trimmed, canon))
            return false;
        if (IsUltraShortGenericName(trimmed, canon))
            return false;
        if (trimmed.All(ch => ch < 128)) {
            if (IsUnsafeEnglishCommonWord(trimmed)) return false;
            string[] words = trimmed.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return false;
            if (words.Length == 1)
                return canon.Length >= 4 && !UnsafeEnglishCommonWords.Contains(words[0]);
            // Multi-word ASCII: require at least one distinctive non-stopword word (>= 3 chars) and total canon >= 6
            return canon.Length >= 6 && words.Any(w => w.Length >= 3 && !UnsafeEnglishCommonWords.Contains(w));
        }
        return true;
    }

    public static bool IsSafeForAliasReverseMatch(string? raw)
    {
        string trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0 || IsDirtyUiActorName(trimmed) || IsAmateurPersonaName(trimmed))
            return false;
        string canon = ActorCatalogService.CanonicalKey(trimmed);
        return ActorCatalogService.IsSafeFullActorNameForGlobalAlias(trimmed, canon);
    }

    /// <summary>
    /// Expands a primary actor name (possibly containing parenthetical aliases like "渚あいか（渚あいり）")
    /// and existing aliases into clean deduplicated search terms in priority order:
    /// outer main name -> inner parenthetical alias(es) -> safe full existing aliases -> raw name fallback.
    /// Ultra-short / generic existing aliases (e.g. "あい", "みゆ", "りか") and unsafe parenthetical fragments
    /// are excluded from query expansion to prevent cross-actor snowballing on repeated enrichment runs.
    /// </summary>
    public static IReadOnlyList<string> ExpandQueryNames(string name, IReadOnlyList<string>? aliases = null)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddClean(string? candidate, bool isExtractedToken = false, bool requireSafeFullName = false)
        {
            string trimmed = (candidate ?? "").Trim();
            if (trimmed.Length == 0) return;
            if (isExtractedToken)
            {
                if (trimmed.Length <= 1) return;
                if (PureDigitsRegex.IsMatch(trimmed) || AgeTokenRegex.IsMatch(trimmed)) return;
                if (trimmed.StartsWith('@') || trimmed.StartsWith('＠')) return;
                if (IsDirtyUiActorName(trimmed) || IsAmateurPersonaName(trimmed)) return;
                if (IsUltraShortGenericName(trimmed)) return;
            }
            if (requireSafeFullName && !IsSafeForAliasReverseMatch(trimmed)) return;
            if (seen.Add(trimmed))
                ordered.Add(trimmed);
        }

        void ExpandSingle(string? raw, bool fromExistingAlias)
        {
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length == 0) return;
            if (fromExistingAlias && (IsDirtyUiActorName(trimmed) || IsAmateurPersonaName(trimmed)))
                return;

            string withoutAt = AtLocationSuffixRegex.Replace(trimmed, " ").Trim();
            MatchCollection matches = ParentheticalSegmentRegex.Matches(withoutAt);
            if (matches.Count > 0)
            {
                string outer = ParentheticalSegmentRegex.Replace(withoutAt, " ");
                outer = Regex.Replace(outer, @"\s+", " ").Trim();
                AddClean(outer, isExtractedToken: true, requireSafeFullName: true);

                foreach (Match match in matches)
                {
                    string inner = match.Groups[1].Value.Trim();
                    foreach (string part in AliasSplitRegex.Split(inner))
                        AddClean(part, isExtractedToken: true, requireSafeFullName: true);
                }
            }
            else if (!string.Equals(withoutAt, trimmed, StringComparison.Ordinal))
            {
                AddClean(withoutAt, isExtractedToken: true, requireSafeFullName: fromExistingAlias);
            }

            AddClean(trimmed, requireSafeFullName: fromExistingAlias);

            // For CJK/Kana names with internal spaces (e.g. "若菜 奈央", "柚月 あい", "ニキータ デニス"),
            // also query the space-stripped form so Amane/MetaTube can match cleanly.
            // Pure ASCII names ("John Doe") are intentionally untouched.
            if (CjkInternalSpaceRegex.IsMatch(trimmed))
            {
                string collapsed = trimmed;
                while (CjkInternalSpaceRegex.IsMatch(collapsed))
                    collapsed = CjkInternalSpaceRegex.Replace(collapsed, "$1$2");
                if (!string.Equals(collapsed, trimmed, StringComparison.Ordinal))
                    AddClean(collapsed, isExtractedToken: true, requireSafeFullName: fromExistingAlias);
            }
        }

        ExpandSingle(name, fromExistingAlias: false);
        if (aliases is not null)
        {
            int addedSafeAliases = 0;
            foreach (string alias in aliases)
            {
                int before = ordered.Count;
                ExpandSingle(alias, fromExistingAlias: true);
                if (ordered.Count > before && ++addedSafeAliases >= 6)
                    break;
            }
        }

        return ordered;
    }
}

/// <summary>
/// Lightweight persistence store in AppSettings tracking actor names explicitly deleted
/// as male/dirty actors so future metadata sync or NFO import does not resurrect them.
/// Manual actor creation, editing, or assignment automatically removes the name from the blocklist.
/// </summary>
public static class ActorGovernanceStore
{
    public const string BlockedActorNamesSettingKey = "actors.blockedNames.v1";

    public static string NormalizeKey(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public static async Task<HashSet<string>> ReadBlockedNamesAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        System.Data.Common.DbTransaction? tx = null,
        CancellationToken token = default)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, tx as Microsoft.Data.Sqlite.SqliteTransaction))
            return result;
        await using Microsoft.Data.Sqlite.SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx as Microsoft.Data.Sqlite.SqliteTransaction;
        cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$k LIMIT 1";
        cmd.Parameters.AddWithValueSafe("$k", BlockedActorNamesSettingKey);
        string? json = Convert.ToString(await cmd.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            foreach (string raw in System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [])
            {
                string key = NormalizeKey(raw);
                if (key.Length > 0) result.Add(key);
            }
        }
        catch (System.Text.Json.JsonException) { }
        return result;
    }

    public static async Task AddBlockedNamesAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        System.Data.Common.DbTransaction? tx,
        IEnumerable<string?> names,
        CancellationToken token = default)
    {
        string[] incoming = (names ?? [])
            .Select(NormalizeKey)
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (incoming.Length == 0) return;
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, tx as Microsoft.Data.Sqlite.SqliteTransaction))
            return;

        HashSet<string> current = await ReadBlockedNamesAsync(connection, tx, token);
        bool changed = false;
        foreach (string key in incoming)
            changed |= current.Add(key);
        if (!changed) return;

        await WriteBlockedNamesAsync(connection, tx, current, token);
    }

    public static async Task RemoveBlockedNamesAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        System.Data.Common.DbTransaction? tx,
        IEnumerable<string?> names,
        CancellationToken token = default)
    {
        string[] targets = (names ?? [])
            .Select(NormalizeKey)
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (targets.Length == 0) return;
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, tx as Microsoft.Data.Sqlite.SqliteTransaction))
            return;

        HashSet<string> current = await ReadBlockedNamesAsync(connection, tx, token);
        if (current.Count == 0) return;
        bool changed = false;
        foreach (string key in targets)
            changed |= current.Remove(key);
        if (!changed) return;

        await WriteBlockedNamesAsync(connection, tx, current, token);
    }

    private static async Task WriteBlockedNamesAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        System.Data.Common.DbTransaction? tx,
        HashSet<string> keys,
        CancellationToken token)
    {
        string[] sorted = keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        await using Microsoft.Data.Sqlite.SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx as Microsoft.Data.Sqlite.SqliteTransaction;
        cmd.CommandText = """
            INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
            VALUES($k, $v, 'json', $at)
            ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson, ValueType='json', UpdatedAt=excluded.UpdatedAt
            """;
        cmd.Parameters.AddWithValueSafe("$k", BlockedActorNamesSettingKey);
        cmd.Parameters.AddWithValueSafe("$v", System.Text.Json.JsonSerializer.Serialize(sorted));
        cmd.Parameters.AddWithValueSafe("$at", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(token);
    }
}
