namespace LocalMediaManager.Bridge;

public enum LibraryType
{
    Standard,
    Local,
    /// <summary>Folder hierarchy browsing; persisted separately for old schema compatibility.</summary>
    Folder,
    /// <summary>Read-only pre-organized library (Emby / MDCX / Kodi); persisted as Local + IsReadOnlySidecar=1.</summary>
    Imported,
    /// <summary>Mainstream cinema movie library scraped natively via TMDB; persisted as Local + IsTmdbMovie=1.</summary>
    MovieTmdb,
}

public enum LibrarySourceType
{
    LocalStorage,
    RemoteMount,
}

public enum LibraryAvailabilityStatus
{
    Online,
    Offline,
}

public enum ScreenshotStatus
{
    None,
    Pending,
    Processing,
    Completed,
    Failed,
}

public enum CoverSource
{
    None,
    Uploaded,
    Screenshot,
    Scraped,
}

public interface IVideoScreenshotService
{
    Task QueueAsync(long movieId, CancellationToken cancellationToken = default);
}

public static class MediaLibraryType
{
    public static LibraryType Parse(string? value) =>
        Enum.TryParse(value?.Trim(), ignoreCase: true, out LibraryType result)
            ? result
            : throw new ArgumentException("媒体库类型只支持 Standard、Local、Folder、Imported 或 MovieTmdb。");

    // Migrations 0031 (IsFolder), 0044 (IsReadOnlySidecar), and 0052 (IsTmdbMovie) extend library modes
    // without breaking the historical Libraries.LibraryType CHECK constraint.
    public static string StorageValue(LibraryType value) =>
        value is LibraryType.Folder or LibraryType.Imported or LibraryType.MovieTmdb
            ? nameof(LibraryType.Local)
            : value.ToString();

    public static LibraryType ResolveEffectiveType(string? storedType, bool isFolder, bool isReadOnlySidecar, bool isTmdbMovie = false)
    {
        if (isTmdbMovie || string.Equals(storedType, nameof(LibraryType.MovieTmdb), StringComparison.OrdinalIgnoreCase))
            return LibraryType.MovieTmdb;
        if (isReadOnlySidecar || string.Equals(storedType, nameof(LibraryType.Imported), StringComparison.OrdinalIgnoreCase))
            return LibraryType.Imported;
        if (isFolder || string.Equals(storedType, nameof(LibraryType.Folder), StringComparison.OrdinalIgnoreCase))
            return LibraryType.Folder;
        if (Enum.TryParse(storedType?.Trim(), ignoreCase: true, out LibraryType parsed))
            return parsed;
        return LibraryType.Standard;
    }

    public static string ResolveEffectiveTypeName(string? storedType, bool isFolder, bool isReadOnlySidecar, bool isTmdbMovie = false) =>
        ResolveEffectiveType(storedType, isFolder, isReadOnlySidecar, isTmdbMovie).ToString();

    public static string SqlEffectiveTypeExpression(
        string alias,
        bool hasLibraryType,
        bool hasIsFolder,
        bool hasIsReadOnlySidecar,
        bool hasIsTmdbMovie = false)
    {
        string baseExpr = hasLibraryType ? $"COALESCE({alias}.LibraryType,'Standard')" : "'Standard'";
        var whens = new List<string>(3);
        if (hasIsTmdbMovie) whens.Add($"WHEN COALESCE({alias}.IsTmdbMovie,0)=1 THEN 'MovieTmdb'");
        if (hasIsReadOnlySidecar) whens.Add($"WHEN COALESCE({alias}.IsReadOnlySidecar,0)=1 THEN 'Imported'");
        if (hasIsFolder) whens.Add($"WHEN COALESCE({alias}.IsFolder,0)=1 THEN 'Folder'");
        return whens.Count > 0 ? $"CASE {string.Join(" ", whens)} ELSE {baseExpr} END" : baseExpr;
    }

    public static string PublicOrCinemaLibraryPredicate(string alias, bool hasIsPublicSpace, bool hasIsTmdbMovie)
    {
        if (hasIsPublicSpace && hasIsTmdbMovie)
            return $"(COALESCE({alias}.IsPublicSpace,0)=1 OR COALESCE({alias}.IsTmdbMovie,0)=1)";
        if (hasIsPublicSpace)
            return $"COALESCE({alias}.IsPublicSpace,0)=1";
        if (hasIsTmdbMovie)
            return $"COALESCE({alias}.IsTmdbMovie,0)=1";
        return "0=1";
    }

    public static string PrivateLibraryPredicate(string alias, bool hasIsPublicSpace, bool hasIsTmdbMovie)
    {
        if (hasIsPublicSpace && hasIsTmdbMovie)
            return $"(COALESCE({alias}.IsPublicSpace,0)=0 AND COALESCE({alias}.IsTmdbMovie,0)=0)";
        if (hasIsPublicSpace)
            return $"COALESCE({alias}.IsPublicSpace,0)=0";
        if (hasIsTmdbMovie)
            return $"COALESCE({alias}.IsTmdbMovie,0)=0";
        return "1=1";
    }

    /// <summary>
    /// Single-source predicate excluding movies that only belong to public-space or cinema (MovieTmdb) libraries.
    /// </summary>
    public static string NotPublicOrCinemaMovieSql(string movieIdExpr, bool hasIsPublicSpace, bool hasIsTmdbMovie)
    {
        if (!hasIsPublicSpace && !hasIsTmdbMovie) return "1=1";
        string pubPred = PublicOrCinemaLibraryPredicate("psl", hasIsPublicSpace, hasIsTmdbMovie);
        string privPred = PrivateLibraryPredicate("psl2", hasIsPublicSpace, hasIsTmdbMovie);
        return $"NOT (EXISTS(SELECT 1 FROM MediaFiles psmf JOIN Libraries psl ON psl.Id=psmf.LibraryId WHERE psmf.MovieId={movieIdExpr} AND psmf.MediaType='Video' AND {pubPred}) AND NOT EXISTS(SELECT 1 FROM MediaFiles psmf2 LEFT JOIN Libraries psl2 ON psl2.Id=psmf2.LibraryId WHERE psmf2.MovieId={movieIdExpr} AND psmf2.MediaType='Video' AND {privPred}))";
    }

    /// <summary>
    /// Single-source predicate excluding entities (actors/directors/tags/series/studios) exclusively tied to public/cinema libraries.
    /// </summary>
    public static string NotPublicOrCinemaOnlyEntitySql(
        string relation,
        string key,
        string alias,
        bool hasIsPublicSpace,
        bool hasIsTmdbMovie,
        bool isActors,
        bool hasActorSource)
    {
        if (!hasIsPublicSpace && !hasIsTmdbMovie && !(isActors && hasActorSource)) return string.Empty;
        string privPred = PrivateLibraryPredicate("pl", hasIsPublicSpace, hasIsTmdbMovie);
        string hasPrivateMovieSql = (hasIsPublicSpace || hasIsTmdbMovie)
            ? $"EXISTS(SELECT 1 FROM {relation} pr JOIN MediaFiles pmf ON pmf.MovieId=pr.MovieId LEFT JOIN Libraries pl ON pl.Id=pmf.LibraryId WHERE pr.{key}={alias}.Id AND pmf.MediaType='Video' AND {privPred})"
            : $"EXISTS(SELECT 1 FROM {relation} pr WHERE pr.{key}={alias}.Id)";
        string clause = string.Empty;
        if (hasIsPublicSpace || hasIsTmdbMovie) {
            string pubPred = PublicOrCinemaLibraryPredicate("pbl", hasIsPublicSpace, hasIsTmdbMovie);
            clause += $" AND NOT (EXISTS(SELECT 1 FROM {relation} pbr JOIN MediaFiles pbmf ON pbmf.MovieId=pbr.MovieId JOIN Libraries pbl ON pbl.Id=pbmf.LibraryId WHERE pbr.{key}={alias}.Id AND pbmf.MediaType='Video' AND {pubPred}) AND NOT {hasPrivateMovieSql})";
        }
        if (isActors && hasActorSource) {
            clause += $" AND NOT (LOWER(COALESCE({alias}.Source,'')) IN ('douban','itunes','tmdb') AND NOT {hasPrivateMovieSql})";
        }
        return clause;
    }

    public static string ActivePrivateVideoExistsSql(
        string movieIdExpr,
        bool hasIsPublicSpace,
        bool hasIsTmdbMovie,
        bool primaryOnly = false)
    {
        string primaryCond = primaryOnly ? " AND hf.IsPrimary=1" : "";
        string privCond = (hasIsPublicSpace || hasIsTmdbMovie)
            ? $" AND (hf.LibraryId IS NULL OR (COALESCE(hfl.IsEnabled,1)=1 AND {PrivateLibraryPredicate("hfl", hasIsPublicSpace, hasIsTmdbMovie)}))"
            : " AND (hf.LibraryId IS NULL OR COALESCE(hfl.IsEnabled,1)=1)";
        return $"EXISTS(SELECT 1 FROM MediaFiles hf LEFT JOIN Libraries hfl ON hfl.Id=hf.LibraryId WHERE hf.MovieId={movieIdExpr}{primaryCond} AND hf.MediaType='Video' AND COALESCE(hf.ExistsState,'')<>'Missing'{privCond})";
    }
}

public static class MediaLibrarySourceType
{
    public static LibrarySourceType Parse(string? value) =>
        Enum.TryParse(value?.Trim(), ignoreCase: true, out LibrarySourceType result)
            ? result
            : throw new ArgumentException("媒体库来源类型只支持 LocalStorage 或 RemoteMount。");
}
