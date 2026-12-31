using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

/// <summary>
/// Centralized cleanup boundary invoked whenever a movie's identity changes to a
/// different movie (code switch in editor / re-identify / batch repair / NFO import /
/// manual candidate re-match / clearing dirty code, or cinema manual external-ID switch).
/// Preserves all user-owned assets (ratings, favorites, play history, notes, custom tags,
/// user-uploaded/locked images, local screenshots/GIFs, user-locked NFOs, and media files)
/// while removing stale provider-derived artifacts so old codes never linger in search,
/// source links, cover caches, or mixed artwork.
/// </summary>
internal static class MovieIdentityRebindCleaner
{
    public static bool AreDifferentMovieCodes(IMovieNumberExtractor? extractor, string? oldCode, string? newCode)
    {
        string oldTrim = (oldCode ?? string.Empty).Trim();
        string newTrim = (newCode ?? string.Empty).Trim();
        if (oldTrim.Length == 0) return false;
        if (newTrim.Length == 0) return true;
        return !ProductReader.AreDuplicateCodesEquivalent(oldTrim, newTrim, extractor);
    }

    public static async Task CleanupInTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long movieId,
        string? preserveNfoPath = null,
        bool clearScrapedMetadataAndImages = false,
        IReadOnlySet<string>? manualLocks = null,
        IReadOnlyCollection<string>? preserveImagePaths = null,
        CancellationToken token = default,
        string? fallbackTitle = null)
    {
        if (movieId <= 0) return;

        // 1. Clear stale provider ExternalIds so source links never jump back to the wrong movie.
        if (await SqlitePriority.TableExistsAsync(connection, "ExternalIds", token, transaction)) {
            await ExecuteAsync(connection, transaction,
                "DELETE FROM ExternalIds WHERE EntityType='Movie' AND EntityId=$movie",
                token, ("$movie", movieId));
        }

        // 2. Clear stale LMM-managed NfoDocuments rows (never touching Ownership='User' locked NFOs).
        bool hasNfoDocs = await SqlitePriority.TableExistsAsync(connection, "NfoDocuments", token, transaction);
        if (hasNfoDocs) {
            if (!string.IsNullOrWhiteSpace(preserveNfoPath)) {
                await ExecuteAsync(connection, transaction, """
                    DELETE FROM NfoDocuments
                     WHERE MovieId=$movie
                       AND COALESCE(Ownership,'User')='LMM'
                       AND COALESCE(IsLocked,0)=0
                       AND lower(FilePath)<>lower($keep)
                    """, token, ("$movie", movieId), ("$keep", preserveNfoPath.Trim()));
            } else {
                await ExecuteAsync(connection, transaction, """
                    DELETE FROM NfoDocuments
                     WHERE MovieId=$movie
                       AND COALESCE(Ownership,'User')='LMM'
                       AND COALESCE(IsLocked,0)=0
                    """, token, ("$movie", movieId));
            }
        }

        // Clear Movies.NfoPath unless a fresh NFO path is being preserved or the current path is a User NFO.
        if (string.IsNullOrWhiteSpace(preserveNfoPath)) {
            string? currentNfoPath = await ScalarTextAsync(connection, transaction,
                "SELECT NfoPath FROM Movies WHERE Id=$movie", token, ("$movie", movieId));
            if (!string.IsNullOrWhiteSpace(currentNfoPath)) {
                bool isUserProtected = false;
                if (hasNfoDocs) {
                    long userRows = await ScalarLongAsync(connection, transaction, """
                        SELECT COUNT(*) FROM NfoDocuments
                         WHERE MovieId=$movie
                           AND lower(FilePath)=lower($path)
                           AND (COALESCE(Ownership,'User')<>'LMM' OR IsLocked=1)
                        """, token, ("$movie", movieId), ("$path", currentNfoPath.Trim()));
                    isUserProtected = userRows > 0;
                }
                if (!isUserProtected) {
                    await ExecuteAsync(connection, transaction,
                        "UPDATE Movies SET NfoPath=NULL WHERE Id=$movie",
                        token, ("$movie", movieId));
                }
            }
        }

        // 3. Invalidate cached card thumbnails and auto-face crop coordinates from the old cover.
        if (await SqlitePriority.TableExistsAsync(connection, "ImageCacheEntries", token, transaction)) {
            await ExecuteAsync(connection, transaction,
                "DELETE FROM ImageCacheEntries WHERE MovieId=$movie",
                token, ("$movie", movieId));
        }
        if (await SqlitePriority.TableExistsAsync(connection, "MovieCoverCropSettings", token, transaction)) {
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MovieCoverCropSettings WHERE MovieId=$movie AND CoverCropMode='AutoFace'",
                token, ("$movie", movieId));
        }
        if (await SqlitePriority.TableExistsAsync(connection, "MetadataAutoSyncFailureStats", token, transaction)) {
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MetadataAutoSyncFailureStats WHERE MovieId=$movie",
                token, ("$movie", movieId));
        }

        if (!clearScrapedMetadataAndImages) return;

        // 4. When explicitly rebinding to a different movie candidate, clear old non-locked
        // provider artwork (preserving local Screenshot/GIF and user-uploaded/locked images)
        // and non-locked provider metadata so missing optional fields on the new movie do not
        // inherit stale series/director/actors/description/originalTitle from the wrong movie.
        if (await SqlitePriority.TableExistsAsync(connection, "Images", token, transaction)) {
            bool hasSourceProvider = await SqlitePriority.ColumnExistsAsync(connection, "Images", "SourceProvider", token, transaction);
            string localSourceProtection = hasSourceProvider
                ? """
                       AND COALESCE(SourceProvider,'') NOT LIKE 'LocalSidecar%'
                       AND COALESCE(SourceProvider,'') NOT IN ('OfflineRepair','FFmpeg','Local','User')
                       AND COALESCE(SourceProvider,'') NOT LIKE 'Generated%'
                       AND COALESCE(SourceProvider,'') NOT LIKE 'FFmpeg%'
                  """
                : string.Empty;
            string[] keepPaths = (preserveImagePaths ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (keepPaths.Length > 0) {
                await ExecuteAsync(connection, transaction, $"""
                    DELETE FROM Images
                     WHERE MovieId=$movie
                       AND ActorId IS NULL
                       AND IsLocked=0
                       AND COALESCE(Ownership,'') NOT IN ('User','Legacy','Generated')
                       {localSourceProtection}
                       AND ImageType IN ('Poster','Fanart','BigPic','Thumbnail','SmallPic','Preview','ExtraPic')
                       AND lower(FilePath) NOT IN (SELECT lower(value) FROM json_each($keepPaths))
                    """, token, ("$movie", movieId), ("$keepPaths", System.Text.Json.JsonSerializer.Serialize(keepPaths)));
            } else {
                await ExecuteAsync(connection, transaction, $"""
                    DELETE FROM Images
                     WHERE MovieId=$movie
                       AND ActorId IS NULL
                       AND IsLocked=0
                       AND COALESCE(Ownership,'') NOT IN ('User','Legacy','Generated')
                       {localSourceProtection}
                       AND ImageType IN ('Poster','Fanart','BigPic','Thumbnail','SmallPic','Preview','ExtraPic')
                    """, token, ("$movie", movieId));
            }
        }

        HashSet<string> locks = manualLocks is not null
            ? new HashSet<string>(manualLocks, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool lockTitle = MovieManualEditLocks.IsLocked(locks, "Title");
        bool lockOrig = MovieManualEditLocks.IsLocked(locks, "OriginalTitle");
        bool lockDesc = MovieManualEditLocks.IsLocked(locks, "Description");
        bool lockRel = MovieManualEditLocks.IsLocked(locks, "ReleaseDate");
        bool lockDur = MovieManualEditLocks.IsLocked(locks, "DurationSeconds");
        bool lockRating = MovieManualEditLocks.IsLocked(locks, "ProviderRating");
        string safeFallbackTitle = (fallbackTitle ?? string.Empty).Trim();

        await ExecuteAsync(connection, transaction, """
            UPDATE Movies
               SET Title = CASE WHEN $lockTitle=1 THEN Title ELSE $fallbackTitle END,
                   SortTitle = CASE WHEN $lockTitle=1 THEN SortTitle ELSE $fallbackTitle END,
                   OriginalTitle = CASE WHEN $lockOrig=1 THEN OriginalTitle ELSE NULL END,
                   Description = CASE WHEN $lockDesc=1 THEN Description ELSE NULL END,
                   ReleaseDate = CASE WHEN $lockRel=1 THEN ReleaseDate ELSE NULL END,
                   DurationSeconds = CASE WHEN $lockDur=1 THEN DurationSeconds ELSE 0 END,
                   ProviderRating = CASE WHEN $lockRating=1 THEN ProviderRating ELSE NULL END
             WHERE Id=$movie
            """, token,
            ("$lockTitle", lockTitle ? 1 : 0),
            ("$fallbackTitle", safeFallbackTitle),
            ("$lockOrig", lockOrig ? 1 : 0),
            ("$lockDesc", lockDesc ? 1 : 0),
            ("$lockRel", lockRel ? 1 : 0),
            ("$lockDur", lockDur ? 1 : 0),
            ("$lockRating", lockRating ? 1 : 0),
            ("$movie", movieId));

        if (!MovieManualEditLocks.IsLocked(locks, "Actors")
            && await SqlitePriority.TableExistsAsync(connection, "MovieActors", token, transaction)) {
            await ExecuteAsync(connection, transaction, "DELETE FROM MovieActors WHERE MovieId=$movie", token, ("$movie", movieId));
        }
        if (!MovieManualEditLocks.IsLocked(locks, "Genres")
            && await SqlitePriority.TableExistsAsync(connection, "MovieGenres", token, transaction)) {
            await ExecuteAsync(connection, transaction, "DELETE FROM MovieGenres WHERE MovieId=$movie", token, ("$movie", movieId));
        }
        if (!MovieManualEditLocks.IsLocked(locks, "Director")
            && await SqlitePriority.TableExistsAsync(connection, "MovieDirectors", token, transaction)) {
            await ExecuteAsync(connection, transaction, "DELETE FROM MovieDirectors WHERE MovieId=$movie", token, ("$movie", movieId));
        }
        if (!MovieManualEditLocks.IsLocked(locks, "Series")
            && await SqlitePriority.TableExistsAsync(connection, "MovieSeries", token, transaction)) {
            await ExecuteAsync(connection, transaction, "DELETE FROM MovieSeries WHERE MovieId=$movie", token, ("$movie", movieId));
        }
        if (!MovieManualEditLocks.IsLocked(locks, "Studio")
            && await SqlitePriority.TableExistsAsync(connection, "MovieStudios", token, transaction)) {
            await ExecuteAsync(connection, transaction, "DELETE FROM MovieStudios WHERE MovieId=$movie", token, ("$movie", movieId));
        }
    }

    public static async Task DeleteMovieExternalIdsInTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IEnumerable<long> movieIds,
        CancellationToken token = default)
    {
        long[] ids = movieIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return;
        if (!await SqlitePriority.TableExistsAsync(connection, "ExternalIds", token, transaction)) return;
        foreach (long[] batch in ids.Chunk(500)) {
            await ExecuteAsync(connection, transaction,
                "DELETE FROM ExternalIds WHERE EntityType='Movie' AND EntityId IN (SELECT value FROM json_each($ids))",
                token, ("$ids", System.Text.Json.JsonSerializer.Serialize(batch)));
        }
    }

    public static async Task DeleteOrphanMovieExternalIdsInTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken token = default)
    {
        if (!await SqlitePriority.TableExistsAsync(connection, "ExternalIds", token, transaction)) return;
        await ExecuteAsync(connection, transaction,
            "DELETE FROM ExternalIds WHERE EntityType='Movie' AND NOT EXISTS (SELECT 1 FROM Movies m WHERE m.Id=ExternalIds.EntityId)",
            token);
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken token, params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in parameters)
            cmd.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(token);
    }

    private static async Task<string?> ScalarTextAsync(
        SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken token, params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in parameters)
            cmd.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
        object? result = await cmd.ExecuteScalarAsync(token);
        return result is null || result == DBNull.Value ? null : Convert.ToString(result);
    }

    private static async Task<long> ScalarLongAsync(
        SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken token, params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in parameters)
            cmd.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L);
    }
}
