using Microsoft.Data.Sqlite;
using Xunit;

namespace LocalMediaManager.Bridge.Tests;

public sealed class Dev370V14Tests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "lmm-v370-v14-" + Guid.NewGuid().ToString("N"));
    private string Database => Path.Combine(root, "data", "LocalMediaManager.db");

    public Dev370V14Tests()
    {
        Directory.CreateDirectory(root);
        DatabaseUpgradeRunner.InitializeFreshAsync(root).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
    }

    [Fact]
    public async Task MetadataHealthRules_HideRepeatedNoResult_AppliesThreeTierOrConditionAndResets()
    {
        var mediaStorage = new MediaStoragePathResolver(Database, root);
        var coordinator = new SettingsSaveCoordinator(
            Database, root, Path.Combine(root, "legacy.db"),
            new MetadataProviderSettingsService(Database),
            new NfoService(Database, mediaStorage),
            new PlaybackSettingsService(Database, Path.Combine(root, "legacy.db")));

        // Record attempts: movie 101 normal x2 (below 3), movie 102 normal x3, movie 103 deep x1, movie 104 ai x1
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 101, "normal");
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 101, "normal");

        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 102, "normal");
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 102, "normal");
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 102, "normal");

        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 103, "deep");
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 104, "ai");

        await using var conn = new SqliteConnection($"Data Source={Database}");
        await conn.OpenAsync();

        // Default toggle OFF => ReadIgnoredMovieIdsAsync stays empty
        Assert.False(await MetadataHealthRules.ReadHideRepeatedNoResultAsync(conn));
        Assert.Empty(await MetadataHealthRules.ReadIgnoredMovieIdsAsync(conn));

        // Turn toggle ON via coordinator
        MetadataHealthSettingsDto saved = await coordinator.SaveMetadataHealthRulesAsync(
            MetadataHealthRules.DefaultEnabledFields, hideRepeatedNoResult: true);
        Assert.True(saved.HideRepeatedNoResult);
        Assert.True(await MetadataHealthRules.ReadHideRepeatedNoResultAsync(conn));

        HashSet<long> ignored = await MetadataHealthRules.ReadIgnoredMovieIdsAsync(conn);
        Assert.DoesNotContain(101L, ignored);
        Assert.Contains(102L, ignored);
        Assert.Contains(103L, ignored);
        Assert.Contains(104L, ignored);

        // Clearing movie 103 after manual edit / successful sync immediately lifts suppression
        await MetadataHealthRules.ClearNoResultAttemptsAsync(Database, 103);
        HashSet<long> afterClear = await MetadataHealthRules.ReadIgnoredMovieIdsAsync(conn);
        Assert.DoesNotContain(103L, afterClear);
        Assert.Contains(102L, afterClear);
        Assert.Contains(104L, afterClear);

        // Turning toggle OFF immediately restores all movies to missing-info checks
        await coordinator.SaveMetadataHealthRulesAsync(MetadataHealthRules.DefaultEnabledFields, hideRepeatedNoResult: false);
        Assert.Empty(await MetadataHealthRules.ReadIgnoredMovieIdsAsync(conn));
    }

    [Fact]
    public async Task CloudScan_HonorsScanMinFileSizeMbSetting()
    {
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO AppSettings(Key,ValueJson,ValueType,UpdatedAt)
                VALUES('scan.minFileSizeMb','50','number',$at)
                ON CONFLICT(Key) DO UPDATE SET ValueJson='50',UpdatedAt=$at
                """;
            cmd.Parameters.AddWithValueSafe("$at", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }

        var settings = new MetadataProviderSettingsService(Database);
        var connections = new RemoteConnectionService(Database, settings);
        RemoteConnectionDto conn = await connections.CreateAsync(new RemoteConnectionCommand(
            "Cloud Size Filter", "openlist", "http://127.0.0.1:5244", "admin", "secret", "", "/movies", true));
        using var libSvc = new LibraryWorkflowService(Database);
        LibraryMutationResult created = await libSvc.CreateLibraryAsync(new LibraryCommand(
            "Cloud Size Lib", null, true, [], LibraryType: "Standard", StorageType: "remote_cloud",
            RemoteConnectionId: conn.Id, RemoteRootPath: "/movies"));

        var fake = new FakeRemoteProvider(path => path == "/movies"
            ? [
                new("AD-SAMPLE-20MB.mp4", "/movies/AD-SAMPLE-20MB.mp4", false, 20L * 1024 * 1024, null),
                new("SSIS-001-80MB.mp4", "/movies/SSIS-001-80MB.mp4", false, 80L * 1024 * 1024, null),
            ]
            : []);

        var scanSvc = new CloudLibraryScanService(Database, connections, settings, new MovieNumberExtractor(FindMovieNumberRules()), (_, _) => fake);
        CloudScanImportResult result = await scanSvc.ImportAsync(created.Id, forceRefresh: false, CancellationToken.None, reconcileMissing: false, autoSync: false);

        Assert.Equal(1, result.Added);
    }

    [Fact]
    public async Task ActorProfileSort_PopulatesSortBadgeForSixDimensionsAndNullForDefaultOrMissing()
    {
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            string now = DateTimeOffset.UtcNow.ToString("O");
            cmd.CommandText = """
                INSERT INTO Actors(Id,Name,NormalizedName,Cup,HeightCm,Measurements,BirthDate,CreatedAt,UpdatedAt)
                VALUES (501,'安齋らら','安齋らら','Jカップ',165,'B100-W58-H89','1999-01-01',$at,$at),
                       (502,'未同步演员','未同步演员',NULL,NULL,NULL,NULL,$at,$at);
                """;
            cmd.Parameters.AddWithValueSafe("$at", now);
            await cmd.ExecuteNonQueryAsync();
        }

        async Task<(string? full, string? empty)> FetchBadge(string sort)
        {
            EntityPageDto page = await ProductReader.ReadEntitiesPageAsync(
                Database, "http://127.0.0.1:47831", "actors", search: "", sort: sort, limit: 20, offset: 0);
            EntityCardDto a = Assert.Single(page.Items, x => x.Id == 501);
            EntityCardDto b = Assert.Single(page.Items, x => x.Id == 502);
            return (a.SortBadge, b.SortBadge);
        }

        var (cupA, cupB) = await FetchBadge("cup:desc");
        Assert.Equal("罩杯：J", cupA);
        Assert.Null(cupB);

        var (hA, hB) = await FetchBadge("height:desc");
        Assert.Equal("身高：165cm", hA);
        Assert.Null(hB);

        var (bustA, _) = await FetchBadge("bust:desc");
        Assert.Equal("胸围：100", bustA);

        var (waistA, _) = await FetchBadge("waist:asc");
        Assert.Equal("腰围：58", waistA);

        var (hipA, _) = await FetchBadge("hip:desc");
        Assert.Equal("臀围：89", hipA);

        var (ageA, ageB) = await FetchBadge("age:asc");
        Assert.NotNull(ageA);
        Assert.StartsWith("年龄：", ageA);
        Assert.EndsWith("岁", ageA);
        Assert.Null(ageB);

        var (countA, _) = await FetchBadge("count:desc");
        Assert.Null(countA);
    }

    [Fact]
    public async Task SearchDefaultSort_SupportsAllSixWallFieldsWithAscAndDescDirection()
    {
        var mediaStorage = new MediaStoragePathResolver(Database, root);
        var coordinator = new SettingsSaveCoordinator(
            Database, root, Path.Combine(root, "legacy.db"),
            new MetadataProviderSettingsService(Database),
            new NfoService(Database, mediaStorage),
            new PlaybackSettingsService(Database, Path.Combine(root, "legacy.db")));

        var cur = await coordinator.ReadAsync();
        foreach (string expected in new[] { "newest:desc", "newest:asc", "title:asc", "release:desc", "rating:desc", "size:desc", "files:asc", "rating" }) {
            await coordinator.SaveAsync(cur with { Search = new SearchSettingsDto(expected, "all") }, createMissingMediaStorageRoot: true);
            var reloaded = await coordinator.ReadAsync();
            Assert.Equal(expected, reloaded.Search.DefaultSort);
        }
    }

    [Fact]
    public async Task MetadataHealthRules_SubtitleFieldDefaultUpgradeAndSchemeARestore_WorkCorrectly()
    {
        // Scheme A: subtitle is optional by default (9 core + 7 optional); never included in core completeness labels.
        Assert.DoesNotContain("subtitle", MetadataHealthRules.DefaultEnabledFields);
        Assert.DoesNotContain("中文字幕", MetadataHealthRules.DefaultLabels);

        var mediaStorage = new MediaStoragePathResolver(Database, root);
        var coordinator = new SettingsSaveCoordinator(
            Database, root, Path.Combine(root, "legacy.db"),
            new MetadataProviderSettingsService(Database),
            new NfoService(Database, mediaStorage),
            new PlaybackSettingsService(Database, Path.Combine(root, "legacy.db")));

        // Saved rules WITHOUT "subtitle" stay without "subtitle" (no forced injection).
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO AppSettings(Key,ValueJson,ValueType,UpdatedAt)
                VALUES('metadataHealth.enabledFields','["code","title"]','json','2026-12-20T00:00:00Z')
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson;
                INSERT INTO Movies(Id,Code,Title,CreatedAt,UpdatedAt) VALUES(501,'ABW-314','Test Movie','2026-12-20T00:00:00Z','2026-12-20T00:00:00Z');
                """;
            await cmd.ExecuteNonQueryAsync();
            IReadOnlyList<string> savedWithoutSub = await MetadataHealthRules.ReadEnabledFieldsAsync(db);
            Assert.DoesNotContain("subtitle", savedWithoutSub);
        }

        // Explicitly opting into "subtitle" persists cleanly; unchecking removes it cleanly.
        await coordinator.SaveMetadataHealthRulesAsync(["code", "title", "subtitle"], hideRepeatedNoResult: true);
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            IReadOnlyList<string> enabledWithSub = await MetadataHealthRules.ReadEnabledFieldsAsync(db);
            Assert.Contains("subtitle", enabledWithSub);
        }
        await coordinator.SaveMetadataHealthRulesAsync(["code", "title"], hideRepeatedNoResult: true);
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            IReadOnlyList<string> saved = await MetadataHealthRules.ReadEnabledFieldsAsync(db);
            Assert.DoesNotContain("subtitle", saved);
        }

        // Scheme A: auto-excluded movie can be genuinely restored via UpdateIgnoredMovieIdsAsync(ignore: false)
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 501, "deep");
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            Assert.Contains(501L, await MetadataHealthRules.ReadIgnoredMovieIdsAsync(db));
        }
        MetadataHealthIgnoreResult restoreRes = await MetadataHealthRules.UpdateIgnoredMovieIdsAsync(Database, [501L], false);
        Assert.True(restoreRes.Changed);
        Assert.Equal(1, restoreRes.UpdatedCount);
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            Assert.DoesNotContain(501L, await MetadataHealthRules.ReadIgnoredMovieIdsAsync(db));
        }

        // Subtitle auto-exclusion requires 3 cross-cycle no-result attempts + restore + hardcoded mark attaching "字幕" tag
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 501, "subtitle");
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 501, "subtitle");
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            Assert.DoesNotContain(501L, await MetadataHealthRules.ReadIgnoredSubtitleMovieIdsAsync(db));
        }
        await MetadataHealthRules.RecordNoResultAttemptAsync(Database, 501, "subtitle");
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            Assert.Contains(501L, await MetadataHealthRules.ReadIgnoredSubtitleMovieIdsAsync(db));
        }
        MetadataHealthIgnoreResult subRestore = await MetadataHealthRules.UpdateIgnoredSubtitleMovieIdsAsync(Database, [501L], false);
        Assert.True(subRestore.Changed);
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            Assert.DoesNotContain(501L, await MetadataHealthRules.ReadIgnoredSubtitleMovieIdsAsync(db));
        }

        HardcodedSubtitleMarkResult mark = await MetadataHealthRules.UpdateHardcodedSubtitleMovieIdsAsync(Database, [501L], true);
        Assert.True(mark.Changed);
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            Assert.Contains(501L, await MetadataHealthRules.ReadHardcodedSubtitleMovieIdsAsync(db));
            await using var tagCmd = db.CreateCommand();
            tagCmd.CommandText = "SELECT COUNT(*) FROM MovieTags mt JOIN Tags t ON t.Id=mt.TagId WHERE mt.MovieId=501 AND t.Name='字幕'";
            Assert.Equal(1L, Convert.ToInt64(await tagCmd.ExecuteScalarAsync()));
        }
    }

    [Fact]
    public async Task SubtitleCatSyncService_BatchMissingReportDetectsManagedSidecarAndCaches()
    {
        string mediaDir = Path.Combine(root, "media-batch-sub");
        string storageDir = Path.Combine(root, "storage-batch-sub");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(Path.Combine(storageDir, "ABP-101"));

        string vidManaged = Path.Combine(mediaDir, "ABP-101.mp4");
        string vidSidecar = Path.Combine(mediaDir, "ABP-102.mp4");
        string vidMissing = Path.Combine(mediaDir, "ABP-103.mp4");
        await File.WriteAllBytesAsync(vidManaged, [1, 2, 3]);
        await File.WriteAllBytesAsync(vidSidecar, [1, 2, 3]);
        await File.WriteAllBytesAsync(vidMissing, [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(storageDir, "ABP-101", "ABP-101.zh.srt"), "1\n00:00:01,000 --> 00:00:02,000\nmanaged\n");
        await File.WriteAllTextAsync(Path.Combine(mediaDir, "ABP-102.srt"), "1\n00:00:01,000 --> 00:00:02,000\nsidecar\n");

        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, IsEnabled, SortOrder, CreatedAt, UpdatedAt, LibraryType)
                VALUES(91, 'StandardBatch', 1, 1, '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z', 'Standard');
                INSERT INTO LibraryFolders(LibraryId, FolderPath, NormalizedPath, IncludeSubfolders, IsEnabled, ScanMode, CreatedAt, UpdatedAt)
                VALUES(91, $dir, $dir, 1, 1, 'normal', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                INSERT INTO Movies(Id, Code, Title, CreatedAt, UpdatedAt) VALUES
                    (601, 'ABP-101', 'HasManaged', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
                    (602, 'ABP-102', 'HasSidecar', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
                    (603, 'ABP-103', 'MissingSub', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                INSERT INTO MediaFiles(MovieId, LibraryId, FilePath, NormalizedPath, FileName, MediaType, IsPrimary, ExistsState, CreatedAt, UpdatedAt) VALUES
                    (601, 91, $v1, $v1, 'ABP-101.mp4', 'Video', 1, 'Present', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
                    (602, 91, $v2, $v2, 'ABP-102.mp4', 'Video', 1, 'Present', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
                    (603, 91, $v3, $v3, 'ABP-103.mp4', 'Video', 1, 'Present', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                """;
            cmd.Parameters.AddWithValueSafe("$dir", mediaDir);
            cmd.Parameters.AddWithValueSafe("$v1", vidManaged);
            cmd.Parameters.AddWithValueSafe("$v2", vidSidecar);
            cmd.Parameters.AddWithValueSafe("$v3", vidMissing);
            await cmd.ExecuteNonQueryAsync();
        }

        var locator = new FfmpegLocator(Database, root, searchEnvironmentPath: false);
        var resolver = new MediaStoragePathResolver(Database, root, storageDir);
        var videoSubs = new VideoSubtitleService(Database, locator, new FfmpegPluginSettingsService(Database, locator), new ResourceAccessTicketService(), resolver);
        var sync = new SubtitleCatSyncService(Database, videoSubs, new MetadataProviderSettingsService(Database), new TaskLogService(Database));

        // By default (Scheme A), subtitle health check is optional/off until enabled
        MissingSubtitlesReportDto defaultOff = await sync.ReadMissingSubtitlesReportAsync(CancellationToken.None);
        Assert.False(defaultOff.Enabled);
        Assert.Empty(defaultOff.Items);

        // Opt into the optional "subtitle" health check
        await using (var db = new SqliteConnection($"Data Source={Database}")) {
            await db.OpenAsync();
            await MetadataHealthRules.WriteEnabledFieldsAsync(db, null, MetadataHealthRules.DefaultEnabledFields.Append("subtitle").ToArray());
        }
        sync.InvalidateCache();

        MissingSubtitlesReportDto report = await sync.ReadMissingSubtitlesReportAsync(CancellationToken.None);
        Assert.True(report.Enabled);
        Assert.Equal(1, report.TotalMissing);
        Assert.Single(report.Items);
        Assert.Equal(603, report.Items[0].MovieId);

        // Cached fast read hits instantaneously and returns the same result.
        MissingSubtitlesReportDto? cached = await sync.ReadMissingSubtitlesReportFastAsync(CancellationToken.None, maxWaitMs: 500);
        Assert.NotNull(cached);
        Assert.Equal(1, cached!.TotalMissing);
        sync.InvalidateCache();
    }

    private static string FindMovieNumberRules()
    {
        for (DirectoryInfo? current = new(AppContext.BaseDirectory); current is not null; current = current.Parent) {
            string file = Path.Combine(current.FullName, "backend", "LocalMediaManager.Bridge", "movie-number-rules.json");
            if (File.Exists(file)) return file;
        }
        throw new FileNotFoundException("movie-number-rules.json not found");
    }

    private sealed class FakeRemoteProvider(Func<string, IReadOnlyList<RemoteDirectoryEntry>> listHandler) : IRemoteStorageProvider
    {
        public Task<RemoteConnectionTestResultDto> TestAsync(RemoteStorageContext context, CancellationToken token) =>
            Task.FromResult(new RemoteConnectionTestResultDto(true, "ok", 1));

        public Task<RemoteDirectoryPage> ListAsync(RemoteStorageContext context, string path, int page, int pageSize, bool refresh, CancellationToken token)
        {
            IReadOnlyList<RemoteDirectoryEntry> items = page == 1 ? listHandler(path) : [];
            return Task.FromResult(new RemoteDirectoryPage(path, items, items.Count, page, pageSize, !refresh));
        }

        public Task<RemotePlaybackInfo> ResolvePlaybackAsync(RemoteStorageContext context, string path, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<RemoteReadResult> OpenReadAsync(RemoteStorageContext context, string path, string? range, CancellationToken token) =>
            throw new NotSupportedException();

        public Task DeleteFileAsync(RemoteStorageContext context, string path, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
