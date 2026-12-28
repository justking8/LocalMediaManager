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
}

public static class MediaLibrarySourceType
{
    public static LibrarySourceType Parse(string? value) =>
        Enum.TryParse(value?.Trim(), ignoreCase: true, out LibrarySourceType result)
            ? result
            : throw new ArgumentException("媒体库来源类型只支持 LocalStorage 或 RemoteMount。");
}
