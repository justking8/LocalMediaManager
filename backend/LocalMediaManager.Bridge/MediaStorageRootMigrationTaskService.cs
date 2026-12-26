using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

namespace LocalMediaManager.Bridge;

public sealed record MediaStorageRootMigrationStatusDto(
    bool Active,
    long? TaskId,
    string State,
    string? SourceRootPath,
    string? TargetRootPath,
    int TotalFiles,
    int CopiedFiles,
    int SkippedMissingFiles,
    long TotalBytes,
    long CopiedBytes,
    double Progress,
    string? StageMessage,
    long? OldDirectoryBytes,
    string? CompletedAt,
    string? Error,
    bool CompletionAcknowledged);

/// <summary>
/// Background low-impact MediaStorage root migration service (Scheme B):
/// - Strict single-active lock prevents overlapping directory changes (user must cancel in Tasks first).
/// - Single-stream sequential 256 KB chunked copy + streaming SHA-256 verification on a low-priority
///   background worker that actively yields to foreground UI/playback/SQLite requests.
/// - Zero SQLite write locks during file copy; switches mediaStorage.rootPath and DB rows in one
///   millisecond-level atomic transaction only after 100% verification passes.
/// - Never auto-deletes the old directory; records OldDirectoryBytes for user cleanup guidance.
/// </summary>
public sealed class MediaStorageRootMigrationTaskService(
    string databasePath,
    TaskLogService logs,
    MediaStoragePathResolver? pathResolver = null,
    MetadataHealthAnalysisService? healthService = null,
    DashboardSnapshotService? dashboards = null,
    SubtitleCatSyncService? subtitleSync = null,
    Action? onFnosStorageReconcile = null) : BackgroundService
{
    public const string TaskTypeName = "MediaStorageRootMigration";
    private const long GentleBreatherIntervalBytes = 8L * 1024 * 1024;
    private const int GentleBreatherMs = 4;

    private sealed record RootMigrationPayload(
        IReadOnlyList<string> OldRoots,
        string SourceRoot,
        string TargetPhysicalRoot,
        string TargetDbRoot,
        bool FnosManaged);

    private readonly object stateGate = new();
    private readonly ConcurrentDictionary<long, CancellationTokenSource> cancellations = new();
    private readonly SemaphoreSlim queueSignal = new(0);
    private MediaStorageRootMigrationStatusDto currentStatus = IdleStatus();

    private static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private static MediaStorageRootMigrationStatusDto IdleStatus() => new(
        Active: false,
        TaskId: null,
        State: "idle",
        SourceRootPath: null,
        TargetRootPath: null,
        TotalFiles: 0,
        CopiedFiles: 0,
        SkippedMissingFiles: 0,
        TotalBytes: 0,
        CopiedBytes: 0,
        Progress: 0,
        StageMessage: null,
        OldDirectoryBytes: null,
        CompletedAt: null,
        Error: null,
        CompletionAcknowledged: true);

    public MediaStorageRootMigrationStatusDto GetStatus()
    {
        lock (stateGate) return currentStatus;
    }

    public MediaStorageRootMigrationStatusDto AcknowledgeCompletion()
    {
        lock (stateGate)
        {
            currentStatus = currentStatus with { CompletionAcknowledged = true };
            return currentStatus;
        }
    }

    public bool IsActiveInMemory
    {
        get { lock (stateGate) return currentStatus.Active; }
    }

    public async Task<bool> HasActiveMigrationAsync(CancellationToken token = default)
    {
        if (IsActiveInMemory) return true;
        if (!File.Exists(databasePath)) return false;
        try
        {
            await using var conn = await OpenReadAsync(token).ConfigureAwait(false);
            if (!await SqlitePriority.TableExistsAsync(conn, "Tasks", token).ConfigureAwait(false))
                return false;
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Tasks WHERE TaskType=$type AND Status IN ('Pending','Running','Retrying')";
            cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) ?? 0L) > 0;
        }
        catch (OperationCanceledException) { throw; }
        catch { return IsActiveInMemory; }
    }

    public async Task<long> EnqueueAsync(
        IReadOnlyList<string> oldRoots,
        string sourceRoot,
        string targetPhysicalRoot,
        string targetDbRoot,
        bool fnosManaged,
        CancellationToken token = default)
    {
        if (await HasActiveMigrationAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("当前已有媒体资源根目录迁移任务正在运行，请等待完成或先在「任务中心」取消后再更换目录。");

        var payload = new RootMigrationPayload(
            oldRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            sourceRoot,
            targetPhysicalRoot,
            targetDbRoot,
            fnosManaged);

        long taskId = await SqliteBusyRetry.ExecuteAsync(async ct =>
        {
            await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT COUNT(*) FROM Tasks WHERE TaskType=$type AND Status IN ('Pending','Running','Retrying')";
                check.Parameters.AddWithValueSafe("$type", TaskTypeName);
                if (Convert.ToInt64(await check.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L) > 0)
                    throw new InvalidOperationException("当前已有媒体资源根目录迁移任务正在运行，请等待完成或先在「任务中心」取消后再更换目录。");
            }
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Tasks(TaskType, Status, Stage, Provider, Progress, TotalItems, CompletedItems, PayloadJson, CreatedAt, UpdatedAt)
                VALUES($type, 'Pending', 'Queued', 'Local', 0, 1, 0, $payload, $at, $at);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
            cmd.Parameters.AddWithValueSafe("$payload", JsonSerializer.Serialize(payload));
            cmd.Parameters.AddWithValueSafe("$at", Now());
            long id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return id;
        }, token).ConfigureAwait(false);

        lock (stateGate)
        {
            currentStatus = new(
                Active: true,
                TaskId: taskId,
                State: "queued",
                SourceRootPath: sourceRoot,
                TargetRootPath: targetPhysicalRoot,
                TotalFiles: 0,
                CopiedFiles: 0,
                SkippedMissingFiles: 0,
                TotalBytes: 0,
                CopiedBytes: 0,
                Progress: 0,
                StageMessage: "已加入后台队列，准备扫描待迁移资源…",
                OldDirectoryBytes: null,
                CompletedAt: null,
                Error: null,
                CompletionAcknowledged: false);
        }

        await logs.EnqueueDetachedAsync(
            taskId,
            "Info",
            $"已启动媒体资源根目录后台迁移：{sourceRoot} → {targetPhysicalRoot}（低扰动流式 SHA-256 校验模式，不删旧目录）。",
            token).ConfigureAwait(false);
        queueSignal.Release();
        return taskId;
    }

    public async Task<TaskMutationResult> CancelAsync(long taskId)
    {
        bool isRunningInMemory = cancellations.TryGetValue(taskId, out CancellationTokenSource? cts);
        if (isRunningInMemory && cts is not null)
            await cts.CancelAsync().ConfigureAwait(false);

        bool wasCancelledNow = false;
        await SqliteBusyRetry.ExecuteAsync(async ct =>
        {
            await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            // If the worker is no longer active in memory (orphaned Running row), finalize to Cancelled directly
            // so the task cannot remain permanently stuck in Running and block future directory changes.
            string finalizeStatuses = isRunningInMemory ? "('Pending','Retrying')" : "('Pending','Running','Retrying')";
            cmd.CommandText = $"""
                UPDATE Tasks
                   SET CancellationRequested=1,
                       Status=CASE WHEN Status IN {finalizeStatuses} THEN 'Cancelled' ELSE Status END,
                       Stage=CASE WHEN Status IN {finalizeStatuses} THEN 'Cancelled' ELSE Stage END,
                       ResultSummary=CASE WHEN Status IN {finalizeStatuses} THEN '已取消目录迁移，原目录与设置未改动' ELSE ResultSummary END,
                       CompletedAt=CASE WHEN Status IN {finalizeStatuses} THEN $at ELSE CompletedAt END,
                       UpdatedAt=$at
                 WHERE Id=$id AND TaskType=$type
                """;
            cmd.Parameters.AddWithValueSafe("$id", taskId);
            cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
            cmd.Parameters.AddWithValueSafe("$at", Now());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            await using var check = conn.CreateCommand();
            check.CommandText = "SELECT Status FROM Tasks WHERE Id=$id AND TaskType=$type";
            check.Parameters.AddWithValueSafe("$id", taskId);
            check.Parameters.AddWithValueSafe("$type", TaskTypeName);
            wasCancelledNow = string.Equals(Convert.ToString(await check.ExecuteScalarAsync(ct).ConfigureAwait(false)), "Cancelled", StringComparison.OrdinalIgnoreCase);
        }, CancellationToken.None).ConfigureAwait(false);

        if (wasCancelledNow)
        {
            lock (stateGate)
            {
                if (currentStatus.TaskId == taskId || !isRunningInMemory)
                {
                    currentStatus = currentStatus with
                    {
                        Active = false,
                        State = "cancelled",
                        StageMessage = "已取消目录迁移，原目录与设置保持不变，可重新选择目录。",
                        CompletedAt = Now(),
                        CompletionAcknowledged = true,
                    };
                }
            }
        }

        return new(taskId, wasCancelledNow ? "Cancelled" : "Cancelling", wasCancelledNow
            ? "已取消目录迁移任务，原目录与设置保持不变。"
            : "已请求取消目录迁移任务，正在安全回滚半成品并保持原目录不变。");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var errorBackoff = new WorkerErrorBackoff("MediaStorageRootMigration runner");
        try { await RecoverInterruptedAsync(stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception ex) { Console.Error.WriteLine($"MediaStorageRootMigration recovery skipped: {ex}"); }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SqlitePriority.WaitForBackgroundTurnAsync(stoppingToken).ConfigureAwait(false);
                long? taskId = await SqliteBusyRetry.ExecuteAsync(ClaimNextAsync, stoppingToken).ConfigureAwait(false);
                errorBackoff.Reset();
                if (taskId is null)
                {
                    await queueSignal.WaitAsync(TimeSpan.FromSeconds(3), stoppingToken).ConfigureAwait(false);
                    continue;
                }
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                cancellations[taskId.Value] = linked;
                try
                {
                    // Run on a dedicated low-priority thread so large copy/SHA-256 work never competes with foreground UI/playback.
                    await Task.Factory.StartNew(
                        () => RunOnBelowNormalThreadAsync(taskId.Value, linked.Token),
                        linked.Token,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default).Unwrap().ConfigureAwait(false);
                }
                finally
                {
                    cancellations.TryRemove(taskId.Value, out _);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                SqliteLockDiagnostics.ObserveException(ex, "root-migration worker", worker: nameof(MediaStorageRootMigrationTaskService));
                await errorBackoff.DelayAfterFailureAsync(ex, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task RunOnBelowNormalThreadAsync(long taskId, CancellationToken token)
    {
        ThreadPriority originalPriority = Thread.CurrentThread.Priority;
        try
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { }
            await ExecuteTaskAsync(taskId, token).ConfigureAwait(false);
        }
        finally
        {
            try { Thread.CurrentThread.Priority = originalPriority; } catch { }
        }
    }

    internal async Task ExecuteTaskAsync(long taskId, CancellationToken token)
    {
        var createdFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RootMigrationPayload? payload = null;
        try
        {
            payload = await ReadPayloadAsync(taskId, token).ConfigureAwait(false);
            if (payload is null)
            {
                await FinishFailedAsync(taskId, null, "找不到媒体资源根目录迁移任务参数。", token).ConfigureAwait(false);
                return;
            }

            UpdateMemoryStatus(s => s with
            {
                Active = true,
                TaskId = taskId,
                State = "running",
                SourceRootPath = payload.SourceRoot,
                TargetRootPath = payload.TargetPhysicalRoot,
                Progress = 1,
                StageMessage = "正在扫描待迁移文件列表…",
                Error = null,
                CompletionAcknowledged = false,
            });
            await UpdateTaskRowBestEffortAsync(taskId, "Running", "Planning", 1, 1, 0, "正在扫描待迁移文件列表…", token).ConfigureAwait(false);

            // Step 1: Brief read-only SQLite snapshot to plan files; close DB immediately before copying!
            MediaStorageMigrationService.MigrationPlan plan;
            await using (var readConn = await OpenReadAsync(token).ConfigureAwait(false))
            {
                plan = await new MediaStorageMigrationService().BuildPlanAsync(
                    readConn,
                    transaction: null,
                    payload.OldRoots,
                    payload.TargetPhysicalRoot,
                    payload.TargetDbRoot,
                    token).ConfigureAwait(false);
            }

            int totalFiles = plan.FilesToCopy.Count;
            long totalBytes = plan.TotalBytes;
            int skippedMissing = plan.SkippedMissingFiles;

            UpdateMemoryStatus(s => s with
            {
                TotalFiles = totalFiles,
                TotalBytes = totalBytes,
                SkippedMissingFiles = skippedMissing,
                Progress = totalFiles == 0 ? 90 : 3,
                StageMessage = totalFiles == 0
                    ? "无需复制文件，准备切换目录设置…"
                    : $"共 {totalFiles} 个文件（{FormatBytes(totalBytes)}），开始低扰动流式复制与 SHA-256 校验…",
            });
            await UpdateTaskRowBestEffortAsync(
                taskId,
                "Running",
                "Copying",
                totalFiles == 0 ? 90 : 3,
                Math.Max(1, totalFiles),
                0,
                $"共 {totalFiles} 个文件（{FormatBytes(totalBytes)}），开始流式复制与校验…",
                token).ConfigureAwait(false);

            // Step 2: Zero-SQLite-lock low-impact sequential streaming copy + SHA-256 verification.
            int copiedFiles = 0;
            int processedFiles = 0;
            long copiedBytes = 0;
            long bytesSinceBreather = 0;
            long lastDbTick = Environment.TickCount64;

            async Task ForegroundYieldAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (SqlitePriority.ForegroundActive)
                {
                    await SqlitePriority.WaitForCpuBackgroundTurnAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await Task.Yield();
                }
            }

            foreach (MediaStorageMigrationService.CopyPlanItem item in plan.FilesToCopy)
            {
                token.ThrowIfCancellationRequested();
                if (await IsCancellationRequestedInDbAsync(taskId, token).ConfigureAwait(false))
                    throw new OperationCanceledException(token);

                await ForegroundYieldAsync(token).ConfigureAwait(false);

                bool actuallyCopied = await MediaStorageMigrationService.CopyStreamVerifiedAsync(
                    item.SourcePath,
                    item.DestinationPath,
                    createdFiles,
                    onBytesCopied: delta =>
                    {
                        copiedBytes += delta;
                        bytesSinceBreather += delta;
                    },
                    yieldHook: ForegroundYieldAsync,
                    token).ConfigureAwait(false);

                if (actuallyCopied) copiedFiles++;
                processedFiles++;

                double progress = totalBytes > 0
                    ? Math.Clamp(3 + 87.0 * copiedBytes / totalBytes, 3, 90)
                    : Math.Clamp(3 + 87.0 * processedFiles / Math.Max(1, totalFiles), 3, 90);
                string stageMsg = $"低扰动迁移校验中：{processedFiles}/{totalFiles}（{FormatBytes(copiedBytes)} / {FormatBytes(totalBytes)}）";
                UpdateMemoryStatus(s => s with
                {
                    CopiedFiles = copiedFiles,
                    CopiedBytes = copiedBytes,
                    Progress = Math.Round(progress, 1),
                    StageMessage = stageMsg,
                });

                if (bytesSinceBreather >= GentleBreatherIntervalBytes)
                {
                    bytesSinceBreather = 0;
                    await Task.Delay(GentleBreatherMs, token).ConfigureAwait(false);
                }

                long nowTick = Environment.TickCount64;
                if ((nowTick - lastDbTick >= 1500 && !SqlitePriority.ForegroundActive) || nowTick - lastDbTick >= 4000)
                {
                    lastDbTick = nowTick;
                    await UpdateTaskRowBestEffortAsync(taskId, "Running", "Copying", Math.Round(progress, 1), Math.Max(1, totalFiles), processedFiles, stageMsg, token).ConfigureAwait(false);
                }
            }

            // Re-check cancellation right before atomic switch!
            token.ThrowIfCancellationRequested();
            if (await IsCancellationRequestedInDbAsync(taskId, token).ConfigureAwait(false))
                throw new OperationCanceledException(token);

            // Step 3: Millisecond-level atomic SQLite transaction switching mediaStorage.rootPath and path pointers.
            UpdateMemoryStatus(s => s with { Progress = 94, StageMessage = "全部文件 SHA-256 校验通过，正在原子切换目录设置…" });
            int updatedRows = await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
                int updated = await MediaStorageMigrationService.ApplyDatabaseUpdatesAsync(conn, tx, plan.Rows, plan.EffectiveDbTarget, ct).ConfigureAwait(false);
                await StoreRootPathSettingAsync(conn, tx, payload.TargetPhysicalRoot, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return updated;
            }, token).ConfigureAwait(false);

            // Step 4: Post-commit cache invalidation, legacy dir cleanup & fnOS reconcile.
            pathResolver?.InvalidateSettingsCache();
            LibraryCacheVersion.BumpMetadata(databasePath);
            SmartOrganizationReader.Invalidate(databasePath);
            healthService?.Invalidate();
            dashboards?.Invalidate();
            subtitleSync?.InvalidateCache();
            MediaStorageLegacyCleanupService.DeleteLegacyDirectories(payload.TargetPhysicalRoot);
            if (payload.FnosManaged)
                onFnosStorageReconcile?.Invoke();

            // Step 5: Tally old directory size for user release-space prompt (never delete old files!).
            UpdateMemoryStatus(s => s with { Progress = 98, StageMessage = "正在统计旧目录占用空间…" });
            long oldDirBytes = 0;
            if (!string.Equals(payload.SourceRoot, payload.TargetPhysicalRoot, StringComparison.OrdinalIgnoreCase))
            {
                try { oldDirBytes = await MediaStorageMigrationService.ComputeDirectoryBytesSafeAsync(payload.SourceRoot, CancellationToken.None).ConfigureAwait(false); }
                catch { oldDirBytes = 0; }
            }

            string skipNote = skippedMissing > 0 ? $"（跳过 {skippedMissing} 条已失效记录）" : string.Empty;
            string fnosNote = payload.FnosManaged ? "，已触发 NAS 存储挂载同步" : string.Empty;
            string summary = $"媒体资源根目录迁移完成：校验复制 {copiedFiles} 个文件（{FormatBytes(copiedBytes)}），更新 {updatedRows} 条记录{skipNote}{fnosNote}；旧目录未自动删除。";
            string completedAt = Now();

            await FinishTaskInDbAsync(taskId, "Completed", "Completed", 100, Math.Max(1, totalFiles), processedFiles, summary, null, completedAt).ConfigureAwait(false);
            await logs.EnqueueDetachedAsync(taskId, "Info", summary, CancellationToken.None).ConfigureAwait(false);

            UpdateMemoryStatus(s => s with
            {
                Active = false,
                TaskId = taskId,
                State = "completed",
                SourceRootPath = payload.SourceRoot,
                TargetRootPath = payload.TargetPhysicalRoot,
                TotalFiles = totalFiles,
                CopiedFiles = copiedFiles,
                SkippedMissingFiles = skippedMissing,
                TotalBytes = totalBytes,
                CopiedBytes = copiedBytes,
                Progress = 100,
                StageMessage = summary,
                OldDirectoryBytes = oldDirBytes,
                CompletedAt = completedAt,
                Error = null,
                CompletionAcknowledged = false,
            });
        }
        catch (OperationCanceledException)
        {
            MediaStorageMigrationService.CleanupCreatedFiles(createdFiles);
            string completedAt = Now();
            string msg = "目录迁移任务已取消，已清理新建半成品，原目录与设置保持不变。";
            await FinishTaskInDbAsync(taskId, "Cancelled", "Cancelled", 0, 1, 0, msg, null, completedAt).ConfigureAwait(false);
            await logs.EnqueueDetachedAsync(taskId, "Warning", msg, CancellationToken.None).ConfigureAwait(false);
            UpdateMemoryStatus(s => s with
            {
                Active = false,
                State = "cancelled",
                StageMessage = msg,
                CompletedAt = completedAt,
                Error = null,
                CompletionAcknowledged = true,
            });
        }
        catch (Exception ex)
        {
            MediaStorageMigrationService.CleanupCreatedFiles(createdFiles);
            await FinishFailedAsync(taskId, payload, ex.Message, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task FinishFailedAsync(long taskId, RootMigrationPayload? payload, string errorMessage, CancellationToken token)
    {
        string completedAt = Now();
        string msg = $"媒体资源根目录迁移失败（已回滚新建文件，原目录未受损）：{errorMessage}";
        await FinishTaskInDbAsync(taskId, "Failed", "Failed", 0, 1, 0, msg, errorMessage, completedAt).ConfigureAwait(false);
        await logs.EnqueueDetachedAsync(taskId, "Error", msg, token).ConfigureAwait(false);
        UpdateMemoryStatus(s => s with
        {
            Active = false,
            TaskId = taskId,
            State = "failed",
            SourceRootPath = payload?.SourceRoot ?? s.SourceRootPath,
            TargetRootPath = payload?.TargetPhysicalRoot ?? s.TargetRootPath,
            StageMessage = msg,
            CompletedAt = completedAt,
            Error = errorMessage,
            CompletionAcknowledged = true,
        });
    }

    private void UpdateMemoryStatus(Func<MediaStorageRootMigrationStatusDto, MediaStorageRootMigrationStatusDto> update)
    {
        lock (stateGate) currentStatus = update(currentStatus);
    }

    private async Task RecoverInterruptedAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath)) return;
        await SqliteBusyRetry.ExecuteAsync(async ct =>
        {
            await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
            if (!await SqlitePriority.TableExistsAsync(conn, "Tasks", ct).ConfigureAwait(false)) return;
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Tasks
                   SET Status='Cancelled',
                       Stage='Cancelled',
                       ResultSummary='服务重启导致目录迁移中断，原目录与设置未改动，请重新选择目录发起迁移',
                       CompletedAt=$at,
                       UpdatedAt=$at
                 WHERE TaskType=$type AND Status IN ('Pending','Running','Retrying')
                """;
            cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
            cmd.Parameters.AddWithValueSafe("$at", Now());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }, token).ConfigureAwait(false);
    }

    private async Task<long?> ClaimNextAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath)) return null;
        await using var conn = await OpenWriteAsync(token).ConfigureAwait(false);
        if (!await SqlitePriority.TableExistsAsync(conn, "Tasks", token).ConfigureAwait(false)) return null;
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(token).ConfigureAwait(false);
        await using var select = conn.CreateCommand();
        select.Transaction = tx;
        select.CommandText = "SELECT Id FROM Tasks WHERE TaskType=$type AND Status='Pending' ORDER BY Id LIMIT 1";
        select.Parameters.AddWithValueSafe("$type", TaskTypeName);
        object? raw = await select.ExecuteScalarAsync(token).ConfigureAwait(false);
        if (raw is null or DBNull)
        {
            await tx.CommitAsync(token).ConfigureAwait(false);
            return null;
        }
        long id = Convert.ToInt64(raw);
        await using var update = conn.CreateCommand();
        update.Transaction = tx;
        update.CommandText = "UPDATE Tasks SET Status='Running', Stage='Running', StartedAt=COALESCE(StartedAt,$at), UpdatedAt=$at WHERE Id=$id AND Status='Pending'";
        update.Parameters.AddWithValueSafe("$at", Now());
        update.Parameters.AddWithValueSafe("$id", id);
        int affected = await update.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
        return affected > 0 ? id : null;
    }

    private async Task<RootMigrationPayload?> ReadPayloadAsync(long taskId, CancellationToken token)
    {
        await using var conn = await OpenReadAsync(token).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM Tasks WHERE Id=$id AND TaskType=$type";
        cmd.Parameters.AddWithValueSafe("$id", taskId);
        cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
        string? raw = Convert.ToString(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return JsonSerializer.Deserialize<RootMigrationPayload>(raw);
    }

    private async Task<bool> IsCancellationRequestedInDbAsync(long taskId, CancellationToken token)
    {
        try
        {
            await using var conn = await OpenReadAsync(token).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(CancellationRequested, 0) FROM Tasks WHERE Id=$id";
            cmd.Parameters.AddWithValueSafe("$id", taskId);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) ?? 0L) != 0;
        }
        catch { return false; }
    }

    private async Task UpdateTaskRowBestEffortAsync(
        long taskId,
        string status,
        string stage,
        double progress,
        int totalItems,
        int completedItems,
        string summary,
        CancellationToken token)
    {
        try
        {
            await using var conn = await OpenWriteAsync(token).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE Tasks
                   SET Status=$status, Stage=$stage, Progress=$progress, TotalItems=$total,
                       CompletedItems=$done, ResultSummary=$summary, UpdatedAt=$at
                 WHERE Id=$id AND TaskType=$type AND Status='Running'
                """;
            cmd.Parameters.AddWithValueSafe("$status", status);
            cmd.Parameters.AddWithValueSafe("$stage", stage);
            cmd.Parameters.AddWithValueSafe("$progress", progress);
            cmd.Parameters.AddWithValueSafe("$total", totalItems);
            cmd.Parameters.AddWithValueSafe("$done", completedItems);
            cmd.Parameters.AddWithValueSafe("$summary", summary);
            cmd.Parameters.AddWithValueSafe("$at", Now());
            cmd.Parameters.AddWithValueSafe("$id", taskId);
            cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        catch { }
    }

    private async Task FinishTaskInDbAsync(
        long taskId,
        string status,
        string stage,
        double progress,
        int totalItems,
        int completedItems,
        string summary,
        string? error,
        string completedAt)
    {
        try
        {
            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status=$status, Stage=$stage, Progress=$progress, TotalItems=$total,
                           CompletedItems=$done, ResultSummary=$summary, ErrorMessage=$err,
                           CompletedAt=$at, UpdatedAt=$at
                     WHERE Id=$id AND TaskType=$type
                    """;
                cmd.Parameters.AddWithValueSafe("$status", status);
                cmd.Parameters.AddWithValueSafe("$stage", stage);
                cmd.Parameters.AddWithValueSafe("$progress", progress);
                cmd.Parameters.AddWithValueSafe("$total", totalItems);
                cmd.Parameters.AddWithValueSafe("$done", completedItems);
                cmd.Parameters.AddWithValueSafe("$summary", summary);
                cmd.Parameters.AddWithValueSafe("$err", error);
                cmd.Parameters.AddWithValueSafe("$at", completedAt);
                cmd.Parameters.AddWithValueSafe("$id", taskId);
                cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"MediaStorageRootMigration FinishTaskInDbAsync failed (task={taskId}, status={status}): {ex}");
        }
    }

    private static async Task StoreRootPathSettingAsync(SqliteConnection connection, SqliteTransaction transaction, string rootPath, CancellationToken token)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO AppSettings(Key,ValueJson,ValueType,UpdatedAt)
            VALUES('mediaStorage.rootPath',$val,'string',$at)
            ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson,ValueType=excluded.ValueType,UpdatedAt=excluded.UpdatedAt
            """;
        cmd.Parameters.AddWithValueSafe("$val", JsonSerializer.Serialize(rootPath));
        cmd.Parameters.AddWithValueSafe("$at", Now());
        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenReadAsync(CancellationToken token) =>
        await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token).ConfigureAwait(false);

    private async Task<SqliteConnection> OpenWriteAsync(CancellationToken token) =>
        await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token).ConfigureAwait(false);

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.1} MB";
        return $"{mb / 1024.0:0.2} GB";
    }
}
