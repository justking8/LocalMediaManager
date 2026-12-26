using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

namespace LocalMediaManager.Bridge;

public sealed record BackupDirectoryMigrationStatusDto(
    bool Active,
    long? TaskId,
    string State,
    string? SourceDirectory,
    IReadOnlyList<string> SourceDirectories,
    string? TargetDirectory,
    int TotalFiles,
    int CopiedFiles,
    int SkippedExistingFiles,
    long TotalBytes,
    long CopiedBytes,
    long OldBackupBytes,
    double Progress,
    string? StageMessage,
    string? CompletedAt,
    string? Error,
    bool CompletionAcknowledged);

/// <summary>
/// Background low-impact backup directory migration service:
/// - Single-active lock prevents overlapping backup directory switches (cancel in Tasks first).
/// - Dynamically collects real source directories containing existing .zip backups (including
///   historical runtime/default roots when a previously saved custom directory was empty).
/// - Streams 256 KB chunked copy + SHA-256 verification on a BelowNormal thread yielding to foreground work.
/// - Switches dataBackup.backupDirectory in a single atomic SQLite transaction only after 100% verification passes.
/// - Never deletes old .zip backups; reports OldBackupBytes for user cleanup guidance.
/// </summary>
public sealed class BackupDirectoryMigrationTaskService(
    string databasePath,
    TaskLogService logs,
    Action? onFnosStorageReconcile = null) : BackgroundService
{
    public const string TaskTypeName = "BackupDirectoryMigration";
    private const long GentleBreatherIntervalBytes = 8L * 1024 * 1024;
    private const int GentleBreatherMs = 4;

    private sealed record BackupMigrationPayload(
        IReadOnlyList<string> SourceDirectories,
        string DisplaySourceDirectory,
        string TargetPhysicalDirectory,
        string PersistedBackupDirectory);

    private readonly object stateGate = new();
    private readonly ConcurrentDictionary<long, CancellationTokenSource> cancellations = new();
    private readonly SemaphoreSlim queueSignal = new(0);
    private BackupDirectoryMigrationStatusDto currentStatus = IdleStatus();

    private static string Now() => DateTimeOffset.UtcNow.ToString("O");

    private static BackupDirectoryMigrationStatusDto IdleStatus() => new(
        Active: false,
        TaskId: null,
        State: "idle",
        SourceDirectory: null,
        SourceDirectories: [],
        TargetDirectory: null,
        TotalFiles: 0,
        CopiedFiles: 0,
        SkippedExistingFiles: 0,
        TotalBytes: 0,
        CopiedBytes: 0,
        OldBackupBytes: 0,
        Progress: 0,
        StageMessage: null,
        CompletedAt: null,
        Error: null,
        CompletionAcknowledged: true);

    public BackupDirectoryMigrationStatusDto GetStatus()
    {
        lock (stateGate) return currentStatus;
    }

    public BackupDirectoryMigrationStatusDto AcknowledgeCompletion()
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
        IReadOnlyList<string> sourceDirectories,
        string displaySourceDirectory,
        string targetPhysicalDirectory,
        string persistedBackupDirectory,
        CancellationToken token = default)
    {
        if (await HasActiveMigrationAsync(token).ConfigureAwait(false))
            throw new InvalidOperationException("当前已有备份目录迁移任务正在运行，请等待完成或先在「任务中心」取消后再更换目录。");

        string[] normalizedSources = sourceDirectories
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.GetFullPath(d.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        string normalizedTarget = Path.GetFullPath(targetPhysicalDirectory.Trim())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string effectiveDisplaySource = !string.IsNullOrWhiteSpace(displaySourceDirectory)
            ? displaySourceDirectory.Trim()
            : (normalizedSources.FirstOrDefault() ?? "");

        var payload = new BackupMigrationPayload(
            normalizedSources,
            effectiveDisplaySource,
            normalizedTarget,
            persistedBackupDirectory ?? "");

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
                    throw new InvalidOperationException("当前已有备份目录迁移任务正在运行，请等待完成或先在「任务中心」取消后再更换目录。");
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
                SourceDirectory: effectiveDisplaySource,
                SourceDirectories: normalizedSources,
                TargetDirectory: normalizedTarget,
                TotalFiles: 0,
                CopiedFiles: 0,
                SkippedExistingFiles: 0,
                TotalBytes: 0,
                CopiedBytes: 0,
                OldBackupBytes: 0,
                Progress: 0,
                StageMessage: "已加入后台队列，准备扫描待迁移的备份文件…",
                CompletedAt: null,
                Error: null,
                CompletionAcknowledged: false);
        }

        await logs.EnqueueDetachedAsync(
            taskId,
            "Info",
            $"已启动备份目录后台迁移：{effectiveDisplaySource} → {normalizedTarget}（流式 SHA-256 校验复制，不删除旧备份）。",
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
            string finalizeStatuses = isRunningInMemory ? "('Pending','Retrying')" : "('Pending','Running','Retrying')";
            cmd.CommandText = $"""
                UPDATE Tasks
                   SET CancellationRequested=1,
                       Status=CASE WHEN Status IN {finalizeStatuses} THEN 'Cancelled' ELSE Status END,
                       Stage=CASE WHEN Status IN {finalizeStatuses} THEN 'Cancelled' ELSE Stage END,
                       ResultSummary=CASE WHEN Status IN {finalizeStatuses} THEN '已取消备份目录迁移，原备份目录与文件未改动' ELSE ResultSummary END,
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
                        StageMessage = "已取消备份目录迁移，原备份目录与设置保持不变，可重新选择目录。",
                        CompletedAt = Now(),
                        CompletionAcknowledged = true,
                    };
                }
            }
        }

        return new(taskId, wasCancelledNow ? "Cancelled" : "Cancelling", wasCancelledNow
            ? "已取消备份目录迁移任务，原备份目录与设置保持不变。"
            : "已请求取消备份目录迁移任务，正在安全回滚新建半成品并保持原目录不变。");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var errorBackoff = new WorkerErrorBackoff("BackupDirectoryMigration runner");
        try { await RecoverInterruptedAsync(stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        catch (Exception ex) { Console.Error.WriteLine($"BackupDirectoryMigration recovery skipped: {ex}"); }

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
                SqliteLockDiagnostics.ObserveException(ex, "backup-migration worker", worker: nameof(BackupDirectoryMigrationTaskService));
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
        BackupMigrationPayload? payload = null;
        try
        {
            payload = await ReadPayloadAsync(taskId, token).ConfigureAwait(false);
            if (payload is null)
            {
                await FinishFailedAsync(taskId, null, "找不到备份目录迁移任务参数。", token).ConfigureAwait(false);
                return;
            }

            UpdateMemoryStatus(s => s with
            {
                Active = true,
                TaskId = taskId,
                State = "running",
                SourceDirectory = payload.DisplaySourceDirectory,
                SourceDirectories = payload.SourceDirectories,
                TargetDirectory = payload.TargetPhysicalDirectory,
                Progress = 2,
                StageMessage = "正在扫描旧备份目录中的 .zip 文件…",
                Error = null,
                CompletionAcknowledged = false,
            });
            await UpdateTaskRowBestEffortAsync(taskId, "Running", "Planning", 2, 1, 0, "正在扫描旧备份目录中的 .zip 文件…", token).ConfigureAwait(false);

            var archives = new List<(string SourceDir, FileInfo File)>();
            var activeSources = new List<string>();
            string normalizedTarget = Path.GetFullPath(payload.TargetPhysicalDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            foreach (string src in payload.SourceDirectories)
            {
                token.ThrowIfCancellationRequested();
                string normalizedSrc = Path.GetFullPath(src).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(normalizedSrc, normalizedTarget, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Directory.Exists(normalizedSrc)) continue;
                FileInfo[] found = new DirectoryInfo(normalizedSrc)
                    .EnumerateFiles("*.zip", SearchOption.TopDirectoryOnly)
                    .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.LinkTarget is null)
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToArray();
                if (found.Length > 0)
                {
                    activeSources.Add(normalizedSrc);
                    foreach (FileInfo file in found)
                        archives.Add((normalizedSrc, file));
                }
            }

            string effectiveSourceDisplay = activeSources.Count > 0
                ? string.Join("；", activeSources)
                : payload.DisplaySourceDirectory;
            int totalFiles = archives.Count;
            long totalBytes = archives.Sum(a => a.File.Length);

            Directory.CreateDirectory(normalizedTarget);

            UpdateMemoryStatus(s => s with
            {
                SourceDirectory = effectiveSourceDisplay,
                SourceDirectories = activeSources.Count > 0 ? activeSources : payload.SourceDirectories,
                TotalFiles = totalFiles,
                TotalBytes = totalBytes,
                OldBackupBytes = totalBytes,
                Progress = totalFiles == 0 ? 88 : 5,
                StageMessage = totalFiles == 0
                    ? "旧目录暂无已有 .zip 备份，准备切换备份目录设置…"
                    : $"共发现 {totalFiles} 个备份文件（{FormatBytes(totalBytes)}），开始低扰动流式复制与 SHA-256 校验…",
            });
            await UpdateTaskRowBestEffortAsync(
                taskId,
                "Running",
                "Copying",
                totalFiles == 0 ? 88 : 5,
                Math.Max(1, totalFiles),
                0,
                totalFiles == 0
                    ? "旧目录暂无已有 .zip 备份，准备切换备份目录…"
                    : $"共 {totalFiles} 个备份文件（{FormatBytes(totalBytes)}），开始流式复制与校验…",
                token).ConfigureAwait(false);

            int copiedFiles = 0;
            int skippedExisting = 0;
            int processedFiles = 0;
            long copiedBytes = 0;
            long processedBytes = 0;
            long bytesSinceBreather = 0;
            long lastDbTick = Environment.TickCount64;

            async Task ForegroundYieldAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (SqlitePriority.ForegroundActive)
                {
                    await SqlitePriority.WaitForCpuBackgroundTurnAsync(ct).ConfigureAwait(false);
                }
            }

            foreach ((string _, FileInfo archive) in archives)
            {
                await ForegroundYieldAsync(token).ConfigureAwait(false);
                if (await IsCancellationRequestedAsync(taskId, token).ConfigureAwait(false))
                    throw new OperationCanceledException(token);

                string destPath = Path.Combine(normalizedTarget, archive.Name);
                bool alreadyIdentical = false;
                if (File.Exists(destPath))
                {
                    if (await MediaStorageMigrationService.FilesEqualStreamAsync(archive.FullName, destPath, ForegroundYieldAsync, token).ConfigureAwait(false))
                    {
                        alreadyIdentical = true;
                        skippedExisting++;
                        processedBytes += archive.Length;
                    }
                    else
                    {
                        string stem = Path.GetFileNameWithoutExtension(archive.Name);
                        string ext = Path.GetExtension(archive.Name);
                        int suffix = 1;
                        do
                        {
                            destPath = Path.Combine(normalizedTarget, $"{stem}-migrated-{suffix}{ext}");
                            suffix++;
                        }
                        while (File.Exists(destPath));
                    }
                }

                if (!alreadyIdentical)
                {
                    bool copied = await MediaStorageMigrationService.CopyStreamVerifiedAsync(
                        archive.FullName,
                        destPath,
                        createdFiles,
                        delta =>
                        {
                            copiedBytes += delta;
                            processedBytes += delta;
                            bytesSinceBreather += delta;
                        },
                        ForegroundYieldAsync,
                        token).ConfigureAwait(false);
                    if (copied) copiedFiles++;
                }

                processedFiles++;
                double pct = totalBytes > 0
                    ? Math.Min(92d, 5d + (processedBytes * 87d / totalBytes))
                    : Math.Min(92d, 5d + (processedFiles * 87d / Math.Max(1, totalFiles)));
                string msg = $"正在迁移备份 {processedFiles}/{totalFiles}（{FormatBytes(processedBytes)} / {FormatBytes(totalBytes)}）…";
                UpdateMemoryStatus(s => s with
                {
                    CopiedFiles = copiedFiles,
                    SkippedExistingFiles = skippedExisting,
                    CopiedBytes = copiedBytes,
                    Progress = Math.Round(pct, 1),
                    StageMessage = msg,
                });

                long nowTick = Environment.TickCount64;
                if (nowTick - lastDbTick >= 1500 || processedFiles == totalFiles)
                {
                    lastDbTick = nowTick;
                    await UpdateTaskRowBestEffortAsync(taskId, "Running", "Copying", Math.Round(pct, 1), Math.Max(1, totalFiles), processedFiles, msg, token).ConfigureAwait(false);
                }

                if (bytesSinceBreather >= GentleBreatherIntervalBytes)
                {
                    bytesSinceBreather = 0;
                    await Task.Delay(GentleBreatherMs, token).ConfigureAwait(false);
                }
            }

            if (await IsCancellationRequestedAsync(taskId, token).ConfigureAwait(false))
                throw new OperationCanceledException(token);

            UpdateMemoryStatus(s => s with
            {
                Progress = 95,
                StageMessage = "全部备份校验通过，正在原子切换备份目录配置…",
            });
            await UpdateTaskRowBestEffortAsync(taskId, "Running", "Switching", 95, Math.Max(1, totalFiles), processedFiles, "全部备份校验通过，正在切换备份目录配置…", token).ConfigureAwait(false);

            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO AppSettings(Key, ValueJson, ValueType, UpdatedAt)
                    VALUES('dataBackup.backupDirectory', $val, 'string', $at)
                    ON CONFLICT(Key) DO UPDATE SET ValueJson=excluded.ValueJson, ValueType=excluded.ValueType, UpdatedAt=excluded.UpdatedAt
                    """;
                cmd.Parameters.AddWithValueSafe("$val", JsonSerializer.Serialize(payload.PersistedBackupDirectory));
                cmd.Parameters.AddWithValueSafe("$at", Now());
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            try { onFnosStorageReconcile?.Invoke(); } catch { }

            string summary = copiedFiles > 0
                ? $"备份目录迁移完成：共校验复制 {copiedFiles} 个备份（{FormatBytes(copiedBytes)}）"
                    + (skippedExisting > 0 ? $"，另有 {skippedExisting} 个相同备份已存在" : "")
                    + $"；旧目录原文件未删除（占用 {FormatBytes(totalBytes)}）。"
                : skippedExisting > 0
                    ? $"备份目录已切换：目标目录已包含全部 {skippedExisting} 个校验一致的备份（旧目录原文件未删除，占用 {FormatBytes(totalBytes)}）。"
                    : "备份目录已切换（旧目录暂无已有 .zip 备份需要复制），后续手动与自动备份将直接写入新目录。";

            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status='Completed', Stage='Completed', Progress=100,
                           TotalItems=$total, CompletedItems=$done,
                           ResultSummary=$summary, ErrorMessage=NULL, CompletedAt=$at, UpdatedAt=$at
                     WHERE Id=$id
                    """;
                cmd.Parameters.AddWithValueSafe("$total", Math.Max(1, totalFiles));
                cmd.Parameters.AddWithValueSafe("$done", Math.Max(1, totalFiles));
                cmd.Parameters.AddWithValueSafe("$summary", summary);
                cmd.Parameters.AddWithValueSafe("$at", Now());
                cmd.Parameters.AddWithValueSafe("$id", taskId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }, CancellationToken.None).ConfigureAwait(false);

            await logs.EnqueueDetachedAsync(taskId, "Info", summary, CancellationToken.None).ConfigureAwait(false);

            UpdateMemoryStatus(s => s with
            {
                Active = false,
                State = "completed",
                SourceDirectory = effectiveSourceDisplay,
                SourceDirectories = activeSources.Count > 0 ? activeSources : payload.SourceDirectories,
                TargetDirectory = normalizedTarget,
                TotalFiles = totalFiles,
                CopiedFiles = copiedFiles,
                SkippedExistingFiles = skippedExisting,
                TotalBytes = totalBytes,
                CopiedBytes = copiedBytes,
                OldBackupBytes = totalBytes,
                Progress = 100,
                StageMessage = summary,
                CompletedAt = Now(),
                Error = null,
                CompletionAcknowledged = false,
            });
        }
        catch (OperationCanceledException)
        {
            MediaStorageMigrationService.CleanupCreatedFiles(createdFiles);
            await FinishCancelledAsync(taskId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            MediaStorageMigrationService.CleanupCreatedFiles(createdFiles);
            await FinishFailedAsync(taskId, payload, ex.Message, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task FinishCancelledAsync(long taskId)
    {
        const string msg = "已取消备份目录迁移，已清理半成品并保持原备份目录与设置不变。";
        try
        {
            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status='Cancelled', Stage='Cancelled', ResultSummary=$summary, ErrorMessage=NULL, CompletedAt=$at, UpdatedAt=$at
                     WHERE Id=$id
                    """;
                cmd.Parameters.AddWithValueSafe("$summary", msg);
                cmd.Parameters.AddWithValueSafe("$at", Now());
                cmd.Parameters.AddWithValueSafe("$id", taskId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }, CancellationToken.None).ConfigureAwait(false);
            await logs.EnqueueDetachedAsync(taskId, "Info", msg, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) { Console.Error.WriteLine($"BackupDirectoryMigration FinishCancelledAsync failed (task={taskId}): {ex}"); }

        UpdateMemoryStatus(s => s with
        {
            Active = false,
            State = "cancelled",
            StageMessage = msg,
            CompletedAt = Now(),
            Error = null,
            CompletionAcknowledged = true,
        });
    }

    private async Task FinishFailedAsync(long taskId, BackupMigrationPayload? payload, string errorMessage, CancellationToken token)
    {
        string msg = $"备份目录迁移失败（已安全回滚，原备份目录未改动）：{errorMessage}";
        try
        {
            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status='Failed', Stage='Failed', ResultSummary=$summary, ErrorMessage=$err, CompletedAt=$at, UpdatedAt=$at
                     WHERE Id=$id
                    """;
                cmd.Parameters.AddWithValueSafe("$summary", msg);
                cmd.Parameters.AddWithValueSafe("$err", errorMessage);
                cmd.Parameters.AddWithValueSafe("$at", Now());
                cmd.Parameters.AddWithValueSafe("$id", taskId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            await logs.EnqueueDetachedAsync(taskId, "Error", msg, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) { Console.Error.WriteLine($"BackupDirectoryMigration FinishFailedAsync failed (task={taskId}): {ex}"); }

        UpdateMemoryStatus(s => s with
        {
            Active = false,
            State = "failed",
            SourceDirectory = payload?.DisplaySourceDirectory ?? s.SourceDirectory,
            TargetDirectory = payload?.TargetPhysicalDirectory ?? s.TargetDirectory,
            StageMessage = msg,
            CompletedAt = Now(),
            Error = errorMessage,
            CompletionAcknowledged = true,
        });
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
                   SET Status='Failed', Stage='Interrupted',
                       ResultSummary='服务重启导致上次备份目录迁移中断，原备份目录与设置未改动，请重新选择目录发起迁移。',
                       ErrorMessage='服务重启中断迁移', CompletedAt=$at, UpdatedAt=$at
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
        await using var query = conn.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT Id FROM Tasks WHERE TaskType=$type AND Status='Pending' ORDER BY Id ASC LIMIT 1";
        query.Parameters.AddWithValueSafe("$type", TaskTypeName);
        object? raw = await query.ExecuteScalarAsync(token).ConfigureAwait(false);
        if (raw is null or DBNull)
        {
            await tx.CommitAsync(token).ConfigureAwait(false);
            return null;
        }
        long id = Convert.ToInt64(raw);
        await using var claim = conn.CreateCommand();
        claim.Transaction = tx;
        claim.CommandText = "UPDATE Tasks SET Status='Running', Stage='Planning', StartedAt=COALESCE(StartedAt,$at), UpdatedAt=$at WHERE Id=$id";
        claim.Parameters.AddWithValueSafe("$id", id);
        claim.Parameters.AddWithValueSafe("$at", Now());
        await claim.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
        return id;
    }

    private async Task<BackupMigrationPayload?> ReadPayloadAsync(long taskId, CancellationToken token)
    {
        await using var conn = await OpenReadAsync(token).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PayloadJson FROM Tasks WHERE Id=$id";
        cmd.Parameters.AddWithValueSafe("$id", taskId);
        string? json = Convert.ToString(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<BackupMigrationPayload>(json);
    }

    private async Task<bool> IsCancellationRequestedAsync(long taskId, CancellationToken token)
    {
        try
        {
            await using var conn = await OpenReadAsync(token).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(CancellationRequested,0) FROM Tasks WHERE Id=$id";
            cmd.Parameters.AddWithValueSafe("$id", taskId);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) ?? 0L) != 0L;
        }
        catch { return false; }
    }

    private async Task UpdateTaskRowBestEffortAsync(long taskId, string status, string stage, double progress, int totalItems, int completedItems, string summary, CancellationToken token)
    {
        try
        {
            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await OpenWriteAsync(ct).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status=$status, Stage=$stage, Progress=$progress,
                           TotalItems=$total, CompletedItems=$done,
                           ResultSummary=$summary, UpdatedAt=$at
                     WHERE Id=$id AND Status IN ('Pending','Running','Retrying')
                    """;
                cmd.Parameters.AddWithValueSafe("$status", status);
                cmd.Parameters.AddWithValueSafe("$stage", stage);
                cmd.Parameters.AddWithValueSafe("$progress", progress);
                cmd.Parameters.AddWithValueSafe("$total", totalItems);
                cmd.Parameters.AddWithValueSafe("$done", completedItems);
                cmd.Parameters.AddWithValueSafe("$summary", summary);
                cmd.Parameters.AddWithValueSafe("$at", Now());
                cmd.Parameters.AddWithValueSafe("$id", taskId);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }
        catch { }
    }

    private void UpdateMemoryStatus(Func<BackupDirectoryMigrationStatusDto, BackupDirectoryMigrationStatusDto> transform)
    {
        lock (stateGate)
            currentStatus = transform(currentStatus);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024 * 1024):0.2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024d * 1024):0.1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024d:0.1} KB";
        return $"{bytes} B";
    }

    private Task<SqliteConnection> OpenReadAsync(CancellationToken token) =>
        SqlitePriority.OpenReadOnlyAsync(databasePath, token);

    private Task<SqliteConnection> OpenWriteAsync(CancellationToken token) =>
        SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token, foreground: false, busyTimeoutOverrideMs: 1200);
}
