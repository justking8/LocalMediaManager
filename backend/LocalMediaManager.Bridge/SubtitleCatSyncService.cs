using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public sealed record SubtitleSearchCandidateDto(
    string Id,
    string Title,
    string Code,
    string Language,
    string Source,
    string DetailUrl,
    string DownloadUrl,
    string FileName);

public sealed record SubtitleSearchResultDto(
    long MovieId,
    string MovieCode,
    IReadOnlyList<SubtitleSearchCandidateDto> Candidates,
    string? Notice);

public sealed record SubtitleDownloadCommand(
    string DownloadUrl,
    string? FileName = null,
    long? MediaFileId = null);

public sealed record SubtitleBatchCompletePreviewCommand(
    IReadOnlyList<long>? MovieIds = null,
    long? LibraryId = null);

public sealed record SubtitleBatchCompletePreviewDto(
    int EligibleCount,
    int SkippedHasSubtitleCount,
    int SkippedNoCodeCount,
    IReadOnlyList<string> SampleCodes);

public sealed record SubtitleBatchCompleteStartCommand(
    IReadOnlyList<long>? MovieIds = null,
    long? LibraryId = null);

public sealed record SubtitleBatchCompleteLaunchResultDto(
    long? TaskId,
    int TotalCount,
    string Message);

public sealed record MissingSubtitleMovieItemDto(
    long MovieId,
    string Code,
    string Title,
    long LibraryId,
    string LibraryName,
    string? IgnoreReason = null);

public sealed record MissingSubtitlesReportDto(
    int TotalMissing,
    string PreferredLanguage,
    IReadOnlyList<MissingSubtitleMovieItemDto> Items,
    bool Enabled = true,
    IReadOnlyList<MissingSubtitleMovieItemDto>? IgnoredItems = null,
    int TotalIgnored = 0);

public sealed record LocalSubtitleScanResultDto(
    int Moved,
    int Copied,
    int Skipped,
    int Failed,
    string Message);

/// <summary>
/// Searches and downloads subtitles from SubtitleCat for standard-code movies in the user's preferred language
/// (default Simplified Chinese zh-CN), saving directly into MediaStorage without overwriting existing subtitles.
/// Automatically skips movies with existing local subtitles or hardcoded subtitle indicators (-C / 中字 / 字幕 tag),
/// and enforces polite jitter, 429/503/Cloudflare backoff + graceful break, and 7-day no-result cooldown.
/// </summary>
public sealed class SubtitleCatSyncService(
    string databasePath,
    VideoSubtitleService subtitleService,
    MetadataProviderSettingsService providerSettings,
    TaskLogService taskLogs,
    MetadataHealthAnalysisService? healthService = null,
    DashboardSnapshotService? dashboards = null)
{
    public const string TaskTypeName = "SubtitleSync";
    private const string SubtitleCatOrigin = "https://www.subtitlecat.com";
    private const string NoResultCooldownSettingKey = "subtitles.noResultCooldown.v1";
    private const int MinPoliteDelayMs = 2500;
    private const int MaxPoliteDelayMs = 4500;
    private const int ConsecutiveRateLimitBreakThreshold = 3;
    private const int NoResultCooldownDays = 7;
    private const int MaxDownloadBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan ReportCacheMinRebuildInterval = TimeSpan.FromSeconds(60);

    private readonly object reportCacheGate = new();
    private long reportCacheStamp;
    private long reportCacheMainStamp;
    private DateTimeOffset reportCacheBuiltAt;
    private MissingSubtitlesReportDto? cachedFullReport;
    private Task<MissingSubtitlesReportDto>? inFlightFullReport;

    private static readonly Regex SearchLinkRegex = new(
        @"<a\s+[^>]*href\s*=\s*[""'](?<href>/?subs/[^""'#?]+\.html)[""'][^>]*>(?<text>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex GenericSrtLinkRegex = new(
        @"<a\s+[^>]*href\s*=\s*[""'](?<href>/?subs/[^""'#?]+\.srt)[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);

    private static readonly Regex StandardCodeRegex = new(
        @"(?<![A-Za-z0-9])(?:(FC2)[\-_ ]?(?:PPV[\-_ ]?)?(\d{5,7})|([A-Za-z]{2,6})[\-_ ]?(\d{2,6})|(\d{6})([\-_])(\d{2,3}))(?![0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly SemaphoreSlim batchGate = new(1, 1);
    private readonly SemaphoreSlim enqueueGate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, CancellationTokenSource> runningTasks = new();

    private async Task<long?> FindActiveTaskIdAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath)) return null;
        await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        await using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT Id
              FROM Tasks
             WHERE TaskType = $type
               AND Status IN ('Pending', 'Running', 'Preparing', 'Paused')
             ORDER BY Id DESC
             LIMIT 1
            """;
        cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
        object? raw = await cmd.ExecuteScalarAsync(token);
        return raw is null or DBNull ? null : Convert.ToInt64(raw);
    }

    public async Task RecoverInterruptedTasksAsync(CancellationToken token = default)
    {
        if (!File.Exists(databasePath)) return;
        try
        {
            await SqliteBusyRetry.ExecuteAsync(async ct =>
            {
                await using var conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct, foreground: false);
                if (!await SqlitePriority.TableExistsAsync(conn, "Tasks", ct)) return;
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    UPDATE Tasks
                       SET Status='Failed', Stage='Interrupted',
                           ResultSummary='服务重启导致上次字幕同步任务中断，请重新发起。',
                           ErrorMessage='服务重启中断字幕同步',
                           CompletedAt=$at, UpdatedAt=$at
                     WHERE TaskType=$type AND Status IN ('Pending','Running','Retrying')
                    """;
                cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
                cmd.Parameters.AddWithValueSafe("$at", DateTimeOffset.UtcNow.ToString("O"));
                await cmd.ExecuteNonQueryAsync(ct);
            }, token);
        }
        catch { }
    }

    public async Task<TaskMutationResult> CancelAsync(long taskId)
    {
        if (runningTasks.TryGetValue(taskId, out CancellationTokenSource? cts))
        {
            try { await cts.CancelAsync(); } catch { }
        }
        bool updated = false;
        await SqliteBusyRetry.ExecuteAsync(async ct =>
        {
            await using var conn = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct, foreground: true);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                UPDATE Tasks
                   SET CancellationRequested=1,
                       Status=CASE WHEN Status IN {TaskLifecycleCatalog.InFlightOrPausedStatusesSql} THEN 'Cancelled' ELSE Status END,
                       Stage=CASE WHEN Status IN {TaskLifecycleCatalog.InFlightOrPausedStatusesSql} THEN 'Cancelled' ELSE Stage END,
                       ResultSummary=CASE WHEN Status IN {TaskLifecycleCatalog.InFlightOrPausedStatusesSql} THEN '字幕同步已取消' ELSE ResultSummary END,
                       CompletedAt=CASE WHEN Status IN {TaskLifecycleCatalog.InFlightOrPausedStatusesSql} THEN $at ELSE CompletedAt END,
                       UpdatedAt=$at
                 WHERE Id=$id AND TaskType=$type
                """;
            cmd.Parameters.AddWithValueSafe("$id", taskId);
            cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
            cmd.Parameters.AddWithValueSafe("$at", DateTimeOffset.UtcNow.ToString("O"));
            updated = await cmd.ExecuteNonQueryAsync(ct) > 0;
        }, CancellationToken.None);
        return updated
            ? new(taskId, "Cancelled", "字幕同步任务已取消。")
            : new(taskId, "Cancelled", "字幕同步任务已停止。");
    }

    public async Task<SubtitleSearchResultDto> SearchMovieSubtitlesAsync(long movieId, CancellationToken token, string? customQuery = null)
    {
        MovieSubtitleLookupInfo info = await ReadMovieLookupInfoAsync(movieId, token);
        string lang = await ReadPreferredLanguageAsync(token);
        string langLabel = LanguageDisplayLabel(lang);
        string trimmedCustom = (customQuery ?? string.Empty).Trim();

        bool cinemaMode = info.IsCinemaMovie || (!info.IsStandard && !string.IsNullOrWhiteSpace(trimmedCustom));
        if (!info.IsStandard && !info.IsCinemaMovie) {
            return new(movieId, info.Code, [], "当前影片所在媒体库不支持在线字幕检索（仅标准影片库与院线电影库支持）。");
        }

        string effectiveQuery;
        bool strictCodeMatch;
        if (info.IsCinemaMovie) {
            effectiveQuery = !string.IsNullOrWhiteSpace(trimmedCustom)
                ? trimmedCustom
                : BuildCinemaSubtitleQuery(info.Title, info.OriginalTitle, info.ReleaseDate);
            if (string.IsNullOrWhiteSpace(effectiveQuery))
                return new(movieId, string.Empty, [], $"当前影片缺少片名，请先输入片名再搜索{langLabel}字幕。");
            strictCodeMatch = false;
        } else if (!string.IsNullOrWhiteSpace(trimmedCustom)) {
            string normalizedCustom = NormalizeStandardCode(trimmedCustom);
            effectiveQuery = !string.IsNullOrWhiteSpace(normalizedCustom) ? normalizedCustom : trimmedCustom;
            strictCodeMatch = !string.IsNullOrWhiteSpace(normalizedCustom);
        } else {
            string normalized = NormalizeStandardCode(info.Code);
            if (string.IsNullOrWhiteSpace(normalized)) {
                return new(movieId, info.Code, [], $"当前影片无有效标准番号，仅支持标准番号检索{langLabel}字幕。");
            }
            effectiveQuery = normalized;
            strictCodeMatch = true;
        }

        try {
            IReadOnlyList<SubtitleSearchCandidateDto> candidates = await SearchSubtitleCatAsync(effectiveQuery, lang, token, strictCodeMatch);
            string? notice = candidates.Count == 0
                ? $"未在 SubtitleCat 找到「{effectiveQuery}」的{langLabel}字幕{(cinemaMode ? "（可尝试切换英文原名或精简关键词后重新搜索）" : "")}。"
                : null;
            return new(movieId, effectiveQuery, candidates, notice);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception ex) {
            return new(movieId, effectiveQuery, [], $"检索 SubtitleCat 失败：{FormatFriendlyNetworkError(ex)}（请确认外网代理可用）");
        }
    }

    public async Task<VideoSubtitleListDto> DownloadCandidateAsync(long movieId, SubtitleDownloadCommand command, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(command.DownloadUrl))
            throw new ArgumentException("字幕下载地址不能为空。");
        if (!IsAllowedSubtitleCatUrl(command.DownloadUrl))
            throw new ArgumentException("仅允许从 SubtitleCat 官方域名下载字幕。");

        MovieSubtitleLookupInfo info = await ReadMovieLookupInfoAsync(movieId, token);
        string normalized = NormalizeStandardCode(info.Code);
        string lang = await ReadPreferredLanguageAsync(token);
        byte[] content = await FetchSubtitleBytesAsync(command.DownloadUrl, token);
        if (!LooksLikeValidSubtitleContent(content))
            throw new InvalidOperationException("下载到的内容不是有效的字幕文件（可能被来源限流或文件无效）。");

        string fallbackStem = !string.IsNullOrWhiteSpace(normalized)
            ? normalized
            : SanitizeSubtitleStem(info.Title, movieId);
        string fallbackName = $"{fallbackStem}.{lang}.srt";
        string fileName = NormalizeDownloadFileName(command.FileName, fallbackName);

        await using var stream = new MemoryStream(content, writable: false);
        VideoSubtitleListDto updated = await subtitleService.UploadManagedSubtitleAsync(movieId, command.MediaFileId, fileName, stream, content.Length, token);
        await MetadataHealthRules.ClearSubtitleNoResultAttemptsAsync(databasePath, movieId, CancellationToken.None);
        InvalidateSubtitleCaches();
        return updated;
    }

    public void InvalidateCache()
    {
        lock (reportCacheGate) {
            cachedFullReport = null;
            reportCacheStamp = 0;
            reportCacheMainStamp = 0;
            reportCacheBuiltAt = DateTimeOffset.MinValue;
        }
    }

    public async Task<MissingSubtitlesReportDto> ReadMissingSubtitlesReportAsync(
        CancellationToken token,
        int limit = 0,
        bool forceRefresh = false)
    {
        MissingSubtitlesReportDto full = await GetOrBuildFullMissingSubtitlesReportAsync(token, forceRefresh);
        return ProjectMissingSubtitlesReport(full, limit);
    }

    public async Task<MissingSubtitlesReportDto?> ReadMissingSubtitlesReportFastAsync(
        CancellationToken token,
        int limit = 0,
        int maxWaitMs = 3500,
        bool forceRefresh = false)
    {
        MissingSubtitlesReportDto? stale;
        Task<MissingSubtitlesReportDto> task = AcquireFullReportTask(forceRefresh, out stale, out MissingSubtitlesReportDto? immediateHit);
        if (immediateHit is not null)
            return ProjectMissingSubtitlesReport(immediateHit, limit);

        if (maxWaitMs <= 0)
            return stale is not null ? ProjectMissingSubtitlesReport(stale, limit) : null;

        try {
            MissingSubtitlesReportDto completed = await task.WaitAsync(TimeSpan.FromMilliseconds(maxWaitMs), token);
            return ProjectMissingSubtitlesReport(completed, limit);
        } catch (TimeoutException) {
            return stale is not null ? ProjectMissingSubtitlesReport(stale, limit) : null;
        }
    }

    private Task<MissingSubtitlesReportDto> GetOrBuildFullMissingSubtitlesReportAsync(CancellationToken token, bool forceRefresh)
    {
        Task<MissingSubtitlesReportDto> task = AcquireFullReportTask(forceRefresh, out _, out MissingSubtitlesReportDto? immediateHit);
        return immediateHit is not null ? Task.FromResult(immediateHit) : task.WaitAsync(token);
    }

    private Task<MissingSubtitlesReportDto> AcquireFullReportTask(
        bool forceRefresh,
        out MissingSubtitlesReportDto? staleSnapshot,
        out MissingSubtitlesReportDto? immediateHit)
    {
        long stamp = SqlitePriority.ComputeDatabaseTicksStamp(databasePath);
        long mainStamp = ReadDatabaseMainStamp(databasePath);
        lock (reportCacheGate) {
            staleSnapshot = cachedFullReport;
            if (!forceRefresh && cachedFullReport is not null) {
                if (reportCacheStamp == stamp) {
                    immediateHit = cachedFullReport;
                    return Task.FromResult(cachedFullReport);
                }
                if (reportCacheMainStamp == mainStamp && DateTimeOffset.UtcNow - reportCacheBuiltAt < ReportCacheMinRebuildInterval) {
                    immediateHit = cachedFullReport;
                    return Task.FromResult(cachedFullReport);
                }
            }
            immediateHit = null;
            if (inFlightFullReport is not null)
                return inFlightFullReport;

            var tcs = new TaskCompletionSource<MissingSubtitlesReportDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            inFlightFullReport = tcs.Task;
            _ = PopulateFullMissingSubtitlesReportAsync(stamp, mainStamp, tcs);
            return tcs.Task;
        }
    }

    private async Task PopulateFullMissingSubtitlesReportAsync(
        long stamp,
        long mainStamp,
        TaskCompletionSource<MissingSubtitlesReportDto> completion)
    {
        try {
            MissingSubtitlesReportDto built = await BuildFullMissingSubtitlesReportAsync(CancellationToken.None);
            lock (reportCacheGate) {
                cachedFullReport = built;
                reportCacheStamp = stamp;
                reportCacheMainStamp = mainStamp;
                reportCacheBuiltAt = DateTimeOffset.UtcNow;
                if (ReferenceEquals(inFlightFullReport, completion.Task))
                    inFlightFullReport = null;
            }
            completion.TrySetResult(built);
        } catch (Exception ex) {
            lock (reportCacheGate) {
                if (ReferenceEquals(inFlightFullReport, completion.Task))
                    inFlightFullReport = null;
            }
            completion.TrySetException(ex);
        }
    }

    private async Task<MissingSubtitlesReportDto> BuildFullMissingSubtitlesReportAsync(CancellationToken token)
    {
        string lang = await ReadPreferredLanguageAsync(token);
        bool enabled = true;
        if (File.Exists(databasePath)) {
            await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            IReadOnlyList<string> enabledFields = await MetadataHealthRules.ReadEnabledFieldsAsync(db, token);
            enabled = MetadataHealthRules.IsSubtitleCheckEnabled(enabledFields);
        }
        if (!enabled)
            return new(0, lang, [], Enabled: false, IgnoredItems: [], TotalIgnored: 0);

        BatchTargetSnapshot targets = await CollectBatchTargetsAsync(null, null, respectCooldown: false, excludeIgnored: true, token);
        var items = targets.Eligible
            .Select(x => new MissingSubtitleMovieItemDto(x.MovieId, x.Code, x.Title, x.LibraryId, x.LibraryName))
            .ToArray();
        var ignoredItems = targets.Ignored
            .Select(x => new MissingSubtitleMovieItemDto(x.MovieId, x.Code, x.Title, x.LibraryId, x.LibraryName, x.IgnoreReason))
            .ToArray();
        return new(targets.Eligible.Count, lang, items, Enabled: true, IgnoredItems: ignoredItems, TotalIgnored: targets.Ignored.Count);
    }

    private static MissingSubtitlesReportDto ProjectMissingSubtitlesReport(MissingSubtitlesReportDto full, int limit)
    {
        int safeLimit = limit <= 0 ? int.MaxValue : Math.Clamp(limit, 1, 100_000);
        if (full.Items.Count <= safeLimit && (full.IgnoredItems?.Count ?? 0) <= safeLimit)
            return full;
        return full with {
            Items = full.Items.Take(safeLimit).ToArray(),
            IgnoredItems = (full.IgnoredItems ?? []).Take(safeLimit).ToArray(),
        };
    }

    private static long ReadDatabaseMainStamp(string path)
    {
        try { return File.GetLastWriteTimeUtc(path).Ticks; }
        catch { return 0; }
    }

    private void InvalidateSubtitleCaches()
    {
        InvalidateCache();
        LibraryCacheVersion.BumpMetadata(databasePath);
        healthService?.Invalidate();
        dashboards?.Invalidate();
    }

    public async Task<LocalSubtitleScanResultDto> ScanLocalSubtitlesAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath))
            return new(0, 0, 0, 0, "数据库未就绪。");
        var libIds = new List<long>();
        await using (SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token)) {
            await using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = "SELECT Id FROM Libraries WHERE IsEnabled=1 AND LOWER(COALESCE(StorageType,'local'))='local'";
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) libIds.Add(reader.GetInt64(0));
        }
        if (libIds.Count == 0)
            return new(0, 0, 0, 0, "没有启用的本地媒体库。");

        SubtitleAutoManageSummary summary = await subtitleService.AutoManageSidecarSubtitlesForLibrariesAsync(libIds, token);
        InvalidateSubtitleCaches();
        string msg = summary.Moved + summary.Copied > 0
            ? $"本地字幕扫描完成：移入软件目录 {summary.Moved} 条，复制托管 {summary.Copied} 条，原地识别/跳过 {summary.Skipped} 条。"
            : $"本地字幕扫描完成：已原地识别并保留原目录外挂字幕（共 {summary.Skipped} 条；如需移入软件目录可在媒体库编辑中开启「移动外挂字幕到软件目录」）。";
        return new(summary.Moved, summary.Copied, summary.Skipped, summary.Failed, msg);
    }

    public async Task TriggerPostScanSubtitleSyncIfEnabledAsync(IReadOnlyCollection<long> libraryIds, CancellationToken token)
    {
        if (libraryIds.Count == 0 || !File.Exists(databasePath)) return;
        bool enabled = await ReadAutoDownloadAfterScanAsync(token);
        if (!enabled) return;

        await enqueueGate.WaitAsync(token);
        try {
            // Deduplicate: never stack duplicate SubtitleSync tasks while one is already queued or running.
            if (await FindActiveTaskIdAsync(token) is not null)
                return;

            var allEligible = new List<EligibleMovieRow>();
            var seen = new HashSet<long>();
            foreach (long libId in libraryIds.Where(id => id > 0).Distinct()) {
                BatchTargetSnapshot targets = await CollectBatchTargetsAsync(null, libId, respectCooldown: true, excludeIgnored: true, token);
                foreach (EligibleMovieRow row in targets.Eligible) {
                    if (seen.Add(row.MovieId)) allEligible.Add(row);
                }
            }
            if (allEligible.Count == 0) return;

            string lang = await ReadPreferredLanguageAsync(token);
            long taskId = await CreateTaskAsync("PostScan", allEligible.Count, lang, token);
            _ = Task.Run(() => RunBatchWorkerAsync(taskId, allEligible, "PostScan", lang), CancellationToken.None);
        } finally {
            enqueueGate.Release();
        }
    }

    public async Task<SubtitleBatchCompletePreviewDto> PreviewBatchAsync(SubtitleBatchCompletePreviewCommand command, CancellationToken token)
    {
        bool explicitSelection = command.MovieIds is { Count: > 0 };
        BatchTargetSnapshot targets = await CollectBatchTargetsAsync(command.MovieIds, command.LibraryId, respectCooldown: false, excludeIgnored: !explicitSelection, token);
        return new(
            EligibleCount: targets.Eligible.Count,
            SkippedHasSubtitleCount: targets.SkippedHasSubtitle,
            SkippedNoCodeCount: targets.SkippedNoCode,
            SampleCodes: targets.Eligible.Take(12).Select(x => x.Code).ToArray());
    }

    public async Task<SubtitleBatchCompleteLaunchResultDto> StartBatchAsync(SubtitleBatchCompleteStartCommand command, CancellationToken token)
    {
        await enqueueGate.WaitAsync(token);
        try {
            if (await FindActiveTaskIdAsync(token) is { } activeId) {
                return new(activeId, 0, $"已有字幕补全任务正在排队或运行（任务 #{activeId}），无需重复创建。");
            }

            string lang = await ReadPreferredLanguageAsync(token);
            string langLabel = LanguageDisplayLabel(lang);
            bool explicitSelection = command.MovieIds is { Count: > 0 };
            BatchTargetSnapshot targets = await CollectBatchTargetsAsync(command.MovieIds, command.LibraryId, respectCooldown: false, excludeIgnored: !explicitSelection, token);
            if (targets.Eligible.Count == 0) {
                return new(null, 0, $"没有需要补全{langLabel}字幕的标准番号影片（均已有字幕、自带字幕、已忽略或无标准番号）。");
            }
            long taskId = await CreateTaskAsync("Manual", targets.Eligible.Count, lang, token);
            List<EligibleMovieRow> snapshot = targets.Eligible;
            _ = Task.Run(() => RunBatchWorkerAsync(taskId, snapshot, "Manual", lang), CancellationToken.None);
            return new(taskId, snapshot.Count, $"已创建{langLabel}字幕补全任务（共 {snapshot.Count} 部标准番号影片）。");
        } finally {
            enqueueGate.Release();
        }
    }

    public async Task<long?> ExecuteScheduledAsync(AutomationPlan plan, AutomationSchedule schedule, CancellationToken token)
    {
        if (!plan.PlanKey.Equals(AutomationSchedulerCore.SubtitleAutoSyncPlanKey, StringComparison.OrdinalIgnoreCase)
            || !schedule.TaskType.Equals(TaskTypeName, StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidOperationException("标准番号字幕自动同步处理器绑定错误。");
        }

        string lang;
        List<EligibleMovieRow> scheduledTargets;
        long taskId;
        await enqueueGate.WaitAsync(token);
        try {
            if (await FindActiveTaskIdAsync(token) is { } activeId)
                return activeId;

            lang = await ReadPreferredLanguageAsync(token);
            string langLabel = LanguageDisplayLabel(lang);
            // No artificial 80-movie cap: process all remaining eligible movies slowly with jitter + backoff + 7-day cooldown
            BatchTargetSnapshot targets = await CollectBatchTargetsAsync(null, null, respectCooldown: true, excludeIgnored: true, token);
            if (targets.Eligible.Count == 0) {
                long emptyTaskId = await CreateTaskAsync("Scheduled", 0, lang, token);
                await CompleteTaskAsync(emptyTaskId, "Completed", $"全部标准番号影片均已有字幕或处于冷却期，无需补全{langLabel}字幕。", null, 0, token);
                return emptyTaskId;
            }

            scheduledTargets = targets.Eligible;
            taskId = await CreateTaskAsync("Scheduled", scheduledTargets.Count, lang, token);
        } finally {
            enqueueGate.Release();
        }

        await RunBatchWorkerAsync(taskId, scheduledTargets, "Scheduled", lang, token);
        return taskId;
    }

    private async Task RunBatchWorkerAsync(long taskId, List<EligibleMovieRow> targets, string trigger, string lang, CancellationToken token = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        runningTasks[taskId] = linkedCts;
        CancellationToken effectiveToken = linkedCts.Token;
        bool gateAcquired = false;
        int downloaded = 0;
        int notFound = 0;
        int failed = 0;
        int processed = 0;
        int consecutiveRateLimits = 0;
        bool pausedByRateLimit = false;
        string langLabel = LanguageDisplayLabel(lang);
        Dictionary<string, long> cooldownMap = new(StringComparer.OrdinalIgnoreCase);
        bool cooldownDirty = false;
        try {
            await batchGate.WaitAsync(effectiveToken);
            gateAcquired = true;
            cooldownMap = await ReadNoResultCooldownMapAsync(effectiveToken);
            string triggerLabel = trigger switch { "Scheduled" => "定时计划", "PostScan" => "扫描后自动补全", _ => "手动批量" };
            await taskLogs.WriteAsync(taskId, "Info", $"开始执行标准番号{langLabel}字幕同步（触发：{triggerLabel}，待处理 {targets.Count} 部，慢速随机间隔防风控）。", effectiveToken);

            for (int i = 0; i < targets.Count; i++) {
                effectiveToken.ThrowIfCancellationRequested();
                EligibleMovieRow row = targets[i];
                try {
                    VideoSubtitleListDto current = await subtitleService.ListAsync(row.MovieId, null, effectiveToken);
                    if (current.Items.Count > 0 || current.IsFilenameHardcoded) {
                        processed++;
                        await UpdateTaskProgressAsync(taskId, processed, $"已跳过 {row.Code}（已有字幕或自带字幕）", effectiveToken);
                        continue;
                    }

                    IReadOnlyList<SubtitleSearchCandidateDto> candidates = await SearchSubtitleCatAsync(row.Code, lang, effectiveToken);
                    consecutiveRateLimits = 0;

                    if (candidates.Count == 0) {
                        notFound++;
                        cooldownMap[$"{row.MovieId}:{lang}"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        cooldownDirty = true;
                        await MetadataHealthRules.RecordNoResultAttemptAsync(databasePath, row.MovieId, "subtitle", CancellationToken.None);
                        await taskLogs.WriteAsync(taskId, "Info", $"{row.Code}：未找到{langLabel}字幕（已记入 7 天自动冷却与无结果记录）。", effectiveToken);
                    } else {
                        SubtitleSearchCandidateDto best = candidates[0];
                        byte[] bytes = await FetchSubtitleBytesAsync(best.DownloadUrl, effectiveToken);
                        if (!LooksLikeValidSubtitleContent(bytes)) {
                            consecutiveRateLimits++;
                            failed++;
                            await taskLogs.WriteAsync(taskId, "Warning", $"{row.Code}：返回内容疑似限流或非有效字幕，已跳过。", effectiveToken);
                        } else {
                            await using var ms = new MemoryStream(bytes, writable: false);
                            string fileName = NormalizeDownloadFileName(best.FileName, $"{row.Code}.{lang}.srt");
                            await subtitleService.UploadManagedSubtitleAsync(row.MovieId, null, fileName, ms, bytes.Length, effectiveToken);
                            cooldownMap.Remove($"{row.MovieId}:{lang}");
                            cooldownDirty = true;
                            await MetadataHealthRules.ClearSubtitleNoResultAttemptsAsync(databasePath, row.MovieId, CancellationToken.None);
                            downloaded++;
                            await taskLogs.WriteAsync(taskId, "Info", $"{row.Code}：已下载并托管{langLabel}字幕（{fileName}）。", effectiveToken);
                        }
                    }
                } catch (OperationCanceledException) {
                    throw;
                } catch (RateLimitPauseException rlEx) {
                    consecutiveRateLimits++;
                    failed++;
                    await taskLogs.WriteAsync(taskId, "Warning", $"{row.Code}：触发来源限流/风控（{rlEx.Message}，连续第 {consecutiveRateLimits} 次）。", effectiveToken);
                    if (consecutiveRateLimits >= ConsecutiveRateLimitBreakThreshold) {
                        pausedByRateLimit = true;
                        await taskLogs.WriteAsync(taskId, "Warning", $"连续 {consecutiveRateLimits} 次遇到来源限流/风控，已暂停本轮以保护 IP；下次自动从剩余 {targets.Count - processed - 1} 部未补影片继续。", effectiveToken);
                        break;
                    }
                    int backoffSeconds = consecutiveRateLimits == 1 ? 30 : 90;
                    await taskLogs.WriteAsync(taskId, "Info", $"防风控退避等待 {backoffSeconds} 秒后继续…", effectiveToken);
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), effectiveToken);
                } catch (Exception ex) {
                    failed++;
                    await taskLogs.WriteAsync(taskId, "Warning", $"{row.Code}：字幕获取失败（{FormatFriendlyNetworkError(ex)}）。", effectiveToken);
                }

                processed++;
                await UpdateTaskProgressAsync(taskId, processed, $"已处理 {processed}/{targets.Count}（成功 {downloaded}）", effectiveToken);
                if (i + 1 < targets.Count) {
                    int jitterMs = Random.Shared.Next(MinPoliteDelayMs, MaxPoliteDelayMs + 1);
                    await Task.Delay(jitterMs, effectiveToken);
                }
            }

            if (cooldownDirty) await SaveNoResultCooldownMapAsync(cooldownMap, effectiveToken);
            if (downloaded > 0 || notFound > 0) InvalidateSubtitleCaches();

            string summary = pausedByRateLimit
                ? $"{langLabel}字幕同步因来源限流已温和暂停：已完成 {processed}/{targets.Count}，成功 {downloaded} 部，未找到 {notFound} 部，剩余影片将在下次自动续跑。"
                : $"{langLabel}字幕同步完成：成功下载 {downloaded} 部，未找到 {notFound} 部，失败 {failed} 部（共 {targets.Count} 部）。";
            string finalStatus = pausedByRateLimit || (failed > 0 && downloaded == 0 && notFound == 0) ? "CompletedWithWarnings" : "Completed";
            await CompleteTaskAsync(taskId, finalStatus, summary, null, processed, effectiveToken);
        } catch (OperationCanceledException) {
            if (cooldownDirty) await SaveNoResultCooldownMapAsync(cooldownMap, CancellationToken.None);
            await CompleteTaskAsync(taskId, "Cancelled", $"字幕同步已取消（已完成 {processed}/{targets.Count}，成功 {downloaded}）。", null, processed, CancellationToken.None);
        } catch (Exception ex) {
            if (cooldownDirty) await SaveNoResultCooldownMapAsync(cooldownMap, CancellationToken.None);
            await taskLogs.WriteAsync(taskId, "Error", $"字幕同步任务异常终止：{ex.Message}", CancellationToken.None);
            await CompleteTaskAsync(taskId, "Failed", $"字幕同步失败：{ex.Message}", ex.Message, processed, CancellationToken.None);
        } finally {
            runningTasks.TryRemove(taskId, out _);
            if (gateAcquired) batchGate.Release();
        }
    }

    private sealed class RateLimitPauseException(string message) : Exception(message);

    private async Task<IReadOnlyList<SubtitleSearchCandidateDto>> SearchSubtitleCatAsync(string query, string lang, CancellationToken token, bool strictCodeMatch = true)
    {
        ProviderNetworkSettingsDto network = await ResolveNetworkAsync(token);
        string searchUrl = $"{SubtitleCatOrigin}/index.php?search={Uri.EscapeDataString(query)}";
        string searchHtml = await GetHtmlWithRetryAsync(network, searchUrl, token);
        IReadOnlyList<(string DetailUrl, string Title)> detailMatches = strictCodeMatch
            ? ParseSearchResultsHtml(searchHtml, query)
            : ParseCinemaSearchResultsHtml(searchHtml, query);
        if (detailMatches.Count == 0) return [];

        var results = new List<SubtitleSearchCandidateDto>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string detailUrl, string title) in detailMatches.Take(strictCodeMatch ? 3 : 5)) {
            token.ThrowIfCancellationRequested();
            try {
                string detailHtml = await GetHtmlWithRetryAsync(network, detailUrl, token);
                IReadOnlyList<SubtitleSearchCandidateDto> found = ParseDetailLanguageLinksHtml(detailHtml, detailUrl, title, query, lang);
                foreach (SubtitleSearchCandidateDto item in found) {
                    if (seenUrls.Add(item.DownloadUrl))
                        results.Add(item);
                }
            } catch (OperationCanceledException) {
                throw;
            } catch (RateLimitPauseException) {
                throw;
            } catch {
                // Skip individual detail fetch failures and continue other candidates
            }
        }
        return results;
    }

    internal static IReadOnlyList<(string DetailUrl, string Title)> ParseCinemaSearchResultsHtml(string html, string query)
    {
        if (string.IsNullOrWhiteSpace(html) || string.IsNullOrWhiteSpace(query)) return [];
        string[] queryTokens = Regex.Matches(query, @"[\p{IsCJKUnifiedIdeographs}]{2,}|[A-Za-z0-9]{2,}")
            .Select(m => m.Value.ToLowerInvariant())
            .Where(t => t is not ("the" or "and" or "for" or "with" or "from" or "movie" or "film" or "1080p" or "2160p" or "720p"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var scored = new List<(string DetailUrl, string Title, int Score)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SearchLinkRegex.Matches(html)) {
            string href = m.Groups["href"].Value.Trim();
            string rawTitle = WebUtility.HtmlDecode(HtmlTagRegex.Replace(m.Groups["text"].Value, " ")).Trim();
            if (string.IsNullOrWhiteSpace(href)) continue;

            string probeText = $"{rawTitle} {Path.GetFileNameWithoutExtension(href)}".ToLowerInvariant();
            int score = 0;
            if (queryTokens.Length == 0) {
                score = 1;
            } else {
                foreach (string tok in queryTokens) {
                    if (probeText.Contains(tok, StringComparison.OrdinalIgnoreCase)) score++;
                }
                if (score == 0) continue;
            }

            string fullUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : $"{SubtitleCatOrigin}/{(href.StartsWith('/') ? href[1..] : href)}";
            if (seen.Add(fullUrl))
                scored.Add((fullUrl, string.IsNullOrWhiteSpace(rawTitle) ? query : rawTitle, score));
        }
        return scored
            .OrderByDescending(x => x.Score)
            .Take(8)
            .Select(x => (x.DetailUrl, x.Title))
            .ToList();
    }

    internal static IReadOnlyList<(string DetailUrl, string Title)> ParseSearchResultsHtml(string html, string normalizedCode)
    {
        if (string.IsNullOrWhiteSpace(html) || string.IsNullOrWhiteSpace(normalizedCode)) return [];
        string targetKey = NormalizeCodeCompareKey(normalizedCode);
        if (string.IsNullOrWhiteSpace(targetKey)) return [];

        var matches = new List<(string DetailUrl, string Title)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in SearchLinkRegex.Matches(html)) {
            string href = m.Groups["href"].Value.Trim();
            string rawTitle = WebUtility.HtmlDecode(HtmlTagRegex.Replace(m.Groups["text"].Value, " ")).Trim();
            if (string.IsNullOrWhiteSpace(href)) continue;

            string probeText = $"{rawTitle} {Path.GetFileNameWithoutExtension(href)}";
            if (!MatchesCodeStrictly(probeText, normalizedCode, targetKey)) continue;

            string fullUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : $"{SubtitleCatOrigin}/{(href.StartsWith('/') ? href[1..] : href)}";
            if (seen.Add(fullUrl))
                matches.Add((fullUrl, string.IsNullOrWhiteSpace(rawTitle) ? normalizedCode : rawTitle));
        }
        return matches;
    }

    internal static IReadOnlyList<SubtitleSearchCandidateDto> ParseDetailSimplifiedChineseLinksHtml(
        string html,
        string detailUrl,
        string title,
        string normalizedCode) =>
        ParseDetailLanguageLinksHtml(html, detailUrl, title, normalizedCode, "zh-CN");

    internal static IReadOnlyList<SubtitleSearchCandidateDto> ParseDetailLanguageLinksHtml(
        string html,
        string detailUrl,
        string title,
        string normalizedCode,
        string lang)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];
        string normalizedLang = NormalizeLanguageCode(lang);
        string langLabel = LanguageDisplayLabel(normalizedLang);
        string[] tokens = normalizedLang switch {
            "zh-TW" => ["zh-TW", "zh_TW", "zh-Hant", "cht"],
            "ja" => ["-ja.srt", "_ja.srt", "-jp.srt", "_jp.srt", "download_ja"],
            "en" => ["-en.srt", "_en.srt", "download_en"],
            _ => ["zh-CN", "zh_CN", "zh-Hans", "chs"],
        };

        var list = new List<SubtitleSearchCandidateDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddHref(string rawHref)
        {
            string href = WebUtility.HtmlDecode(rawHref).Trim();
            if (string.IsNullOrWhiteSpace(href) || !href.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)) return;
            string fullUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? href
                : $"{SubtitleCatOrigin}/{(href.StartsWith('/') ? href[1..] : href)}";
            if (!IsAllowedSubtitleCatUrl(fullUrl) || !seen.Add(fullUrl)) return;

            string fileName = NormalizeDownloadFileName(Path.GetFileName(new Uri(fullUrl).LocalPath), $"{normalizedCode}.{normalizedLang}.srt");
            list.Add(new(
                Id: Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(fullUrl)))[..12].ToLowerInvariant(),
                Title: string.IsNullOrWhiteSpace(title) ? fileName : title,
                Code: normalizedCode,
                Language: langLabel,
                Source: "SubtitleCat",
                DetailUrl: detailUrl,
                DownloadUrl: fullUrl,
                FileName: fileName));
        }

        string idPattern = $@"<a\s+[^>]*id\s*=\s*[""']download_{Regex.Escape(normalizedLang)}[""'][^>]*href\s*=\s*[""'](?<href>[^""']+)[""'][^>]*>";
        foreach (Match m in Regex.Matches(html, idPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline))
            TryAddHref(m.Groups["href"].Value);

        string hrefBeforeIdPattern = $@"<a\s+[^>]*href\s*=\s*[""'](?<href>[^""']+)[""'][^>]*id\s*=\s*[""']download_{Regex.Escape(normalizedLang)}[""'][^>]*>";
        foreach (Match m in Regex.Matches(html, hrefBeforeIdPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline))
            TryAddHref(m.Groups["href"].Value);

        foreach (Match m in GenericSrtLinkRegex.Matches(html)) {
            string href = m.Groups["href"].Value;
            if (tokens.Any(t => href.Contains(t, StringComparison.OrdinalIgnoreCase)))
                TryAddHref(href);
        }

        return list;
    }

    internal static bool HasHardcodedSubtitleIndicator(string? fileName, string? parentFolderName = null) =>
        FilenameSuffixTagService.HasFileLevelSubtitleIndicator(fileName, parentFolderName);

    internal static bool MatchesCodeStrictly(string text, string normalizedCode, string targetKey)
    {
        string extracted = NormalizeStandardCode(text);
        if (!string.IsNullOrWhiteSpace(extracted)
            && string.Equals(NormalizeCodeCompareKey(extracted), targetKey, StringComparison.OrdinalIgnoreCase)) {
            return true;
        }
        string escaped = Regex.Escape(normalizedCode).Replace(@"\-", @"[\-_ ]?");
        return Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){escaped}(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static bool LooksLikeValidSubtitleContent(byte[] bytes)
    {
        if (bytes.Length < 16 || bytes.Length > MaxDownloadBytes) return false;
        string head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        string trimmed = head.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            return false;
        return head.Contains("-->", StringComparison.Ordinal)
            || head.Contains("[Script Info]", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsAllowedSubtitleCatUrl(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        return string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(uri.Host, "www.subtitlecat.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(uri.Host, "subtitlecat.com", StringComparison.OrdinalIgnoreCase));
    }

    internal static string NormalizeLanguageCode(string? raw) => (raw ?? "zh-CN").Trim() switch {
        "zh-TW" or "zh-Hant" => "zh-TW",
        "ja" or "jp" => "ja",
        "en" => "en",
        _ => "zh-CN",
    };

    internal static string LanguageDisplayLabel(string? raw) => NormalizeLanguageCode(raw) switch {
        "zh-TW" => "繁体中文",
        "ja" => "日文",
        "en" => "英文",
        _ => "简体中文",
    };

    private async Task<ProviderNetworkSettingsDto> ResolveNetworkAsync(CancellationToken token)
    {
        try {
            ProviderNetworkSettingsDto net = await providerSettings.ReadNetworkAsync();
            return ProviderHttpClients.ForEndpoint(SubtitleCatOrigin, net);
        } catch {
            return ProviderNetworkSettingsDto.Default;
        }
    }

    internal static bool IsTransientNetworkError(Exception ex, CancellationToken callerToken)
    {
        if (ex is OperationCanceledException)
            return !callerToken.IsCancellationRequested;
        if (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
            return true;
        return ex.InnerException is not null && IsTransientNetworkError(ex.InnerException, callerToken);
    }

    internal static string FormatFriendlyNetworkError(Exception ex)
    {
        Exception root = ex;
        while (root.InnerException is not null) root = root.InnerException;
        string msg = ex.Message;
        string rootMsg = root.Message;
        if (msg.Contains("SSL connection could not be established", StringComparison.OrdinalIgnoreCase)
            || root is System.Security.Authentication.AuthenticationException) {
            return string.Equals(msg, rootMsg, StringComparison.Ordinal)
                ? "TLS 握手失败（代理节点抖动或网络瞬断）"
                : $"TLS 握手失败（代理节点抖动或网络瞬断：{rootMsg}）";
        }
        if (ex is TaskCanceledException)
            return "请求超时（代理节点响应过慢或网络不稳定）";
        return string.Equals(msg, rootMsg, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(rootMsg)
            ? msg
            : $"{msg}（{rootMsg}）";
    }

    private static async Task<string> GetHtmlWithRetryAsync(ProviderNetworkSettingsDto network, string url, CancellationToken token)
    {
        int[] retryDelaysMs = [1500, 3500];
        for (int attempt = 0; ; attempt++) {
            try {
                using HttpClient client = ProviderHttpClients.Create(25, network);
                return await GetHtmlAsync(client, url, token);
            } catch (RateLimitPauseException) {
                throw;
            } catch (Exception ex) when (attempt < retryDelaysMs.Length && IsTransientNetworkError(ex, token)) {
                await Task.Delay(retryDelaysMs[attempt], token);
            }
        }
    }

    private static async Task<string> GetHtmlAsync(HttpClient client, string url, CancellationToken token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
        int code = (int)resp.StatusCode;
        if (code is 429 or 503 or 403)
            throw new RateLimitPauseException($"HTTP {code}");
        resp.EnsureSuccessStatusCode();
        string html = await resp.Content.ReadAsStringAsync(token);
        if (html.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase)
            || html.Contains("Just a moment...", StringComparison.OrdinalIgnoreCase))
            throw new RateLimitPauseException("Cloudflare 人机拦截");
        return html;
    }

    private async Task<byte[]> FetchSubtitleBytesAsync(string url, CancellationToken token)
    {
        ProviderNetworkSettingsDto network = await ResolveNetworkAsync(token);
        int[] retryDelaysMs = [1500, 3500];
        for (int attempt = 0; ; attempt++) {
            try {
                using HttpClient client = ProviderHttpClients.Create(25, network);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
                req.Headers.TryAddWithoutValidation("Referer", SubtitleCatOrigin + "/");
                using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
                int code = (int)resp.StatusCode;
                if (code is 429 or 503 or 403)
                    throw new RateLimitPauseException($"HTTP {code}");
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength is > MaxDownloadBytes)
                    throw new InvalidOperationException("字幕文件体积超过 10 MB 限制。");
                return await resp.Content.ReadAsByteArrayAsync(token);
            } catch (RateLimitPauseException) {
                throw;
            } catch (Exception ex) when (attempt < retryDelaysMs.Length && IsTransientNetworkError(ex, token)) {
                await Task.Delay(retryDelaysMs[attempt], token);
            }
        }
    }

    private sealed record EligibleMovieRow(long MovieId, string Code, string Title, long LibraryId, string LibraryName, string? IgnoreReason = null);

    private sealed record BatchTargetSnapshot(
        List<EligibleMovieRow> Eligible,
        int SkippedHasSubtitle,
        int SkippedNoCode,
        List<EligibleMovieRow> Ignored);

    private async Task<BatchTargetSnapshot> CollectBatchTargetsAsync(
        IReadOnlyList<long>? movieIds,
        long? libraryId,
        bool respectCooldown,
        bool excludeIgnored,
        CancellationToken token)
    {
        var eligible = new List<EligibleMovieRow>();
        var ignored = new List<EligibleMovieRow>();
        int skippedHasSub = 0;
        int skippedNoCode = 0;
        if (!File.Exists(databasePath)) return new(eligible, 0, 0, ignored);

        string lang = await ReadPreferredLanguageAsync(token);
        Dictionary<string, long> cooldownMap = respectCooldown
            ? await ReadNoResultCooldownMapAsync(token)
            : [];
        long cooldownCutoff = DateTimeOffset.UtcNow.AddDays(-NoResultCooldownDays).ToUnixTimeSeconds();

        HashSet<long> hardcodedIds;
        HashSet<long> manualIgnoredSubIds;
        HashSet<long> autoSuppressedSubIds;
        var libraryRootFolders = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var candidates = new List<(long MovieId, string Code, string Title, long LibraryId, string LibraryName, bool HasSubTag, bool HasHardcodedFile, bool HasCloudSub, string[] VideoPaths)>();
        await using (SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token)) {
            hardcodedIds = await MetadataHealthRules.ReadHardcodedSubtitleMovieIdsAsync(db, token);
            manualIgnoredSubIds = await MetadataHealthRules.ReadManualIgnoredSubtitleMovieIdsAsync(db, token);
            bool hideRepeatedNoResult = await MetadataHealthRules.ReadHideRepeatedNoResultAsync(db, token);
            autoSuppressedSubIds = hideRepeatedNoResult
                ? await MetadataHealthRules.ReadAutoSuppressedSubtitleMovieIdsAsync(db, token)
                : [];
            if (await SqlitePriority.TableExistsAsync(db, "LibraryFolders", token)) {
                await using SqliteCommand lfCmd = db.CreateCommand();
                lfCmd.CommandText = "SELECT FolderPath FROM LibraryFolders WHERE COALESCE(IsEnabled, 1) = 1 AND trim(COALESCE(FolderPath, '')) <> ''";
                await using SqliteDataReader lfReader = await lfCmd.ExecuteReaderAsync(token);
                while (await lfReader.ReadAsync(token)) {
                    string fp = lfReader.GetString(0).Trim();
                    if (!string.IsNullOrEmpty(fp)) libraryRootFolders.Add(fp);
                }
            }
            bool hasIsFolder = await SqlitePriority.ColumnExistsAsync(db, "Libraries", "IsFolder", token);
            bool hasIsPublicSpace = await SqlitePriority.ColumnExistsAsync(db, "Libraries", "IsPublicSpace", token);
            bool hasIsTmdbMovie = await SqlitePriority.ColumnExistsAsync(db, "Libraries", "IsTmdbMovie", token);
            bool hasCloudSubTable = await SqlitePriority.TableExistsAsync(db, "CloudSubtitleFiles", token);
            string cloudSubExpr = hasCloudSubTable
                ? "EXISTS(SELECT 1 FROM CloudSubtitleFiles csf WHERE csf.MovieId = m.Id)"
                : "0";
            string isFolderCond = hasIsFolder ? "COALESCE(l.IsFolder, 0) = 0" : "1=1";
            var where = new List<string> {
                "COALESCE(l.IsEnabled, 1) = 1",
                "COALESCE(l.LibraryType, 'Standard') = 'Standard'",
                isFolderCond,
                "mf.MediaType = 'Video'",
                "COALESCE(mf.ExistsState, 'Present') = 'Present'",
            };
            if (hasIsPublicSpace) where.Add("COALESCE(l.IsPublicSpace, 0) = 0");
            if (hasIsTmdbMovie) where.Add("COALESCE(l.IsTmdbMovie, 0) = 0");
            await using SqliteCommand cmd = db.CreateCommand();
            if (libraryId is > 0) {
                where.Add("mf.LibraryId = $libId");
                cmd.Parameters.AddWithValueSafe("$libId", libraryId.Value);
            }
            if (movieIds is { Count: > 0 }) {
                long[] ids = movieIds.Where(id => id > 0).Distinct().Take(2000).ToArray();
                if (ids.Length == 0) return new(eligible, 0, 0, ignored);
                string ph = string.Join(",", ids.Select((_, idx) => $"$m{idx}"));
                where.Add($"m.Id IN ({ph})");
                for (int i = 0; i < ids.Length; i++) cmd.Parameters.AddWithValueSafe($"$m{i}", ids[i]);
            }
            cmd.CommandText = $"""
                SELECT m.Id,
                       COALESCE(m.Code, ''),
                       COALESCE(m.Title, ''),
                       l.Id,
                       COALESCE(l.Name, ''),
                       EXISTS(
                           SELECT 1 FROM MovieTags mt
                             JOIN Tags t ON t.Id = mt.TagId
                            WHERE mt.MovieId = m.Id
                              AND LOWER(TRIM(COALESCE(t.Name,''))) IN ({FilenameSuffixTagService.SubtitleCustomTagSqlInList})
                       ),
                       GROUP_CONCAT(COALESCE(mf.FilePath, ''), '|'),
                       {cloudSubExpr}
                  FROM Movies m
                  JOIN MediaFiles mf ON mf.MovieId = m.Id
                  JOIN Libraries l ON l.Id = mf.LibraryId
                 WHERE {string.Join(" AND ", where)}
                 GROUP BY m.Id
                 ORDER BY m.Id DESC
                """;
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) {
                string joinedPaths = reader.IsDBNull(6) ? string.Empty : reader.GetString(6);
                string[] videoPaths = joinedPaths.Split('|', StringSplitOptions.RemoveEmptyEntries);
                bool hasHardcoded = videoPaths.Any(p => HasHardcodedSubtitleIndicator(p, FilenameSuffixTagService.ExtractDedicatedFolderHint(p)));
                bool hasCloudSub = !reader.IsDBNull(7) && reader.GetInt64(7) == 1;
                candidates.Add((
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt64(3),
                    reader.GetString(4),
                    reader.GetInt64(5) == 1,
                    hasHardcoded,
                    hasCloudSub,
                    videoPaths));
            }
        }

        // Pre-filter candidates needing filesystem subtitle checks, then inspect in a single batched pass
        // (zero N+1 SQLite connections, directory-grouped sidecar scan).
        var needFsCheck = new List<(long MovieId, string Code, IReadOnlyList<string> VideoPaths)>(candidates.Count);
        var normalizedCodes = new Dictionary<long, string>(candidates.Count);
        foreach (var c in candidates) {
            string normalized = NormalizeStandardCode(c.Code);
            if (string.IsNullOrWhiteSpace(normalized)) continue;
            normalizedCodes[c.MovieId] = normalized;
            if (c.HasSubTag || c.HasHardcodedFile || c.HasCloudSub || hardcodedIds.Contains(c.MovieId)) continue;
            needFsCheck.Add((c.MovieId, normalized, c.VideoPaths));
        }
        HashSet<long> moviesWithSubtitles = await subtitleService.FindMovieIdsWithSubtitlesBatchAsync(needFsCheck, libraryRootFolders, token);

        foreach (var c in candidates) {
            token.ThrowIfCancellationRequested();
            if (!normalizedCodes.TryGetValue(c.MovieId, out string? normalized)) {
                skippedNoCode++;
                continue;
            }
            if (c.HasSubTag || c.HasHardcodedFile || c.HasCloudSub || hardcodedIds.Contains(c.MovieId) || moviesWithSubtitles.Contains(c.MovieId)) {
                skippedHasSub++;
                continue;
            }
            bool isManualIgnored = manualIgnoredSubIds.Contains(c.MovieId);
            bool isAutoSuppressed = !isManualIgnored && autoSuppressedSubIds.Contains(c.MovieId);
            if (excludeIgnored && (isManualIgnored || isAutoSuppressed)) {
                ignored.Add(new(c.MovieId, normalized, c.Title, c.LibraryId, c.LibraryName, isManualIgnored ? "manual" : "auto-no-result"));
                continue;
            }
            if (respectCooldown && cooldownMap.TryGetValue($"{c.MovieId}:{lang}", out long lastAt) && lastAt >= cooldownCutoff) {
                continue;
            }
            eligible.Add(new(c.MovieId, normalized, c.Title, c.LibraryId, c.LibraryName));
        }
        return new(eligible, skippedHasSub, skippedNoCode, ignored);
    }

    private async Task<string> ReadPreferredLanguageAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath)) return "zh-CN";
        try {
            await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            await using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key='scan.subtitleDownloadLanguage'";
            object? raw = await cmd.ExecuteScalarAsync(token);
            if (raw is string s && !string.IsNullOrWhiteSpace(s)) {
                string? parsed = JsonSerializer.Deserialize<string>(s);
                return NormalizeLanguageCode(parsed);
            }
        } catch { }
        return "zh-CN";
    }

    private async Task<bool> ReadAutoDownloadAfterScanAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath)) return false;
        try {
            await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            await using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key='scan.autoDownloadSubtitlesAfterScan'";
            object? raw = await cmd.ExecuteScalarAsync(token);
            if (raw is string s && !string.IsNullOrWhiteSpace(s))
                return JsonSerializer.Deserialize<bool>(s);
        } catch { }
        return false;
    }

    private async Task<Dictionary<string, long>> ReadNoResultCooldownMapAsync(CancellationToken token)
    {
        if (!File.Exists(databasePath)) return [];
        try {
            await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            await using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$k";
            cmd.Parameters.AddWithValueSafe("$k", NoResultCooldownSettingKey);
            object? raw = await cmd.ExecuteScalarAsync(token);
            if (raw is string s && !string.IsNullOrWhiteSpace(s)) {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, long>>(s);
                if (parsed is not null) {
                    long cutoff = DateTimeOffset.UtcNow.AddDays(-NoResultCooldownDays).ToUnixTimeSeconds();
                    return parsed.Where(kv => kv.Value >= cutoff).ToDictionary(kv => kv.Key, kv => kv.Value);
                }
            }
        } catch { }
        return [];
    }

    private async Task SaveNoResultCooldownMapAsync(Dictionary<string, long> map, CancellationToken token)
    {
        if (!File.Exists(databasePath)) return;
        try {
            long cutoff = DateTimeOffset.UtcNow.AddDays(-NoResultCooldownDays).ToUnixTimeSeconds();
            var pruned = map.Where(kv => kv.Value >= cutoff).Take(5000).ToDictionary(kv => kv.Key, kv => kv.Value);
            string json = JsonSerializer.Serialize(pruned);
            string now = DateTimeOffset.UtcNow.ToString("O");
            await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
            await using SqliteCommand cmd = db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO AppSettings (Key, ValueJson, ValueType, UpdatedAt)
                VALUES ($k, $v, 'json', $now)
                ON CONFLICT(Key) DO UPDATE SET ValueJson=$v, UpdatedAt=$now
                """;
            cmd.Parameters.AddWithValueSafe("$k", NoResultCooldownSettingKey);
            cmd.Parameters.AddWithValueSafe("$v", json);
            cmd.Parameters.AddWithValueSafe("$now", now);
            await cmd.ExecuteNonQueryAsync(token);
        } catch { }
    }

    private sealed record MovieSubtitleLookupInfo(string Code, string Title, string OriginalTitle, string ReleaseDate, bool IsStandard, bool IsCinemaMovie);

    private async Task<MovieSubtitleLookupInfo> ReadMovieLookupInfoAsync(long movieId, CancellationToken token)
    {
        if (!File.Exists(databasePath)) return new("", "", "", "", false, false);
        await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
        bool hasIsFolder = await SqlitePriority.ColumnExistsAsync(db, "Libraries", "IsFolder", token);
        bool hasIsTmdbMovie = await SqlitePriority.ColumnExistsAsync(db, "Libraries", "IsTmdbMovie", token);
        bool hasOriginalTitle = await SqlitePriority.ColumnExistsAsync(db, "Movies", "OriginalTitle", token);
        string isFolderExpr = hasIsFolder ? "COALESCE(l.IsFolder, 0)" : "0";
        string cinemaExpr = hasIsTmdbMovie
            ? "EXISTS(SELECT 1 FROM MediaFiles mf JOIN Libraries l ON l.Id = mf.LibraryId WHERE mf.MovieId = m.Id AND COALESCE(l.IsTmdbMovie, 0) = 1)"
            : "0";
        string originalTitleExpr = hasOriginalTitle ? "COALESCE(m.OriginalTitle, '')" : "''";
        await using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = $"""
            SELECT COALESCE(m.Code, ''),
                   COALESCE(m.Title, ''),
                   {originalTitleExpr},
                   COALESCE(m.ReleaseDate, ''),
                   EXISTS(
                       SELECT 1 FROM MediaFiles mf
                         JOIN Libraries l ON l.Id = mf.LibraryId
                        WHERE mf.MovieId = m.Id
                          AND COALESCE(l.LibraryType, 'Standard') = 'Standard'
                          AND {isFolderExpr} = 0
                   ),
                   {cinemaExpr}
              FROM Movies m
             WHERE m.Id = $id
            """;
        cmd.Parameters.AddWithValueSafe("$id", movieId);
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return new("", "", "", "", false, false);
        return new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetInt64(4) == 1, reader.GetInt64(5) == 1);
    }

    internal static string BuildCinemaSubtitleQuery(string? title, string? originalTitle, string? releaseDate)
    {
        string baseTitle = !string.IsNullOrWhiteSpace(originalTitle)
            ? originalTitle.Trim()
            : (title ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(baseTitle)) return string.Empty;
        Match yearMatch = Regex.Match(releaseDate ?? string.Empty, @"(19|20)\d{2}");
        if (yearMatch.Success && !baseTitle.Contains(yearMatch.Value, StringComparison.Ordinal))
            return $"{baseTitle} {yearMatch.Value}";
        return baseTitle;
    }

    private static string SanitizeSubtitleStem(string? title, long movieId)
    {
        string clean = Regex.Replace((title ?? string.Empty).Trim(), @"[\\/:*?""<>|\r\n]+", " ").Trim();
        if (clean.Length > 60) clean = clean[..60].Trim();
        return string.IsNullOrWhiteSpace(clean) ? $"movie-{movieId}" : clean;
    }

    private static string NormalizeStandardCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        Match m = StandardCodeRegex.Match(raw.Trim());
        if (!m.Success) return string.Empty;
        if (m.Groups[1].Success)
            return $"FC2-PPV-{m.Groups[2].Value}";
        if (m.Groups[3].Success)
            return $"{m.Groups[3].Value.ToUpperInvariant()}-{m.Groups[4].Value}";
        if (m.Groups[5].Success)
            return $"{m.Groups[5].Value}{m.Groups[6].Value}{m.Groups[7].Value}";
        return string.Empty;
    }

    private static string NormalizeCodeCompareKey(string code) =>
        Regex.Replace(code ?? string.Empty, @"[^A-Za-z0-9]", "").ToUpperInvariant();

    private static string NormalizeDownloadFileName(string? rawName, string fallback)
    {
        string name = Path.GetFileName((rawName ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(name)) name = fallback;
        if (!name.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
            name += ".srt";
        return name;
    }

    private async Task<long> CreateTaskAsync(string trigger, int totalItems, string lang, CancellationToken token)
    {
        string langLabel = LanguageDisplayLabel(lang);
        await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Tasks (TaskType, Status, Stage, Provider, TotalItems, CompletedItems, ResultSummary, PayloadJson, CreatedAt, StartedAt, UpdatedAt)
            VALUES ($type, 'Running', $stage, 'SubtitleCat', $total, 0, $summary, $payload, $now, $now, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValueSafe("$type", TaskTypeName);
        cmd.Parameters.AddWithValueSafe("$stage", $"检索{langLabel}字幕");
        cmd.Parameters.AddWithValueSafe("$total", totalItems);
        cmd.Parameters.AddWithValueSafe("$summary", $"正在同步标准番号{langLabel}字幕（0/{totalItems}）…");
        cmd.Parameters.AddWithValueSafe("$payload", JsonSerializer.Serialize(new { trigger, language = lang, source = "SubtitleCat" }));
        cmd.Parameters.AddWithValueSafe("$now", now);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(token));
    }

    private async Task UpdateTaskProgressAsync(long taskId, int completed, string stage, CancellationToken token)
    {
        await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
        await using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE Tasks SET CompletedItems=$done, Stage=$stage, ResultSummary=$stage, UpdatedAt=$now WHERE Id=$id";
        cmd.Parameters.AddWithValueSafe("$done", completed);
        cmd.Parameters.AddWithValueSafe("$stage", stage);
        cmd.Parameters.AddWithValueSafe("$now", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValueSafe("$id", taskId);
        await cmd.ExecuteNonQueryAsync(token);
    }

    private async Task CompleteTaskAsync(long taskId, string status, string summary, string? error, int completed, CancellationToken token)
    {
        await using SqliteConnection db = await SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
        string now = DateTimeOffset.UtcNow.ToString("O");
        await using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE Tasks SET Status=$status, Stage=$stage, CompletedItems=$done, ResultSummary=$summary, ErrorMessage=$err, CompletedAt=$now, UpdatedAt=$now WHERE Id=$id";
        cmd.Parameters.AddWithValueSafe("$status", status);
        cmd.Parameters.AddWithValueSafe("$stage", status == "Completed" ? "已完成" : status);
        cmd.Parameters.AddWithValueSafe("$done", completed);
        cmd.Parameters.AddWithValueSafe("$summary", summary);
        cmd.Parameters.AddWithValueSafe("$err", error);
        cmd.Parameters.AddWithValueSafe("$now", now);
        cmd.Parameters.AddWithValueSafe("$id", taskId);
        await cmd.ExecuteNonQueryAsync(token);
    }
}
