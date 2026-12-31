using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public readonly record struct VideoStreamProbeInfo(double DurationSeconds, int Width, int Height);

public sealed record MediaResolutionScanStartResult(bool Started, long TaskId, int CandidateCount, string Message);

/// <summary>
/// Local-only video resolution backfill service.
/// Strictly skips <c>remote_cloud</c> and <c>cloud_mount</c> libraries so cloud accounts
/// are never probed in bulk. Cloud files populate resolution via filename hints, manual
/// screenshot/probe piggyback, and native HTML5 playback metadata reporting.
/// </summary>
public sealed class MediaResolutionScanTaskService(
    string databasePath,
    FfmpegLocator ffmpegLocator,
    FfmpegPluginSettingsService ffmpegSettings,
    TaskLogService logs)
{
    public const string TaskType = "MediaResolutionScan";
    public const string UpgradeMarkerKey = "maintenance.mediaResolutionScanV1.enqueued";

    private readonly SemaphoreSlim startGate = new(1, 1);
    private readonly ConcurrentDictionary<long, CancellationTokenSource> activeCancellations = new();
    private readonly object followUpLock = new();
    private bool pendingFollowUpScan;
    private long? pendingFollowUpLibraryId;
    private bool pendingFollowUpAllLibraries;

    public bool IsExecuting(long taskId) => activeCancellations.ContainsKey(taskId);

    public Task SignalCancellationAsync(long taskId) =>
        activeCancellations.TryGetValue(taskId, out CancellationTokenSource? cts)
            ? cts.CancelAsync()
            : Task.CompletedTask;

    public async Task<TaskMutationResult> CancelTaskAsync(long taskId)
    {
        await SignalCancellationAsync(taskId);
        await UpdateTaskStateAsync(taskId, "Cancelled", "Cancelled", 0, 0, "视频清晰度扫描任务已取消。", null, CancellationToken.None);
        return new(taskId, "Cancelled", "视频清晰度扫描任务已取消。");
    }

    public async Task RecoverInterruptedTasksAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return;
        try {
            await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
                if (!await SqlitePriority.TableExistsAsync(conn, "Tasks", ct)) return;
                string at = DateTimeOffset.UtcNow.ToString("O");
                await using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    UPDATE Tasks
                       SET Status='Cancelled',
                           Stage='Interrupted',
                           ResultSummary='服务重启，上次视频清晰度扫描任务已安全中止。',
                           UpdatedAt=$at
                     WHERE TaskType=$type
                       AND Status IN {TaskLifecycleCatalog.InFlightStatusesSql}
                    """;
                cmd.Parameters.AddWithValueSafe("$at", at);
                cmd.Parameters.AddWithValueSafe("$type", TaskType);
                await cmd.ExecuteNonQueryAsync(ct);
            }, token, maxAttempts: 4);
        } catch {
            // Non-fatal on startup recovery.
        }
    }

    /// <summary>
    /// Runs once after upgrading to populate missing <c>ResolutionWidth</c>/<c>ResolutionHeight</c>
    /// for existing local libraries. Never touches cloud/mounted libraries.
    /// </summary>
    public async Task<bool> EnsureOneTimeUpgradeScanAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return false;
        try {
            string? existingMarker = await ReadSettingAsync(UpgradeMarkerKey, token);
            if (string.Equals(existingMarker?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                return false;

            string? ffprobe = await LocateFfprobeAsync(token);
            if (string.IsNullOrWhiteSpace(ffprobe))
                return false;

            int pendingCount = await CountPendingLocalFilesAsync(null, token);
            if (pendingCount <= 0) {
                // Do NOT permanently burn the one-time marker if ANY enabled local video
                // (including temporarily Offline or Missing files) still lacks resolution.
                int unprobedAnyCount = await CountAnyUnprobedLocalFilesAsync(token);
                if (unprobedAnyCount <= 0)
                    await WriteSettingAsync(UpgradeMarkerKey, "true", token);
                return false;
            }

            MediaResolutionScanStartResult started = await StartScanAsync(libraryId: null, triggeredByUpgrade: true, token);
            return started.Started || started.TaskId > 0;
        } catch (OperationCanceledException) {
            return false;
        } catch (Exception ex) {
            RuntimeLogHub.WriteApp("Warning", "MediaResolutionScan", $"升级清晰度一次性补扫启动检查跳过：{ex.Message}");
            return false;
        }
    }

    public async Task<MediaResolutionScanStartResult> StartScanAsync(
        long? libraryId = null,
        bool triggeredByUpgrade = false,
        CancellationToken token = default)
    {
        if (!File.Exists(databasePath))
            return new(false, 0, 0, "数据库不存在。");

        string? ffprobe = await LocateFfprobeAsync(token);
        if (string.IsNullOrWhiteSpace(ffprobe))
            return new(false, 0, 0, "未检测到 ffprobe，跳过本地视频清晰度扫描。");

        await startGate.WaitAsync(token);
        try {
            long existingTaskId = await FindActiveTaskIdAsync(token);
            if (existingTaskId > 0) {
                lock (followUpLock) {
                    if (!pendingFollowUpScan) {
                        pendingFollowUpScan = true;
                        pendingFollowUpAllLibraries = !libraryId.HasValue;
                        pendingFollowUpLibraryId = libraryId;
                    } else if (!libraryId.HasValue || pendingFollowUpAllLibraries || pendingFollowUpLibraryId != libraryId) {
                        pendingFollowUpAllLibraries = true;
                        pendingFollowUpLibraryId = null;
                    }
                }
                return new(false, existingTaskId, 0, "已有视频清晰度扫描任务正在执行中，新增待识别文件将在当前任务结束后自动续扫。");
            }

            List<PendingLocalVideo> candidates = await QueryPendingLocalFilesAsync(libraryId, token);
            if (candidates.Count == 0)
                return new(false, 0, 0, "所有本地媒体库视频均已包含清晰度信息，无需补扫。");

            string at = DateTimeOffset.UtcNow.ToString("O");
            object payload = libraryId is > 0
                ? new { LibraryId = libraryId.Value, TriggeredByUpgrade = triggeredByUpgrade, LocalOnly = true }
                : new { TriggeredByUpgrade = triggeredByUpgrade, LocalOnly = true };
            string payloadJson = JsonSerializer.Serialize(payload);
            long taskId = await InsertTaskAsync(candidates.Count, payloadJson, at, token);
            var cts = new CancellationTokenSource();
            activeCancellations[taskId] = cts;

            _ = Task.Run(() => RunScanAsync(taskId, ffprobe, candidates, triggeredByUpgrade, cts), CancellationToken.None);
            return new(true, taskId, candidates.Count, $"已创建本地视频清晰度扫描任务（待处理 {candidates.Count} 个本地视频，已自动跳过网盘库）。");
        } finally {
            startGate.Release();
        }
    }

    private async Task RunScanAsync(
        long taskId,
        string ffprobePath,
        List<PendingLocalVideo> candidates,
        bool triggeredByUpgrade,
        CancellationTokenSource cts)
    {
        CancellationToken token = cts.Token;
        int total = candidates.Count;
        int processed = 0;
        int updated = 0;
        int skippedMissing = 0;
        int failed = 0;
        bool cancelled = false;
        var pendingWrites = new ConcurrentQueue<(long MediaFileId, long MovieId, bool IsPrimary, VideoStreamProbeInfo Info)>();
        long lastProgressTick = Environment.TickCount64;

        try {
            string reason = triggeredByUpgrade ? "版本升级自动补扫" : "媒体库本地视频扫描";
            await logs.WriteAsync(taskId, "Info",
                $"开始视频清晰度扫描（{reason}）：共 {total} 个待识别本地视频，已严格跳过所有网盘与云挂载库以防风控。",
                CancellationToken.None);

            await UpdateTaskStateAsync(taskId, "Running", "Scanning", total, 0,
                $"正在读取本地视频清晰度（0/{total}）", null, CancellationToken.None);

            var options = new ParallelOptions {
                MaxDegreeOfParallelism = 2,
                CancellationToken = token,
            };

            await Parallel.ForEachAsync(candidates, options, async (item, ct) => {
                ct.ThrowIfCancellationRequested();
                await SqlitePriority.WaitForCpuBackgroundTurnAsync(ct);

                if (string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath)) {
                    Interlocked.Increment(ref skippedMissing);
                    Interlocked.Increment(ref processed);
                    return;
                }

                VideoStreamProbeInfo? probed = await ProbeLocalVideoAsync(ffprobePath, item.FilePath, ct);
                int done = Interlocked.Increment(ref processed);
                if (probed is { Width: > 0, Height: > 0 } info) {
                    pendingWrites.Enqueue((item.MediaFileId, item.MovieId, item.IsPrimary, info));
                    Interlocked.Increment(ref updated);
                } else {
                    Interlocked.Increment(ref failed);
                }

                if (pendingWrites.Count >= 20) {
                    await FlushWritesAsync(pendingWrites, ct);
                }

                long now = Environment.TickCount64;
                long prev = Interlocked.Read(ref lastProgressTick);
                if (now - prev >= 1500 && Interlocked.CompareExchange(ref lastProgressTick, now, prev) == prev) {
                    await UpdateTaskStateAsync(taskId, "Running", "Scanning", total, done,
                        $"正在读取本地视频清晰度：{done}/{total}（已识别 {Volatile.Read(ref updated)}，无法读取 {Volatile.Read(ref failed)}）",
                        null, CancellationToken.None);
                }
            });

            await FlushWritesAsync(pendingWrites, CancellationToken.None);
            if (updated > 0)
                LibraryCacheVersion.BumpMetadata(databasePath);

            // Only permanently mark the one-time upgrade backfill as completed when EVERY
            // local candidate succeeded with zero missing/failed items AND no offline/missing
            // enabled local videos remain unprobed.
            if (triggeredByUpgrade) {
                try {
                    bool fullyClean = skippedMissing == 0 && failed == 0
                        && await CountAnyUnprobedLocalFilesAsync(CancellationToken.None) == 0;
                    await WriteSettingAsync(UpgradeMarkerKey, fullyClean ? "true" : "false", CancellationToken.None);
                } catch { }
            }

            string summary = $"本地视频清晰度扫描完成：共扫描 {total} 个，已写入 {updated} 个" +
                (skippedMissing > 0 ? $"，文件不在盘跳过 {skippedMissing} 个" : "") +
                (failed > 0 ? $"，无法读取 {failed} 个" : "") + "。";
            await UpdateTaskStateAsync(taskId, "Completed", "Completed", total, processed, summary, null, CancellationToken.None);
            await logs.WriteAsync(taskId, "Info", summary, CancellationToken.None);
        } catch (OperationCanceledException) {
            cancelled = true;
            await FlushWritesAsync(pendingWrites, CancellationToken.None);
            if (updated > 0)
                LibraryCacheVersion.BumpMetadata(databasePath);
            string summary = $"视频清晰度扫描已取消（已写入 {updated}/{total} 个）。";
            await UpdateTaskStateAsync(taskId, "Cancelled", "Cancelled", total, processed, summary, null, CancellationToken.None);
            await logs.WriteAsync(taskId, "Warning", summary, CancellationToken.None);
        } catch (Exception ex) {
            await FlushWritesAsync(pendingWrites, CancellationToken.None);
            if (updated > 0)
                LibraryCacheVersion.BumpMetadata(databasePath);
            string summary = $"视频清晰度扫描失败：{ex.Message}";
            await UpdateTaskStateAsync(taskId, "Failed", "Failed", total, processed, summary, ex.Message, CancellationToken.None);
            await logs.WriteAsync(taskId, "Error", summary, CancellationToken.None);
        } finally {
            activeCancellations.TryRemove(taskId, out _);
            cts.Dispose();
            bool shouldFollowUp = false;
            long? nextLibId = null;
            lock (followUpLock) {
                if (pendingFollowUpScan) {
                    shouldFollowUp = !cancelled;
                    nextLibId = pendingFollowUpAllLibraries ? null : pendingFollowUpLibraryId;
                    pendingFollowUpScan = false;
                    pendingFollowUpAllLibraries = false;
                    pendingFollowUpLibraryId = null;
                }
            }
            if (shouldFollowUp) {
                _ = Task.Run(async () => {
                    try { await StartScanAsync(nextLibId, triggeredByUpgrade: false, CancellationToken.None); }
                    catch { }
                }, CancellationToken.None);
            }
        }
    }

    private async Task FlushWritesAsync(
        ConcurrentQueue<(long MediaFileId, long MovieId, bool IsPrimary, VideoStreamProbeInfo Info)> queue,
        CancellationToken token)
    {
        var batch = new List<(long MediaFileId, long MovieId, bool IsPrimary, VideoStreamProbeInfo Info)>();
        while (batch.Count < 100 && queue.TryDequeue(out var item))
            batch.Add(item);
        if (batch.Count == 0) return;

        try {
            await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
                await using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
                string at = DateTimeOffset.UtcNow.ToString("O");
                foreach ((long mediaFileId, long movieId, bool isPrimary, VideoStreamProbeInfo info) in batch) {
                    long dur = info.DurationSeconds > 0.5d ? Math.Max(1L, (long)Math.Round(info.DurationSeconds)) : 0L;
                    await using (SqliteCommand mfCmd = conn.CreateCommand()) {
                        mfCmd.Transaction = tx;
                        mfCmd.CommandText = """
                            UPDATE MediaFiles
                               SET ResolutionWidth = CASE WHEN COALESCE(ResolutionWidth,0)<=0 THEN $w ELSE ResolutionWidth END,
                                   ResolutionHeight = CASE WHEN COALESCE(ResolutionHeight,0)<=0 THEN $h ELSE ResolutionHeight END,
                                   DurationSeconds = CASE WHEN COALESCE(DurationSeconds,0)<=0 AND $dur>0 THEN $dur ELSE DurationSeconds END,
                                   UpdatedAt = $at
                             WHERE Id = $fid
                            """;
                        mfCmd.Parameters.AddWithValueSafe("$w", info.Width);
                        mfCmd.Parameters.AddWithValueSafe("$h", info.Height);
                        mfCmd.Parameters.AddWithValueSafe("$dur", dur);
                        mfCmd.Parameters.AddWithValueSafe("$at", at);
                        mfCmd.Parameters.AddWithValueSafe("$fid", mediaFileId);
                        await mfCmd.ExecuteNonQueryAsync(ct);
                    }
                    if (dur > 0 && movieId > 0) {
                        HashSet<string> locks = await MovieManualEditLocks.ReadLockedFieldsAsync(conn, tx, movieId, ct);
                        if (!MovieManualEditLocks.IsLocked(locks, "DurationSeconds")) {
                            await using SqliteCommand mCmd = conn.CreateCommand();
                            mCmd.Transaction = tx;
                            mCmd.CommandText = isPrimary
                                ? "UPDATE Movies SET DurationSeconds=$dur, UpdatedAt=$at WHERE Id=$mid AND COALESCE(DurationSeconds,0)<=0"
                                : """
                                  UPDATE Movies
                                     SET DurationSeconds=$dur, UpdatedAt=$at
                                   WHERE Id=$mid
                                     AND COALESCE(DurationSeconds,0)<=0
                                     AND NOT EXISTS (
                                         SELECT 1 FROM MediaFiles pf
                                          WHERE pf.MovieId=$mid AND pf.MediaType='Video' AND pf.IsPrimary=1
                                            AND pf.Id<>$fid AND COALESCE(pf.ExistsState,'')<>'Missing'
                                     )
                                  """;
                            mCmd.Parameters.AddWithValueSafe("$dur", dur);
                            mCmd.Parameters.AddWithValueSafe("$at", at);
                            mCmd.Parameters.AddWithValueSafe("$mid", movieId);
                            if (!isPrimary) mCmd.Parameters.AddWithValueSafe("$fid", mediaFileId);
                            await mCmd.ExecuteNonQueryAsync(ct);
                        }
                    }
                }
                await tx.CommitAsync(ct);
            }, token, maxAttempts: 5);
        } catch {
            // Re-enqueue uncommitted items so caller's final flush (CancellationToken.None) never drops probed data.
            foreach (var item in batch)
                queue.Enqueue(item);
            throw;
        }
    }

    internal static async Task<VideoStreamProbeInfo?> ProbeLocalVideoAsync(
        string ffprobePath,
        string localVideoPath,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(ffprobePath) || string.IsNullOrWhiteSpace(localVideoPath))
            return null;
        var psi = new ProcessStartInfo(ffprobePath) {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-select_streams"); psi.ArgumentList.Add("v:0");
        psi.ArgumentList.Add("-show_entries"); psi.ArgumentList.Add("stream=width,height:format=duration");
        psi.ArgumentList.Add("-of"); psi.ArgumentList.Add("json");
        psi.ArgumentList.Add(localVideoPath);

        using Process? proc = Process.Start(psi);
        if (proc is null) return null;
        try { proc.StandardInput.Close(); } catch { }
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        try {
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            string stdout = await stdoutTask;
            _ = await stderrTask;
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
            return ParseFfprobeStreamJson(stdout);
        } catch (OperationCanceledException) {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            if (token.IsCancellationRequested) throw;
            return null;
        } catch {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return null;
        }
    }

    internal static VideoStreamProbeInfo? ParseFfprobeStreamJson(string json)
    {
        try {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            double duration = 0d;
            if (root.TryGetProperty("format", out JsonElement formatEl)
                && formatEl.ValueKind == JsonValueKind.Object
                && formatEl.TryGetProperty("duration", out JsonElement durEl)
                && durEl.ValueKind == JsonValueKind.String
                && double.TryParse(durEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedDur)
                && parsedDur > 0d)
            {
                duration = parsedDur;
            }
            int width = 0, height = 0;
            if (root.TryGetProperty("streams", out JsonElement streamsEl) && streamsEl.ValueKind == JsonValueKind.Array) {
                foreach (JsonElement stream in streamsEl.EnumerateArray()) {
                    if (stream.ValueKind != JsonValueKind.Object) continue;
                    int w = stream.TryGetProperty("width", out JsonElement wEl) && wEl.ValueKind == JsonValueKind.Number && wEl.TryGetInt32(out int wv) ? wv : 0;
                    int h = stream.TryGetProperty("height", out JsonElement hEl) && hEl.ValueKind == JsonValueKind.Number && hEl.TryGetInt32(out int hv) ? hv : 0;
                    if (w > 0 && h > 0) {
                        width = w;
                        height = h;
                        break;
                    }
                }
            }
            if (width <= 0 && height <= 0 && duration <= 0d) return null;
            return new(duration, width, height);
        } catch {
            return null;
        }
    }

    private async Task<string?> LocateFfprobeAsync(CancellationToken token)
    {
        FfmpegPluginSettingsDto settings = await ffmpegSettings.ReadAsync(token);
        string? probe = ffmpegLocator.LocateProbe(settings.ExecutablePath);
        return !string.IsNullOrWhiteSpace(probe) && File.Exists(probe) ? probe : null;
    }

    private async Task<int> CountPendingLocalFilesAsync(long? libraryId, CancellationToken token)
    {
        await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        bool hasStorageType = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "StorageType", token: token);
        bool hasAvailability = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "AvailabilityStatus", token: token);
        bool hasWidth = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionWidth", token: token);
        bool hasHeight = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionHeight", token: token);
        if (!hasWidth || !hasHeight) return 0;

        string storageClause = hasStorageType ? "AND COALESCE(l.StorageType,'local')='local'" : "";
        string onlineClause = hasAvailability ? "AND COALESCE(l.AvailabilityStatus,'Online')='Online'" : "";
        string libClause = libraryId is > 0 ? "AND f.LibraryId=$libId" : "";
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(*)
              FROM MediaFiles f
              JOIN Libraries l ON l.Id=f.LibraryId
             WHERE f.MediaType='Video'
               AND COALESCE(f.ExistsState,'')<>'Missing'
               AND COALESCE(f.SourceType,'Local')<>'RemoteCloud'
               AND COALESCE(f.FileSize,0)>0
               AND COALESCE(l.IsEnabled,1)=1
               {storageClause}
               {onlineClause}
               {libClause}
               AND (COALESCE(f.ResolutionWidth,0)<=0 OR COALESCE(f.ResolutionHeight,0)<=0)
            """;
        if (libraryId is > 0) cmd.Parameters.AddWithValueSafe("$libId", libraryId.Value);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(token) ?? 0);
    }

    private async Task<int> CountAnyUnprobedLocalFilesAsync(CancellationToken token)
    {
        await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        bool hasStorageType = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "StorageType", token: token);
        bool hasWidth = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionWidth", token: token);
        bool hasHeight = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionHeight", token: token);
        if (!hasWidth || !hasHeight) return 0;

        string storageClause = hasStorageType ? "AND COALESCE(l.StorageType,'local')='local'" : "";
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COUNT(*)
              FROM MediaFiles f
              JOIN Libraries l ON l.Id=f.LibraryId
             WHERE f.MediaType='Video'
               AND COALESCE(f.SourceType,'Local')<>'RemoteCloud'
               AND COALESCE(f.FileSize,0)>0
               AND COALESCE(l.IsEnabled,1)=1
               {storageClause}
               AND (COALESCE(f.ResolutionWidth,0)<=0 OR COALESCE(f.ResolutionHeight,0)<=0)
            """;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(token) ?? 0);
    }

    internal async Task<List<PendingLocalVideo>> QueryPendingLocalFilesAsync(long? libraryId, CancellationToken token)
    {
        var list = new List<PendingLocalVideo>();
        await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        bool hasStorageType = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "StorageType", token: token);
        bool hasAvailability = await SqlitePriority.ColumnExistsAsync(conn, "Libraries", "AvailabilityStatus", token: token);
        bool hasWidth = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionWidth", token: token);
        bool hasHeight = await SqlitePriority.ColumnExistsAsync(conn, "MediaFiles", "ResolutionHeight", token: token);
        if (!hasWidth || !hasHeight) return list;

        string storageClause = hasStorageType ? "AND COALESCE(l.StorageType,'local')='local'" : "";
        string onlineClause = hasAvailability ? "AND COALESCE(l.AvailabilityStatus,'Online')='Online'" : "";
        string libClause = libraryId is > 0 ? "AND f.LibraryId=$libId" : "";
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT f.Id, f.MovieId, COALESCE(f.FilePath,''), COALESCE(f.IsPrimary,0)
              FROM MediaFiles f
              JOIN Libraries l ON l.Id=f.LibraryId
             WHERE f.MediaType='Video'
               AND COALESCE(f.ExistsState,'')<>'Missing'
               AND COALESCE(f.SourceType,'Local')<>'RemoteCloud'
               AND COALESCE(f.FileSize,0)>0
               AND COALESCE(l.IsEnabled,1)=1
               {storageClause}
               {onlineClause}
               {libClause}
               AND (COALESCE(f.ResolutionWidth,0)<=0 OR COALESCE(f.ResolutionHeight,0)<=0)
             ORDER BY f.IsPrimary DESC, f.Id DESC
            """;
        if (libraryId is > 0) cmd.Parameters.AddWithValueSafe("$libId", libraryId.Value);
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(token);
        while (await r.ReadAsync(token)) {
            string path = r.GetString(2);
            if (!string.IsNullOrWhiteSpace(path))
                list.Add(new(r.GetInt64(0), r.GetInt64(1), path, r.GetInt64(3) == 1));
        }
        return list;
    }

    private async Task<long> FindActiveTaskIdAsync(CancellationToken token)
    {
        await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        if (!await SqlitePriority.TableExistsAsync(conn, "Tasks", token)) return 0;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COALESCE(MAX(Id), 0)
              FROM Tasks
             WHERE TaskType=$type
               AND Status IN {TaskLifecycleCatalog.InFlightStatusesSql}
            """;
        cmd.Parameters.AddWithValueSafe("$type", TaskType);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token) ?? 0L);
    }

    private async Task<long> InsertTaskAsync(int totalItems, string payloadJson, string at, CancellationToken token)
    {
        long id = 0;
        await SqliteBusyRetry.ExecuteAsync(async ct => {
            await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Tasks(TaskType,Status,Stage,Provider,Progress,TotalItems,CompletedItems,PayloadJson,ResultSummary,CreatedAt,UpdatedAt)
                VALUES($type,'Pending','Pending','FFprobe',0,$total,0,$payload,$summary,$at,$at);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValueSafe("$type", TaskType);
            cmd.Parameters.AddWithValueSafe("$total", totalItems);
            cmd.Parameters.AddWithValueSafe("$payload", payloadJson);
            cmd.Parameters.AddWithValueSafe("$summary", $"准备扫描 {totalItems} 个本地视频清晰度...");
            cmd.Parameters.AddWithValueSafe("$at", at);
            id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0L);
        }, token, maxAttempts: 4);
        return id;
    }

    private async Task UpdateTaskStateAsync(
        long taskId, string status, string stage, int total, int done, string summary, string? error, CancellationToken token)
    {
        try {
            await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
                double progress = status == "Completed"
                    ? 100d
                    : (total > 0 ? Math.Round(Math.Clamp(done * 100d / total, 0d, 99d), 1) : 0d);
                bool isTerminal = status is "Completed" or "Cancelled" or "Failed";
                await using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status=$status, Stage=$stage, Progress=$progress, TotalItems=$total,
                           CompletedItems=$done, ResultSummary=$summary, ErrorMessage=$err,
                           StartedAt=CASE WHEN $status='Running' THEN COALESCE(StartedAt,$at) ELSE StartedAt END,
                           CompletedAt=CASE WHEN $isTerminal=1 THEN COALESCE(CompletedAt,$at) ELSE CompletedAt END,
                           UpdatedAt=$at
                     WHERE Id=$id
                    """;
                cmd.Parameters.AddWithValueSafe("$status", status);
                cmd.Parameters.AddWithValueSafe("$stage", stage);
                cmd.Parameters.AddWithValueSafe("$progress", progress);
                cmd.Parameters.AddWithValueSafe("$total", total);
                cmd.Parameters.AddWithValueSafe("$done", done);
                cmd.Parameters.AddWithValueSafe("$summary", summary);
                cmd.Parameters.AddWithValueSafe("$err", (object?)error ?? DBNull.Value);
                cmd.Parameters.AddWithValueSafe("$isTerminal", isTerminal ? 1 : 0);
                cmd.Parameters.AddWithValueSafe("$at", DateTimeOffset.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValueSafe("$id", taskId);
                await cmd.ExecuteNonQueryAsync(ct);
            }, token, maxAttempts: 4);
        } catch {
            // Non-fatal progress update.
        }
    }

    private async Task<string?> ReadSettingAsync(string key, CancellationToken token)
    {
        await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        if (!await SqlitePriority.TableExistsAsync(conn, "AppSettings", token)) return null;
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key LIMIT 1";
        cmd.Parameters.AddWithValueSafe("$key", key);
        string? raw = (await cmd.ExecuteScalarAsync(token))?.ToString();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<string>(raw) ?? raw; }
        catch (JsonException) { return raw.Trim().Trim('"'); }
    }

    private async Task WriteSettingAsync(string key, string value, CancellationToken token)
    {
        await SqliteBusyRetry.ExecuteAsync(async ct => {
            await using SqliteConnection conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                VALUES($key, $val, 'string', $at)
                ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson, UpdatedAt=excluded.UpdatedAt
                """;
            cmd.Parameters.AddWithValueSafe("$key", key);
            cmd.Parameters.AddWithValueSafe("$val", JsonSerializer.Serialize(value));
            cmd.Parameters.AddWithValueSafe("$at", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct);
        }, token, maxAttempts: 4);
    }

    internal sealed record PendingLocalVideo(long MediaFileId, long MovieId, string FilePath, bool IsPrimary = true);
}
