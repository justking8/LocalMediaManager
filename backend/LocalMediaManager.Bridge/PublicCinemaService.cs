using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public sealed record PublicCinemaLibrarySummaryDto(long Id, string Name, long MovieCount);

public sealed record PublicCinemaMovieCardDto(
    long Id,
    string Title,
    string? OriginalTitle,
    string? ReleaseDate,
    int? Year,
    long DurationSeconds,
    double Rating,
    string ResolutionLabel,
    long FileSizeBytes,
    IReadOnlyList<string> Genres,
    string? Director,
    bool HasCover,
    string? CoverUrl,
    string? FanartUrl,
    int? TmdbId,
    bool Playable);

public sealed record PublicCinemaOverviewDto(
    bool HasPublicLibrary,
    long MovieCount,
    long ActorCount,
    long GenreCount,
    IReadOnlyList<PublicCinemaLibrarySummaryDto> Libraries,
    IReadOnlyList<PublicCinemaMovieCardDto> RecentMovies);

public sealed record PublicCinemaMoviePageDto(
    IReadOnlyList<PublicCinemaMovieCardDto> Items,
    long Total,
    int Page,
    int PageSize,
    IReadOnlyList<string> AvailableGenres,
    IReadOnlyList<PublicCinemaLibrarySummaryDto> Libraries);

public sealed record PublicCinemaActorDto(
    long Id,
    string Name,
    long MovieCount,
    bool HasAvatar,
    string? AvatarUrl);

public sealed record PublicCinemaGenreDto(string Name, long MovieCount);

public sealed record PublicCinemaMediaFileDto(
    long Id,
    string FileName,
    string Extension,
    long FileSizeBytes,
    string ResolutionLabel,
    long DurationSeconds,
    bool IsPrimary,
    bool IsRemoteCloud);

public sealed record PublicCinemaStillDto(long Id, string Type, string Url);

public sealed record PublicCinemaMovieDetailDto(
    long Id,
    string Title,
    string? OriginalTitle,
    string? ReleaseDate,
    int? Year,
    long DurationSeconds,
    double Rating,
    string? Description,
    string? Director,
    string? Studio,
    string? Series,
    string? Country,
    int? TmdbId,
    string ResolutionLabel,
    long FileSizeBytes,
    bool HasCover,
    string? CoverUrl,
    string? FanartUrl,
    IReadOnlyList<string> Genres,
    IReadOnlyList<PublicCinemaActorDto> Actors,
    IReadOnlyList<PublicCinemaStillDto> Stills,
    IReadOnlyList<PublicCinemaMediaFileDto> MediaFiles);

public sealed record PublicCinemaSubtitleTrackDto(
    int Index,
    string Label,
    string Language,
    string Format,
    string Url);

public sealed record PublicCinemaPlaybackPrefsDto(
    int SeekForwardSeconds = 30,
    int SeekBackwardSeconds = 5,
    bool DefaultMuted = false,
    bool RememberVolume = true,
    double Volume = 1.0,
    double PlaybackRate = 1.0,
    bool RememberProgress = true,
    int SubtitleFontSize = 40,
    string DefaultMode = "floating");

public sealed record PublicCinemaStreamTicketDto(
    string Token,
    DateTimeOffset ExpiresAt,
    string Url,
    string PlaybackMode,
    string? HlsUrl,
    string? TranscodeHlsUrl,
    double DurationSeconds,
    string? RepairReason,
    int? VideoHeight,
    bool IsRemoteCloud,
    long MediaFileId,
    IReadOnlyList<PublicCinemaSubtitleTrackDto> Subtitles,
    PublicCinemaPlaybackPrefsDto? PlaybackPrefs = null);

public sealed record PublicCinemaPlayableFile(
    long MediaFileId,
    string FilePath,
    int ResolutionHeight,
    bool IsRemoteCloud);

/// <summary>
/// Strictly isolated read-only service for the unauthenticated public cinema
/// space. Every query enforces Libraries.IsEnabled = 1 AND
/// COALESCE(Libraries.IsPublicSpace, 0) = 1 AND MovieTmdb library type. Private
/// libraries, private movies, private actors, private images, and raw filesystem
/// paths are never returned.
/// </summary>
public sealed class PublicCinemaService(string databasePath)
{
    private const string PublicMovieExistsSql = """
        EXISTS (
            SELECT 1
              FROM MediaFiles pmf
              JOIN Libraries pl ON pl.Id = pmf.LibraryId
             WHERE pmf.MovieId = m.Id
               AND pmf.MediaType = 'Video'
               AND COALESCE(pmf.ExistsState, '') <> 'Missing'
               AND pl.IsEnabled = 1
               AND COALESCE(pl.IsPublicSpace, 0) = 1
               AND (COALESCE(pl.IsTmdbMovie, 0) = 1 OR pl.LibraryType = 'MovieTmdb')
        )
        """;

    public async Task<bool> HasEnabledPublicLibraryAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return false;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return false;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Libraries WHERE IsEnabled=1 AND COALESCE(IsPublicSpace,0)=1 AND (COALESCE(IsTmdbMovie,0)=1 OR LibraryType='MovieTmdb')";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L) > 0;
    }

    public async Task<long> CountPublicMoviesAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return 0;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return 0;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(DISTINCT m.Id)
              FROM Movies m
             WHERE {PublicMovieExistsSql}
            """;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L);
    }

    public async Task<bool> IsPublicMovieAsync(long movieId, CancellationToken token = default)
    {
        if (movieId <= 0 || !File.Exists(databasePath)) return false;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return false;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
              FROM MediaFiles pmf
              JOIN Libraries pl ON pl.Id = pmf.LibraryId
             WHERE pmf.MovieId = $movieId
               AND pmf.MediaType = 'Video'
               AND COALESCE(pmf.ExistsState, '') <> 'Missing'
               AND pl.IsEnabled = 1
               AND COALESCE(pl.IsPublicSpace, 0) = 1
               AND (COALESCE(pl.IsTmdbMovie, 0) = 1 OR pl.LibraryType = 'MovieTmdb')
            """;
        cmd.Parameters.AddWithValueSafe("$movieId", movieId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L) > 0;
    }

    public async Task<bool> IsPublicActorAsync(long actorId, CancellationToken token = default)
    {
        if (actorId <= 0 || !File.Exists(databasePath)) return false;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return false;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(*)
              FROM MovieActors ma
              JOIN Movies m ON m.Id = ma.MovieId
             WHERE ma.ActorId = $actorId
               AND {PublicMovieExistsSql}
            """;
        cmd.Parameters.AddWithValueSafe("$actorId", actorId);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L) > 0;
    }

    public async Task<bool> IsPublicImageAssetAsync(long imageId, CancellationToken token = default)
    {
        if (imageId <= 0 || !File.Exists(databasePath)) return false;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return false;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MovieId, ActorId FROM Images WHERE Id=$id LIMIT 1";
        cmd.Parameters.AddWithValueSafe("$id", imageId);
        long? movieId = null;
        long? actorId = null;
        await using (SqliteDataReader reader = await cmd.ExecuteReaderAsync(token))
        {
            if (!await reader.ReadAsync(token)) return false;
            if (!reader.IsDBNull(0)) movieId = reader.GetInt64(0);
            if (!reader.IsDBNull(1)) actorId = reader.GetInt64(1);
        }
        if (movieId is > 0) return await IsPublicMovieAsync(movieId.Value, token);
        if (actorId is > 0) return await IsPublicActorAsync(actorId.Value, token);
        return false;
    }

    public async Task<PublicCinemaPlayableFile?> ResolvePlayablePublicFileAsync(long movieId, long? mediaFileId, CancellationToken token = default)
    {
        if (movieId <= 0 || !File.Exists(databasePath)) return null;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return null;
        bool hasStorageType = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "StorageType", token: token);
        bool hasResHeight = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionHeight", token: token);
        string storageExpr = hasStorageType ? "COALESCE(l.StorageType,'local')" : "'local'";
        string resExpr = hasResHeight ? "COALESCE(f.ResolutionHeight,0)" : "0";
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = mediaFileId is > 0
            ? $"""
              SELECT f.Id, COALESCE(f.FilePath,''), {resExpr}, {storageExpr}
                FROM MediaFiles f
                JOIN Libraries l ON l.Id = f.LibraryId
               WHERE f.Id = $fileId
                 AND f.MovieId = $movieId
                 AND f.MediaType = 'Video'
                 AND COALESCE(f.ExistsState,'') <> 'Missing'
                 AND l.IsEnabled = 1
                 AND COALESCE(l.IsPublicSpace,0) = 1
                 AND (COALESCE(l.IsTmdbMovie,0) = 1 OR l.LibraryType = 'MovieTmdb')
               LIMIT 1
              """
            : $"""
              SELECT f.Id, COALESCE(f.FilePath,''), {resExpr}, {storageExpr}
                FROM MediaFiles f
                JOIN Libraries l ON l.Id = f.LibraryId
               WHERE f.MovieId = $movieId
                 AND f.MediaType = 'Video'
                 AND COALESCE(f.ExistsState,'') <> 'Missing'
                 AND l.IsEnabled = 1
                 AND COALESCE(l.IsPublicSpace,0) = 1
                 AND (COALESCE(l.IsTmdbMovie,0) = 1 OR l.LibraryType = 'MovieTmdb')
               ORDER BY f.IsPrimary DESC, f.Id ASC
               LIMIT 1
              """;
        cmd.Parameters.AddWithValueSafe("$movieId", movieId);
        if (mediaFileId is > 0) cmd.Parameters.AddWithValueSafe("$fileId", mediaFileId.Value);
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        long fid = reader.GetInt64(0);
        string filePath = reader.GetString(1);
        int height = reader.GetInt32(2);
        bool isRemoteCloud = string.Equals(reader.GetString(3), "remote_cloud", StringComparison.OrdinalIgnoreCase);
        return new(fid, filePath, height, isRemoteCloud);
    }

    public async Task<PublicCinemaOverviewDto> GetOverviewAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath))
            return new(false, 0, 0, 0, [], []);
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token))
            return new(false, 0, 0, 0, [], []);

        IReadOnlyList<PublicCinemaLibrarySummaryDto> libraries = await ReadPublicLibrariesAsync(conn, token);
        if (libraries.Count == 0)
            return new(false, 0, 0, 0, [], []);

        long movieCount = await CountDistinctPublicMoviesAsync(conn, token);
        long actorCount = await CountDistinctPublicActorsAsync(conn, token);
        long genreCount = await CountDistinctPublicGenresAsync(conn, token);
        PublicCinemaMoviePageDto recent = await ListMoviesCoreAsync(conn, null, null, null, null, null, "newest", 1, 12, token);
        return new(true, movieCount, actorCount, genreCount, libraries, recent.Items);
    }

    public async Task<PublicCinemaMoviePageDto> ListMoviesAsync(
        string? query,
        string? genre,
        long? actorId,
        long? libraryId,
        string? resolution,
        string? sort,
        int page,
        int pageSize,
        CancellationToken token = default)
    {
        int safePage = Math.Max(1, page);
        int safePageSize = Math.Clamp(pageSize, 1, 120);
        if (!File.Exists(databasePath))
            return new([], 0, safePage, safePageSize, [], []);
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token))
            return new([], 0, safePage, safePageSize, [], []);
        return await ListMoviesCoreAsync(conn, query, genre, actorId, libraryId, resolution, sort, safePage, safePageSize, token);
    }

    public async Task<PublicCinemaMovieDetailDto?> GetMovieDetailAsync(long movieId, CancellationToken token = default)
    {
        if (movieId <= 0 || !File.Exists(databasePath)) return null;
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return null;

        bool hasTmdbId = await SqlitePriority.ColumnExistsAsync(conn, "Movies", "TmdbId", token: token);
        bool hasDirectors = await SqlitePriority.TableExistsAsync(conn, "Directors", token: token)
            && await SqlitePriority.TableExistsAsync(conn, "MovieDirectors", token: token);
        bool hasStorageType = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "StorageType", token: token);
        bool hasResWidth = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionWidth", token: token);
        bool hasResHeight = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionHeight", token: token);
        bool hasCountry = await SqlitePriority.ColumnExistsAsync(conn, "Movies", "Country", token: token);

        string tmdbExpr = hasTmdbId ? "m.TmdbId" : "NULL";
        string countryExpr = hasCountry ? "m.Country" : "NULL";
        string dirExpr = hasDirectors
            ? "(SELECT d.Name FROM MovieDirectors md JOIN Directors d ON d.Id=md.DirectorId WHERE md.MovieId=m.Id ORDER BY md.DirectorId LIMIT 1)"
            : "NULL";

        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT m.Id,
                   COALESCE(NULLIF(m.Title,''), CAST(m.Id AS TEXT)),
                   m.OriginalTitle,
                   m.ReleaseDate,
                   COALESCE(m.DurationSeconds, 0),
                   COALESCE(m.ProviderRating, 0),
                   m.Description,
                   {dirExpr},
                   (SELECT s.Name FROM MovieStudios ms JOIN Studios s ON s.Id=ms.StudioId WHERE ms.MovieId=m.Id ORDER BY CASE WHEN ms.RelationType='Studio' THEN 0 ELSE 1 END, ms.StudioId LIMIT 1),
                   (SELECT sr.Name FROM MovieSeries msr JOIN Series sr ON sr.Id=msr.SeriesId WHERE msr.MovieId=m.Id ORDER BY msr.SortOrder, msr.SeriesId LIMIT 1),
                   {countryExpr},
                   {tmdbExpr},
                   COALESCE((SELECT MAX(i.Id) FROM Images i WHERE i.MovieId=m.Id AND i.ActorId IS NULL AND trim(COALESCE(i.FilePath,''))<>'' AND COALESCE(i.ValidationStatus,'') NOT IN ('Missing','Corrupt','Invalid') AND i.ImageType<>'GIF'), 0)
              FROM Movies m
             WHERE m.Id = $id
               AND {PublicMovieExistsSql}
             LIMIT 1
            """;
        cmd.Parameters.AddWithValueSafe("$id", movieId);

        long id;
        string title;
        string? originalTitle;
        string? releaseDate;
        long durationSeconds;
        double rating;
        string? description;
        string? director;
        string? studio;
        string? series;
        string? country;
        int? tmdbId;
        long coverRev;
        await using (SqliteDataReader r = await cmd.ExecuteReaderAsync(token))
        {
            if (!await r.ReadAsync(token)) return null;
            id = r.GetInt64(0);
            title = r.GetString(1);
            originalTitle = r.IsDBNull(2) ? null : r.GetString(2);
            releaseDate = r.IsDBNull(3) ? null : r.GetString(3);
            durationSeconds = r.GetInt64(4);
            rating = r.GetDouble(5);
            description = r.IsDBNull(6) ? null : r.GetString(6);
            director = r.IsDBNull(7) ? null : r.GetString(7);
            studio = r.IsDBNull(8) ? null : r.GetString(8);
            series = r.IsDBNull(9) ? null : r.GetString(9);
            country = r.IsDBNull(10) ? null : r.GetString(10);
            tmdbId = r.IsDBNull(11) ? null : Convert.ToInt32(r.GetInt64(11));
            coverRev = r.GetInt64(12);
        }

        // Genres
        var genres = new List<string>();
        await using (SqliteCommand gCmd = conn.CreateCommand())
        {
            gCmd.CommandText = "SELECT DISTINCT g.Name FROM MovieGenres mg JOIN Genres g ON g.Id=mg.GenreId WHERE mg.MovieId=$id AND trim(COALESCE(g.Name,''))<>'' ORDER BY g.Name";
            gCmd.Parameters.AddWithValueSafe("$id", id);
            await using SqliteDataReader r = await gCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) genres.Add(r.GetString(0));
        }

        // Public-scoped Actors with public movie counts
        var actors = new List<PublicCinemaActorDto>();
        await using (SqliteCommand aCmd = conn.CreateCommand())
        {
            aCmd.CommandText = $"""
                SELECT a.Id,
                       a.Name,
                       (SELECT COUNT(DISTINCT ma2.MovieId)
                          FROM MovieActors ma2
                          JOIN Movies m ON m.Id = ma2.MovieId
                         WHERE ma2.ActorId = a.Id AND {PublicMovieExistsSql}),
                       EXISTS(SELECT 1 FROM Images i WHERE i.ActorId=a.Id AND trim(COALESCE(i.FilePath,''))<>'' AND COALESCE(i.ValidationStatus,'') NOT IN ('Missing','Corrupt','Invalid'))
                  FROM MovieActors ma
                  JOIN Actors a ON a.Id = ma.ActorId
                 WHERE ma.MovieId = $id
                 ORDER BY ma.SortOrder ASC, a.Id ASC
                """;
            aCmd.Parameters.AddWithValueSafe("$id", id);
            await using SqliteDataReader r = await aCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                long aid = r.GetInt64(0);
                bool hasAvatar = r.GetInt64(3) > 0;
                actors.Add(new(aid, r.GetString(1), r.GetInt64(2), hasAvatar,
                    hasAvatar ? $"/api/public-cinema/actors/{aid}/image?variant=thumb" : null));
            }
        }

        // Stills / Previews / Fanart / Screenshots belonging strictly to this public movie
        var rawStills = new List<(long Id, string Type, int TypeOrder, string SortName)>();
        await using (SqliteCommand sCmd = conn.CreateCommand())
        {
            sCmd.CommandText = """
                SELECT Id, ImageType, COALESCE(FilePath,''), COALESCE(SourceUrl,''), COALESCE(SourceProvider,'')
                  FROM Images
                 WHERE MovieId = $id
                   AND ActorId IS NULL
                   AND ImageType IN ('Fanart','Preview','Screenshot')
                   AND trim(COALESCE(FilePath,'')) <> ''
                   AND COALESCE(ValidationStatus,'') NOT IN ('Missing','Corrupt','Invalid')
                 ORDER BY CASE ImageType WHEN 'Fanart' THEN 0 WHEN 'Preview' THEN 1 ELSE 2 END, Id ASC
                """;
            sCmd.Parameters.AddWithValueSafe("$id", id);
            await using SqliteDataReader r = await sCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                long imgId = r.GetInt64(0);
                string imgType = r.GetString(1);
                int typeOrder = imgType == "Fanart" ? 0 : imgType == "Preview" ? 1 : 2;
                string sortName = imgType == "Preview"
                    ? LocalMediaManager.Migration.NaturalFileNameComparer.EffectivePreviewSortName(r.GetString(2), r.GetString(3), r.GetString(4))
                    : string.Empty;
                rawStills.Add((imgId, imgType, typeOrder, sortName));
            }
        }
        rawStills.Sort((a, b) =>
        {
            int tCmp = a.TypeOrder.CompareTo(b.TypeOrder);
            if (tCmp != 0) return tCmp;
            if (a.TypeOrder == 1)
            {
                int nCmp = LocalMediaManager.Migration.NaturalFileNameComparer.Instance.Compare(a.SortName, b.SortName);
                if (nCmp != 0) return nCmp;
            }
            return a.Id.CompareTo(b.Id);
        });
        var stills = rawStills
            .Take(16)
            .Select(s => new PublicCinemaStillDto(s.Id, s.Type, $"/api/public-cinema/image-assets/{s.Id}/content"))
            .ToList();

        // Public-library-scoped MediaFiles (ZERO raw FilePath returned!)
        var mediaFiles = new List<PublicCinemaMediaFileDto>();
        string storageExpr = hasStorageType ? "COALESCE(l.StorageType,'local')" : "'local'";
        string widthExpr = hasResWidth ? "COALESCE(f.ResolutionWidth,0)" : "0";
        string heightExpr = hasResHeight ? "COALESCE(f.ResolutionHeight,0)" : "0";
        await using (SqliteCommand fCmd = conn.CreateCommand())
        {
            fCmd.CommandText = $"""
                SELECT f.Id, COALESCE(f.FileName,''), COALESCE(f.Extension,''), COALESCE(f.FileSize,0),
                       {widthExpr}, {heightExpr}, COALESCE(f.DurationSeconds,0), COALESCE(f.IsPrimary,0), {storageExpr}
                  FROM MediaFiles f
                  JOIN Libraries l ON l.Id = f.LibraryId
                 WHERE f.MovieId = $id
                   AND f.MediaType = 'Video'
                   AND COALESCE(f.ExistsState,'') <> 'Missing'
                   AND l.IsEnabled = 1
                   AND COALESCE(l.IsPublicSpace,0) = 1
                   AND (COALESCE(l.IsTmdbMovie,0) = 1 OR l.LibraryType = 'MovieTmdb')
                 ORDER BY f.IsPrimary DESC, f.Id ASC
                """;
            fCmd.Parameters.AddWithValueSafe("$id", id);
            await using SqliteDataReader r = await fCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                int w = r.GetInt32(4);
                int h = r.GetInt32(5);
                mediaFiles.Add(new(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetInt64(3),
                    FormatResolution(w, h),
                    r.GetInt64(6),
                    r.GetInt64(7) == 1,
                    string.Equals(r.GetString(8), "remote_cloud", StringComparison.OrdinalIgnoreCase)));
            }
        }

        PublicCinemaMediaFileDto? primaryFile = mediaFiles.FirstOrDefault();
        long effectiveDuration = durationSeconds > 0 ? durationSeconds : (primaryFile?.DurationSeconds ?? 0);
        long totalBytes = primaryFile?.FileSizeBytes ?? 0;
        string resLabel = primaryFile?.ResolutionLabel ?? "HD";
        bool hasCover = coverRev > 0;

        return new(
            id,
            title,
            originalTitle,
            releaseDate,
            ParseYear(releaseDate),
            effectiveDuration,
            rating,
            description,
            director,
            studio,
            series,
            country,
            tmdbId,
            resLabel,
            totalBytes,
            hasCover,
            hasCover ? $"/api/public-cinema/images/{id}/primary?variant=original&v={coverRev}" : null,
            hasCover ? $"/api/public-cinema/images/{id}/primary?variant=original&source=fanart&v={coverRev}" : null,
            genres,
            actors,
            stills,
            mediaFiles);
    }

    public async Task<IReadOnlyList<PublicCinemaActorDto>> ListActorsAsync(string? query = null, CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return [];
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return [];

        string trimmed = (query ?? string.Empty).Trim();
        string queryFilter = string.IsNullOrWhiteSpace(trimmed) ? "" : " AND (a.Name LIKE $like ESCAPE '\\' OR COALESCE(a.Alias,'') LIKE $like ESCAPE '\\')";
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT a.Id,
                   a.Name,
                   COUNT(DISTINCT ma.MovieId) AS PublicMovieCount,
                   EXISTS(SELECT 1 FROM Images i WHERE i.ActorId=a.Id AND trim(COALESCE(i.FilePath,''))<>'' AND COALESCE(i.ValidationStatus,'') NOT IN ('Missing','Corrupt','Invalid'))
              FROM Actors a
              JOIN MovieActors ma ON ma.ActorId = a.Id
              JOIN Movies m ON m.Id = ma.MovieId
             WHERE {PublicMovieExistsSql}{queryFilter}
             GROUP BY a.Id
             ORDER BY PublicMovieCount DESC, a.Name ASC
             LIMIT 300
            """;
        if (!string.IsNullOrWhiteSpace(trimmed))
            cmd.Parameters.AddWithValueSafe("$like", $"%{EscapeLike(trimmed)}%");
        var list = new List<PublicCinemaActorDto>();
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token))
        {
            long aid = r.GetInt64(0);
            bool hasAvatar = r.GetInt64(3) > 0;
            list.Add(new(aid, r.GetString(1), r.GetInt64(2), hasAvatar,
                hasAvatar ? $"/api/public-cinema/actors/{aid}/image?variant=thumb" : null));
        }
        return list;
    }

    public async Task<IReadOnlyList<PublicCinemaGenreDto>> ListGenresAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return [];
        await using SqliteConnection conn = await OpenReadOnlyAsync(token);
        if (!await HasPublicSpaceColumnAsync(conn, token)) return [];

        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT g.Name, COUNT(DISTINCT mg.MovieId) AS Cnt
              FROM Genres g
              JOIN MovieGenres mg ON mg.GenreId = g.Id
              JOIN Movies m ON m.Id = mg.MovieId
             WHERE trim(COALESCE(g.Name,'')) <> ''
               AND {PublicMovieExistsSql}
             GROUP BY g.Id
             ORDER BY Cnt DESC, g.Name ASC
             LIMIT 100
            """;
        var list = new List<PublicCinemaGenreDto>();
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token))
            list.Add(new(r.GetString(0), r.GetInt64(1)));
        return list;
    }

    private async Task<PublicCinemaMoviePageDto> ListMoviesCoreAsync(
        SqliteConnection conn,
        string? query,
        string? genre,
        long? actorId,
        long? libraryId,
        string? resolution,
        string? sort,
        int page,
        int pageSize,
        CancellationToken token)
    {
        IReadOnlyList<PublicCinemaLibrarySummaryDto> libraries = await ReadPublicLibrariesAsync(conn, token);
        if (libraries.Count == 0)
            return new([], 0, page, pageSize, [], []);

        bool hasTmdbId = await SqlitePriority.ColumnExistsAsync(conn, "Movies", "TmdbId", token: token);
        bool hasDirectors = await SqlitePriority.TableExistsAsync(conn, "Directors", token: token)
            && await SqlitePriority.TableExistsAsync(conn, "MovieDirectors", token: token);
        bool hasResWidth = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionWidth", token: token);
        bool hasResHeight = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionHeight", token: token);
        bool hasStorageType = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "StorageType", token: token);

        var conditions = new List<string> { PublicMovieExistsSql };
        var parms = new List<(string Name, object Value)>();

        if (libraryId is > 0)
        {
            conditions.Add("""
                EXISTS (
                    SELECT 1 FROM MediaFiles lmf
                      JOIN Libraries ll ON ll.Id = lmf.LibraryId
                     WHERE lmf.MovieId = m.Id AND lmf.LibraryId = $libId
                       AND lmf.MediaType='Video' AND COALESCE(lmf.ExistsState,'')<>'Missing'
                       AND ll.IsEnabled=1 AND COALESCE(ll.IsPublicSpace,0)=1 AND (COALESCE(ll.IsTmdbMovie,0)=1 OR ll.LibraryType='MovieTmdb')
                )
                """);
            parms.Add(("$libId", libraryId.Value));
        }
        if (!string.IsNullOrWhiteSpace(query))
        {
            string trimmed = query.Trim();
            string like = $"%{EscapeLike(trimmed)}%";
            string dirMatch = hasDirectors
                ? " OR EXISTS(SELECT 1 FROM MovieDirectors qmd JOIN Directors qd ON qd.Id=qmd.DirectorId WHERE qmd.MovieId=m.Id AND qd.Name LIKE $qLike ESCAPE '\\')"
                : "";
            conditions.Add($"""
                (COALESCE(m.Title,'') LIKE $qLike ESCAPE '\'
                 OR COALESCE(m.OriginalTitle,'') LIKE $qLike ESCAPE '\'
                 OR COALESCE(m.Description,'') LIKE $qLike ESCAPE '\'
                 OR EXISTS(SELECT 1 FROM MovieActors qma JOIN Actors qa ON qa.Id=qma.ActorId WHERE qma.MovieId=m.Id AND qa.Name LIKE $qLike ESCAPE '\')
                 OR EXISTS(SELECT 1 FROM MovieGenres qmg JOIN Genres qg ON qg.Id=qmg.GenreId WHERE qmg.MovieId=m.Id AND qg.Name LIKE $qLike ESCAPE '\'){dirMatch})
                """);
            parms.Add(("$qLike", like));
        }
        if (!string.IsNullOrWhiteSpace(genre) && !genre.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            conditions.Add("EXISTS(SELECT 1 FROM MovieGenres mgf JOIN Genres gf ON gf.Id=mgf.GenreId WHERE mgf.MovieId=m.Id AND gf.Name=$genre)");
            parms.Add(("$genre", genre.Trim()));
        }
        if (actorId is > 0)
        {
            conditions.Add("EXISTS(SELECT 1 FROM MovieActors maf WHERE maf.MovieId=m.Id AND maf.ActorId=$actorId)");
            parms.Add(("$actorId", actorId.Value));
        }
        if (!string.IsNullOrWhiteSpace(resolution) && !resolution.Equals("all", StringComparison.OrdinalIgnoreCase) && hasResHeight)
        {
            string normalizedRes = resolution.Trim().ToUpperInvariant();
            if (normalizedRes == "4K")
                conditions.Add("EXISTS(SELECT 1 FROM MediaFiles rmf JOIN Libraries rl ON rl.Id=rmf.LibraryId WHERE rmf.MovieId=m.Id AND rmf.MediaType='Video' AND COALESCE(rmf.ExistsState,'')<>'Missing' AND rl.IsEnabled=1 AND COALESCE(rl.IsPublicSpace,0)=1 AND (COALESCE(rl.IsTmdbMovie,0)=1 OR rl.LibraryType='MovieTmdb') AND (COALESCE(rmf.ResolutionHeight,0)>=2000 OR COALESCE(rmf.ResolutionWidth,0)>=3600))");
            else if (normalizedRes == "1080P")
                conditions.Add("EXISTS(SELECT 1 FROM MediaFiles rmf JOIN Libraries rl ON rl.Id=rmf.LibraryId WHERE rmf.MovieId=m.Id AND rmf.MediaType='Video' AND COALESCE(rmf.ExistsState,'')<>'Missing' AND rl.IsEnabled=1 AND COALESCE(rl.IsPublicSpace,0)=1 AND (COALESCE(rl.IsTmdbMovie,0)=1 OR rl.LibraryType='MovieTmdb') AND COALESCE(rmf.ResolutionHeight,0)>=900 AND COALESCE(rmf.ResolutionHeight,0)<2000)");
            else if (normalizedRes == "720P")
                conditions.Add("EXISTS(SELECT 1 FROM MediaFiles rmf JOIN Libraries rl ON rl.Id=rmf.LibraryId WHERE rmf.MovieId=m.Id AND rmf.MediaType='Video' AND COALESCE(rmf.ExistsState,'')<>'Missing' AND rl.IsEnabled=1 AND COALESCE(rl.IsPublicSpace,0)=1 AND (COALESCE(rl.IsTmdbMovie,0)=1 OR rl.LibraryType='MovieTmdb') AND COALESCE(rmf.ResolutionHeight,0)>0 AND COALESCE(rmf.ResolutionHeight,0)<900)");
        }

        string whereSql = string.Join(" AND ", conditions);

        long total;
        await using (SqliteCommand countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = $"SELECT COUNT(DISTINCT m.Id) FROM Movies m WHERE {whereSql}";
            foreach ((string name, object val) in parms) countCmd.Parameters.AddWithValueSafe(name, val);
            total = Convert.ToInt64(await countCmd.ExecuteScalarAsync(token) ?? 0L);
        }

        string orderBy = (sort ?? "rating").Trim().ToLowerInvariant() switch {
            "year" or "release" => "COALESCE(m.ReleaseDate,'') DESC, m.Id DESC",
            "newest" or "imported" => "COALESCE(m.ImportedAt, m.CreatedAt, '') DESC, m.Id DESC",
            "title" => "COALESCE(m.SortTitle, m.Title, '') ASC, m.Id ASC",
            "duration" => "COALESCE(m.DurationSeconds, 0) DESC, m.Id DESC",
            _ => "COALESCE(m.ProviderRating, 0) DESC, COALESCE(m.ReleaseDate,'') DESC, m.Id DESC",
        };

        string tmdbExpr = hasTmdbId ? "m.TmdbId" : "NULL";
        string dirExpr = hasDirectors
            ? "(SELECT d.Name FROM MovieDirectors md JOIN Directors d ON d.Id=md.DirectorId WHERE md.MovieId=m.Id ORDER BY md.DirectorId LIMIT 1)"
            : "NULL";
        string widthExpr = hasResWidth ? "COALESCE(pf.ResolutionWidth,0)" : "0";
        string heightExpr = hasResHeight ? "COALESCE(pf.ResolutionHeight,0)" : "0";
        string storageExpr = hasStorageType ? "COALESCE(pl2.StorageType,'local')" : "'local'";

        int offset = (page - 1) * pageSize;
        var items = new List<PublicCinemaMovieCardDto>(pageSize);
        await using (SqliteCommand listCmd = conn.CreateCommand())
        {
            listCmd.CommandText = $"""
                SELECT m.Id,
                       COALESCE(NULLIF(m.Title,''), CAST(m.Id AS TEXT)),
                       m.OriginalTitle,
                       m.ReleaseDate,
                       COALESCE(NULLIF(m.DurationSeconds,0), COALESCE(pf.DurationSeconds,0), 0),
                       COALESCE(m.ProviderRating, 0),
                       {widthExpr},
                       {heightExpr},
                       COALESCE(pf.FileSize, 0),
                       {dirExpr},
                       COALESCE((SELECT MAX(i.Id) FROM Images i WHERE i.MovieId=m.Id AND i.ActorId IS NULL AND trim(COALESCE(i.FilePath,''))<>'' AND COALESCE(i.ValidationStatus,'') NOT IN ('Missing','Corrupt','Invalid') AND i.ImageType<>'GIF'), 0),
                       {tmdbExpr},
                       COALESCE(pf.FilePath, ''),
                       {storageExpr},
                       COALESCE((SELECT group_concat(g.Name, char(31)) FROM MovieGenres mg JOIN Genres g ON g.Id=mg.GenreId WHERE mg.MovieId=m.Id), '')
                  FROM Movies m
                  LEFT JOIN MediaFiles pf ON pf.Id = (
                      SELECT f2.Id FROM MediaFiles f2
                        JOIN Libraries l2 ON l2.Id = f2.LibraryId
                       WHERE f2.MovieId = m.Id AND f2.MediaType='Video' AND COALESCE(f2.ExistsState,'')<>'Missing'
                         AND l2.IsEnabled=1 AND COALESCE(l2.IsPublicSpace,0)=1 AND (COALESCE(l2.IsTmdbMovie,0)=1 OR l2.LibraryType='MovieTmdb')
                       ORDER BY f2.IsPrimary DESC, f2.Id ASC LIMIT 1
                  )
                  LEFT JOIN Libraries pl2 ON pl2.Id = pf.LibraryId
                 WHERE {whereSql}
                 ORDER BY {orderBy}
                 LIMIT $limit OFFSET $offset
                """;
            foreach ((string name, object val) in parms) listCmd.Parameters.AddWithValueSafe(name, val);
            listCmd.Parameters.AddWithValueSafe("$limit", pageSize);
            listCmd.Parameters.AddWithValueSafe("$offset", offset);

            await using SqliteDataReader r = await listCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                long id = r.GetInt64(0);
                string title = r.GetString(1);
                string? originalTitle = r.IsDBNull(2) ? null : r.GetString(2);
                string? releaseDate = r.IsDBNull(3) ? null : r.GetString(3);
                long durationSec = r.GetInt64(4);
                double rating = r.GetDouble(5);
                int w = r.GetInt32(6);
                int h = r.GetInt32(7);
                long fileBytes = r.GetInt64(8);
                string? director = r.IsDBNull(9) ? null : r.GetString(9);
                long coverRev = r.GetInt64(10);
                int? tmdbId = r.IsDBNull(11) ? null : Convert.ToInt32(r.GetInt64(11));
                string filePath = r.GetString(12);
                bool isRemoteCloud = string.Equals(r.GetString(13), "remote_cloud", StringComparison.OrdinalIgnoreCase);
                string rawGenres = r.GetString(14);
                string[] genres = string.IsNullOrWhiteSpace(rawGenres)
                    ? []
                    : rawGenres.Split('\x1f', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
                bool hasCover = coverRev > 0;
                bool playable = isRemoteCloud || (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath));
                items.Add(new(
                    id,
                    title,
                    originalTitle,
                    releaseDate,
                    ParseYear(releaseDate),
                    durationSec,
                    rating,
                    FormatResolution(w, h),
                    fileBytes,
                    genres,
                    director,
                    hasCover,
                    hasCover ? $"/api/public-cinema/images/{id}/primary?variant=thumb&v={coverRev}" : null,
                    hasCover ? $"/api/public-cinema/images/{id}/primary?variant=original&source=fanart&v={coverRev}" : null,
                    tmdbId,
                    playable));
            }
        }

        var genreList = new List<string>();
        await using (SqliteCommand genreCmd = conn.CreateCommand())
        {
            genreCmd.CommandText = $"""
                SELECT g.Name, COUNT(DISTINCT mg.MovieId) AS Cnt
                  FROM Genres g
                  JOIN MovieGenres mg ON mg.GenreId = g.Id
                  JOIN Movies m ON m.Id = mg.MovieId
                 WHERE trim(COALESCE(g.Name,'')) <> ''
                   AND {PublicMovieExistsSql}
                 GROUP BY g.Id
                 ORDER BY Cnt DESC, g.Name ASC
                 LIMIT 40
                """;
            await using SqliteDataReader r = await genreCmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) genreList.Add(r.GetString(0));
        }

        return new(items, total, page, pageSize, genreList, libraries);
    }

    private static async Task<IReadOnlyList<PublicCinemaLibrarySummaryDto>> ReadPublicLibrariesAsync(SqliteConnection conn, CancellationToken token)
    {
        var list = new List<PublicCinemaLibrarySummaryDto>();
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT l.Id, l.Name,
                   COUNT(DISTINCT CASE WHEN f.MediaType='Video' AND COALESCE(f.ExistsState,'')<>'Missing' THEN f.MovieId END)
              FROM Libraries l
              LEFT JOIN MediaFiles f ON f.LibraryId = l.Id
             WHERE l.IsEnabled = 1 AND COALESCE(l.IsPublicSpace, 0) = 1 AND (COALESCE(l.IsTmdbMovie, 0) = 1 OR l.LibraryType = 'MovieTmdb')
             GROUP BY l.Id
             ORDER BY l.SortOrder, l.Name
            """;
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token))
            list.Add(new(r.GetInt64(0), r.GetString(1), r.GetInt64(2)));
        return list;
    }

    private static async Task<long> CountDistinctPublicMoviesAsync(SqliteConnection conn, CancellationToken token)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(DISTINCT m.Id) FROM Movies m WHERE {PublicMovieExistsSql}";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L);
    }

    private static async Task<long> CountDistinctPublicActorsAsync(SqliteConnection conn, CancellationToken token)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(DISTINCT ma.ActorId) FROM MovieActors ma JOIN Movies m ON m.Id=ma.MovieId WHERE {PublicMovieExistsSql}";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L);
    }

    private static async Task<long> CountDistinctPublicGenresAsync(SqliteConnection conn, CancellationToken token)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(DISTINCT mg.GenreId) FROM MovieGenres mg JOIN Movies m ON m.Id=mg.MovieId WHERE {PublicMovieExistsSql}";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L);
    }

    private static Task<bool> HasPublicSpaceColumnAsync(SqliteConnection conn, CancellationToken token) =>
        SqlitePriority.ColumnExistsAsync(conn, "Libraries", "IsPublicSpace", token: token);

    private Task<SqliteConnection> OpenReadOnlyAsync(CancellationToken token) =>
        SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);

    private static int? ParseYear(string? releaseDate)
    {
        if (string.IsNullOrWhiteSpace(releaseDate) || releaseDate.Length < 4) return null;
        return int.TryParse(releaseDate[..4], out int y) && y is >= 1888 and <= 2100 ? y : null;
    }

    private static string FormatResolution(int width, int height)
    {
        (_, string label) = ProductReader.ClassifyCardResolution(width, height, string.Empty);
        return string.IsNullOrEmpty(label) ? "HD" : label;
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
