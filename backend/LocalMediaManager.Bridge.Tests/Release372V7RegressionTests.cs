using LocalMediaManager.Bridge;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LocalMediaManager.Bridge.Tests;

[Collection(RuntimeDiagnosticsCollection.Name)]
public sealed class Release372V7RegressionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "lmm-v7-regression-tests", Guid.NewGuid().ToString("N"));

    private async Task<string> CreateFreshDatabaseAsync()
    {
        string dataRoot = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataRoot);
        await DatabaseUpgradeRunner.InitializeFreshAsync(dataRoot);
        return Path.Combine(dataRoot, "data", "LocalMediaManager.db");
    }

    [Fact]
    public async Task MediaStorageRootMigration_PersistsTerminalTaskStatusesWithoutLastErrorSqlFailure()
    {
        string dbPath = await CreateFreshDatabaseAsync();
        string oldRoot = Path.Combine(root, "old-storage");
        string newRoot = Path.Combine(root, "new-storage");
        string conflictRoot = Path.Combine(root, "conflict-storage");
        Directory.CreateDirectory(Path.Combine(oldRoot, "ABC-001"));
        Directory.CreateDirectory(newRoot);
        Directory.CreateDirectory(Path.Combine(conflictRoot, "ABC-001"));

        string posterPath = Path.Combine(oldRoot, "ABC-001", "poster.jpg");
        await File.WriteAllBytesAsync(posterPath, "fake-poster-bytes-v7"u8.ToArray());
        // Pre-create conflicting file in conflictRoot so the second migration fails with IOException
        await File.WriteAllBytesAsync(Path.Combine(conflictRoot, "ABC-001", "poster.jpg"), "DIFFERENT-CONTENT"u8.ToArray());

        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, IsEnabled, SortOrder, LibraryType, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES(1, 'Std', 1, 0, 'Standard', 'Online', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ScrapeStatus, LegacySource, CreatedAt, UpdatedAt, ImportedAt)
                VALUES(1, 'ABC-001', 'Test', 1, 'complete', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO Images(Id, MovieId, ImageType, FilePath, IsPrimary, ValidationStatus, CreatedAt, UpdatedAt)
                VALUES(1, 1, 'Poster', $p, 1, 'Valid', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("$p", posterPath);
            await cmd.ExecuteNonQueryAsync();
        }

        await using var logs = new TaskLogService(dbPath);
        using var service = new MediaStorageRootMigrationTaskService(dbPath, logs);

        // 1. Failing migration must update Tasks.Status='Failed' and populate ErrorMessage (not fail silently on missing LastError column).
        long failTaskId = await service.EnqueueAsync([oldRoot], oldRoot, conflictRoot, conflictRoot, fnosManaged: false);
        await service.ExecuteTaskAsync(failTaskId, CancellationToken.None);

        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Status, COALESCE(ErrorMessage, '') FROM Tasks WHERE Id=$id";
            cmd.Parameters.AddWithValue("$id", failTaskId);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("Failed", reader.GetString(0));
            Assert.Contains("已存在且内容不同", reader.GetString(1));
        }
        Assert.False(await service.HasActiveMigrationAsync());

        // 2. Completing migration must update Tasks.Status='Completed' and migrate files cleanly.
        long okTaskId = await service.EnqueueAsync([oldRoot], oldRoot, newRoot, newRoot, fnosManaged: false);
        await service.ExecuteTaskAsync(okTaskId, CancellationToken.None);

        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Status, Progress FROM Tasks WHERE Id=$id";
            cmd.Parameters.AddWithValue("$id", okTaskId);
            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("Completed", reader.GetString(0));
            Assert.Equal(100d, reader.GetDouble(1));
        }
        Assert.True(File.Exists(Path.Combine(newRoot, "ABC-001", "poster.jpg")));
        Assert.False(await service.HasActiveMigrationAsync());

        // 3. Orphaned Running row in DB must be immediately cancellable via CancelAsync even when no worker is in memory.
        long orphanTaskId;
        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Tasks(TaskType, Status, Stage, Provider, Progress, TotalItems, CompletedItems, CreatedAt, UpdatedAt)
                VALUES($type, 'Running', 'Copying', 'Local', 3, 100, 0, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$type", MediaStorageRootMigrationTaskService.TaskTypeName);
            orphanTaskId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        TaskMutationResult cancelRes = await service.CancelAsync(orphanTaskId);
        Assert.Equal("Cancelled", cancelRes.Status);
        Assert.False(await service.HasActiveMigrationAsync());
    }

    [Fact]
    public async Task HealthCheck_ImageNfoLinksExcludesValidActorAvatarsAndWritesTaskLogs()
    {
        string dbPath = await CreateFreshDatabaseAsync();
        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA foreign_keys=OFF;
                INSERT INTO Libraries(Id, Name, IsEnabled, SortOrder, LibraryType, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES(1, 'Std', 1, 0, 'Standard', 'Online', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ScrapeStatus, LegacySource, CreatedAt, UpdatedAt, ImportedAt)
                VALUES(1, 'VLD-001', 'Valid Movie', 1, 'complete', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO Actors(Id, Name, NormalizedName, CreatedAt, UpdatedAt)
                VALUES(10, 'Actor A', 'actor a', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                -- Valid movie image
                INSERT INTO Images(Id, MovieId, ActorId, ImageType, FilePath, IsPrimary, ValidationStatus, CreatedAt, UpdatedAt)
                VALUES(1, 1, NULL, 'Poster', '/tmp/p1.jpg', 1, 'Valid', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                -- Valid actor avatar (MovieId IS NULL, ActorId IS NOT NULL) -> must NOT be flagged!
                INSERT INTO Images(Id, MovieId, ActorId, ImageType, FilePath, IsPrimary, ValidationStatus, CreatedAt, UpdatedAt)
                VALUES(2, NULL, 10, 'ActorAvatar', '/tmp/a10.jpg', 1, 'Valid', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                -- Broken movie image (ActorId IS NULL, MovieId points to non-existent movie) -> MUST be flagged (1)
                INSERT INTO Images(Id, MovieId, ActorId, ImageType, FilePath, IsPrimary, ValidationStatus, CreatedAt, UpdatedAt)
                VALUES(3, 9999, NULL, 'Poster', '/tmp/orphan.jpg', 0, 'Valid', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                -- Broken actor avatar (ActorId points to non-existent actor) -> MUST be flagged (2)
                INSERT INTO Images(Id, MovieId, ActorId, ImageType, FilePath, IsPrimary, ValidationStatus, CreatedAt, UpdatedAt)
                VALUES(4, NULL, 8888, 'ActorAvatar', '/tmp/orphan-actor.jpg', 0, 'Valid', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        HealthCheckSnapshotDto snapshot;
        await using (var logs = new TaskLogService(dbPath))
        {
            var health = new HealthCheckService(dbPath, taskLogs: logs);
            snapshot = await health.RunAsync(full: true);
        }

        HealthCheckResultDto linksResult = Assert.Single(snapshot.Results, r => r.Key == "image-nfo-links");
        Assert.Equal(4, linksResult.Total);
        Assert.Equal(2, linksResult.Affected); // Only id 3 & 4, NOT healthy actor avatar id 2!
        Assert.NotNull(snapshot.TaskId);

        // TaskLogService.DisposeAsync drains all pending logs into SQLite
        IReadOnlyList<TaskLogDto> taskLogs = await ProductReader.ReadTaskLogsAsync(dbPath, snapshot.TaskId!.Value, 50);
        Assert.True(taskLogs.Count >= 14, $"Expected >=14 health check task logs, got {taskLogs.Count}");
        Assert.Contains(taskLogs, entry => entry.Message.Contains("图片与 NFO 关联"));
    }

    [Fact]
    public void AdaptivePlaybackHls_MaxHeightScalingGeneratesValidFilterAndCaps()
    {
        Assert.Equal(1080, AdaptivePlaybackHlsService.NormalizeRequestedMaxHeight(1080));
        Assert.Equal(720, AdaptivePlaybackHlsService.NormalizeRequestedMaxHeight(720));
        Assert.Equal(480, AdaptivePlaybackHlsService.NormalizeRequestedMaxHeight(480));
        Assert.Null(AdaptivePlaybackHlsService.NormalizeRequestedMaxHeight(0));
        Assert.Null(AdaptivePlaybackHlsService.NormalizeRequestedMaxHeight(999));

        string[] cpu480 = AdaptivePlaybackHlsService.BuildHlsFfmpegArguments(
            "/tmp/sample.mp4", startSegment: 5, isRemux: false, deinterlace: false,
            copyAudio: true, useMp4ToAnnexB: false, threadCount: 4, maxHeight: 480);
        string cpu480Joined = string.Join(" ", cpu480);
        Assert.Contains("min(1,480/ih)", cpu480Joined);
        Assert.Contains("-maxrate 1400k", cpu480Joined);

        string[] vaapi720 = AdaptivePlaybackHlsService.BuildHlsFfmpegArguments(
            "/tmp/sample.mp4", startSegment: 2, isRemux: false, deinterlace: false,
            copyAudio: true, useMp4ToAnnexB: false, threadCount: 4,
            hardwareEncoder: new HardwareEncoderSelection("vaapi", "h264_vaapi", "/dev/dri/renderD128", "VAAPI"),
            maxHeight: 720);
        string vaapi720Joined = string.Join(" ", vaapi720);
        Assert.Contains("min(1,720/ih)", vaapi720Joined);
        Assert.Contains("h264_vaapi", vaapi720Joined);
    }

    [Fact]
    public async Task VideoSubtitleService_DistinguishesIgnoredSubtitlesHardcodedAndNonStandardLibraries()
    {
        string dbPath = await CreateFreshDatabaseAsync();
        string videoDir = Path.Combine(root, "videos");
        Directory.CreateDirectory(videoDir);
        string v1 = Path.Combine(videoDir, "STD-001.mp4");
        string v2 = Path.Combine(videoDir, "STD-002.mp4");
        string v3 = Path.Combine(videoDir, "LOC-001.mp4");
        await File.WriteAllBytesAsync(v1, []);
        await File.WriteAllBytesAsync(v2, []);
        await File.WriteAllBytesAsync(v3, []);

        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Libraries(Id, Name, IsEnabled, SortOrder, LibraryType, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES(1, 'Std', 1, 0, 'Standard', 'Online', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (2, 'LocalLib', 1, 1, 'Local', 'Online', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO Movies(Id, Code, Title, IsScraped, ScrapeStatus, LegacySource, CreatedAt, UpdatedAt, ImportedAt)
                VALUES(1, 'STD-001', 'Ignored Sub Movie', 1, 'complete', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (2, 'STD-002', 'Embedded Sub Movie', 1, 'complete', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (3, '', 'Local Movie', 0, 'unscraped', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, FileSize, MediaType, SourceType, IsPrimary, ExistsState, DurationSeconds, CreatedAt, UpdatedAt)
                VALUES(1, 1, 1, $v1, $v1, 'STD-001.mp4', 100, 'Video', 'Test', 1, 'Present', 60, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (2, 2, 1, $v2, $v2, 'STD-002.mp4', 100, 'Video', 'Test', 1, 'Present', 60, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (3, 3, 2, $v3, $v3, 'LOC-001.mp4', 100, 'Video', 'Test', 1, 'Present', 60, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("$v1", v1);
            cmd.Parameters.AddWithValue("$v2", v2);
            cmd.Parameters.AddWithValue("$v3", v3);
            await cmd.ExecuteNonQueryAsync();
        }

        await MetadataHealthRules.UpdateIgnoredSubtitleMovieIdsAsync(dbPath, [1L], ignore: true);
        HardcodedSubtitleMarkResult markRes = await MetadataHealthRules.UpdateHardcodedSubtitleMovieIdsAsync(dbPath, [2L], hardcoded: true);
        Assert.DoesNotContain("硬字幕", markRes.Message);
        Assert.Contains("自带字幕", markRes.Message);

        var subService = new VideoSubtitleService(
            dbPath,
            new FfmpegLocator(dbPath, root, searchEnvironmentPath: false),
            new FfmpegPluginSettingsService(dbPath),
            new ResourceAccessTicketService());

        VideoSubtitleListDto ignoredDto = await subService.ListAsync(1, null, CancellationToken.None);
        Assert.False(ignoredDto.IsHardcodedMarked);
        Assert.True(ignoredDto.IsSubtitleIgnored);
        Assert.True(ignoredDto.IsStandardLibrary);

        VideoSubtitleListDto hardcodedDto = await subService.ListAsync(2, null, CancellationToken.None);
        Assert.True(hardcodedDto.IsHardcodedMarked);
        Assert.False(hardcodedDto.IsSubtitleIgnored);
        Assert.True(hardcodedDto.IsStandardLibrary);

        VideoSubtitleListDto localDto = await subService.ListAsync(3, null, CancellationToken.None);
        Assert.False(localDto.IsHardcodedMarked);
        Assert.False(localDto.IsSubtitleIgnored);
        Assert.False(localDto.IsStandardLibrary);
    }

    [Fact]
    public async Task StreamTicket_MediaFilesResolutionHeightQuery_MatchesSchema()
    {
        string dbPath = await CreateFreshDatabaseAsync();
        await using var conn = new SqliteConnection($"Data Source={dbPath}");
        await conn.OpenAsync();
        await using (var seed = conn.CreateCommand())
        {
            seed.CommandText = """
                INSERT INTO Movies(Id, Code, Title, IsScraped, ScrapeStatus, LegacySource, CreatedAt, UpdatedAt, ImportedAt)
                VALUES(10, 'TEST-010', 'Test 1080p', 0, 'unscraped', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO MediaFiles(Id, MovieId, FilePath, NormalizedPath, FileName, FileSize, MediaType, SourceType, IsPrimary, ExistsState, DurationSeconds, ResolutionWidth, ResolutionHeight, CreatedAt, UpdatedAt)
                VALUES(20, 10, '/tmp/test.mp4', '/tmp/test.mp4', 'test.mp4', 100, 'Video', 'Test', 1, 'Present', 60, 1920, 1080, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                """;
            await seed.ExecuteNonQueryAsync();
        }
        await using var q1 = conn.CreateCommand();
        q1.CommandText = "SELECT COALESCE(FilePath, ''), COALESCE(ResolutionHeight, 0) FROM MediaFiles WHERE MovieId=$id AND IsPrimary=1 AND MediaType='Video' LIMIT 1";
        q1.Parameters.AddWithValue("$id", 10L);
        await using (var r1 = await q1.ExecuteReaderAsync())
        {
            Assert.True(await r1.ReadAsync());
            Assert.Equal("/tmp/test.mp4", r1.GetString(0));
            Assert.Equal(1080, r1.GetInt32(1));
        }
        await using var q2 = conn.CreateCommand();
        q2.CommandText = "SELECT COALESCE(FilePath, ''), COALESCE(ResolutionHeight, 0) FROM MediaFiles WHERE Id=$file AND MovieId=$movie AND MediaType='Video' AND ExistsState<>'Missing' LIMIT 1";
        q2.Parameters.AddWithValue("$file", 20L);
        q2.Parameters.AddWithValue("$movie", 10L);
        await using (var r2 = await q2.ExecuteReaderAsync())
        {
            Assert.True(await r2.ReadAsync());
            Assert.Equal("/tmp/test.mp4", r2.GetString(0));
            Assert.Equal(1080, r2.GetInt32(1));
        }
    }

    [Fact]
    public void AccessLockService_SupportsIndependentPasswordAndSecurityQuestionUpdates()
    {
        string dbPath = Path.Combine(root, "lock-data", "LocalMediaManager.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var service = new AccessLockService(dbPath);
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();

        AccessLockResultDto enabled = service.Configure(
            new AccessLockCommand("pass1234", "pass1234", "你最喜欢的一部电影是？", "千与千寻"), ctx);
        Assert.True(enabled.Success);
        Assert.True(enabled.Locked);

        // 1. Update ONLY password -> preserves existing security question & answer, requires re-unlock
        AccessLockResultDto pwdUpdated = service.Configure(
            new AccessLockCommand("newpass5678", "newpass5678", "", "", "pass1234", Mode: "password"), ctx);
        Assert.True(pwdUpdated.Success);
        Assert.True(pwdUpdated.Locked);
        Assert.Equal("你最喜欢的一部电影是？", service.Status(ctx).SecurityQuestion);

        // Verify old password fails & new password succeeds
        Assert.False(service.Unlock(new AccessLockUnlockCommand("pass1234"), ctx).Success);
        AccessLockResultDto unlocked = service.Unlock(new AccessLockUnlockCommand("newpass5678"), ctx);
        Assert.True(unlocked.Success);
        Assert.False(string.IsNullOrWhiteSpace(unlocked.AccessToken));

        // 2. Update ONLY security question -> preserves password & keeps current session unlocked
        ctx.Request.Headers["X-LMM-Access-Token"] = unlocked.AccessToken!;
        AccessLockResultDto secUpdated = service.Configure(
            new AccessLockCommand("", "", "你最喜欢的城市是？", "京都", "newpass5678", Mode: "security"), ctx);
        Assert.True(secUpdated.Success);
        Assert.False(secUpdated.Locked);
        Assert.Equal("你最喜欢的城市是？", service.Status(ctx).SecurityQuestion);
        Assert.True(service.IsUnlocked(ctx));

        // Verify reset works with the NEW security answer and NOT the old answer
        Assert.False(service.Reset(new AccessLockResetCommand("千与千寻", "reset9999", "reset9999"), ctx).Success);
        Assert.True(service.Reset(new AccessLockResetCommand("京都", "reset9999", "reset9999"), ctx).Success);
    }

    [Fact]
    public async Task HealthCheckService_AlignsOrphansNfoTechnicalInfoAndPreviewWithSmartOrganization()
    {
        string dbPath = await CreateFreshDatabaseAsync();
        string validNfo = Path.Combine(root, "valid.nfo");
        string missingNfo = Path.Combine(root, "missing.nfo");
        await File.WriteAllTextAsync(validNfo, "<movie><title>Valid</title></movie>");

        await using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA foreign_keys=OFF;
                INSERT INTO Libraries(Id, Name, IsEnabled, SortOrder, LibraryType, SourceType, AvailabilityStatus, CreatedAt, UpdatedAt)
                VALUES(1, 'Std', 1, 0, 'Standard', 'LocalStorage', 'Online', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (2, 'LocalLib', 1, 1, 'Local', 'LocalStorage', 'Online', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO Movies(Id, Code, Title, NfoPath, IsScraped, ScrapeStatus, LegacySource, CreatedAt, UpdatedAt, ImportedAt)
                VALUES(1, 'STD-101', 'Valid NFO Unscraped', $validNfo, 0, 'unscraped', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (2, 'STD-102', 'Missing NFO', $missingNfo, 1, 'complete', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (3, '', 'Local Video', '', 0, 'unscraped', 'Test', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');
                INSERT INTO MediaFiles(Id, MovieId, LibraryId, FilePath, NormalizedPath, FileName, FileSize, MediaType, SourceType, IsPrimary, ExistsState, DurationSeconds, CreatedAt, UpdatedAt)
                VALUES(1, 1, 1, '/tmp/a.mp4', '/tmp/a.mp4', 'a.mp4', 102400, 'Video', 'Test', 1, 'Present', 0, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (2, 2, 1, '/tmp/b.mp4', '/tmp/b.mp4', 'b.mp4', 0, 'Video', 'Test', 1, 'Present', 0, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z'),
                      (3, 3, 2, '/tmp/c.mp4', '/tmp/c.mp4', 'c.mp4', 512000, 'Video', 'Test', 1, 'Present', 0, '2026-12-26T00:00:00Z', '2026-12-26T00:00:00Z');

                -- Seed stale historical RetainedResources rows (NOT in latest OrphanResourceScan.CompletedTaskId=99)
                INSERT INTO RetainedResources(Id, Kind, Path, PathKey, Classification, UpdatedAt)
                VALUES(10, 'Image', '/stale/old1.jpg', '/stale/old1.jpg', 'Confirmed', '2026-12-01T00:00:00Z'),
                      (11, 'Image', '/stale/old2.jpg', '/stale/old2.jpg', 'Possible', '2026-12-01T00:00:00Z'),
                      (12, 'Image', '/live/orphan1.jpg', '/live/orphan1.jpg', 'Confirmed', '2026-12-26T00:00:00Z'),
                      (13, 'Image', '/live/inuse1.jpg', '/live/inuse1.jpg', 'Referenced', '2026-12-26T00:00:00Z');
                INSERT OR REPLACE INTO OrphanResourceScan(Id, Status, CompletedTaskId, Total, Confirmed, Possible, Unknown, EstimatedBytes, IsStale, Revision)
                VALUES(1, 'Completed', 99, 2, 1, 0, 0, 1234, 0, 1);
                INSERT INTO OrphanResourceScanItems(ScanTaskId, ResourceId, Classification, Size, Reason)
                VALUES(99, 12, 'Confirmed', 1234, 'unused'),
                      (99, 13, 'Referenced', 5678, 'in-use');
                """;
            cmd.Parameters.AddWithValue("$validNfo", validNfo);
            cmd.Parameters.AddWithValue("$missingNfo", missingNfo);
            await cmd.ExecuteNonQueryAsync();
        }

        var health = new HealthCheckService(dbPath);
        HealthCheckSnapshotDto snapshot = await health.RunAsync(full: true, CancellationToken.None);

        // 1. orphan-resources matches latest completed scan ONLY (Confirmed=1, Total=2), ignoring stale RetainedResources!
        HealthCheckResultDto orphans = Assert.Single(snapshot.Results, r => r.Key == "orphan-resources");
        Assert.Equal(2, orphans.Total);
        Assert.Equal(1, orphans.Affected);

        // 2. nfo-content flags ONLY missing/empty disk NFO (movie 2), NOT valid local NFO with IsScraped=0 (movie 1)!
        HealthCheckResultDto nfo = Assert.Single(snapshot.Results, r => r.Key == "nfo-content");
        Assert.Equal(2, nfo.Total);
        Assert.Equal(1, nfo.Affected);

        // 3. technical-info flags ONLY 0-byte corrupted video (file 2), NOT unprobed DurationSeconds=0 healthy videos!
        HealthCheckResultDto tech = Assert.Single(snapshot.Results, r => r.Key == "technical-info");
        Assert.Equal(3, tech.Total);
        Assert.Equal(1, tech.Affected);

        // 4. preview-resources returns 0 affected when neither preview nor screenshot is enabled in default health rules!
        HealthCheckResultDto preview = Assert.Single(snapshot.Results, r => r.Key == "preview-resources");
        Assert.Equal(2, preview.Total);
        Assert.Equal(0, preview.Affected);
    }

    [Fact]
    public void AccessLockService_TracksRememberedStateAndPersistsIdleAutoLockSetting()
    {
        string dbPath = Path.Combine(root, "lock-v9", "LocalMediaManager.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var service = new AccessLockService(dbPath);
        var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();

        // 1. Default idle auto-lock is enabled even before password lock is turned on
        AccessLockStatusDto initial = service.Status(ctx);
        Assert.False(initial.Enabled);
        Assert.False(initial.Remembered);
        Assert.True(initial.IdleAutoLockEnabled);

        // 2. Enable lock, unlock WITHOUT remember -> Remembered = false
        Assert.True(service.Configure(new AccessLockCommand("pass1234", "pass1234", "问题", "答案"), ctx).Success);
        AccessLockResultDto nonRemUnlock = service.Unlock(new AccessLockUnlockCommand("pass1234", Remember: false), ctx);
        Assert.True(nonRemUnlock.Success);
        ctx.Request.Headers["X-LMM-Access-Token"] = nonRemUnlock.AccessToken!;
        AccessLockStatusDto nonRemStatus = service.Status(ctx);
        Assert.True(nonRemStatus.Enabled);
        Assert.False(nonRemStatus.Locked);
        Assert.False(nonRemStatus.Remembered);
        Assert.True(nonRemStatus.IdleAutoLockEnabled);

        // 3. Unlock WITH remember -> Remembered = true
        AccessLockResultDto remUnlock = service.Unlock(new AccessLockUnlockCommand("pass1234", Remember: true), ctx);
        Assert.True(remUnlock.Success);
        ctx.Request.Headers["X-LMM-Access-Token"] = remUnlock.AccessToken!;
        AccessLockStatusDto remStatus = service.Status(ctx);
        Assert.False(remStatus.Locked);
        Assert.True(remStatus.Remembered);

        // 4. Toggle idle auto-lock off -> persists across restart and survives Disable/Configure
        AccessLockResultDto toggledOff = service.SetIdleAutoLock(false, ctx);
        Assert.True(toggledOff.Success);
        Assert.False(service.Status(ctx).IdleAutoLockEnabled);

        var restarted = new AccessLockService(dbPath);
        Assert.False(restarted.IdleAutoLockEnabled);
        Assert.False(restarted.Status(ctx).IdleAutoLockEnabled);

        // 5. Legacy config file missing IdleAutoLockEnabled defaults back to true
        string legacyJson = File.ReadAllText(restarted.ConfigPath).Replace("\"IdleAutoLockEnabled\": false", "");
        legacyJson = System.Text.RegularExpressions.Regex.Replace(legacyJson, @",\s*\}", "\n}");
        File.WriteAllText(restarted.ConfigPath, legacyJson);
        var fromLegacy = new AccessLockService(dbPath);
        Assert.True(fromLegacy.IdleAutoLockEnabled);
    }

    [Fact]
    public async Task AccessLockService_CamouflageModeAndFailedAttemptAlerts_PersistResetAndMaskExtensionPing()
    {
        string dbPath = await CreateFreshDatabaseAsync();
        var service = new AccessLockService(dbPath);
        var remoteCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        remoteCtx.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.168.10.50");

        // 1. Cannot enable camouflage before password lock is enabled
        AccessLockResultDto blockedBeforeEnable = service.SetCamouflage(true, remoteCtx);
        Assert.False(blockedBeforeEnable.Success);
        Assert.False(service.CamouflageEnabled);

        // 2. Enable password lock + camouflage mode -> persists across restart
        Assert.True(service.Configure(new AccessLockCommand("pass1234", "pass1234", "问题", "答案"), remoteCtx).Success);
        AccessLockResultDto camoOn = service.SetCamouflage(true, remoteCtx);
        Assert.True(camoOn.Success);
        Assert.True(service.CamouflageEnabled);
        Assert.True(service.Status(remoteCtx).CamouflageEnabled);

        // 3. Wrong password attempts persist across restart and are NOT leaked to locked Status() callers
        Assert.False(service.Unlock(new AccessLockUnlockCommand("wrong-1"), remoteCtx).Success);
        Assert.False(service.Unlock(new AccessLockUnlockCommand("wrong-2"), remoteCtx).Success);
        AccessLockStatusDto lockedStatus = service.Status(remoteCtx);
        Assert.True(lockedStatus.Locked);
        Assert.Equal(0, lockedStatus.FailedAttemptsSinceLastUnlock);
        Assert.Null(lockedStatus.LastFailedAttemptUtc);

        var restarted = new AccessLockService(dbPath);
        Assert.True(restarted.CamouflageEnabled);
        Assert.True(restarted.IsExtensionCamouflageActive(remoteCtx));

        // Extension ping masks stats to match built-in 8-movie decoy catalog while camouflaged & locked
        var providerSettings = new MetadataProviderSettingsService(dbPath);
        var amaneSync = new AmaneConfigSyncService(dbPath, null, providerSettings);
        var extService = new ExtensionIntegrationService(dbPath, providerSettings, amaneSync);
        ExtensionPingDto maskedPing = await extService.ReadPingAsync("3.7.4", "测试V1", CancellationToken.None, camouflageActive: true);
        Assert.True(maskedPing.CamouflageActive);
        Assert.Equal(ExtensionIntegrationService.CamouflageDemoMovieCount, maskedPing.MovieCount);
        Assert.Equal(0, maskedPing.DeletedCount);
        Assert.Equal("", maskedPing.JavBusBaseUrl);
        Assert.Empty(maskedPing.JavBusMirrorUrls);

        // 4. Correct unlock returns previous failed attempts once and clears persisted counter
        AccessLockResultDto unlocked = restarted.Unlock(new AccessLockUnlockCommand("pass1234"), remoteCtx);
        Assert.True(unlocked.Success);
        Assert.Equal(2, unlocked.PreviousFailedAttempts);
        Assert.False(string.IsNullOrWhiteSpace(unlocked.LastFailedAttemptUtc));

        remoteCtx.Request.Headers["X-LMM-Access-Token"] = unlocked.AccessToken!;
        Assert.False(restarted.IsExtensionCamouflageActive(remoteCtx));

        // Separate browser on LAN without unlock cookie STILL gets camouflage masking
        var otherBrowserCtx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        otherBrowserCtx.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.168.10.99");
        Assert.True(restarted.IsExtensionCamouflageActive(otherBrowserCtx));

        // Next unlock has 0 previous failed attempts
        restarted.Lock(remoteCtx);
        AccessLockResultDto cleanUnlock = restarted.Unlock(new AccessLockUnlockCommand("pass1234"), remoteCtx);
        Assert.True(cleanUnlock.Success);
        Assert.Equal(0, cleanUnlock.PreviousFailedAttempts);
        Assert.Null(cleanUnlock.LastFailedAttemptUtc);

        // 5. Disabling password lock automatically disables camouflage mode
        Assert.True(restarted.Disable("pass1234", remoteCtx).Success);
        Assert.False(restarted.CamouflageEnabled);
        Assert.False(restarted.Status(remoteCtx).CamouflageEnabled);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
    }
}
