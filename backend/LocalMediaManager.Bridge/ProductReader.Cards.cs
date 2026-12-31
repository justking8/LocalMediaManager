using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public static partial class ProductReader
{
    internal static (int Rank, string Label) ClassifyCardResolution(int width, int height, string fileName)
    {
        int longSide = Math.Max(width, height);
        int shortSide = Math.Min(width, height);
        if (shortSide >= 2000 || longSide >= 3600) return (5, "4K");
        if (shortSide >= 1400 || longSide >= 2500) return (4, "2K");
        if (shortSide >= 1000 || longSide >= 1800) return (3, "1080P");
        if (shortSide >= 680 || longSide >= 1200) return (2, "720P");
        if (longSide > 0) return (1, "标清");
        if (!string.IsNullOrWhiteSpace(fileName)) {
            if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(?<![A-Z0-9])(?:4K|2160P|UHD)(?![A-Z0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (5, "4K");
            if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(?<![A-Z0-9])(?:2K|1440P)(?![A-Z0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (4, "2K");
            if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(?<![A-Z0-9])(?:1080P|FHD)(?![A-Z0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (3, "1080P");
            if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(?<![A-Z0-9])720P(?![A-Z0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (2, "720P");
            if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"(?<![A-Z0-9])(?:540P|480P|360P|SD)(?![A-Z0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (1, "标清");
        }
        return (0, "");
    }

    private static async Task EnrichCardsDisplayMetaAsync(SqliteConnection connection, List<MediaCardDto> items, CancellationToken token)
    {
        if (items.Count == 0) return;
        long[] targetIds = items
            .Where(item => !item.IsFolderCollection && item.DataId > 0)
            .Select(item => item.DataId)
            .Distinct()
            .ToArray();
        if (targetIds.Length == 0) return;

        string idsJson = JsonSerializer.Serialize(targetIds);
        var cardById = new Dictionary<long, MediaCardDto>(targetIds.Length);
        foreach (MediaCardDto card in items) {
            if (!card.IsFolderCollection && card.DataId > 0) cardById.TryAdd(card.DataId, card);
        }

        var actorsByMovie = new Dictionary<long, List<string>>();
        var subMovies = new HashSet<long>();
        var uncensoredMovies = new HashSet<long>();
        var crackedMovies = new HashSet<long>();
        var privateLibMovies = new HashSet<long>();
        var publicOrCinemaLibMovies = new HashSet<long>();
        var resolutionByMovie = new Dictionary<long, (int Rank, string Label)>();

        static void RecordRes(Dictionary<long, (int Rank, string Label)> map, long mid, int rank, string label)
        {
            if (rank <= 0 || string.IsNullOrEmpty(label)) return;
            if (!map.TryGetValue(mid, out var current) || rank > current.Rank)
                map[mid] = (rank, label);
        }

        HashSet<long> hardcodedSubIds = await MetadataHealthRules.ReadHardcodedSubtitleMovieIdsAsync(connection, token);
        foreach (long mid in targetIds) {
            if (hardcodedSubIds.Contains(mid)) subMovies.Add(mid);
        }

        if (await TableExistsAsync(connection, "CloudSubtitleFiles")) {
            await using var cq = connection.CreateCommand();
            cq.CommandText = "SELECT DISTINCT MovieId FROM CloudSubtitleFiles WHERE MovieId IN (SELECT value FROM json_each($ids))";
            cq.Parameters.AddWithValueSafe("$ids", idsJson);
            await using var cr = await cq.ExecuteReaderAsync(token);
            while (await cr.ReadAsync(token)) {
                if (!cr.IsDBNull(0)) subMovies.Add(cr.GetInt64(0));
            }
        }

        if (await TableExistsAsync(connection, "MovieActors") && await TableExistsAsync(connection, "Actors")) {
            await using var aq = connection.CreateCommand();
            aq.CommandText = """
                SELECT ma.MovieId, COALESCE(a.Name, '')
                  FROM MovieActors ma
                  JOIN Actors a ON a.Id = ma.ActorId
                 WHERE ma.MovieId IN (SELECT value FROM json_each($ids))
                 ORDER BY ma.MovieId, ma.SortOrder, ma.ActorId
                """;
            aq.Parameters.AddWithValueSafe("$ids", idsJson);
            await using var ar = await aq.ExecuteReaderAsync(token);
            while (await ar.ReadAsync(token)) {
                long mid = ar.GetInt64(0);
                string actorName = ar.IsDBNull(1) ? "" : ar.GetString(1).Trim();
                if (actorName.Length == 0) continue;
                if (!actorsByMovie.TryGetValue(mid, out var list)) actorsByMovie[mid] = list = [];
                if (list.Count < 4 && !list.Contains(actorName, StringComparer.OrdinalIgnoreCase))
                    list.Add(actorName);
            }
        }

        if (await TableExistsAsync(connection, "MovieTags") && await TableExistsAsync(connection, "Tags")) {
            await using var tq = connection.CreateCommand();
            tq.CommandText = """
                SELECT mt.MovieId, LOWER(TRIM(COALESCE(t.Name,'')))
                  FROM MovieTags mt
                  JOIN Tags t ON t.Id = mt.TagId
                 WHERE mt.MovieId IN (SELECT value FROM json_each($ids))
                """;
            tq.Parameters.AddWithValueSafe("$ids", idsJson);
            await using var tr = await tq.ExecuteReaderAsync(token);
            while (await tr.ReadAsync(token)) {
                long mid = tr.GetInt64(0);
                string tag = tr.IsDBNull(1) ? "" : tr.GetString(1);
                if (FilenameSuffixTagService.IsSubtitleCustomTag(tag)) subMovies.Add(mid);
                else if (FilenameSuffixTagService.IsUncensoredCustomTag(tag)) uncensoredMovies.Add(mid);
                else if (FilenameSuffixTagService.IsCrackedCustomTag(tag)) crackedMovies.Add(mid);
                else if (tag is "4k" or "uhd" or "2160p") RecordRes(resolutionByMovie, mid, 5, "4K");
            }
        }

        if (await TableExistsAsync(connection, "MediaFiles")) {
            bool hasWidth = await HasColumnCachedAsync(connection, connection.DataSource, "MediaFiles", "ResolutionWidth");
            bool hasHeight = await HasColumnCachedAsync(connection, connection.DataSource, "MediaFiles", "ResolutionHeight");
            bool hasFilePath = await HasColumnCachedAsync(connection, connection.DataSource, "MediaFiles", "FilePath");
            bool hasLibraries = await TableExistsAsync(connection, "Libraries");
            bool hasIsTmdb = hasLibraries && await HasColumnCachedAsync(connection, connection.DataSource, "Libraries", "IsTmdbMovie");
            bool hasIsPublic = hasLibraries && await HasColumnCachedAsync(connection, connection.DataSource, "Libraries", "IsPublicSpace");
            string widthExpr = hasWidth ? "COALESCE(mf.ResolutionWidth, 0)" : "0";
            string heightExpr = hasHeight ? "COALESCE(mf.ResolutionHeight, 0)" : "0";
            string pathExpr = hasFilePath ? "COALESCE(mf.FilePath, '')" : "''";
            string libJoin = hasLibraries ? "LEFT JOIN Libraries l ON l.Id = mf.LibraryId" : string.Empty;
            string pubOrCinemaExpr = (hasIsTmdb, hasIsPublic) switch {
                (true, true) => "CASE WHEN COALESCE(l.IsTmdbMovie,0)=1 OR COALESCE(l.IsPublicSpace,0)=1 THEN 1 ELSE 0 END",
                (true, false) => "CASE WHEN COALESCE(l.IsTmdbMovie,0)=1 THEN 1 ELSE 0 END",
                (false, true) => "CASE WHEN COALESCE(l.IsPublicSpace,0)=1 THEN 1 ELSE 0 END",
                _ => "0",
            };
            await using var fq = connection.CreateCommand();
            fq.CommandText = $"""
                SELECT mf.MovieId, mf.MediaType, COALESCE(mf.FileName,''), {pathExpr}, {widthExpr}, {heightExpr}, {pubOrCinemaExpr}
                  FROM MediaFiles mf
                  {libJoin}
                 WHERE mf.MovieId IN (SELECT value FROM json_each($ids))
                   AND COALESCE(mf.ExistsState,'') <> 'Missing'
                 ORDER BY COALESCE(mf.IsPrimary, 0) DESC, mf.Id ASC
                """;
            fq.Parameters.AddWithValueSafe("$ids", idsJson);
            await using var fr = await fq.ExecuteReaderAsync(token);
            while (await fr.ReadAsync(token)) {
                long mid = fr.GetInt64(0);
                string mediaType = fr.IsDBNull(1) ? "" : fr.GetString(1);
                string fileName = fr.IsDBNull(2) ? "" : fr.GetString(2);
                string filePath = fr.IsDBNull(3) ? "" : fr.GetString(3);
                int width = fr.IsDBNull(4) ? 0 : fr.GetInt32(4);
                int height = fr.IsDBNull(5) ? 0 : fr.GetInt32(5);
                bool fileInPublicOrCinema = !fr.IsDBNull(6) && fr.GetInt64(6) != 0;
                if (mediaType.Equals("Subtitle", StringComparison.OrdinalIgnoreCase)) {
                    subMovies.Add(mid);
                    continue;
                }
                if (!mediaType.Equals("Video", StringComparison.OrdinalIgnoreCase)) continue;
                if (fileInPublicOrCinema) publicOrCinemaLibMovies.Add(mid);
                else privateLibMovies.Add(mid);

                cardById.TryGetValue(mid, out MediaCardDto? cardRef);
                bool isStandard = !fileInPublicOrCinema && (cardRef is null || string.Equals(cardRef.LibraryType, "Standard", StringComparison.OrdinalIgnoreCase));
                string? parentDir = null;
                if (!string.IsNullOrWhiteSpace(filePath)) {
                    try { parentDir = Path.GetFileName(Path.GetDirectoryName(filePath)); } catch { }
                }
                FileEditionInfo edition = FilenameSuffixTagService.DetectFileEdition(
                    string.IsNullOrWhiteSpace(filePath) ? fileName : filePath,
                    parentDir,
                    isStandardScraped: false,
                    movieCode: isStandard ? cardRef?.Code : null,
                    genres: null,
                    checkSidecarSubtitles: false);
                if (edition.HasSubtitle) subMovies.Add(mid);
                if (!fileInPublicOrCinema && edition.IsUncensored) uncensoredMovies.Add(mid);
                if (!fileInPublicOrCinema && edition.IsCracked) crackedMovies.Add(mid);

                (int resRank, string resLabel) = ClassifyCardResolution(width, height, fileName);
                if (resRank > 0) RecordRes(resolutionByMovie, mid, resRank, resLabel);
            }
        }

        for (int i = 0; i < items.Count; i++) {
            MediaCardDto card = items[i];
            if (card.IsFolderCollection || card.DataId <= 0) continue;
            long mid = card.DataId;
            bool hideMosaic = publicOrCinemaLibMovies.Contains(mid) && !privateLibMovies.Contains(mid);
            string? actors = actorsByMovie.TryGetValue(mid, out var actorList) && actorList.Count > 0
                ? string.Join("、", actorList)
                : null;
            string? mosaic = hideMosaic
                ? null
                : uncensoredMovies.Contains(mid)
                    ? "无码"
                    : crackedMovies.Contains(mid)
                        ? "破解"
                        : null;
            bool hasSub = subMovies.Contains(mid);
            string? res = resolutionByMovie.TryGetValue(mid, out var r) ? r.Label : null;
            if (actors is not null || mosaic is not null || hasSub || res is not null) {
                items[i] = card with {
                    Actors = actors,
                    MosaicEdition = mosaic,
                    HasChineseSubtitle = hasSub,
                    ResolutionLabel = res,
                };
            }
        }
    }
    private static CoverCropDto? ReadCoverCropFromReader(SqliteDataReader reader, int modeIndex, string globalCoverCropMode)
    {
        string? rowMode = reader.IsDBNull(modeIndex) ? null : reader.GetString(modeIndex);
        if (rowMode is "Left" or "Center" or "Right") {
            double x = reader.IsDBNull(modeIndex + 1) ? (rowMode == "Left" ? 0 : rowMode == "Right" ? 1 : .5) : reader.GetDouble(modeIndex + 1);
            double y = reader.IsDBNull(modeIndex + 2) ? .5 : reader.GetDouble(modeIndex + 2);
            return new(rowMode, x, y, true);
        }
        if (globalCoverCropMode is "Left" or "Center" or "Right") {
            return new(globalCoverCropMode, globalCoverCropMode == "Left" ? 0 : globalCoverCropMode == "Right" ? 1 : .5, .5, false);
        }
        if (rowMode is not null) {
            string? rowVersion = reader.IsDBNull(modeIndex + 3) ? null : reader.GetString(modeIndex + 3);
            if (!string.Equals(rowMode, "AutoFace", StringComparison.Ordinal) || CoverCropService.IsCurrentAutoFaceVersion(rowVersion)) {
                double x = reader.IsDBNull(modeIndex + 1) ? .5 : reader.GetDouble(modeIndex + 1);
                double y = reader.IsDBNull(modeIndex + 2) ? .5 : reader.GetDouble(modeIndex + 2);
                return new(rowMode, x, y, false);
            }
        }
        return null;
    }

    private static MediaCardDto Card(SqliteDataReader reader,string bridgeUrl,string imageSource, int aggregateStart = -1, string globalCoverCropMode = "AutoFace", int coverRevisionColumn = -1, IReadOnlyCollection<string>? enabledFields = null, HashSet<long>? ignoredMovieIds = null, int coverCropStart = -1, int storageTypeColumn = -1, int libraryTypeColumn = -1, int fileSizeColumn = -1)
    {
        long movieId = reader.GetInt64(0);
        long coverRevision = coverRevisionColumn >= 0 && !reader.IsDBNull(coverRevisionColumn) ? reader.GetInt64(coverRevisionColumn) : 0;
        string wallVersionTag = coverRevision > 0 ? $"wall-v6-{coverRevision}" : "wall-thumbnail-v6";
        bool isIgnored = ignoredMovieIds is not null && ignoredMovieIds.Contains(movieId);
        MediaCardDto card = new(movieId,reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetDouble(4),reader.GetInt64(5)==1,reader.GetString(6),reader.GetString(7),reader.GetInt64(8)==1?$"{bridgeUrl}/api/images/{movieId}/primary?variant=thumbnail&source={imageSource}&v={wallVersionTag}":null,MetadataStatusFromReader(reader,9,enabledFields,isIgnored));
        if (storageTypeColumn >= 0 && !reader.IsDBNull(storageTypeColumn))
            card = card with { StorageType = reader.GetString(storageTypeColumn) };
        if (libraryTypeColumn >= 0 && !reader.IsDBNull(libraryTypeColumn))
            card = card with { LibraryType = reader.GetString(libraryTypeColumn) };
        if (fileSizeColumn >= 0 && !reader.IsDBNull(fileSizeColumn))
            card = card with { FileSizeBytes = reader.GetInt64(fileSizeColumn) };
        if (aggregateStart >= 0) {
            CoverCropDto? crop = ReadCoverCropFromReader(reader, aggregateStart + 2, globalCoverCropMode);
            return card with { FileCount = reader.GetInt64(aggregateStart), SegmentCount = reader.GetInt64(aggregateStart + 1), CoverCrop = crop };
        }
        if (coverCropStart >= 0) {
            return card with { CoverCrop = ReadCoverCropFromReader(reader, coverCropStart, globalCoverCropMode) };
        }
        return card;
    }
    private static async Task<IReadOnlyList<SearchEntityDto>> ReadEntitiesAsync(SqliteConnection connection,string table,string relation,string key,string like,int limit,
        bool hasIsPublicSpace = false, bool hasIsTmdbMovie = false, bool isActors = false, bool hasActorSource = false){
        string activeMoviePredicate = ActivePrivatePrimaryVideoExistsSql("r.MovieId", hasIsPublicSpace, hasIsTmdbMovie);
        string entityCond = NotPublicOnlyEntitySql(relation, key, "e", hasIsPublicSpace, hasIsTmdbMovie, isActors, hasActorSource);
        await using var command=connection.CreateCommand();command.CommandText=$"SELECT e.Id,e.Name,COUNT(DISTINCT CASE WHEN {activeMoviePredicate} THEN r.MovieId END) FROM {table} e LEFT JOIN {relation} r ON r.{key}=e.Id WHERE e.Name LIKE $like ESCAPE '\\'{entityCond} GROUP BY e.Id ORDER BY COUNT(DISTINCT CASE WHEN {activeMoviePredicate} THEN r.MovieId END) DESC,e.Name LIMIT $limit";command.Parameters.AddWithValueSafe("$like",like);command.Parameters.AddWithValueSafe("$limit",limit);
        var result=new List<SearchEntityDto>();await using var reader=await command.ExecuteReaderAsync();while(await reader.ReadAsync())result.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetInt64(2)));return result;
    }
}
