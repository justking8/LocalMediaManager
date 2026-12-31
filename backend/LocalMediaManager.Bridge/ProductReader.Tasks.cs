using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public static partial class ProductReader
{
    public static async Task<IReadOnlyList<TaskDto>> ReadTasksAsync(string databasePath, int? limit = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenTaskConnectionAsync(databasePath, cancellationToken);
        return await ReadTaskRowsAsync(connection, limit, 0, "all", null, cancellationToken);
    }

    public static async Task<TaskDto?> ReadTaskAsync(string databasePath, long taskId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenTaskConnectionAsync(databasePath, cancellationToken);
        IReadOnlyList<TaskDto> rows = await ReadTaskRowsAsync(connection, 1, 0, "all", null, cancellationToken, taskId);
        return rows.FirstOrDefault();
    }

    public static async Task<TaskPageDto> ReadTasksPageAsync(string databasePath, int limit, int offset,
        string? status = null, string? types = null, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 200); offset = Math.Max(0, offset);
        return await SqliteBusyRetry.ExecuteAsync(token => ReadTasksPageCoreAsync(databasePath, limit, offset, status, types, token), cancellationToken);
    }

    private static async Task<TaskPageDto> ReadTasksPageCoreAsync(string databasePath, int limit, int offset,
        string? status, string? types, CancellationToken cancellationToken)
    {
        await using var connection = await OpenTaskConnectionAsync(databasePath, cancellationToken);
        var counts = new List<TaskStatusCountDto>();
        const string normalizedStatusSql = "CASE WHEN TaskType='MetadataCompletion' AND Status='Completed' THEN lmm_task_status(TaskType,Status,ResultSummary,TotalItems) ELSE Status END";
        await using (var command = connection.CreateCommand()) {
            command.CommandText = $"SELECT TaskType,{normalizedStatusSql},COUNT(*) FROM Tasks WHERE {VisibleTaskHistory} GROUP BY 1,2";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) counts.Add(new(reader.GetString(0),reader.GetString(1),reader.GetInt64(2)));
        }
        string[] selectedTypes = ParseTaskTypes(types);
        long total = counts.Where(item => MatchesTaskStatus(item.Status, status) && (selectedTypes.Length == 0 || selectedTypes.Contains(item.Type))).Sum(item => item.Count);
        var items = await ReadTaskRowsAsync(connection, limit, offset, status, types, cancellationToken);
        return new(items, total, limit, offset, counts);
    }

    private static async Task<SqliteConnection> OpenTaskConnectionAsync(string path, CancellationToken token)
    {
        // The PRAGMA busy_timeout is applied after OpenAsync. Bound the
        // provider-level open/prepare wait as well, otherwise a blocked
        // connection can use the driver's default ~30 second timeout before
        // our four-attempt retry policy even starts.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=path, Mode=SqliteOpenMode.ReadOnly, Cache=SqliteCacheMode.Private,
            Pooling=false, DefaultTimeout=1
        }.ToString());
        try {
            await connection.OpenAsync(token);
            SqliteLockDiagnostics.AttachConnection(connection,"ProductReader.Tasks","read");
            await SqlitePriority.ConfigureConnectionAsync(connection,SqliteOpenMode.ReadOnly, token);
            connection.CreateFunction<string,string,string?,long,string>("lmm_task_status", MetadataCompletionTaskStatus.NormalizeSummary, isDeterministic:true);
            return connection;
        } catch { await connection.DisposeAsync(); throw; }
    }

    private static string[] ParseTaskTypes(string? types) => (types ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().Take(30).ToArray();
    private static bool MatchesTaskStatus(string value, string? filter) => filter switch {
        "active" => value is "Pending" or "Preparing" or "FetchingMetadata" or "DownloadingImages" or "WritingMetadata" or "WritingNfo" or "Retrying" or "Running" or "Paused",
        "preview" => value == "PreviewReady",
        "completed" => value == "Completed", "warning" => value is "CompletedWithErrors" or "CompletedWithWarnings",
        "noresult" => value is "NoResult" or "Blocked",
        "attention" => value is "Failed" or "Blocked" or "NoResult", "failed" => value == "Failed", "cancelled" => value == "Cancelled", _ => true,
    };
    private const string VisibleTaskHistory = "NOT EXISTS (SELECT 1 FROM TaskHistoryDismissals h WHERE h.TaskId=Tasks.Id)";

    private static void AddTaskFilters(SqliteCommand command, string? status, string? types)
    {
        command.Parameters.AddWithValueSafe("$status", status ?? "all");
        command.Parameters.AddWithValueSafe("$types", System.Text.Json.JsonSerializer.Serialize(ParseTaskTypes(types)));
    }

    private static async Task<IReadOnlyList<TaskDto>> ReadTaskRowsAsync(SqliteConnection connection, int? limit, int offset,
        string? status, string? types, CancellationToken cancellationToken, long? taskId = null)
    {
        const string normalized = "CASE WHEN TaskType='MetadataCompletion' AND Status='Completed' THEN lmm_task_status(TaskType,Status,ResultSummary,TotalItems) ELSE Status END";
        string filter = $"""
            (CASE $status WHEN 'active' THEN {normalized} IN ('Pending','Preparing','FetchingMetadata','DownloadingImages','WritingMetadata','WritingNfo','Retrying','Running','Paused')
            WHEN 'preview' THEN {normalized}='PreviewReady'
            WHEN 'completed' THEN {normalized}='Completed' WHEN 'warning' THEN {normalized} IN ('CompletedWithErrors','CompletedWithWarnings')
            WHEN 'noresult' THEN {normalized} IN ('NoResult','Blocked')
            WHEN 'attention' THEN {normalized} IN ('Failed','Blocked','NoResult') WHEN 'failed' THEN {normalized}='Failed' WHEN 'cancelled' THEN {normalized}='Cancelled' ELSE 1 END)
            AND (json_array_length($types)=0 OR TaskType IN (SELECT value FROM json_each($types)))
            """;
        if (taskId.HasValue) filter += " AND Id=$taskId";
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT Id,TaskType,Status,
                   CASE WHEN Status IN ('Completed','CompletedWithErrors','CompletedWithWarnings','NoResult','Blocked') THEN 100 ELSE Progress END,
                   TotalItems,
                   CASE WHEN Status IN ('Completed','CompletedWithErrors','CompletedWithWarnings') THEN MAX(TotalItems,CompletedItems) ELSE CompletedItems END,
                   ErrorMessage,CreatedAt,StartedAt,CompletedAt,PayloadJson,Stage,Provider,RetryCount,CurrentMovieId,ResultSummary
            FROM Tasks WHERE {VisibleTaskHistory} AND {filter}
            ORDER BY CASE WHEN Status IN ('Preparing','FetchingMetadata','DownloadingImages','WritingMetadata','WritingNfo','Running') THEN 0
                          WHEN Status IN ('Pending','Retrying','Paused') THEN 1
                          ELSE 2 END,
                     Id DESC
            """;
        AddTaskFilters(command, status, types);
        if (taskId.HasValue) command.Parameters.AddWithValueSafe("$taskId", taskId.Value);
        if (limit is > 0) {
            command.CommandText += " LIMIT $limit OFFSET $offset";
            command.Parameters.AddWithValueSafe("$offset", offset);
            command.Parameters.AddWithValueSafe("$limit", limit.Value);
        }
        var tasks = new List<TaskDto>();
        var payloads = new Dictionary<long, string?>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)) {
        while (await reader.ReadAsync(cancellationToken)) {
            string type = reader.GetString(1);
            string? payload = Text(reader, 10);
            long? currentMovieId = reader.IsDBNull(14)?null:reader.GetInt64(14);
            string? resultSummary = Text(reader, 15);
            string normalizedStatus = MetadataCompletionTaskStatus.NormalizeSummary(
                type, reader.GetString(2), resultSummary, reader.GetInt64(4));
            string? stage = Text(reader, 11);
            if (normalizedStatus == "CompletedWithErrors" && stage == "Completed") stage = normalizedStatus;
            payloads[reader.GetInt64(0)] = payload;
            string? errorMessage = Text(reader, 6);
            SyncFailureSummary? failure = type is "Sync" or "Poster" or "Preview" or "ActorProfileComplete"
                && normalizedStatus is "Failed" or "NoResult" or "Blocked" or "CompletedWithErrors" or "CompletedWithWarnings"
                && !string.IsNullOrWhiteSpace(errorMessage)
                ? MetadataSyncFailureCatalog.Classify(normalizedStatus, errorMessage)
                : ClassifyTaskFailure(type, normalizedStatus, errorMessage);
            tasks.Add(new(reader.GetInt64(0),type,normalizedStatus,type,reader.GetDouble(3),
                reader.GetInt64(4),reader.GetInt64(5),errorMessage,reader.GetString(7),Text(reader,8),Text(reader,9),
                stage,Text(reader,12),reader.GetInt64(13),currentMovieId,resultSummary,null,
                failure?.Category,failure?.Label,failure?.Advice));
        }
        }

        // Resolve names only for the returned page, after releasing its reader.
        var libraryIds = new HashSet<long>(); var movieIds = new HashSet<long>();
        foreach (var task in tasks) {
            if (task.CurrentMovieId is long current) movieIds.Add(current);
            try {
                if (payloads[task.Id] is not string payload) continue;
                using var json = System.Text.Json.JsonDocument.Parse(payload);
                if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                if (TryExtractLibraryId(json.RootElement, out long id)) libraryIds.Add(id);
                if (json.RootElement.TryGetProperty("MovieId", out var movie)
                    && movie.ValueKind == System.Text.Json.JsonValueKind.Number
                    && movie.TryGetInt64(out id)) movieIds.Add(id);
            } catch (System.Text.Json.JsonException) { }
        }
        var libraryNames = await ReadNamesAsync(connection, "SELECT Id,Name FROM Libraries WHERE Id IN (SELECT value FROM json_each($ids))", libraryIds, cancellationToken);
        var movieNames = await ReadNamesAsync(connection, """
            SELECT m.Id,COALESCE(NULLIF(trim(m.Code),''),NULLIF(trim(m.Title),''),NULLIF(trim(mf.FileName),''))
            FROM Movies m LEFT JOIN MediaFiles mf ON mf.MovieId=m.Id AND mf.IsPrimary=1 AND mf.MediaType='Video'
            WHERE m.Id IN (SELECT value FROM json_each($ids))
            """, movieIds, cancellationToken);
        return tasks.Select(task => task with {
            Name = TaskName(task.Type, payloads[task.Id], libraryNames, movieNames, task.CurrentMovieId),
            LibraryId = TaskLibraryId(payloads[task.Id]),
        }).ToArray();
    }

    private static bool TryExtractLibraryId(System.Text.Json.JsonElement root, out long libraryId)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object) {
            libraryId = 0;
            return false;
        }
        if ((root.TryGetProperty("LibraryId", out var library) || root.TryGetProperty("libraryId", out library))
            && library.ValueKind == System.Text.Json.JsonValueKind.Number
            && library.TryGetInt64(out libraryId))
            return true;
        if ((root.TryGetProperty("Options", out var options) || root.TryGetProperty("options", out options))
            && options.ValueKind == System.Text.Json.JsonValueKind.Object
            && (options.TryGetProperty("LibraryId", out var nested) || options.TryGetProperty("libraryId", out nested))
            && nested.ValueKind == System.Text.Json.JsonValueKind.Number
            && nested.TryGetInt64(out libraryId))
            return true;
        libraryId = 0;
        return false;
    }

    private static SyncFailureSummary? ClassifyTaskFailure(string type, string status, string? errorMessage)
    {
        if (status is not ("Failed" or "CompletedWithErrors")) return null;
        string msg = errorMessage?.Trim() ?? string.Empty;
        string? detail = string.IsNullOrEmpty(msg) ? null : msg;
        if (type == "Scan") {
            if (msg.Contains("仅大小写不同", StringComparison.Ordinal) || msg.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase))
                return new("CaseConflict", "存在同目录同名/大小写冲突文件", "点击「查看日志」定位冲突文件名；删除同目录多余副本或将其中一个改名后，重新执行「增量扫描」即可，其余文件已安全入库。", detail);
            if (msg.Contains("不存在", StringComparison.Ordinal) || msg.Contains("不可访问", StringComparison.Ordinal) || msg.Contains("离线", StringComparison.Ordinal))
                return new("SourceUnavailable", "媒体库来源目录不可访问", "请检查磁盘/NAS 挂载或 fnOS 目录访问权限，恢复在线后重新扫描；现有影片数据不会被删除。", detail);
            if (msg.Contains("权限", StringComparison.Ordinal) || msg.Contains("Access", StringComparison.OrdinalIgnoreCase) || msg.Contains("denied", StringComparison.OrdinalIgnoreCase) || msg.Contains("Permission", StringComparison.OrdinalIgnoreCase))
                return new("PermissionDenied", "部分文件缺少读取权限", "点击「查看日志」查看具体路径，检查文件权限或是否被占用后重新扫描。", detail);
            return new("ScanPartialFailure", "部分文件导入失败（其余已完成）", "点击「查看日志」查看失败的具体文件名与原因；处理异常文件（如损坏、被占用或同名冲突）后点击重试或重新扫描即可。", detail);
        }
        if (type == "Organizer") {
            return new("OrganizerFailure", "部分文件整理失败（未改动失败项）", "点击「查看日志」查看失败文件与原因；确认源文件存在且未被占用后重新预览执行。", detail);
        }
        return null;
    }


    private static async Task<Dictionary<long,string>> ReadNamesAsync(SqliteConnection connection, string sql, HashSet<long> ids, CancellationToken token)
    {
        var result = new Dictionary<long,string>();
        if (ids.Count == 0) return result;
        await using var command = connection.CreateCommand(); command.CommandText = sql;
        command.Parameters.AddWithValueSafe("$ids",System.Text.Json.JsonSerializer.Serialize(ids));
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) if (!reader.IsDBNull(1)) result[reader.GetInt64(0)] = reader.GetString(1);
        return result;
    }

    public static async Task<IReadOnlyList<TaskLogDto>> ReadTaskLogsAsync(string databasePath, long taskId, int limit,
        CancellationToken cancellationToken = default, long? beforeId = null)
    {
        return await SqliteBusyRetry.ExecuteAsync(token => ReadTaskLogsCoreAsync(databasePath, taskId, limit, token, beforeId), cancellationToken);
    }

    private static async Task<IReadOnlyList<TaskLogDto>> ReadTaskLogsCoreAsync(string databasePath, long taskId, int limit,
        CancellationToken cancellationToken, long? beforeId)
    {
        await using var connection = await OpenTaskConnectionAsync(databasePath, cancellationToken);
        await using (var exists = connection.CreateCommand()) {
            exists.CommandText = "SELECT EXISTS(SELECT 1 FROM Tasks WHERE Id=$task)"; exists.Parameters.AddWithValueSafe("$task",taskId);
            if (Convert.ToInt64(await exists.ExecuteScalarAsync(cancellationToken)) == 0) throw new KeyNotFoundException("任务不存在。");
        }
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id,Level,Message,CreatedAt FROM TaskLogs WHERE TaskId=$task AND ($before IS NULL OR Id<$before) ORDER BY Id DESC LIMIT $limit";
        command.Parameters.AddWithValueSafe("$task", taskId); command.Parameters.AddWithValueSafe("$limit", Math.Clamp(limit,1,1000)); command.Parameters.AddWithValueSafe("$before",(object?)beforeId ?? DBNull.Value);
        var result = new List<TaskLogDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.GetString(3)));
        result.Reverse(); return result;
    }

    private static long? TaskLibraryId(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try {
            using var json = System.Text.Json.JsonDocument.Parse(payload);
            if (TryExtractLibraryId(json.RootElement, out long libraryId))
                return libraryId;
        } catch (System.Text.Json.JsonException) { }
        return null;
    }

    private static string TaskName(string type, string? payload, IReadOnlyDictionary<long, string> libraryNames,
        IReadOnlyDictionary<long, string> movieNames, long? currentMovieId)
    {
        if (currentMovieId.HasValue && movieNames.TryGetValue(currentMovieId.Value, out string? currentMovie))
            return currentMovie;
        if (!string.IsNullOrWhiteSpace(payload)) {
            try {
                using var json = System.Text.Json.JsonDocument.Parse(payload);
                if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object) {
                    if (type == "Scan"
                        && json.RootElement.TryGetProperty("AllLibraries", out var allLibs)
                        && allLibs.ValueKind == System.Text.Json.JsonValueKind.True) {
                        bool fullScan = json.RootElement.TryGetProperty("FullScan", out var full)
                            && full.ValueKind == System.Text.Json.JsonValueKind.True;
                        return fullScan ? "全部媒体库全量扫描" : "全部媒体库增量扫描";
                    }
                    if (TryExtractLibraryId(json.RootElement, out long libraryId))
                        return libraryNames.GetValueOrDefault(libraryId, "媒体库任务");
                    if (json.RootElement.TryGetProperty("MovieId", out var movie)
                        && movie.ValueKind == System.Text.Json.JsonValueKind.Number
                        && movie.TryGetInt64(out long movieId))
                        return movieNames.GetValueOrDefault(movieId, type);
                    if (type == "ActorProfileComplete"
                        && json.RootElement.TryGetProperty("Search", out var search)
                        && search.ValueKind == System.Text.Json.JsonValueKind.String) {
                        string? value = search.GetString();
                        return string.IsNullOrWhiteSpace(value) ? "演员信息补全" : $"演员信息补全：{value.Trim()}";
                    }
                    if (type == "VisualDuplicateVerify"
                        && json.RootElement.TryGetProperty("Label", out var verifyLabel)
                        && verifyLabel.ValueKind == System.Text.Json.JsonValueKind.String) {
                        string? value = verifyLabel.GetString();
                        if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
                    }
                }
            } catch (System.Text.Json.JsonException) { }
        }
        return type switch {
            "ActorRepair" => "演员关系修复",
            "ActorProfileComplete" => "演员信息补全",
            "ActorMovieRecalibration" => "按番号校正演员关联",
            "AiActorDuplicateScan" => "AI 演员查重",
            "AiActorRecommendFilter" => "推荐演员 AI 去噪",
            "AiBatchTranslate" => "AI 一键翻译",
            "SidecarImport" => "导入本地资料",
            "OrphanResourceScan" => "扫描孤立资源",
            "DeleteResources" => "清理孤立资源",
            "MetadataCompletion" => "元数据补全",
            "MetadataRepair" => "元数据修复",
            "ImageCacheRebuild" => "图片缓存重建",
            "GeneratedCover" => "备用封面生成",
            "WebEnrich" => "AI 补全",
            "MediaResolutionScan" => "本地视频清晰度扫描",
            "Scan" => "媒体库扫描",
            _ => type,
        };
    }

}
