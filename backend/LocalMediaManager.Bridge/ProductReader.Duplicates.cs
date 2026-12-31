using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public static partial class ProductReader
{
    internal static string? ExtractFilenameCodeForDuplicateGuard(string? fileName, string? filePath, IMovieNumberExtractor? extractor)
    {
        string source = !string.IsNullOrWhiteSpace(fileName)
            ? fileName
            : (!string.IsNullOrWhiteSpace(filePath) ? Path.GetFileName(filePath) : string.Empty);
        if (string.IsNullOrWhiteSpace(source)) return null;
        if (extractor is not null) {
            MovieNumberExtractionResult extracted = extractor.Extract(source);
            if (!string.IsNullOrWhiteSpace(extracted.NormalizedNumber)
                && extracted.Confidence >= extractor.MinimumAutoSyncConfidence)
                return extracted.NormalizedNumber.Trim().ToUpperInvariant();
        }
        string? normalized = MovieCodeNormalizer.Normalize(Path.GetFileNameWithoutExtension(source));
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized.Trim().ToUpperInvariant();
    }

    internal static bool AreDuplicateCodesEquivalent(string? left, string? right, IMovieNumberExtractor? extractor)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        if (string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (extractor is not null && extractor.AreEquivalent(left, right)) return true;
        return JavBusCode.CodeMatches(left, right);
    }

    private static string ClassifyDuplicateEditionBucket(string? edition)
    {
        string text = (edition ?? string.Empty).Trim();
        if (text.Contains("无码", StringComparison.Ordinal) || text.Contains("無碼", StringComparison.Ordinal))
            return "uncensored";
        if (text.Contains("破解", StringComparison.Ordinal) || text.Contains("AI-破解", StringComparison.OrdinalIgnoreCase))
            return "cracked";
        if (text.Contains("有码", StringComparison.Ordinal) || text.Contains("有碼", StringComparison.Ordinal))
            return "censored";
        return "other";
    }

    internal static bool HasDuplicateSubtitleSignal(string? edition, string? fileName, string? filePath, IEnumerable<string>? customTags = null)
    {
        if (!string.IsNullOrWhiteSpace(edition)
            && (edition.Contains("字幕", StringComparison.Ordinal) || edition.Contains("中字", StringComparison.Ordinal)))
            return true;
        if (customTags is not null && customTags.Any(FilenameSuffixTagService.IsSubtitleCustomTag))
            return true;
        return FilenameSuffixTagService.HasFileLevelSubtitleIndicator(filePath, fileName);
    }

    internal static string ClassifyEffectiveEditionBucket(string? edition, string? fileName, string? filePath, IEnumerable<string>? customTags = null)
    {
        if (customTags is not null) {
            foreach (string rawTag in customTags) {
                if (FilenameSuffixTagService.IsUncensoredCustomTag(rawTag)) return "uncensored";
                if (FilenameSuffixTagService.IsCrackedCustomTag(rawTag)) return "cracked";
            }
        }
        string fromEdition = ClassifyDuplicateEditionBucket(edition);
        if (fromEdition is "uncensored" or "cracked") return fromEdition;
        if (!string.IsNullOrWhiteSpace(fileName) || !string.IsNullOrWhiteSpace(filePath)) {
            string effectiveName = !string.IsNullOrWhiteSpace(fileName) ? fileName : Path.GetFileName(filePath ?? string.Empty);
            FileEditionInfo detected = FilenameSuffixTagService.DetectFileEdition(
                effectiveName,
                FilenameSuffixTagService.ExtractDedicatedFolderHint(filePath));
            if (detected.IsUncensored) return "uncensored";
            if (detected.IsCracked) return "cracked";
            if (detected.IsCensored && fromEdition == "other") return "censored";
        }
        return fromEdition;
    }

    public static async Task<DuplicateResultsDto> ReadDuplicateResultsAsync(
        string databasePath,
        string rule,
        int limit,
        string? imageRoot = null,
        IMovieNumberExtractor? extractor = null)
    {
        string normalizedRule = rule.ToLowerInvariant();
        if (normalizedRule is not ("all" or "code" or "path" or "hash")) normalizedRule = "all";
        var rawGroups = new List<(string Rule, string Key, long Count, List<DuplicateRawCandidate> Items)>();
        var imagePathsByMovie = new Dictionary<long, List<string>>();
        var customTagsByMovie = new Dictionary<long, List<string>>();
        string? resolvedImageRoot = !string.IsNullOrWhiteSpace(imageRoot)
            ? imageRoot
            : Environment.GetEnvironmentVariable("LMM_IMAGE_ROOT");

        await using (var connection = await OpenAsync(databasePath)) {
            if (string.IsNullOrWhiteSpace(resolvedImageRoot)) {
                resolvedImageRoot = ReadImageRootSetting(connection);
            }
            bool hasAvailabilityColumn = await HasColumnCachedAsync(connection, databasePath, "Libraries", "AvailabilityStatus");
            bool hasIdentityColumns = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "RenamedByLmm");
            bool hasEditionColumn = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "Edition");
            bool hasIsPublicSpace = await HasColumnCachedAsync(connection, databasePath, "Libraries", "IsPublicSpace");
            bool hasIsTmdbMovie = await HasColumnCachedAsync(connection, databasePath, "Libraries", "IsTmdbMovie");
            string onlineLibraryCondition = hasAvailabilityColumn ? "COALESCE(vl.AvailabilityStatus,'Online')='Online'" : "1=1";
            string onlineOuterCondition = hasAvailabilityColumn ? "COALESCE(dl.AvailabilityStatus,'Online')='Online'" : "1=1";
            string privateCodeCondition = (hasIsPublicSpace ? " AND COALESCE(vl.IsPublicSpace,0)=0" : string.Empty)
                + (hasIsTmdbMovie ? " AND COALESCE(vl.IsTmdbMovie,0)=0" : string.Empty);
            string privateOuterCondition = (hasIsPublicSpace ? " AND COALESCE(dl.IsPublicSpace,0)=0" : string.Empty)
                + (hasIsTmdbMovie ? " AND COALESCE(dl.IsTmdbMovie,0)=0" : string.Empty);
            if (normalizedRule is "all" or "code")
                rawGroups.AddRange(await ReadDuplicateGroupsRawAsync(connection, "code", "lower(trim(m.Code))", "Movies m", $"trim(COALESCE(m.Code,''))<>'' AND EXISTS(SELECT 1 FROM MediaFiles vf LEFT JOIN Libraries vl ON vl.Id=vf.LibraryId WHERE vf.MovieId=m.Id AND vf.IsPrimary=1 AND vf.MediaType='Video' AND vf.ExistsState<>'Missing' AND {onlineLibraryCondition}{privateCodeCondition})", "m.Id", limit, hasIdentityColumns, hasAvailabilityColumn, hasEditionColumn));
            if (normalizedRule is "all" or "path")
                rawGroups.AddRange(await ReadDuplicateGroupsRawAsync(connection, "path", "lower(trim(f.NormalizedPath))", "MediaFiles f JOIN Movies m ON m.Id=f.MovieId LEFT JOIN Libraries dl ON dl.Id=f.LibraryId", $"f.MediaType='Video' AND f.ExistsState<>'Missing' AND {onlineOuterCondition}{privateOuterCondition} AND trim(COALESCE(f.NormalizedPath,''))<>''", "f.MovieId", limit, hasIdentityColumns, hasAvailabilityColumn, hasEditionColumn));
            if (normalizedRule is "all" or "hash")
                rawGroups.AddRange(await ReadDuplicateGroupsRawAsync(connection, "hash", "lower(trim(f.FileHash))", "MediaFiles f JOIN Movies m ON m.Id=f.MovieId LEFT JOIN Libraries dl ON dl.Id=f.LibraryId", $"f.MediaType='Video' AND f.ExistsState<>'Missing' AND {onlineOuterCondition}{privateOuterCondition} AND trim(COALESCE(f.FileHash,''))<>'' AND lower(trim(COALESCE(f.FileHash,''))) NOT LIKE 'cloud-v1:%' AND COALESCE(f.FileSize,0)>0", "f.MovieId", limit, hasIdentityColumns, hasAvailabilityColumn, hasEditionColumn));

            long[] movieIds = rawGroups.SelectMany(g => g.Items.Select(i => i.Item.MovieId)).Distinct().ToArray();
            if (movieIds.Length > 0) {
                await using var imgCmd = connection.CreateCommand();
                imgCmd.CommandText = """
                    SELECT MovieId, FilePath
                      FROM Images
                     WHERE MovieId IN (SELECT value FROM json_each($ids))
                       AND ImageType IN ('Poster','Fanart','BigPic','Thumbnail','SmallPic','GeneratedCard','Screenshot','Preview','ExtraPic')
                       AND NULLIF(TRIM(COALESCE(FilePath,'')),'') IS NOT NULL
                    """;
                imgCmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(movieIds));
                await using var imgReader = await imgCmd.ExecuteReaderAsync();
                while (await imgReader.ReadAsync()) {
                    long movieId = imgReader.GetInt64(0);
                    string path = imgReader.GetString(1);
                    if (!imagePathsByMovie.TryGetValue(movieId, out List<string>? list))
                        imagePathsByMovie[movieId] = list = [];
                    list.Add(path);
                }
                if (await TableExistsAsync(connection, "MovieTags") && await TableExistsAsync(connection, "Tags")) {
                    await using var tagCmd = connection.CreateCommand();
                    tagCmd.CommandText = """
                        SELECT mt.MovieId, COALESCE(t.Name,'')
                          FROM MovieTags mt
                          JOIN Tags t ON t.Id=mt.TagId
                         WHERE mt.MovieId IN (SELECT value FROM json_each($ids))
                        """;
                    tagCmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(movieIds));
                    await using var tagReader = await tagCmd.ExecuteReaderAsync();
                    while (await tagReader.ReadAsync()) {
                        long mid = tagReader.GetInt64(0);
                        string tagName = tagReader.GetString(1).Trim();
                        if (tagName.Length == 0) continue;
                        if (!customTagsByMovie.TryGetValue(mid, out List<string>? list))
                            customTagsByMovie[mid] = list = [];
                        list.Add(tagName);
                    }
                }
            }
        }

        // Batch-check file and physical cover/screenshot existence after closing the SQLite connection.
        var allPaths = rawGroups.SelectMany(g => g.Items.Select(i => i.Item.FilePath)).Where(p => !string.IsNullOrWhiteSpace(p));
        Dictionary<string, bool> existsMap = MaintenanceReader.CheckPathsBatch(allPaths, null, CancellationToken.None);
        var allImagePaths = imagePathsByMovie.Values.SelectMany(list => list).Where(p => !string.IsNullOrWhiteSpace(p));
        Dictionary<string, bool> imageExistsMap = MaintenanceReader.CheckPathsBatch(allImagePaths, resolvedImageRoot, CancellationToken.None);
        var perMovieDirCache = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.OrdinalIgnoreCase);
        Func<string, IReadOnlyList<string>?> dirLookup = dir => {
            if (perMovieDirCache.TryGetValue(dir, out IReadOnlyList<string>? cached)) return cached;
            IReadOnlyList<string>? files = null;
            try { if (Directory.Exists(dir)) files = Directory.GetFiles(dir); }
            catch { files = null; }
            perMovieDirCache[dir] = files;
            return files;
        };
        var moviesWithValidVisual = new HashSet<long>();
        foreach ((long movieId, List<string> paths) in imagePathsByMovie) {
            foreach (string path in paths) {
                if (imageExistsMap.GetValueOrDefault(path)
                    || MediaStoragePathCompatibility.ResolveExistingPath(path, resolvedImageRoot, perMovieDirectoryFiles: dirLookup) is not null) {
                    moviesWithValidVisual.Add(movieId);
                    break;
                }
            }
        }

        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var groups = new List<DuplicateGroupDto>(rawGroups.Count);
        foreach ((string groupRule, string rawKey, long count, List<DuplicateRawCandidate> rawItems) in rawGroups) {
            var candidates = rawItems.Select(item => {
                bool hasValidVisual = moviesWithValidVisual.Contains(item.Item.MovieId);
                int effectiveMetadata = item.MetadataScore + (hasValidVisual ? 1 : 0);
                DuplicateMovieDto dto = item.Item with { MetadataScore = effectiveMetadata };
                bool filePresent = !string.IsNullOrWhiteSpace(dto.FilePath) && existsMap.GetValueOrDefault(dto.FilePath);
                bool hasSubtitle = HasDuplicateSubtitleSignal(dto.Edition, dto.FileName, dto.FilePath, customTagsByMovie.GetValueOrDefault(dto.MovieId));
                return (
                    Item: dto,
                    item.Favorite,
                    item.Rating,
                    item.Size,
                    item.Plays,
                    item.LastPlayed,
                    item.Pixels,
                    MetadataScore: effectiveMetadata,
                    item.RenamedByLmm,
                    FilePresent: filePresent,
                    HasValidVisual: hasValidVisual,
                    item.TagCount,
                    HasSubtitle: hasSubtitle);
            }).ToList();

            bool samePhysicalPath = groupRule == "path"
                || (candidates.Count > 1
                    && candidates.All(c => !string.IsNullOrWhiteSpace(c.Item.FilePath))
                    && candidates.Select(c => c.Item.FilePath).Distinct(pathComparer).Count() == 1);

            bool samePhysicalMedia = samePhysicalPath
                || groupRule == "hash"
                || (candidates.Count > 1
                    && candidates.All(c => !string.IsNullOrWhiteSpace(c.Item.FileHash))
                    && candidates.Select(c => c.Item.FileHash!).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1);

            IOrderedEnumerable<(DuplicateMovieDto Item, long Favorite, double Rating, long Size, long Plays, string LastPlayed, int Pixels, int MetadataScore, bool RenamedByLmm, bool FilePresent, bool HasValidVisual, int TagCount, bool HasSubtitle)> ordered =
                samePhysicalMedia
                    ? candidates
                        .OrderByDescending(item => item.FilePresent)
                        .ThenByDescending(item => item.HasValidVisual)
                        .ThenByDescending(item => item.Favorite)
                        .ThenByDescending(item => item.Rating)
                        .ThenByDescending(item => item.MetadataScore)
                        .ThenByDescending(item => item.TagCount)
                        .ThenByDescending(item => item.HasSubtitle)
                        .ThenByDescending(item => item.Plays)
                        .ThenByDescending(item => item.RenamedByLmm)
                        .ThenByDescending(item => item.Pixels)
                        .ThenByDescending(item => item.Size)
                        .ThenByDescending(item => item.LastPlayed, StringComparer.Ordinal)
                    : candidates
                        .OrderByDescending(item => item.FilePresent)
                        .ThenByDescending(item => item.Favorite)
                        .ThenByDescending(item => item.Rating)
                        .ThenByDescending(item => item.HasSubtitle)
                        .ThenByDescending(item => item.Pixels)
                        .ThenByDescending(item => item.Size)
                        .ThenByDescending(item => item.HasValidVisual)
                        .ThenByDescending(item => item.MetadataScore)
                        .ThenByDescending(item => item.TagCount)
                        .ThenByDescending(item => item.Plays)
                        .ThenByDescending(item => item.RenamedByLmm)
                        .ThenByDescending(item => item.LastPlayed, StringComparer.Ordinal);

            long keepId = ordered.FirstOrDefault().Item?.MovieId ?? 0;
            int maxPixels = candidates.Count == 0 ? 0 : candidates.Max(item => item.Pixels);
            long maxSize = candidates.Count == 0 ? 0 : candidates.Max(item => item.Size);
            int maxMetadata = candidates.Count == 0 ? 0 : candidates.Max(item => item.MetadataScore);
            int maxTagCount = candidates.Count == 0 ? 0 : candidates.Max(item => item.TagCount);
            string displayKey = groupRule == "code" ? rawKey.ToUpperInvariant() : rawKey;

            var extractedByMovie = new Dictionary<long, string?>();
            var distinctFileCodes = new List<string>();
            foreach (var c in candidates) {
                string? extractedCode = ExtractFilenameCodeForDuplicateGuard(c.Item.FileName, c.Item.FilePath, extractor);
                extractedByMovie[c.Item.MovieId] = extractedCode;
                if (!string.IsNullOrWhiteSpace(extractedCode)
                    && !distinctFileCodes.Any(existing => AreDuplicateCodesEquivalent(existing, extractedCode, extractor))) {
                    distinctFileCodes.Add(extractedCode);
                }
            }

            bool hasCodeConflict = !samePhysicalPath && (
                distinctFileCodes.Count >= 2
                || (groupRule == "code"
                    && !string.IsNullOrWhiteSpace(displayKey)
                    && distinctFileCodes.Any(fc => !AreDuplicateCodesEquivalent(fc, displayKey, extractor))));

            bool hasCrossEdition = false;
            if (!samePhysicalPath && candidates.Count >= 2) {
                string[] editionBuckets = candidates
                    .Select(c => ClassifyEffectiveEditionBucket(c.Item.Edition, c.Item.FileName, c.Item.FilePath, customTagsByMovie.GetValueOrDefault(c.Item.MovieId)))
                    .ToArray();
                bool hasSpecialEdition = editionBuckets.Any(b => b is "uncensored" or "cracked");
                if (hasSpecialEdition && editionBuckets.Distinct(StringComparer.Ordinal).Count() >= 2)
                    hasCrossEdition = true;
            }

            string? conflictWarning = null;
            if (hasCodeConflict) {
                string foundCodes = distinctFileCodes.Count >= 2
                    ? string.Join(" / ", distinctFileCodes)
                    : $"{distinctFileCodes[0]} 与库内番号 {displayKey}";
                conflictWarning = $"文件名包含冲突番号（{foundCodes}），疑似刮削或手动绑定串号而非重复影片，已禁止默认勾选删除；请点击右侧进入详情更正番号。";
            } else if (hasCrossEdition) {
                conflictWarning = "同番号存在不同版本（如无码 / AI-破解 / 有码），已取消默认自动勾选，请人工确认需要保留的版本。";
            }

            var items = candidates.Select(candidate => {
                string? extractedCode = extractedByMovie.GetValueOrDefault(candidate.Item.MovieId);
                bool itemCodeConflict = hasCodeConflict && !string.IsNullOrWhiteSpace(extractedCode)
                    && (groupRule == "code"
                        ? !AreDuplicateCodesEquivalent(extractedCode, displayKey, extractor)
                        : distinctFileCodes.Count >= 2);
                bool autoSelect = !hasCodeConflict && !hasCrossEdition && candidate.Item.MovieId != keepId;
                return candidate.Item with {
                    Recommendation = candidate.Item.MovieId == keepId ? "建议保留" : "待选择",
                    RecommendationReasons = candidate.Item.MovieId == keepId
                        ? DuplicateRecommendationReasons(candidate, maxPixels, maxSize, maxMetadata, maxTagCount)
                        : Array.Empty<string>(),
                    AutoSelectForDelete = autoSelect,
                    ExtractedFileCode = extractedCode,
                    HasCodeConflict = itemCodeConflict,
                };
            }).ToList();
            groups.Add(new(groupRule, displayKey, count, items, hasCodeConflict, conflictWarning, hasCrossEdition));
        }
        groups = groups.OrderBy(item => item.Rule).ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
        long totalMovies = groups.SelectMany(group => group.Items.Select(item => item.MovieId)).Distinct().LongCount();
        return new(groups.Count, totalMovies,
            groups.LongCount(group => group.Rule == "code"),
            groups.LongCount(group => group.Rule == "path"),
            groups.LongCount(group => group.Rule == "hash"),
            groups);
    }

    private sealed record MultiFileRawRow(
        long MovieId,
        string Code,
        string Title,
        bool IsScraped,
        long MediaFileId,
        long LibraryId,
        string LibraryName,
        bool IsReadOnlyLibrary,
        bool IsStandardLibrary,
        string FilePath,
        string FileName,
        long FileSize,
        int Width,
        int Height,
        double DurationSeconds,
        bool IsPrimary,
        int? PartIndex,
        string StoredEdition,
        string CreatedAt,
        double MovieDurationSeconds = 0,
        string OriginalFileName = "");

    public static async Task<MultiFileDuplicateResultsDto> ReadMultiFileDuplicatesAsync(
        string databasePath,
        string bucket = "all",
        string editionFilter = "all",
        long? libraryId = null,
        string keepStrategy = "quality",
        int limit = 200,
        IMovieNumberExtractor? extractor = null)
    {
        string normalizedBucket = (bucket ?? "all").Trim().ToLowerInvariant();
        if (normalizedBucket is not ("all" or "same_edition_dup" or "cross_edition" or "suspect_part" or "normal_parts"))
            normalizedBucket = "all";
        string normalizedEdition = (editionFilter ?? "all").Trim().ToLowerInvariant();
        if (normalizedEdition is not ("all" or "censored" or "uncensored" or "cracked" or "other"))
            normalizedEdition = "all";
        string normalizedStrategy = string.Equals(keepStrategy, "earliest", StringComparison.OrdinalIgnoreCase)
            ? "earliest"
            : "quality";
        limit = Math.Clamp(limit, 1, 500);

        var rowsByMovie = new Dictionary<long, List<MultiFileRawRow>>();
        await using (SqliteConnection connection = await OpenAsync(databasePath)) {
            bool hasAvailabilityColumn = await HasColumnCachedAsync(connection, databasePath, "Libraries", "AvailabilityStatus");
            bool hasIsReadOnlySidecar = await HasColumnCachedAsync(connection, databasePath, "Libraries", "IsReadOnlySidecar");
            bool hasLibraryType = await HasColumnCachedAsync(connection, databasePath, "Libraries", "LibraryType");
            bool hasIsFolder = await HasColumnCachedAsync(connection, databasePath, "Libraries", "IsFolder");
            bool hasIsPublicSpace = await HasColumnCachedAsync(connection, databasePath, "Libraries", "IsPublicSpace");
            bool hasIsTmdbMovie = await HasColumnCachedAsync(connection, databasePath, "Libraries", "IsTmdbMovie");
            bool hasPartIndex = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "PartIndex");
            bool hasEdition = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "Edition");
            bool hasDuration = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "DurationSeconds");
            bool hasWidth = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "ResolutionWidth");
            bool hasHeight = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "ResolutionHeight");
            bool hasOriginalFileName = await HasColumnCachedAsync(connection, databasePath, "MediaFiles", "OriginalFileName");

            string onlineCondition = hasAvailabilityColumn ? "COALESCE(l.AvailabilityStatus,'Online')='Online'" : "1=1";
            string privateLibraryCondition = (hasIsPublicSpace ? " AND COALESCE(l.IsPublicSpace,0)=0" : string.Empty)
                + (hasIsTmdbMovie ? " AND COALESCE(l.IsTmdbMovie,0)=0" : string.Empty);
            string effectiveLibType = MediaLibraryType.SqlEffectiveTypeExpression("l", hasLibraryType, hasIsFolder, hasIsReadOnlySidecar, hasIsTmdbMovie);
            string partExpr = hasPartIndex ? "f.PartIndex" : "NULL";
            string editionExpr = hasEdition ? "COALESCE(f.Edition,'')" : "''";
            string durationExpr = hasDuration ? "COALESCE(f.DurationSeconds,0)" : "0";
            string widthExpr = hasWidth ? "COALESCE(f.ResolutionWidth,0)" : "0";
            string heightExpr = hasHeight ? "COALESCE(f.ResolutionHeight,0)" : "0";
            string originalFileNameExpr = hasOriginalFileName ? "COALESCE(f.OriginalFileName,'')" : "''";

            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                WITH MultiMovies AS (
                    SELECT f.MovieId
                      FROM MediaFiles f
                      LEFT JOIN Libraries l ON l.Id=f.LibraryId
                     WHERE f.MediaType='Video'
                       AND COALESCE(f.ExistsState,'')<>'Missing'
                       AND COALESCE(l.IsEnabled,1)=1
                       AND {onlineCondition}{privateLibraryCondition}
                     GROUP BY f.MovieId
                    HAVING COUNT(*) > 1
                )
                SELECT m.Id, COALESCE(m.Code,''), COALESCE(m.Title,''), COALESCE(m.IsScraped,0),
                       f.Id, COALESCE(f.LibraryId,0), COALESCE(l.Name,''),
                       ({effectiveLibType})='Imported' AS IsReadOnly,
                       ({effectiveLibType})='Standard' AS IsStandard,
                       COALESCE(f.FilePath,''), COALESCE(f.FileName,''), COALESCE(f.FileSize,0),
                       {widthExpr}, {heightExpr}, {durationExpr}, COALESCE(f.IsPrimary,0),
                       {partExpr}, {editionExpr}, COALESCE(f.CreatedAt,''),
                       COALESCE(m.DurationSeconds,0), {originalFileNameExpr}
                  FROM MultiMovies mm
                  JOIN Movies m ON m.Id=mm.MovieId
                  JOIN MediaFiles f ON f.MovieId=m.Id AND f.MediaType='Video' AND COALESCE(f.ExistsState,'')<>'Missing'
                  LEFT JOIN Libraries l ON l.Id=f.LibraryId
                 WHERE COALESCE(l.IsEnabled,1)=1 AND {onlineCondition}{privateLibraryCondition}
                 ORDER BY m.Code COLLATE NOCASE, m.Id, f.IsPrimary DESC, f.CreatedAt ASC, f.Id ASC
                """;
            await using SqliteDataReader r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) {
                long movieId = r.GetInt64(0);
                if (!rowsByMovie.TryGetValue(movieId, out List<MultiFileRawRow>? list))
                    rowsByMovie[movieId] = list = [];
                list.Add(new(
                    MovieId: movieId,
                    Code: r.GetString(1),
                    Title: r.GetString(2),
                    IsScraped: r.GetInt64(3) == 1,
                    MediaFileId: r.GetInt64(4),
                    LibraryId: r.GetInt64(5),
                    LibraryName: r.GetString(6),
                    IsReadOnlyLibrary: r.GetInt64(7) == 1,
                    IsStandardLibrary: r.GetInt64(8) == 1,
                    FilePath: r.GetString(9),
                    FileName: r.GetString(10),
                    FileSize: r.GetInt64(11),
                    Width: r.GetInt32(12),
                    Height: r.GetInt32(13),
                    DurationSeconds: r.GetDouble(14),
                    IsPrimary: r.GetInt64(15) == 1,
                    PartIndex: r.IsDBNull(16) ? null : Convert.ToInt32(r.GetInt64(16)),
                    StoredEdition: r.GetString(17),
                    CreatedAt: r.GetString(18),
                    MovieDurationSeconds: r.GetDouble(19),
                    OriginalFileName: r.GetString(20)));
            }
        }

        var studiosByMultiMovie = new Dictionary<long, List<string>>();
        var providersByMultiMovie = new Dictionary<long, List<string>>();
        if (rowsByMovie.Count > 0) {
            await using var metaConn = await OpenAsync(databasePath);
            string idsJson = System.Text.Json.JsonSerializer.Serialize(rowsByMovie.Keys.ToArray());
            if (await SqlitePriority.TableExistsAsync(metaConn, "MovieStudios")
                && await SqlitePriority.TableExistsAsync(metaConn, "Studios")) {
                await using SqliteCommand scmd = metaConn.CreateCommand();
                scmd.CommandText = """
                    SELECT ms.MovieId, COALESCE(s.Name, '')
                      FROM MovieStudios ms
                      JOIN Studios s ON s.Id = ms.StudioId
                     WHERE ms.MovieId IN (SELECT value FROM json_each($ids))
                    """;
                scmd.Parameters.AddWithValueSafe("$ids", idsJson);
                await using SqliteDataReader sr = await scmd.ExecuteReaderAsync();
                while (await sr.ReadAsync()) {
                    long mid = sr.GetInt64(0);
                    string sname = sr.IsDBNull(1) ? "" : sr.GetString(1).Trim();
                    if (sname.Length == 0) continue;
                    if (!studiosByMultiMovie.TryGetValue(mid, out var list)) studiosByMultiMovie[mid] = list = [];
                    list.Add(sname);
                }
            }
            if (await SqlitePriority.TableExistsAsync(metaConn, "ExternalIds")) {
                await using SqliteCommand ecmd = metaConn.CreateCommand();
                ecmd.CommandText = """
                    SELECT DISTINCT EntityId, COALESCE(Provider, '')
                      FROM ExternalIds
                     WHERE EntityType = 'Movie'
                       AND EntityId IN (SELECT value FROM json_each($ids))
                    """;
                ecmd.Parameters.AddWithValueSafe("$ids", idsJson);
                await using SqliteDataReader er = await ecmd.ExecuteReaderAsync();
                while (await er.ReadAsync()) {
                    long mid = er.GetInt64(0);
                    string prov = er.IsDBNull(1) ? "" : er.GetString(1).Trim();
                    if (prov.Length == 0) continue;
                    if (!providersByMultiMovie.TryGetValue(mid, out var list)) providersByMultiMovie[mid] = list = [];
                    list.Add(prov);
                }
            }
        }

        var allGroups = new List<MultiFileDuplicateGroupDto>(rowsByMovie.Count);
        foreach ((long movieId, List<MultiFileRawRow> movieRows) in rowsByMovie) {
            if (movieRows.Count < 2) continue;
            if (libraryId.HasValue && movieRows.All(r => r.LibraryId != libraryId.Value)) continue;

            var parsedFiles = new List<(
                MultiFileRawRow Row,
                string EditionLabel,
                string EditionKey,
                int EditionTier,
                bool HasSubtitle,
                int? ExplicitPartNumber,
                bool HasExplicitPartMarker)>(movieRows.Count);

            string groupCode = movieRows[0].Code;
            bool hasLetterPartSet = FileOrganizerService.HasSiblingLetterPartSet(
                movieRows.Select(row => (string.IsNullOrWhiteSpace(row.FilePath) ? row.FileName : row.FilePath, (string?)row.OriginalFileName)).ToList(),
                groupCode);

            foreach (MultiFileRawRow row in movieRows) {
                string pathOrName = string.IsNullOrWhiteSpace(row.FilePath) ? row.FileName : row.FilePath;
                FileOrganizerService.CodeDecorationInfo deco = FileOrganizerService.ParseCodeDecorations(
                    pathOrName, row.Code, row.OriginalFileName, row.PartIndex, hasLetterPartSet);
                FileEditionInfo detected = FilenameSuffixTagService.DetectFileEdition(
                    pathOrName,
                    FilenameSuffixTagService.ExtractDedicatedFolderHint(row.FilePath),
                    isStandardScraped: false,
                    movieCode: row.Code);
                string stored = row.StoredEdition.Trim();
                bool letterPartOverridesCSubtitle = deco.IsLetterPart
                    && string.Equals(deco.PartToken, "-C", StringComparison.OrdinalIgnoreCase)
                    && !stored.Contains("字幕", StringComparison.Ordinal);

                string[] suffixTokens = string.IsNullOrWhiteSpace(deco.EditionSuffix)
                    ? []
                    : deco.EditionSuffix.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                bool suffixUncensored = suffixTokens.Any(t => t.Equals("UC", StringComparison.OrdinalIgnoreCase) || t.Equals("U", StringComparison.OrdinalIgnoreCase) || t.Equals("UNC", StringComparison.OrdinalIgnoreCase));
                bool suffixSubtitle = suffixTokens.Any(t => t.Equals("UC", StringComparison.OrdinalIgnoreCase) || t.Equals("C", StringComparison.OrdinalIgnoreCase) || t.Equals("CH", StringComparison.OrdinalIgnoreCase) || t.Equals("CHS", StringComparison.OrdinalIgnoreCase) || t.Equals("CHT", StringComparison.OrdinalIgnoreCase) || t.Equals("SUB", StringComparison.OrdinalIgnoreCase));
                bool isUncensored = detected.IsUncensored || suffixUncensored || stored.Contains("无码", StringComparison.Ordinal);
                bool isCracked = !isUncensored && (detected.IsCracked || stored.Contains("AI-破解", StringComparison.OrdinalIgnoreCase) || stored.Contains("破解", StringComparison.Ordinal));
                bool isCommercialCensored = FilenameSuffixTagService.IsHighConfidenceCommercialCensored(
                    row.Code,
                    studiosByMultiMovie.GetValueOrDefault(movieId),
                    providersByMultiMovie.GetValueOrDefault(movieId),
                    row.IsStandardLibrary,
                    row.IsScraped);
                bool isCensored = !isUncensored && !isCracked && (detected.IsCensored || stored.Contains("有码", StringComparison.Ordinal) || isCommercialCensored);
                bool hasSubtitle = (!letterPartOverridesCSubtitle && detected.HasSubtitle) || suffixSubtitle || stored.Contains("字幕", StringComparison.Ordinal);

                string key = isUncensored ? "uncensored"
                    : isCracked ? "cracked"
                    : isCensored ? "censored"
                    : "other";
                int tier = key switch {
                    "uncensored" => 3,
                    "cracked" => 2,
                    "censored" => 1,
                    _ => 0,
                };
                string baseLabel = key switch {
                    "uncensored" => "无码",
                    "cracked" => "AI-破解",
                    "censored" => "有码",
                    _ => "未标注",
                };
                string label = !string.IsNullOrWhiteSpace(stored)
                    ? stored
                    : (hasSubtitle && baseLabel != "未标注" ? $"{baseLabel} · 字幕" : hasSubtitle ? "字幕" : baseLabel);

                int? effectivePart = deco.PartNumber ?? (row.PartIndex is >= 1 and <= 99 ? row.PartIndex : null);
                bool hasMarker = row.PartIndex is > 0 || !string.IsNullOrEmpty(deco.PartToken);
                parsedFiles.Add((row, label, key, tier, hasSubtitle, effectivePart, hasMarker));
            }

            // Recognize sibling trailing sequential slice markers (e.g. "MD-0370-1 ... _v1" .. "_v4")
            // when all sibling files in an edition share the exact same base stem with distinct trailing indices.
            // Without this, a head sub-code like "MD-0370-1" makes all 4 slices look like duplicate "Part #1".
            foreach (var edIndices in parsedFiles
                .Select((item, idx) => (item, idx))
                .GroupBy(x => x.item.EditionKey, StringComparer.Ordinal))
            {
                var bucketIndices = edIndices.Select(x => x.idx).ToList();
                if (bucketIndices.Count < 2) continue;
                var sliced = new List<(int Idx, string BaseStem, int SliceNum)>(bucketIndices.Count);
                bool allMatched = true;
                foreach (int idx in bucketIndices) {
                    if (TryExtractTrailingSliceIndex(parsedFiles[idx].Row.FileName, out string baseStem, out int sliceNum)) {
                        sliced.Add((idx, baseStem, sliceNum));
                    } else {
                        allMatched = false;
                        break;
                    }
                }
                if (allMatched
                    && sliced.Select(s => s.BaseStem).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                    && sliced.Select(s => s.SliceNum).Distinct().Count() == sliced.Count)
                {
                    foreach (var (idx, _, sliceNum) in sliced) {
                        parsedFiles[idx] = parsedFiles[idx] with {
                            ExplicitPartNumber = sliceNum,
                            HasExplicitPartMarker = true,
                        };
                    }
                }
            }

            // If at least one file is uncensored/cracked, upgrade any "other" sibling to "censored"
            bool anyHigher = parsedFiles.Any(p => p.EditionKey is "uncensored" or "cracked");
            if (anyHigher) {
                for (int i = 0; i < parsedFiles.Count; i++) {
                    var p = parsedFiles[i];
                    if (p.EditionKey == "other") {
                        parsedFiles[i] = p with {
                            EditionKey = "censored",
                            EditionTier = 1,
                            EditionLabel = p.HasSubtitle ? "有码 · 字幕" : "有码",
                        };
                    }
                }
            }

            int distinctEditions = parsedFiles.Select(p => p.EditionKey).Distinct(StringComparer.Ordinal).Count();
            bool allDistinctEditions = distinctEditions == parsedFiles.Count;

            // Detect suspect part markers (mixed editions with part, duplicate/partial part numbers, or full-length similar durations).
            bool hasAnyPartMarker = parsedFiles.Any(p => p.HasExplicitPartMarker);
            string? groupSuspectReason = null;
            if (hasAnyPartMarker) {
                if (allDistinctEditions) {
                    groupSuspectReason = "不同版本（如无码/有码）被误标为分段（-part / PartIndex）";
                } else {
                    foreach (var edGroup in parsedFiles.GroupBy(p => p.EditionKey)) {
                        var groupItems = edGroup.ToList();
                        if (groupItems.Count < 2 || !groupItems.Any(g => g.HasExplicitPartMarker)) continue;
                        var partNums = groupItems.Select(g => g.ExplicitPartNumber).ToList();
                        int nullParts = partNums.Count(p => !p.HasValue);
                        List<int> nonNullParts = partNums.Where(p => p.HasValue).Select(p => p!.Value).ToList();
                        bool implicitPartOneSet = nullParts == 1
                            && nonNullParts.Count == groupItems.Count - 1
                            && nonNullParts.All(n => n >= 2)
                            && nonNullParts.Distinct().Count() == nonNullParts.Count;
                        // Common FC2 / creator multi-file pattern: "CODE.mp4" (main) + "CODE_1.mp4" (bonus/part 2).
                        // Exclude exact-size identical copies (and near-duplicate full-length durations checked below).
                        bool implicitTwoFileZeroBasedSet = groupItems.Count == 2
                            && nullParts == 1
                            && nonNullParts.Count == 1
                            && nonNullParts[0] == 1
                            && !(groupItems[0].Row.FileSize > 0 && groupItems[0].Row.FileSize == groupItems[1].Row.FileSize);
                        if (!implicitPartOneSet && !implicitTwoFileZeroBasedSet && (nullParts > 0 || nonNullParts.Distinct().Count() < groupItems.Count)) {
                            groupSuspectReason = "同版本文件分段号重复或残缺，疑似重复副本误标分段";
                            break;
                        }
                        bool allHaveDurations = groupItems.All(g => g.Row.DurationSeconds > 0);
                        double movieDuration = groupItems[0].Row.MovieDurationSeconds;
                        bool durationsMatchMovieTotal = allHaveDurations && movieDuration >= 600
                            && Math.Abs(groupItems.Sum(g => g.Row.DurationSeconds) - movieDuration) / movieDuration <= 0.15;
                        if (!durationsMatchMovieTotal) {
                            bool nearDuplicateDuration = false;
                            for (int a = 0; a < groupItems.Count && !nearDuplicateDuration; a++) {
                                double da = groupItems[a].Row.DurationSeconds;
                                if (da < 600) continue;
                                for (int b = a + 1; b < groupItems.Count; b++) {
                                    double db = groupItems[b].Row.DurationSeconds;
                                    if (db < 600) continue;
                                    double diff = Math.Abs(da - db);
                                    if (diff <= 15 || diff / Math.Max(da, db) <= 0.02) {
                                        nearDuplicateDuration = true;
                                        break;
                                    }
                                }
                            }
                            if (nearDuplicateDuration) {
                                groupSuspectReason = "同版本文件时长几乎一致（相差 ≤ 2%），疑似完整影片重复而非真实上下集";
                                break;
                            }
                        }
                    }
                }
            }
            bool hasSuspectPart = groupSuspectReason is not null;

            string movieBucket;
            string bucketLabel;
            string? sameEditionSubType = null;
            if (allDistinctEditions) {
                movieBucket = "cross_edition";
                bucketLabel = "跨版本共存";
            } else {
                bool validMultiPartSet = !hasSuspectPart && parsedFiles.GroupBy(p => p.EditionKey).All(g => {
                    var items = g.ToList();
                    if (items.Count < 2) return true;
                    int nullParts = items.Count(i => !i.ExplicitPartNumber.HasValue);
                    var nonNull = items.Where(i => i.ExplicitPartNumber.HasValue).Select(i => i.ExplicitPartNumber!.Value).ToList();
                    bool explicitComplete = nullParts == 0 && nonNull.Distinct().Count() == items.Count;
                    bool implicitPartOne = nullParts == 1 && nonNull.Count == items.Count - 1
                        && nonNull.All(n => n >= 2) && nonNull.Distinct().Count() == nonNull.Count;
                    bool implicitTwoFileZeroBased = items.Count == 2 && nullParts == 1 && nonNull.Count == 1
                        && nonNull[0] == 1
                        && !(items[0].Row.FileSize > 0 && items[0].Row.FileSize == items[1].Row.FileSize);
                    return explicitComplete || implicitPartOne || implicitTwoFileZeroBased;
                });
                if (validMultiPartSet) {
                    movieBucket = "normal_parts";
                    bucketLabel = "正常分集";
                } else {
                    movieBucket = "same_edition_dup";
                    bucketLabel = "同版本疑似重复";
                    sameEditionSubType = parsedFiles
                        .GroupBy(p => p.EditionKey)
                        .OrderByDescending(g => g.Count())
                        .ThenBy(g => g.Key, StringComparer.Ordinal)
                        .First().Key;
                }
            }

            long keepFileId;
            if (movieBucket == "cross_edition") {
                keepFileId = parsedFiles
                    .OrderByDescending(p => p.EditionTier)
                    .ThenByDescending(p => (long)p.Row.Width * p.Row.Height)
                    .ThenByDescending(p => p.Row.FileSize)
                    .ThenByDescending(p => p.HasSubtitle)
                    .ThenBy(p => string.IsNullOrEmpty(p.Row.CreatedAt) ? "9999" : p.Row.CreatedAt, StringComparer.Ordinal)
                    .ThenBy(p => p.Row.MediaFileId)
                    .First().Row.MediaFileId;
            } else if (normalizedStrategy == "earliest") {
                keepFileId = parsedFiles
                    .OrderByDescending(p => p.Row.IsPrimary)
                    .ThenBy(p => string.IsNullOrEmpty(p.Row.CreatedAt) ? "9999" : p.Row.CreatedAt, StringComparer.Ordinal)
                    .ThenBy(p => p.Row.MediaFileId)
                    .First().Row.MediaFileId;
            } else {
                keepFileId = parsedFiles
                    .OrderByDescending(p => p.HasSubtitle)
                    .ThenByDescending(p => (long)p.Row.Width * p.Row.Height)
                    .ThenByDescending(p => p.Row.FileSize)
                    .ThenByDescending(p => p.Row.IsPrimary)
                    .ThenBy(p => string.IsNullOrEmpty(p.Row.CreatedAt) ? "9999" : p.Row.CreatedAt, StringComparer.Ordinal)
                    .ThenBy(p => p.Row.MediaFileId)
                    .First().Row.MediaFileId;
            }

            int maxPixels = parsedFiles.Max(p => p.Row.Width * p.Row.Height);
            long maxSize = parsedFiles.Max(p => p.Row.FileSize);
            int maxTier = parsedFiles.Max(p => p.EditionTier);

            // Cluster files within each edition so 3+ file groups only auto-check actual duplicate siblings,
            // leaving standalone short clips / distinct parts (e.g. part3 06:59 alongside two 39:51 dupes) unchecked.
            int fileCount = parsedFiles.Count;
            int[] ufParent = new int[fileCount];
            for (int i = 0; i < fileCount; i++) ufParent[i] = i;
            int FindClusterRoot(int x) {
                while (ufParent[x] != x) {
                    ufParent[x] = ufParent[ufParent[x]];
                    x = ufParent[x];
                }
                return x;
            }
            void UnionCluster(int a, int b) {
                int ra = FindClusterRoot(a);
                int rb = FindClusterRoot(b);
                if (ra != rb) ufParent[rb] = ra;
            }

            if (movieBucket == "same_edition_dup") {
                for (int i = 0; i < fileCount; i++) {
                    for (int j = i + 1; j < fileCount; j++) {
                        var a = parsedFiles[i];
                        var b = parsedFiles[j];
                        if (!string.Equals(a.EditionKey, b.EditionKey, StringComparison.Ordinal)) continue;
                        if (AreMultiFilesLikelySameCluster(a, b))
                            UnionCluster(i, j);
                    }
                }
            }

            var rootMembers = new Dictionary<int, List<int>>();
            for (int i = 0; i < fileCount; i++) {
                int root = FindClusterRoot(i);
                if (!rootMembers.TryGetValue(root, out var members))
                    rootMembers[root] = members = [];
                members.Add(i);
            }

            // Order cluster IDs stably (keeper's cluster = 1, then largest/best clusters).
            var orderedRoots = rootMembers.Keys
                .OrderByDescending(r => rootMembers[r].Any(idx => parsedFiles[idx].Row.MediaFileId == keepFileId))
                .ThenByDescending(r => rootMembers[r].Count)
                .ThenBy(r => rootMembers[r][0])
                .ToList();
            var rootToClusterId = new Dictionary<int, int>(orderedRoots.Count);
            var clusterKeepFileIds = new Dictionary<int, long>(orderedRoots.Count);
            for (int cid = 0; cid < orderedRoots.Count; cid++) {
                int r = orderedRoots[cid];
                int clusterId = cid + 1;
                rootToClusterId[r] = clusterId;
                List<int> memberIndices = rootMembers[r];
                long cKeepId = memberIndices.Any(idx => parsedFiles[idx].Row.MediaFileId == keepFileId)
                    ? keepFileId
                    : normalizedStrategy == "earliest"
                        ? memberIndices
                            .OrderByDescending(idx => parsedFiles[idx].Row.IsPrimary)
                            .ThenBy(idx => string.IsNullOrEmpty(parsedFiles[idx].Row.CreatedAt) ? "9999" : parsedFiles[idx].Row.CreatedAt, StringComparer.Ordinal)
                            .ThenBy(idx => parsedFiles[idx].Row.MediaFileId)
                            .Select(idx => parsedFiles[idx].Row.MediaFileId)
                            .First()
                        : memberIndices
                            .OrderByDescending(idx => parsedFiles[idx].HasSubtitle)
                            .ThenByDescending(idx => (long)parsedFiles[idx].Row.Width * parsedFiles[idx].Row.Height)
                            .ThenByDescending(idx => parsedFiles[idx].Row.FileSize)
                            .ThenByDescending(idx => parsedFiles[idx].Row.IsPrimary)
                            .ThenBy(idx => string.IsNullOrEmpty(parsedFiles[idx].Row.CreatedAt) ? "9999" : parsedFiles[idx].Row.CreatedAt, StringComparer.Ordinal)
                            .ThenBy(idx => parsedFiles[idx].Row.MediaFileId)
                            .Select(idx => parsedFiles[idx].Row.MediaFileId)
                            .First();
                clusterKeepFileIds[r] = cKeepId;
            }

            var distinctMultiFileCodes = new List<string>();
            var extractedMultiCodeByFileId = new Dictionary<long, string?>();
            foreach (MultiFileRawRow row in movieRows) {
                string? extracted = ExtractFilenameCodeForDuplicateGuard(row.FileName, row.FilePath, extractor);
                extractedMultiCodeByFileId[row.MediaFileId] = extracted;
                if (!string.IsNullOrWhiteSpace(extracted)
                    && !distinctMultiFileCodes.Any(existing => AreDuplicateCodesEquivalent(existing, extracted, extractor))) {
                    distinctMultiFileCodes.Add(extracted);
                }
            }
            string normalizedMovieCode = (movieRows[0].Code ?? string.Empty).Trim();
            bool movieCodeMismatch = !string.IsNullOrWhiteSpace(normalizedMovieCode)
                && distinctMultiFileCodes.Any(fc => !AreDuplicateCodesEquivalent(fc, normalizedMovieCode, extractor));
            bool multiHasCodeConflict = distinctMultiFileCodes.Count >= 2 || movieCodeMismatch;
            string? multiConflictWarning = distinctMultiFileCodes.Count >= 2
                ? $"同影片下挂接的文件名包含不同番号（{string.Join(" / ", distinctMultiFileCodes)}），疑似串号误归并，已禁止自动勾选删除，请先人工核对。"
                : movieCodeMismatch
                    ? $"同影片下挂接的文件名番号（{string.Join(" / ", distinctMultiFileCodes)}）与库内番号 {normalizedMovieCode} 不一致，疑似串号误归并，已禁止自动勾选删除，请先人工核对。"
                    : null;

            bool hasAnyMultiMemberCluster = rootMembers.Values.Any(m => m.Count >= 2);
            var fileDtos = new List<MultiFileDuplicateFileDto>(parsedFiles.Count);
            for (int i = 0; i < fileCount; i++) {
                var p = parsedFiles[i];
                int root = FindClusterRoot(i);
                int clusterId = rootToClusterId[root];
                int clusterSize = rootMembers[root].Count;
                long clusterKeepId = clusterKeepFileIds[root];
                bool isKeep = p.Row.MediaFileId == keepFileId || (clusterSize >= 2 && p.Row.MediaFileId == clusterKeepId);
                var reasons = new List<string>(3);
                if (isKeep) {
                    if (movieBucket == "cross_edition" && p.EditionTier == maxTier && p.EditionTier >= 2)
                        reasons.Add(p.EditionTier == 3 ? "无码版本优先" : "AI-破解版本优先");
                    if (maxPixels > 0 && p.Row.Width * p.Row.Height == maxPixels) reasons.Add("分辨率最高");
                    if (maxSize > 0 && p.Row.FileSize == maxSize) reasons.Add("体积最大");
                    if (p.HasSubtitle) reasons.Add("含中文字幕");
                    if (p.Row.IsPrimary) reasons.Add("当前主文件");
                    if (reasons.Count == 0) reasons.Add("先入库");
                }
                bool fileHasSuspect = hasSuspectPart && p.HasExplicitPartMarker;
                bool isDistinctClip = movieBucket == "same_edition_dup" && clusterSize == 1;
                bool autoDelete = !multiHasCodeConflict
                    && movieBucket == "same_edition_dup"
                    && !p.Row.IsReadOnlyLibrary
                    && (clusterSize >= 2
                        ? p.Row.MediaFileId != clusterKeepId
                        : false);
                string? extractedFileCode = extractedMultiCodeByFileId.GetValueOrDefault(p.Row.MediaFileId);
                string? clusterNote = multiHasCodeConflict
                    ? (!string.IsNullOrWhiteSpace(extractedFileCode) ? $"文件名番号 {extractedFileCode} 与同组冲突（已取消自动勾选）" : "同组存在文件名番号冲突（已取消自动勾选）")
                    : movieBucket == "same_edition_dup"
                    ? clusterSize >= 2
                        ? (p.Row.MediaFileId == clusterKeepId ? $"簇 #{clusterId} 建议保留" : $"簇 #{clusterId} 同片重复副本")
                        : (hasAnyMultiMemberCluster
                            ? (p.HasExplicitPartMarker ? "独立分集 / 短片段（未勾选）" : "独立时长片段（未勾选，建议视觉复核）")
                            : (parsedFiles.Any(other =>
                                    other.Row.MediaFileId != p.Row.MediaFileId
                                    && string.Equals(other.EditionKey, p.EditionKey, StringComparison.Ordinal)
                                    && (p.Row.DurationSeconds <= 0 || other.Row.DurationSeconds <= 0))
                                ? "缺少时长信息，请人工或视觉复核"
                                : "时长差异较大，请人工或视觉复核"))
                    : null;
                fileDtos.Add(new(
                    MediaFileId: p.Row.MediaFileId,
                    LibraryId: p.Row.LibraryId,
                    LibraryName: p.Row.LibraryName,
                    IsReadOnlyLibrary: p.Row.IsReadOnlyLibrary,
                    FilePath: p.Row.FilePath,
                    FileName: p.Row.FileName,
                    FileSize: p.Row.FileSize,
                    ResolutionWidth: p.Row.Width,
                    ResolutionHeight: p.Row.Height,
                    DurationSeconds: p.Row.DurationSeconds,
                    IsPrimary: p.Row.IsPrimary,
                    PartIndex: p.Row.PartIndex,
                    Edition: p.EditionLabel,
                    EditionKey: p.EditionKey,
                    HasExplicitPartMarker: p.HasExplicitPartMarker,
                    HasSuspectPart: fileHasSuspect,
                    SuspectPartReason: fileHasSuspect ? groupSuspectReason : null,
                    CreatedAt: p.Row.CreatedAt,
                    RecommendedKeep: isKeep,
                    AutoSelectForDelete: autoDelete,
                    KeepReasons: reasons,
                    ClusterId: clusterId,
                    IsDistinctClip: isDistinctClip,
                    ClusterNote: clusterNote));
            }

            allGroups.Add(new(
                MovieId: movieId,
                Code: movieRows[0].Code,
                Title: movieRows[0].Title,
                Bucket: movieBucket,
                BucketLabel: bucketLabel,
                SameEditionSubType: sameEditionSubType,
                HasSuspectPart: hasSuspectPart,
                SuspectPartReason: groupSuspectReason,
                RecommendedKeepFileId: keepFileId,
                Files: fileDtos,
                HasCodeConflict: multiHasCodeConflict,
                ConflictWarning: multiConflictWarning));
        }

        long sameEditionGroups = allGroups.LongCount(g => g.Bucket == "same_edition_dup");
        long crossEditionGroups = allGroups.LongCount(g => g.Bucket == "cross_edition");
        long suspectPartGroups = allGroups.LongCount(g => g.HasSuspectPart);
        long normalPartGroups = allGroups.LongCount(g => g.Bucket == "normal_parts");
        long actionableGroups = allGroups.LongCount(g => g.Bucket != "normal_parts" || g.HasSuspectPart);

        IEnumerable<MultiFileDuplicateGroupDto> filtered = normalizedBucket switch {
            "same_edition_dup" => allGroups.Where(g => g.Bucket == "same_edition_dup"),
            "cross_edition" => allGroups.Where(g => g.Bucket == "cross_edition"),
            "suspect_part" => allGroups.Where(g => g.HasSuspectPart),
            "normal_parts" => allGroups.Where(g => g.Bucket == "normal_parts"),
            _ => allGroups.Where(g => g.Bucket != "normal_parts" || g.HasSuspectPart),
        };
        if (normalizedEdition != "all") {
            filtered = filtered.Where(g => g.SameEditionSubType == normalizedEdition
                || g.Files.Any(f => f.EditionKey == normalizedEdition));
        }

        List<MultiFileDuplicateGroupDto> resultGroups = filtered
            .OrderBy(g => g.Bucket == "same_edition_dup" ? 0 : g.HasSuspectPart ? 1 : g.Bucket == "cross_edition" ? 2 : 3)
            .ThenBy(g => string.IsNullOrWhiteSpace(g.Code) ? g.Title : g.Code, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.MovieId)
            .Take(limit)
            .ToList();

        long extraFiles = resultGroups.Sum(g => Math.Max(0, g.Files.Count(f => f.AutoSelectForDelete)));
        long reclaimBytes = resultGroups.Sum(g => g.Files.Where(f => f.AutoSelectForDelete).Sum(f => f.FileSize));

        return new(
            TotalGroups: allGroups.Count,
            SameEditionGroups: sameEditionGroups,
            CrossEditionGroups: crossEditionGroups,
            SuspectPartGroups: suspectPartGroups,
            NormalPartGroups: normalPartGroups,
            TotalExtraFiles: extraFiles,
            EstimatedReclaimBytes: reclaimBytes,
            Groups: resultGroups,
            ActionableGroups: actionableGroups);
    }

    private static bool AreMultiFilesLikelySameCluster(
        (MultiFileRawRow Row, string EditionLabel, string EditionKey, int EditionTier, bool HasSubtitle, int? ExplicitPartNumber, bool HasExplicitPartMarker) a,
        (MultiFileRawRow Row, string EditionLabel, string EditionKey, int EditionTier, bool HasSubtitle, int? ExplicitPartNumber, bool HasExplicitPartMarker) b)
    {
        double da = a.Row.DurationSeconds;
        double db = b.Row.DurationSeconds;
        bool bothPositive = da > 0 && db > 0;
        double diff = Math.Abs(da - db);
        double maxDur = Math.Max(da, db);
        bool veryCloseFullLength = bothPositive && da >= 600 && db >= 600 && (diff <= 15 || diff / maxDur <= 0.02);

        // Never auto-cluster distinct sequential tail slices (e.g. "_v1" vs "_v2") sharing the same base stem
        // unless they are full-length near-duplicates with identical size.
        if (TryExtractTrailingSliceIndex(a.Row.FileName, out string baseA, out int sliceA)
            && TryExtractTrailingSliceIndex(b.Row.FileName, out string baseB, out int sliceB)
            && string.Equals(baseA, baseB, StringComparison.OrdinalIgnoreCase)
            && sliceA != sliceB
            && !(veryCloseFullLength && a.Row.FileSize > 0 && a.Row.FileSize == b.Row.FileSize))
        {
            return false;
        }

        if (a.ExplicitPartNumber.HasValue && b.ExplicitPartNumber.HasValue) {
            if (a.ExplicitPartNumber.Value == b.ExplicitPartNumber.Value)
                return true;
            return veryCloseFullLength;
        }

        if (a.HasExplicitPartMarker != b.HasExplicitPartMarker) {
            return veryCloseFullLength;
        }

        // Neither has explicit part markers (or both lack part numbers).
        if (bothPositive) {
            return diff <= 15 || diff / maxDur <= 0.05;
        }

        string stemA = NormalizeCopyStem(Path.GetFileNameWithoutExtension(a.Row.FileName));
        string stemB = NormalizeCopyStem(Path.GetFileNameWithoutExtension(b.Row.FileName));
        return string.Equals(stemA, stemB, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly System.Text.RegularExpressions.Regex TrailingSliceRegex = new(
        @"^(?<base>.+?)[-_.\s]+(?:v|p|part|cd|disc|disk|ep|clip|seg)(?<num>0?[1-9]|[1-9]\d)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static bool TryExtractTrailingSliceIndex(string? fileName, out string baseStem, out int sliceIndex)
    {
        baseStem = string.Empty;
        sliceIndex = 0;
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        string stem = Path.GetFileNameWithoutExtension(fileName).Trim();
        if (stem.Length < 4) return false;
        var m = TrailingSliceRegex.Match(stem);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups["num"].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int num)
            || num is < 1 or > 99)
            return false;
        baseStem = m.Groups["base"].Value.Trim();
        if (baseStem.Length == 0) return false;
        sliceIndex = num;
        return true;
    }

    private static string NormalizeCopyStem(string stem)
    {
        string trimmed = stem.Trim();
        return System.Text.RegularExpressions.Regex.Replace(
            trimmed,
            @"(?:[\s_-]*\(\d+\)|[\s_-]*-\s*\d+|[\s_-]*(?:copy|副本|720p|1080p|4k|2160p))+$",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
    }

    private static string? ReadImageRootSetting(SqliteConnection connection)
    {
        try {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key='mediaStorage.rootPath'";
            string? raw = Convert.ToString(cmd.ExecuteScalar());
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try { return JsonSerializer.Deserialize<string>(raw); }
            catch (JsonException) { return raw.Trim().Trim('"'); }
        } catch {
            return null;
        }
    }

    private sealed record DuplicateRawCandidate(DuplicateMovieDto Item, long Favorite, double Rating, long Size, long Plays,
        string LastPlayed, int Pixels, int MetadataScore, bool RenamedByLmm, int TagCount);

    private static async Task<List<(string Rule, string Key, long Count, List<DuplicateRawCandidate> Items)>> ReadDuplicateGroupsRawAsync(
        SqliteConnection connection, string rule, string keyExpression, string from, string where, string movieIdExpression,
        int limit, bool hasIdentityColumns, bool hasAvailabilityColumn, bool hasEditionColumn)
    {
        var keys = new List<(string Key, long Count)>();
        await using (var command = connection.CreateCommand()) {
            command.CommandText = $"""
                SELECT {keyExpression} AS DuplicateKey, COUNT(DISTINCT {movieIdExpression}) AS DuplicateCount
                  FROM {from}
                 WHERE {where}
                 GROUP BY DuplicateKey
                HAVING COUNT(DISTINCT {movieIdExpression}) > 1
                 ORDER BY DuplicateCount DESC, DuplicateKey COLLATE NOCASE
                 LIMIT $limit
                """;
            command.Parameters.AddWithValueSafe("$limit", limit);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) keys.Add((reader.GetString(0), reader.GetInt64(1)));
        }
        if (keys.Count == 0) return [];

        string onlineCondition = hasAvailabilityColumn ? "COALESCE(vl.AvailabilityStatus,'Online')='Online'" : "1=1";
        string onlineOuterCondition = hasAvailabilityColumn ? "COALESCE(l.AvailabilityStatus,'Online')='Online'" : "1=1";
        string renamedExpression = hasIdentityColumns ? "COALESCE(f.RenamedByLmm,0)" : "0";
        string editionExpression = hasEditionColumn ? "COALESCE(f.Edition,'')" : "''";
        (string groupKeySelect, string condition) = rule switch {
            "code" => ("lower(trim(m.Code))", $"lower(trim(m.Code)) IN (SELECT value FROM json_each($keys)) AND EXISTS(SELECT 1 FROM MediaFiles vf LEFT JOIN Libraries vl ON vl.Id=vf.LibraryId WHERE vf.MovieId=m.Id AND vf.IsPrimary=1 AND vf.MediaType='Video' AND vf.ExistsState<>'Missing' AND {onlineCondition})"),
            "path" => ("lower(trim(f.NormalizedPath))", $"lower(trim(f.NormalizedPath)) IN (SELECT value FROM json_each($keys)) AND {onlineOuterCondition}"),
            _ => ("lower(trim(f.FileHash))", $"lower(trim(f.FileHash)) IN (SELECT value FROM json_each($keys)) AND {onlineOuterCondition}"),
        };

        var itemsByKey = new Dictionary<string, List<DuplicateRawCandidate>>(StringComparer.OrdinalIgnoreCase);
        var seenByKey = new Dictionary<string, HashSet<long>>(StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand()) {
            command.CommandText = $"""
                SELECT {groupKeySelect} AS GroupKey,
                       m.Id,COALESCE(m.Code,''),COALESCE(m.Title,''),COALESCE(f.FilePath,''),f.FileHash,COALESCE(m.ImportedAt,m.CreatedAt,''),
                       CASE WHEN COALESCE(s.HasUserRating,0)=1 AND COALESCE(s.UserRating,0)>=1 AND COALESCE(s.UserRating,0)<=5 THEN 1 ELSE 0 END,COALESCE(s.UserRating,0),COALESCE(f.FileSize,0),COALESCE(s.PlayCount,0),COALESCE(s.LastPlayedAt,''),
                       COALESCE(f.FileName,''),COALESCE(f.ResolutionWidth,0),COALESCE(f.ResolutionHeight,0),COALESCE(s.HasUserRating,0),
                       COALESCE(l.Name,f.SourceType,''),COALESCE(f.SourceType,''),
                       (CASE WHEN trim(COALESCE(m.Code,''))<>'' THEN 1 ELSE 0 END+
                        CASE WHEN trim(COALESCE(m.Title,''))<>'' THEN 1 ELSE 0 END+
                        CASE WHEN trim(COALESCE(m.ReleaseDate,''))<>'' THEN 1 ELSE 0 END+
                        CASE WHEN trim(COALESCE(m.Description,''))<>'' THEN 1 ELSE 0 END+
                        CASE WHEN EXISTS(SELECT 1 FROM MovieActors ma WHERE ma.MovieId=m.Id) THEN 1 ELSE 0 END+
                        CASE WHEN EXISTS(SELECT 1 FROM MovieTags mt WHERE mt.MovieId=m.Id) THEN 1 ELSE 0 END) AS MetadataScore,
                       {renamedExpression} AS RenamedByLmm,
                       {editionExpression} AS Edition,
                       COALESCE(m.IsScraped,0) AS IsScraped,
                       COALESCE((SELECT COUNT(*) FROM MovieTags mt WHERE mt.MovieId=m.Id),0) AS TagCount,
                       COALESCE(f.Id,0) AS MediaFileId,
                       COALESCE(NULLIF(f.DurationSeconds,0), m.DurationSeconds, 0) AS DurationSeconds
                  FROM Movies m
                  LEFT JOIN MediaFiles f ON f.MovieId=m.Id AND f.MediaType='Video' AND f.ExistsState<>'Missing' AND (f.IsPrimary=1 OR $rule<>'code')
                  LEFT JOIN Libraries l ON l.Id=f.LibraryId
                  LEFT JOIN UserMovieState s ON s.MovieId=m.Id
                 WHERE {condition}
                 ORDER BY m.Code COLLATE NOCASE,m.Id,f.Id
                """;
            command.Parameters.AddWithValueSafe("$keys", JsonSerializer.Serialize(keys.Select(k => k.Key).ToArray()));
            command.Parameters.AddWithValueSafe("$rule", rule);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) {
                string groupKey = reader.GetString(0);
                long id = reader.GetInt64(1);
                if (!seenByKey.TryGetValue(groupKey, out var seen)) seenByKey[groupKey] = seen = [];
                if (!seen.Add(id)) continue;
                int width = reader.GetInt32(13);
                int height = reader.GetInt32(14);
                int metadataScore = reader.GetInt32(18);
                bool renamedByLmm = hasIdentityColumns && reader.GetInt64(19) == 1;
                string filePath = reader.GetString(4);
                string fileName = reader.GetString(12);
                string code = reader.GetString(2);
                bool isScraped = reader.GetInt64(21) == 1;
                int tagCount = reader.GetInt32(22);
                long mediaFileId = reader.GetInt64(23);
                double durationSeconds = Convert.ToDouble(reader.GetValue(24), CultureInfo.InvariantCulture);
                string rawEdition = reader.GetString(20).Trim();
                string? edition = !string.IsNullOrWhiteSpace(rawEdition)
                    ? rawEdition
                    : FilenameSuffixTagService.DetectFileEdition(
                        string.IsNullOrWhiteSpace(filePath) ? fileName : filePath,
                        FilenameSuffixTagService.ExtractDedicatedFolderHint(filePath),
                        isScraped,
                        code).EditionLabel;
                var dto = new DuplicateMovieDto(id, code, reader.GetString(3), filePath, Text(reader, 5), reader.GetString(6),
                    "待选择", Array.Empty<string>(), fileName, reader.GetInt64(9), width, height, reader.GetInt64(7) == 1,
                    reader.GetDouble(8), reader.GetInt64(15) == 1, reader.GetString(16), reader.GetString(17), metadataScore, renamedByLmm, edition,
                    mediaFileId > 0 ? mediaFileId : null, durationSeconds);
                if (!itemsByKey.TryGetValue(groupKey, out var list)) itemsByKey[groupKey] = list = [];
                list.Add(new DuplicateRawCandidate(dto, reader.GetInt64(7), reader.GetDouble(8), reader.GetInt64(9), reader.GetInt64(10), reader.GetString(11), width * height, metadataScore, renamedByLmm, tagCount));
            }
        }
        return keys.Select(entry => (rule, entry.Key, entry.Count, itemsByKey.GetValueOrDefault(entry.Key) ?? [])).ToList();
    }

    private static IReadOnlyList<string> DuplicateRecommendationReasons(
        (DuplicateMovieDto Item, long Favorite, double Rating, long Size, long Plays, string LastPlayed, int Pixels, int MetadataScore, bool RenamedByLmm, bool FilePresent, bool HasValidVisual, int TagCount, bool HasSubtitle) candidate,
        int maxPixels,
        long maxSize,
        int maxMetadata,
        int maxTagCount)
    {
        var reasons = new List<string>();
        if (candidate.FilePresent) reasons.Add("文件当前可访问");
        if (candidate.Favorite == 1) reasons.Add("收藏");
        if (candidate.Item.UserRatingSet) reasons.Add("已评分");
        if (candidate.HasSubtitle) reasons.Add("含中文字幕");
        if (candidate.Pixels > 0 && candidate.Pixels == maxPixels) reasons.Add("分辨率最高");
        if (candidate.Size > 0 && candidate.Size == maxSize) reasons.Add("文件最大");
        if (candidate.HasValidVisual) reasons.Add("有封面/截图");
        if (candidate.TagCount > 0 && candidate.TagCount == maxTagCount) reasons.Add("标签更完整");
        if (candidate.MetadataScore > 0 && candidate.MetadataScore == maxMetadata) reasons.Add("元数据更完整");
        if (candidate.RenamedByLmm) reasons.Add("已由 LMM 重命名/整理");
        return reasons.Count == 0 ? new[] { "排序优先" } : reasons;
    }

}
