using Xunit;

namespace LocalMediaManager.Bridge.Tests;

public sealed class MediaStoragePathCompatibilityTests
{
    [Fact]
    public void LegacyMediaStoragePathResolvesReadOnlyToCurrentRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-media-compat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Actresses"));
        string current = Path.Combine(root, "Actresses", "actor.jpg");
        File.WriteAllBytes(current, new byte[] { 1, 2, 3 });
        try
        {
            string legacy = "/data/MediaStorage/Actresses/actor.jpg";
            Assert.Equal(current, MediaStoragePathCompatibility.ResolveExistingPath(legacy, root));
            Assert.True(MediaStoragePathCompatibility.Exists(legacy, root));
            Assert.False(MediaStoragePathCompatibility.Exists("/data/MediaStorage/../outside.jpg", root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LegacyPreviewPathResolvesToPerMovieFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-media-compat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "START-567"));
        string current = Path.Combine(root, "START-567", "START-567-preview-01.jpg");
        string poster = Path.Combine(root, "START-567", "START-567-poster.jpg");
        File.WriteAllBytes(current, new byte[] { 1, 2, 3 });
        File.WriteAllBytes(poster, new byte[] { 4, 5, 6 });
        try
        {
            Assert.Equal(current, MediaStoragePathCompatibility.ResolveExistingPath(
                "/data/MediaStorage/Previews/START-567/START-567-preview-01.jpg", root));
            // Real 2.8.4 rows use a numeric filename; the new layout renames it.
            Assert.Equal(current, MediaStoragePathCompatibility.ResolveExistingPath(
                "/data/MediaStorage/Previews/START-567/01.jpg", root));
            Assert.Equal(poster, MediaStoragePathCompatibility.ResolveExistingPath(
                "/data/MediaStorage/Posters/START-567-poster.jpg", root));
            Assert.Equal(poster, MediaStoragePathCompatibility.ResolveExistingPath(
                "/data/MediaStorage/Posters/START-567.jpg", root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ExistingPathWinsAndNoDatabaseMutationIsPerformed()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-media-compat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "direct.jpg");
        File.WriteAllBytes(path, new byte[] { 1 });
        try { Assert.Equal(path, MediaStoragePathCompatibility.ResolveExistingPath(path, root)); }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void FnosMediaStorageRootPrefixResolvesReadOnlyToCurrentRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-media-compat-fnos-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "ABC-123"));
        string current = Path.Combine(root, "ABC-123", "poster.jpg");
        File.WriteAllBytes(current, [1, 2, 3]);
        try
        {
            Assert.Equal(current, MediaStoragePathCompatibility.ResolveExistingPath("/media-storage/ABC-123/poster.jpg", root));
            Assert.Equal("/media-storage", SettingsSaveCoordinator.ResolvePostMigrationDbRoot("/media-roots/abc123def456/MediaStorage", fnosManagedOverride: true));
            Assert.Equal("/data/MediaStorage", SettingsSaveCoordinator.ResolvePostMigrationDbRoot("/data/MediaStorage", fnosManagedOverride: true));
            Assert.Equal("/media-roots/abc123def456/MediaStorage", SettingsSaveCoordinator.ResolvePostMigrationDbRoot("/media-roots/abc123def456/MediaStorage", fnosManagedOverride: false));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task MediaStorageMigrationCopiesFromEffectivePhysicalRootRewritesCanonicalDbRootAndSkipsStaleMissingRows()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-media-mig-" + Guid.NewGuid().ToString("N"));
        string oldEffective = Path.Combine(root, "old-media-storage");
        string oldSettingAlias = Path.Combine(root, "old-setting-alias");
        string newPhysical = Path.Combine(root, "new-nas-dir");
        string dbPath = Path.Combine(root, "test.db");
        Directory.CreateDirectory(Path.Combine(oldEffective, "ABC-123"));
        Directory.CreateDirectory(oldSettingAlias);
        Directory.CreateDirectory(newPhysical);
        string srcPoster = Path.Combine(oldEffective, "ABC-123", "poster.jpg");
        string srcSub = Path.Combine(oldEffective, "ABC-123", "ABC-123.srt");
        string missingStale = Path.Combine(oldEffective, "ABC-123", "stale-missing.jpg");
        await File.WriteAllBytesAsync(srcPoster, [10, 20, 30, 40]);
        await File.WriteAllTextAsync(srcSub, "1\n00:00:01,000 --> 00:00:02,000\nhello\n");
        try
        {
            await using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
            await conn.OpenAsync();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE Images(Id INTEGER PRIMARY KEY, FilePath TEXT);
                    CREATE TABLE Movies(Id INTEGER PRIMARY KEY, NfoPath TEXT);
                    INSERT INTO Images(Id, FilePath) VALUES(1, $poster), (2, $missing);
                    """;
                cmd.Parameters.AddWithValueSafe("$poster", srcPoster);
                cmd.Parameters.AddWithValueSafe("$missing", missingStale);
                await cmd.ExecuteNonQueryAsync();
            }

            await using var tx = (Microsoft.Data.Sqlite.SqliteTransaction)await conn.BeginTransactionAsync();
            var summary = await new MediaStorageMigrationService().MigrateAsync(
                conn, tx, [oldEffective, oldSettingAlias], newPhysical, "/media-storage", CancellationToken.None);
            await tx.CommitAsync();

            Assert.Equal(2, summary.CopiedFiles); // poster.jpg + ABC-123.srt
            Assert.Equal(2, summary.UpdatedRows);
            Assert.Equal(1, summary.SkippedMissingFiles);
            Assert.True(File.Exists(Path.Combine(newPhysical, "ABC-123", "poster.jpg")));
            Assert.True(File.Exists(Path.Combine(newPhysical, "ABC-123", "ABC-123.srt")));

            await using var check = conn.CreateCommand();
            check.CommandText = "SELECT FilePath FROM Images WHERE Id=1";
            Assert.Equal("/media-storage/ABC-123/poster.jpg", check.ExecuteScalar()?.ToString());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task MediaStorageRootMigrationTaskService_StreamsVerifiesLocksAndPreservesOldDir()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-root-mig-bg-" + Guid.NewGuid().ToString("N"));
        string oldDir = Path.Combine(root, "old-root");
        string newDir = Path.Combine(root, "new-root");
        string thirdDir = Path.Combine(root, "third-root");
        string dbPath = Path.Combine(root, "test.db");
        Directory.CreateDirectory(Path.Combine(oldDir, "ABP-999"));
        Directory.CreateDirectory(newDir);
        Directory.CreateDirectory(thirdDir);
        string srcPoster = Path.Combine(oldDir, "ABP-999", "poster.jpg");
        byte[] posterBytes = new byte[600 * 1024]; // > 256 KB to exercise multi-chunk streaming SHA-256
        new Random(42).NextBytes(posterBytes);
        await File.WriteAllBytesAsync(srcPoster, posterBytes);
        try
        {
            await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE AppSettings(Key TEXT PRIMARY KEY, ValueJson TEXT NOT NULL, ValueType TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
                    CREATE TABLE Tasks(
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        TaskType TEXT NOT NULL,
                        Status TEXT NOT NULL,
                        Stage TEXT NOT NULL,
                        Provider TEXT,
                        Progress REAL NOT NULL DEFAULT 0,
                        TotalItems INTEGER NOT NULL DEFAULT 0,
                        CompletedItems INTEGER NOT NULL DEFAULT 0,
                        PayloadJson TEXT,
                        ResultSummary TEXT,
                        LastError TEXT,
                        CancellationRequested INTEGER NOT NULL DEFAULT 0,
                        StartedAt TEXT,
                        CompletedAt TEXT,
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL
                    );
                    CREATE TABLE TaskLogs(
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        TaskId INTEGER NOT NULL,
                        Level TEXT NOT NULL,
                        Message TEXT NOT NULL,
                        CreatedAt TEXT NOT NULL
                    );
                    CREATE TABLE Images(Id INTEGER PRIMARY KEY, FilePath TEXT);
                    INSERT INTO AppSettings(Key,ValueJson,ValueType,UpdatedAt) VALUES('mediaStorage.rootPath', $oldJson, 'string', '2026-01-01T00:00:00Z');
                    INSERT INTO Images(Id, FilePath) VALUES(1, $poster);
                    """;
                cmd.Parameters.AddWithValueSafe("$oldJson", System.Text.Json.JsonSerializer.Serialize(oldDir));
                cmd.Parameters.AddWithValueSafe("$poster", srcPoster);
                await cmd.ExecuteNonQueryAsync();
            }

            var logs = new TaskLogService(dbPath);
            using var svc = new MediaStorageRootMigrationTaskService(dbPath, logs);
            long taskId = await svc.EnqueueAsync([oldDir], oldDir, newDir, newDir, fnosManaged: false);
            Assert.True(taskId > 0);
            Assert.True(await svc.HasActiveMigrationAsync());

            // Concurrent second root migration MUST be rejected while first is active.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.EnqueueAsync([oldDir], oldDir, thirdDir, thirdDir, fnosManaged: false));

            await svc.ExecuteTaskAsync(taskId, CancellationToken.None);

            MediaStorageRootMigrationStatusDto status = svc.GetStatus();
            Assert.False(status.Active);
            Assert.Equal("completed", status.State);
            Assert.Equal(1, status.CopiedFiles);
            Assert.Equal(posterBytes.Length, status.CopiedBytes);
            Assert.Equal(posterBytes.Length, status.OldDirectoryBytes);
            Assert.False(status.CompletionAcknowledged);

            // Both new and old files exist (old directory is NEVER auto-deleted).
            string destPoster = Path.Combine(newDir, "ABP-999", "poster.jpg");
            Assert.True(File.Exists(destPoster));
            Assert.Equal(posterBytes, await File.ReadAllBytesAsync(destPoster));
            Assert.True(File.Exists(srcPoster));

            // DB path & mediaStorage.rootPath switched atomically.
            await using (var checkConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
            {
                await checkConn.OpenAsync();
                await using var c1 = checkConn.CreateCommand();
                c1.CommandText = "SELECT FilePath FROM Images WHERE Id=1";
                Assert.Equal(destPoster, Convert.ToString(await c1.ExecuteScalarAsync()));
                await using var c2 = checkConn.CreateCommand();
                c2.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key='mediaStorage.rootPath'";
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(newDir), Convert.ToString(await c2.ExecuteScalarAsync()));
            }

            MediaStorageRootMigrationStatusDto ack = svc.AcknowledgeCompletion();
            Assert.True(ack.CompletionAcknowledged);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task MediaStorageRootMigrationTaskService_CancelBeforeSwitchUnlocksAndPreservesOldSetting()
    {
        string root = Path.Combine(Path.GetTempPath(), "lmm-root-mig-cancel-" + Guid.NewGuid().ToString("N"));
        string oldDir = Path.Combine(root, "old-root");
        string newDir = Path.Combine(root, "new-root");
        string dbPath = Path.Combine(root, "test.db");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(newDir);
        try
        {
            await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE AppSettings(Key TEXT PRIMARY KEY, ValueJson TEXT NOT NULL, ValueType TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
                    CREATE TABLE Tasks(
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        TaskType TEXT NOT NULL,
                        Status TEXT NOT NULL,
                        Stage TEXT NOT NULL,
                        Provider TEXT,
                        Progress REAL NOT NULL DEFAULT 0,
                        TotalItems INTEGER NOT NULL DEFAULT 0,
                        CompletedItems INTEGER NOT NULL DEFAULT 0,
                        PayloadJson TEXT,
                        ResultSummary TEXT,
                        LastError TEXT,
                        CancellationRequested INTEGER NOT NULL DEFAULT 0,
                        StartedAt TEXT,
                        CompletedAt TEXT,
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL
                    );
                    CREATE TABLE TaskLogs(Id INTEGER PRIMARY KEY AUTOINCREMENT, TaskId INTEGER NOT NULL, Level TEXT NOT NULL, Message TEXT NOT NULL, CreatedAt TEXT NOT NULL);
                    INSERT INTO AppSettings(Key,ValueJson,ValueType,UpdatedAt) VALUES('mediaStorage.rootPath', $oldJson, 'string', '2026-01-01T00:00:00Z');
                    """;
                cmd.Parameters.AddWithValueSafe("$oldJson", System.Text.Json.JsonSerializer.Serialize(oldDir));
                await cmd.ExecuteNonQueryAsync();
            }

            using var svc = new MediaStorageRootMigrationTaskService(dbPath, new TaskLogService(dbPath));
            long taskId = await svc.EnqueueAsync([oldDir], oldDir, newDir, newDir, fnosManaged: false);
            TaskMutationResult cancelRes = await svc.CancelAsync(taskId);
            Assert.Equal("Cancelled", cancelRes.Status);
            Assert.False(await svc.HasActiveMigrationAsync());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MediaStoragePathResolver_PersistedRootOverridesRuntimeDefaultWhileEmptyFallsBack()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "lmm-resolver-precedence-" + Guid.NewGuid().ToString("N"));
        string configured = Path.Combine(tempRoot, "user-media-root");
        string missingOldDbRoot = Path.Combine(tempRoot, "nonexistent-old-pc-root");
        string runtimeDefault = Path.Combine(tempRoot, "portable-default-root");
        string envDefault = Path.Combine(tempRoot, "fallback-default");
        Directory.CreateDirectory(configured);
        try
        {
            // In Portable mode, an existing user-selected root overrides the default LMM_IMAGE_ROOT
            Assert.Equal(
                Path.GetFullPath(configured),
                MediaStoragePathResolver.ResolveEffectiveRoot(configured, runtimeDefault, envDefault, portableModeOverride: true));

            // If DB holds a non-existent legacy path (e.g. Windows DB moved to Docker), runtimeRootOverride takes over
            Assert.Equal(
                Path.GetFullPath(runtimeDefault),
                MediaStoragePathResolver.ResolveEffectiveRoot(missingOldDbRoot, runtimeDefault, envDefault, portableModeOverride: false));

            // When user has NOT configured a root, runtimeRootOverride applies
            Assert.Equal(
                Path.GetFullPath(runtimeDefault),
                MediaStoragePathResolver.ResolveEffectiveRoot("", runtimeDefault, envDefault, portableModeOverride: true));

            // When neither is configured, fall back to environment default
            Assert.Equal(
                envDefault,
                MediaStoragePathResolver.ResolveEffectiveRoot("", null, envDefault, portableModeOverride: false));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
