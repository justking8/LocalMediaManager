using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

public sealed record MetadataHealthFieldDefinition(string Key, string Label, bool DefaultEnabled);

public sealed record MetadataHealthSettingsDto(
    IReadOnlyList<string> EnabledFields,
    bool HideRepeatedNoResult = false)
{
    public bool Equals(MetadataHealthSettingsDto? other) =>
        other is not null
        && HideRepeatedNoResult == other.HideRepeatedNoResult
        && EnabledFields.SequenceEqual(other.EnabledFields, StringComparer.OrdinalIgnoreCase);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(HideRepeatedNoResult);
        foreach (string field in EnabledFields)
            hash.Add(field, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }
}

public sealed record MetadataHealthNoResultState(
    int Normal = 0,
    int Deep = 0,
    int Ai = 0,
    string? ResetAt = null,
    int Subtitle = 0);

public sealed record MetadataHealthIgnoreCommand(IReadOnlyList<long> MovieIds);

public sealed record HardcodedSubtitleMarkCommand(
    IReadOnlyList<long> MovieIds,
    bool Hardcoded = true,
    bool DeleteManagedSubtitles = false);

public sealed record HardcodedSubtitleMarkResult(
    bool Changed,
    long UpdatedCount,
    long DeletedManagedCount,
    long TotalHardcodedCount,
    string Message);

public sealed record MetadataHealthIgnoreResult(
    bool Changed,
    long UpdatedCount,
    long TotalIgnoredCount,
    IReadOnlyList<long> IgnoredMovieIds,
    string Message);

public static class MetadataHealthRules
{
    public const string EnabledFieldsSettingKey = "metadataHealth.enabledFields";
    public const string SubtitleRuleConfiguredSettingKey = "metadataHealth.subtitleRuleConfigured";
    public const string IgnoredMovieIdsSettingKey = "metadataHealth.ignoredMovieIds";
    public const string SubtitleIgnoredMovieIdsSettingKey = "subtitles.ignoredMovieIds";
    public const string HardcodedSubtitleMovieIdsSettingKey = "subtitles.hardcodedMovieIds";
    public const string SubtitleNoResultCooldownSettingKey = "subtitles.noResultCooldown.v1";
    public const string HideRepeatedNoResultSettingKey = "metadataHealth.hideRepeatedNoResult";
    public const string NoResultAttemptsSettingKey = "metadataHealth.noResultAttempts";
    public const int NormalSyncNoResultThreshold = 3;
    public const int DeepSyncNoResultThreshold = 1;
    public const int AiEnrichNoResultThreshold = 1;
    public const int SubtitleNoResultThreshold = 3;

    public static readonly IReadOnlyList<MetadataHealthFieldDefinition> AllFields = [
        new("code", "标准化番号", true),
        new("title", "标题", true),
        new("releaseDate", "发行日期", true),
        new("studio", "片商", true),
        new("actors", "演员", true),
        new("officialTags", "来源标签", true),
        new("poster", "封面", true),
        new("fanart", "背景图", true),
        new("nfo", "NFO 文件", true),
        new("subtitle", "中文字幕", false),
        new("director", "导演", false),
        new("series", "系列", false),
        new("description", "剧情简介", false),
        new("duration", "影片时长", false),
        new("preview", "剧照 / 预览图", false),
        new("screenshot", "视频截图", false),
    ];

    private static readonly Dictionary<string, MetadataHealthFieldDefinition> FieldByKey =
        AllFields.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyList<string> DefaultEnabledFields =
        AllFields.Where(item => item.DefaultEnabled).Select(item => item.Key).ToArray();

    public static readonly IReadOnlyList<string> DefaultLabels =
        AllFields.Where(item => item.DefaultEnabled && !IsSubtitleField(item.Key)).Select(item => item.Label).ToArray();

    public static readonly IReadOnlySet<string> ImageFieldKeys =
        new HashSet<string>(["poster", "fanart", "preview", "screenshot"], StringComparer.OrdinalIgnoreCase);

    public static bool IsImageField(string? key) =>
        !string.IsNullOrWhiteSpace(key) && ImageFieldKeys.Contains(key.Trim());

    public static bool IsSubtitleField(string? key) =>
        !string.IsNullOrWhiteSpace(key) && string.Equals(key.Trim(), "subtitle", StringComparison.OrdinalIgnoreCase);

    public static bool IsCoreField(string? key) =>
        !string.IsNullOrWhiteSpace(key)
        && FieldByKey.TryGetValue(key.Trim(), out MetadataHealthFieldDefinition? def)
        && def.DefaultEnabled;

    public static bool IsSubtitleCheckEnabled(IEnumerable<string>? fields) =>
        NormalizeEnabledFields(fields).Any(IsSubtitleField);

    public static IReadOnlyList<string> CoreLabelsFor(IEnumerable<string>? fields)
    {
        var normalized = NormalizeEnabledFields(fields);
        return normalized.Where(key => !IsSubtitleField(key)).Select(key => FieldByKey[key].Label).ToArray();
    }

    public static IReadOnlyList<string> NormalizeEnabledFields(IEnumerable<string>? fields)
    {
        if (fields is null) return DefaultEnabledFields;
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in fields) {
            string trimmed = raw?.Trim() ?? string.Empty;
            if (trimmed.Length == 0) continue;
            if (FieldByKey.TryGetValue(trimmed, out MetadataHealthFieldDefinition? def))
                selected.Add(def.Key);
        }
        IReadOnlyList<string> normalized = AllFields.Where(item => selected.Contains(item.Key)).Select(item => item.Key).ToArray();
        if (normalized.Count == DefaultEnabledFields.Count && normalized.SequenceEqual(DefaultEnabledFields, StringComparer.Ordinal))
            return DefaultEnabledFields;
        return normalized;
    }

    public static IReadOnlyList<string> LabelsFor(IEnumerable<string>? fields)
    {
        var normalized = NormalizeEnabledFields(fields);
        return normalized.Select(key => FieldByKey[key].Label).ToArray();
    }

    public static string LabelFor(string key) =>
        FieldByKey.TryGetValue(key, out MetadataHealthFieldDefinition? def) ? def.Label : key;

    /// <summary>Maps internal provider/field names to end-user Chinese labels.
    /// Keep external service names (Amane/MetaTube/JavBus) untouched.</summary>
    public static string UserLabelFor(string? field) => (field ?? "").Trim() switch
    {
        "Title" => "标题",
        "OriginalTitle" => "原始标题",
        "Description" or "Overview" => "简介",
        "ReleaseDate" => "发行日期",
        "Duration" or "Runtime" => "时长",
        "Director" => "导演",
        "Studio" => "片商",
        "Publisher" => "发行商",
        "Series" => "系列",
        "Rating" => "评分",
        "Actors" => "演员",
        "Genres" or "Tags" => "标签",
        "Poster" or "Cover" => "封面",
        "Fanart" => "背景图",
        "Preview" => "预览图",
        "Thumbnail" => "缩略图",
        "Screenshot" => "截图",
        "NFO" => "NFO",
        "Number" => "番号",
        _ => string.IsNullOrWhiteSpace(field) ? "" : field.Trim(),
    };

    public static string UserStatusFor(string? status) => (status ?? "").Trim().ToLowerInvariant() switch
    {
        "complete" or "completed" => "已完成",
        "partial" => "部分完成",
        "failed" => "失败",
        "blocked" => "已阻止",
        "cancelled" => "已取消",
        "paused" => "已暂停",
        _ => status ?? "",
    };

    public static string SqlConditionForField(string movieAlias, string key, bool hasDirectors, bool hasNfoDocuments, bool allowNetworkAccess) => key switch
    {
        "code" => MetadataHealthDefinition.Number(movieAlias),
        "title" => MetadataHealthDefinition.Title(movieAlias),
        "releaseDate" => MetadataHealthDefinition.ReleaseDate(movieAlias),
        "studio" => MetadataHealthDefinition.Studios(movieAlias),
        "actors" => MetadataHealthDefinition.Actors(movieAlias),
        "officialTags" => MetadataHealthDefinition.ProviderTags(movieAlias),
        "poster" => MetadataHealthDefinition.ImagePhysical(movieAlias, "Poster", allowNetworkAccess),
        "fanart" => MetadataHealthDefinition.CoverBackgroundPhysical(movieAlias, allowNetworkAccess),
        "nfo" => MetadataHealthDefinition.NfoPhysical(movieAlias, hasNfoDocuments, allowNetworkAccess),
        "director" => MetadataHealthDefinition.Directors(movieAlias, hasDirectors),
        "series" => MetadataHealthDefinition.Series(movieAlias),
        "description" => MetadataHealthDefinition.Description(movieAlias),
        "duration" => MetadataHealthDefinition.Duration(movieAlias),
        "preview" => MetadataHealthDefinition.ImagePhysical(movieAlias, "Preview", allowNetworkAccess),
        "screenshot" => MetadataHealthDefinition.ImagePhysical(movieAlias, "Screenshot", allowNetworkAccess),
        _ => "1=1",
    };

    public static async Task<IReadOnlyList<string>> ReadEnabledFieldsAsync(SqliteConnection connection, CancellationToken token = default)
    {
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token))
            return DefaultEnabledFields;
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key";
        command.Parameters.AddWithValueSafe("$key", EnabledFieldsSettingKey);
        string? raw = Convert.ToString(await command.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(raw)) return DefaultEnabledFields;
        try {
            string[]? parsed = JsonSerializer.Deserialize<string[]>(raw);
            if (parsed is null) return DefaultEnabledFields;
            return NormalizeEnabledFields(parsed);
        } catch (JsonException) {
            return DefaultEnabledFields;
        }
    }

    public static async Task<bool> ReadHideRepeatedNoResultAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, transaction))
            return false;
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key";
        command.Parameters.AddWithValueSafe("$key", HideRepeatedNoResultSettingKey);
        string? raw = Convert.ToString(await command.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try { return JsonSerializer.Deserialize<bool>(raw); }
        catch (JsonException) { return string.Equals(raw.Trim(), "true", StringComparison.OrdinalIgnoreCase); }
    }

    public static Task WriteHideRepeatedNoResultAsync(SqliteConnection connection, SqliteTransaction? transaction,
        bool hideRepeatedNoResult, CancellationToken token = default) =>
        SqliteQueryHelpers.WriteSettingAsync(
            connection,
            transaction,
            HideRepeatedNoResultSettingKey,
            JsonSerializer.Serialize(hideRepeatedNoResult),
            "boolean",
            token: token);

    public static async Task<HashSet<long>> ReadManualIgnoredMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        var result = new HashSet<long>();
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, transaction))
            return result;
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key";
        command.Parameters.AddWithValueSafe("$key", IgnoredMovieIdsSettingKey);
        string? raw = Convert.ToString(await command.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(raw)) return result;
        try {
            long[]? parsed = JsonSerializer.Deserialize<long[]>(raw);
            if (parsed is not null) {
                foreach (long id in parsed) {
                    if (id > 0) result.Add(id);
                }
            }
        } catch (JsonException) { }
        return result;
    }

    internal static async Task<Dictionary<long, MetadataHealthNoResultState>> ReadNoResultAttemptMapAsync(
        SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        var result = new Dictionary<long, MetadataHealthNoResultState>();
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, transaction))
            return result;
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key";
        command.Parameters.AddWithValueSafe("$key", NoResultAttemptsSettingKey);
        string? raw = Convert.ToString(await command.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(raw)) return result;
        try {
            Dictionary<string, MetadataHealthNoResultState>? parsed =
                JsonSerializer.Deserialize<Dictionary<string, MetadataHealthNoResultState>>(raw);
            if (parsed is not null) {
                foreach (var (key, val) in parsed) {
                    if (long.TryParse(key, out long id) && id > 0 && val is not null)
                        result[id] = val;
                }
            }
        } catch (JsonException) { }
        return result;
    }

    public static async Task<HashSet<long>> ReadAutoSuppressedMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        var suppressed = new HashSet<long>();
        Dictionary<long, MetadataHealthNoResultState> map = await ReadNoResultAttemptMapAsync(connection, token, transaction);
        foreach (var (movieId, state) in map) {
            if (state.Normal >= NormalSyncNoResultThreshold
                || state.Deep >= DeepSyncNoResultThreshold
                || state.Ai >= AiEnrichNoResultThreshold) {
                suppressed.Add(movieId);
            }
        }

        // Also incorporate existing historical DB stats (normal sync >=3, deep/web enrich >=1 after last completed sync).
        if (await SqlitePriority.TableExistsAsync(connection, "MetadataAutoSyncFailureStats", token, transaction)) {
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT MovieId, COALESCE(UpdatedAt,'') FROM MetadataAutoSyncFailureStats WHERE ConsecutiveSameReasonCount >= $limit";
            cmd.Parameters.AddWithValueSafe("$limit", NormalSyncNoResultThreshold);
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) {
                long id = reader.GetInt64(0);
                string updatedAt = reader.IsDBNull(1) ? "" : reader.GetString(1);
                if (id <= 0) continue;
                if (map.TryGetValue(id, out var st) && !string.IsNullOrWhiteSpace(st.ResetAt)
                    && string.CompareOrdinal(updatedAt, st.ResetAt) <= 0)
                    continue;
                suppressed.Add(id);
            }
        }

        if (await SqlitePriority.TableExistsAsync(connection, "Tasks", token, transaction)) {
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                WITH last_ok AS (
                    SELECT CurrentMovieId AS MovieId, MAX(Id) AS LastOkId
                      FROM Tasks
                     WHERE TaskType IN ('Sync','WebEnrich') AND Status='Completed' AND CurrentMovieId IS NOT NULL
                     GROUP BY CurrentMovieId
                )
                SELECT t.CurrentMovieId,
                       SUM(CASE WHEN t.TaskType='Sync' AND COALESCE(json_extract(t.PayloadJson,'$.DeepRetry'),0)=0 THEN 1 ELSE 0 END) AS NormalNoResult,
                       SUM(CASE WHEN (t.TaskType='Sync' AND COALESCE(json_extract(t.PayloadJson,'$.DeepRetry'),0)=1)
                                  OR (t.TaskType='WebEnrich' AND COALESCE(t.ResultSummary,'') NOT LIKE '%图片下载失败%')
                                THEN 1 ELSE 0 END) AS DeepNoResult,
                       MAX(COALESCE(t.UpdatedAt,'')) AS LastAt
                  FROM Tasks t
                  LEFT JOIN last_ok lo ON lo.MovieId=t.CurrentMovieId
                 WHERE t.TaskType IN ('Sync','WebEnrich')
                   AND t.Status='NoResult'
                   AND t.CurrentMovieId IS NOT NULL
                   AND t.Id > COALESCE(lo.LastOkId, 0)
                 GROUP BY t.CurrentMovieId
                """;
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) {
                long id = reader.GetInt64(0);
                long normalCnt = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                long deepCnt = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
                string lastAt = reader.IsDBNull(3) ? "" : reader.GetString(3);
                if (id <= 0) continue;
                if (map.TryGetValue(id, out var st) && !string.IsNullOrWhiteSpace(st.ResetAt)
                    && string.CompareOrdinal(lastAt, st.ResetAt) <= 0)
                    continue;
                if (normalCnt >= NormalSyncNoResultThreshold || deepCnt >= DeepSyncNoResultThreshold)
                    suppressed.Add(id);
            }
        }

        return suppressed;
    }

    public static async Task<HashSet<long>> ReadAutoSuppressedSubtitleMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        var suppressed = new HashSet<long>();
        Dictionary<long, MetadataHealthNoResultState> map = await ReadNoResultAttemptMapAsync(connection, token, transaction);
        foreach (var (movieId, state) in map) {
            if (state.Subtitle >= SubtitleNoResultThreshold)
                suppressed.Add(movieId);
        }
        return suppressed;
    }

    /// <summary>
    /// Single-source count of active standard (non-public, non-cinema) movies that currently have
    /// unresolved issues under <paramref name="enabledFields"/>, are not manually ignored, and meet
    /// the automatic repeated-no-result threshold. Shared across Dashboard quick-read, Dashboard counts
    /// refresh, and MetadataHealthReader so all views display identical numbers.
    /// </summary>
    public static async Task<long> CountActiveAutoSuppressedMoviesAsync(
        SqliteConnection connection,
        IReadOnlyList<string> enabledFields,
        CancellationToken token = default)
    {
        HashSet<long> autoSuppressed = await ReadAutoSuppressedMovieIdsAsync(connection, token);
        bool subtitleEnabled = IsSubtitleCheckEnabled(enabledFields);
        HashSet<long> autoSuppressedSubtitles = subtitleEnabled
            ? await ReadAutoSuppressedSubtitleMovieIdsAsync(connection, token)
            : [];
        if (autoSuppressed.Count == 0 && autoSuppressedSubtitles.Count == 0)
            return 0;

        bool hasFolderColumn = await SqlitePriority.ColumnExistsAsync(connection, "Libraries", "IsFolder", token);
        bool hasIsPublicSpace = await SqlitePriority.ColumnExistsAsync(connection, "Libraries", "IsPublicSpace", token);
        bool hasIsTmdbMovie = await SqlitePriority.ColumnExistsAsync(connection, "Libraries", "IsTmdbMovie", token);
        bool hasNfoDocuments = await SqlitePriority.TableExistsAsync(connection, "NfoDocuments", token);
        bool hasDirectors = await SqlitePriority.TableExistsAsync(connection, "Directors", token)
            && await SqlitePriority.TableExistsAsync(connection, "MovieDirectors", token);

        string standard = MetadataHealthDefinition.StandardMovie("m", hasFolderColumn);
        string notPublicOrCinema = MetadataHealthDefinition.NotPublicOrCinemaMovie("m", hasIsPublicSpace, hasIsTmdbMovie);
        var activeQualified = new HashSet<long>();

        if (autoSuppressed.Count > 0) {
            HashSet<long> manualIgnored = await ReadManualIgnoredMovieIdsAsync(connection, token);
            long[] candidateIds = autoSuppressed.Where(id => !manualIgnored.Contains(id)).ToArray();
            if (candidateIds.Length > 0) {
                string completeCondition = MetadataHealthDefinition.Complete("m", enabledFields, hasNfoDocuments, hasDirectors);
                await using SqliteCommand cmd = connection.CreateCommand();
                cmd.CommandText = $"""
                    SELECT m.Id
                      FROM Movies m
                     WHERE m.Id IN (SELECT value FROM json_each($ids))
                       AND {standard}
                       AND {notPublicOrCinema}
                       AND NOT ({completeCondition})
                    """;
                cmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(candidateIds));
                await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) activeQualified.Add(reader.GetInt64(0));
            }
        }

        if (autoSuppressedSubtitles.Count > 0) {
            HashSet<long> manualIgnoredSub = await ReadManualIgnoredSubtitleMovieIdsAsync(connection, token);
            HashSet<long> hardcodedSub = await ReadHardcodedSubtitleMovieIdsAsync(connection, token);
            long[] subCandidateIds = autoSuppressedSubtitles
                .Where(id => !manualIgnoredSub.Contains(id) && !hardcodedSub.Contains(id) && !activeQualified.Contains(id))
                .ToArray();
            if (subCandidateIds.Length > 0) {
                await using SqliteCommand cmd = connection.CreateCommand();
                cmd.CommandText = $"""
                    SELECT m.Id
                      FROM Movies m
                     WHERE m.Id IN (SELECT value FROM json_each($ids))
                       AND {standard}
                       AND {notPublicOrCinema}
                    """;
                cmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(subCandidateIds));
                await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) activeQualified.Add(reader.GetInt64(0));
            }
        }

        return activeQualified.Count;
    }

    public static async Task<HashSet<long>> ReadManualIgnoredSubtitleMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null) =>
        await ReadLongSetSettingAsync(connection, SubtitleIgnoredMovieIdsSettingKey, token, transaction);

    public static async Task<HashSet<long>> ReadIgnoredSubtitleMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        HashSet<long> result = await ReadManualIgnoredSubtitleMovieIdsAsync(connection, token, transaction);
        if (await ReadHideRepeatedNoResultAsync(connection, token, transaction)) {
            HashSet<long> autoSuppressed = await ReadAutoSuppressedSubtitleMovieIdsAsync(connection, token, transaction);
            result.UnionWith(autoSuppressed);
        }
        return result;
    }

    public static async Task<HashSet<long>> ReadHardcodedSubtitleMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null) =>
        await ReadLongSetSettingAsync(connection, HardcodedSubtitleMovieIdsSettingKey, token, transaction);

    private static async Task<HashSet<long>> ReadLongSetSettingAsync(SqliteConnection connection, string settingKey, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        var result = new HashSet<long>();
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, transaction))
            return result;
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key";
        command.Parameters.AddWithValueSafe("$key", settingKey);
        string? raw = Convert.ToString(await command.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(raw)) return result;
        try {
            long[]? parsed = JsonSerializer.Deserialize<long[]>(raw);
            if (parsed is not null) {
                foreach (long id in parsed) {
                    if (id > 0) result.Add(id);
                }
            }
        } catch (JsonException) { }
        return result;
    }

    public static async Task<HashSet<long>> ReadIgnoredMovieIdsAsync(SqliteConnection connection, CancellationToken token = default, SqliteTransaction? transaction = null)
    {
        HashSet<long> result = await ReadManualIgnoredMovieIdsAsync(connection, token, transaction);
        if (await ReadHideRepeatedNoResultAsync(connection, token, transaction)) {
            HashSet<long> autoSuppressed = await ReadAutoSuppressedMovieIdsAsync(connection, token, transaction);
            result.UnionWith(autoSuppressed);
        }
        return result;
    }

    public static async Task RecordNoResultAttemptAsync(string databasePath, long movieId, string kind, CancellationToken token = default)
    {
        if (movieId <= 0) return;
        try {
            await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using SqliteConnection connection = await OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
                await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
                Dictionary<long, MetadataHealthNoResultState> map = await ReadNoResultAttemptMapAsync(connection, ct, tx);
                map.TryGetValue(movieId, out MetadataHealthNoResultState? cur);
                cur ??= new MetadataHealthNoResultState();
                map[movieId] = kind switch {
                    "deep" => cur with { Deep = cur.Deep + 1 },
                    "ai" => cur with { Ai = cur.Ai + 1 },
                    "subtitle" => cur with { Subtitle = cur.Subtitle + 1 },
                    _ => cur with { Normal = cur.Normal + 1 },
                };
                await WriteNoResultAttemptMapAsync(connection, tx, map, ct);
                await tx.CommitAsync(ct);
            }, token, maxAttempts: 4);
        } catch (SqliteException) { }
    }

    public static async Task ClearNoResultAttemptsAsync(string databasePath, long movieId, CancellationToken token = default)
    {
        if (movieId <= 0) return;
        try {
            await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using SqliteConnection connection = await OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
                await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
                Dictionary<long, MetadataHealthNoResultState> map = await ReadNoResultAttemptMapAsync(connection, ct, tx);
                map.TryGetValue(movieId, out MetadataHealthNoResultState? cur);
                int preserveSub = cur?.Subtitle ?? 0;
                map[movieId] = new MetadataHealthNoResultState(0, 0, 0, DateTimeOffset.UtcNow.ToString("O"), preserveSub);
                await WriteNoResultAttemptMapAsync(connection, tx, map, ct);
                await tx.CommitAsync(ct);
            }, token, maxAttempts: 4);
        } catch (SqliteException) { }
    }

    public static async Task ClearSubtitleNoResultAttemptsAsync(string databasePath, long movieId, CancellationToken token = default)
    {
        if (movieId <= 0) return;
        try {
            await SqliteBusyRetry.ExecuteAsync(async ct => {
                await using SqliteConnection connection = await OpenAsync(databasePath, SqliteOpenMode.ReadWrite, ct);
                await using SqliteTransaction tx = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
                Dictionary<long, MetadataHealthNoResultState> map = await ReadNoResultAttemptMapAsync(connection, ct, tx);
                map.TryGetValue(movieId, out MetadataHealthNoResultState? cur);
                cur ??= new MetadataHealthNoResultState();
                map[movieId] = cur with { Subtitle = 0, ResetAt = DateTimeOffset.UtcNow.ToString("O") };
                await WriteNoResultAttemptMapAsync(connection, tx, map, ct);
                await RemoveSubtitleCooldownEntriesAsync(connection, tx, [movieId], ct);
                await tx.CommitAsync(ct);
            }, token, maxAttempts: 4);
        } catch (SqliteException) { }
    }

    private static async Task RemoveSubtitleCooldownEntriesAsync(SqliteConnection connection, SqliteTransaction tx, IReadOnlyCollection<long> movieIds, CancellationToken token)
    {
        if (movieIds.Count == 0) return;
        await using SqliteCommand readCmd = connection.CreateCommand();
        readCmd.Transaction = tx;
        readCmd.CommandText = "SELECT ValueJson FROM AppSettings WHERE Key=$key";
        readCmd.Parameters.AddWithValueSafe("$key", SubtitleNoResultCooldownSettingKey);
        string? raw = Convert.ToString(await readCmd.ExecuteScalarAsync(token));
        if (string.IsNullOrWhiteSpace(raw)) return;
        try {
            var cooldown = JsonSerializer.Deserialize<Dictionary<string, long>>(raw);
            if (cooldown is null || cooldown.Count == 0) return;
            var idSet = new HashSet<long>(movieIds);
            bool removedAny = false;
            foreach (string key in cooldown.Keys.ToArray()) {
                int sep = key.IndexOf(':');
                string idPart = sep > 0 ? key[..sep] : key;
                if (long.TryParse(idPart, out long id) && idSet.Contains(id)) {
                    cooldown.Remove(key);
                    removedAny = true;
                }
            }
            if (!removedAny) return;
            await SqliteQueryHelpers.WriteSettingAsync(
                connection, tx, SubtitleNoResultCooldownSettingKey, JsonSerializer.Serialize(cooldown), "json", token: token);
        } catch (JsonException) { }
    }

    private static Task WriteNoResultAttemptMapAsync(SqliteConnection connection, SqliteTransaction tx,
        Dictionary<long, MetadataHealthNoResultState> map, CancellationToken token) =>
        SqliteQueryHelpers.WriteSettingAsync(
            connection,
            tx,
            NoResultAttemptsSettingKey,
            JsonSerializer.Serialize(map.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value)),
            "json",
            token: token);

    public static string IgnoredMovieIdsSqlCondition(string movieAlias, IReadOnlyCollection<long> ignoredIds) =>
        ignoredIds.Count == 0 ? "0=1" : $"{movieAlias}.Id IN ({string.Join(',', ignoredIds)})";

    public static async Task WriteEnabledFieldsAsync(SqliteConnection connection, SqliteTransaction? transaction,
        IReadOnlyList<string> enabledFields, CancellationToken token = default)
    {
        string at = DateTimeOffset.UtcNow.ToString("O");
        IReadOnlyList<string> normalized = NormalizeEnabledFields(enabledFields);
        await SqliteQueryHelpers.WriteSettingAsync(
            connection, transaction, EnabledFieldsSettingKey, JsonSerializer.Serialize(normalized), "json", at, token);
        await SqliteQueryHelpers.WriteSettingAsync(
            connection, transaction, SubtitleRuleConfiguredSettingKey, "true", "boolean", at, token);
    }

    public static async Task<MetadataHealthIgnoreResult> UpdateIgnoredMovieIdsAsync(
        string databasePath,
        IReadOnlyList<long> movieIds,
        bool ignore,
        CancellationToken token = default)
    {
        long[] targetIds = (movieIds ?? []).Where(id => id > 0).Distinct().ToArray();
        if (targetIds.Length == 0) {
            await using var readDb = await OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            HashSet<long> existing = await ReadManualIgnoredMovieIdsAsync(readDb, token);
            long[] sortedExisting = existing.OrderBy(id => id).ToArray();
            return new(false, 0, sortedExisting.Length, sortedExisting, "未选择有效影片。");
        }

        await using SqliteConnection connection = await OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token);

        HashSet<long> current = await ReadManualIgnoredMovieIdsAsync(connection, token, transaction);
        long changedCount = 0;
        bool manualChanged = false;
        bool noResultReset = false;

        if (ignore) {
            var validIds = new HashSet<long>();
            await using (SqliteCommand checkCmd = connection.CreateCommand()) {
                checkCmd.Transaction = transaction;
                checkCmd.CommandText = "SELECT Id FROM Movies WHERE Id IN (SELECT value FROM json_each($ids))";
                checkCmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(targetIds));
                await using SqliteDataReader reader = await checkCmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) validIds.Add(reader.GetInt64(0));
            }
            foreach (long id in targetIds) {
                if (validIds.Contains(id) && current.Add(id)) {
                    changedCount++;
                    manualChanged = true;
                }
            }
        } else {
            HashSet<long> autoSuppressed = await ReadAutoSuppressedMovieIdsAsync(connection, token, transaction);
            Dictionary<long, MetadataHealthNoResultState>? attemptMap = null;
            string nowIso = DateTimeOffset.UtcNow.ToString("O");
            foreach (long id in targetIds) {
                bool removedManual = current.Remove(id);
                if (removedManual) manualChanged = true;
                bool wasAuto = autoSuppressed.Contains(id);
                if (wasAuto) {
                    attemptMap ??= await ReadNoResultAttemptMapAsync(connection, token, transaction);
                    attemptMap.TryGetValue(id, out MetadataHealthNoResultState? cur);
                    int preserveSub = cur?.Subtitle ?? 0;
                    attemptMap[id] = new MetadataHealthNoResultState(0, 0, 0, nowIso, preserveSub);
                    noResultReset = true;
                }
                if (removedManual || wasAuto) changedCount++;
            }
            if (noResultReset && attemptMap is not null)
                await WriteNoResultAttemptMapAsync(connection, transaction, attemptMap, token);
        }

        long[] sorted = current.OrderBy(id => id).ToArray();
        if (manualChanged) {
            await SqliteQueryHelpers.WriteSettingAsync(
                connection, transaction, IgnoredMovieIdsSettingKey, JsonSerializer.Serialize(sorted), "json", token: token);
        }

        if (changedCount > 0) await transaction.CommitAsync(token);
        else await transaction.RollbackAsync(token);

        string msg = ignore
            ? (changedCount > 0 ? $"已忽略 {changedCount} 部影片的资料缺项检查。" : "所选影片已在忽略列表中。")
            : (changedCount > 0
                ? (noResultReset ? $"已恢复 {changedCount} 部影片的资料缺项检查（同时已清零无结果自动排除计数）。" : $"已恢复 {changedCount} 部影片的资料缺项检查。")
                : "所选影片当前不在忽略列表中。");

        return new(changedCount > 0, changedCount, sorted.Length, sorted, msg);
    }

    public static async Task<MetadataHealthIgnoreResult> UpdateIgnoredSubtitleMovieIdsAsync(
        string databasePath,
        IReadOnlyList<long> movieIds,
        bool ignore,
        CancellationToken token = default)
    {
        long[] targetIds = (movieIds ?? []).Where(id => id > 0).Distinct().ToArray();
        if (targetIds.Length == 0) {
            await using var readDb = await OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            HashSet<long> existing = await ReadManualIgnoredSubtitleMovieIdsAsync(readDb, token);
            long[] sortedExisting = existing.OrderBy(id => id).ToArray();
            return new(false, 0, sortedExisting.Length, sortedExisting, "未选择有效影片。");
        }

        await using SqliteConnection connection = await OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token);

        HashSet<long> current = await ReadManualIgnoredSubtitleMovieIdsAsync(connection, token, transaction);
        long changedCount = 0;
        bool manualChanged = false;
        bool noResultReset = false;

        if (ignore) {
            var validIds = new HashSet<long>();
            await using (SqliteCommand checkCmd = connection.CreateCommand()) {
                checkCmd.Transaction = transaction;
                checkCmd.CommandText = "SELECT Id FROM Movies WHERE Id IN (SELECT value FROM json_each($ids))";
                checkCmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(targetIds));
                await using SqliteDataReader reader = await checkCmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) validIds.Add(reader.GetInt64(0));
            }
            foreach (long id in targetIds) {
                if (validIds.Contains(id) && current.Add(id)) {
                    changedCount++;
                    manualChanged = true;
                }
            }
        } else {
            HashSet<long> autoSuppressed = await ReadAutoSuppressedSubtitleMovieIdsAsync(connection, token, transaction);
            Dictionary<long, MetadataHealthNoResultState>? attemptMap = null;
            var resetIds = new List<long>();
            string nowIso = DateTimeOffset.UtcNow.ToString("O");
            foreach (long id in targetIds) {
                bool removedManual = current.Remove(id);
                if (removedManual) manualChanged = true;
                bool wasAuto = autoSuppressed.Contains(id);
                if (wasAuto) {
                    attemptMap ??= await ReadNoResultAttemptMapAsync(connection, token, transaction);
                    attemptMap.TryGetValue(id, out MetadataHealthNoResultState? cur);
                    cur ??= new MetadataHealthNoResultState();
                    attemptMap[id] = cur with { Subtitle = 0, ResetAt = nowIso };
                    resetIds.Add(id);
                    noResultReset = true;
                }
                if (removedManual || wasAuto) changedCount++;
            }
            if (noResultReset && attemptMap is not null) {
                await WriteNoResultAttemptMapAsync(connection, transaction, attemptMap, token);
                await RemoveSubtitleCooldownEntriesAsync(connection, transaction, resetIds, token);
            }
        }

        long[] sorted = current.OrderBy(id => id).ToArray();
        if (manualChanged) {
            await SqliteQueryHelpers.WriteSettingAsync(
                connection, transaction, SubtitleIgnoredMovieIdsSettingKey, JsonSerializer.Serialize(sorted), "json", token: token);
        }

        if (changedCount > 0) await transaction.CommitAsync(token);
        else await transaction.RollbackAsync(token);

        string msg = ignore
            ? (changedCount > 0 ? $"已忽略 {changedCount} 部影片的缺少字幕检查。" : "所选影片已在字幕忽略列表中。")
            : (changedCount > 0
                ? (noResultReset ? $"已恢复 {changedCount} 部影片的缺少字幕检查（同时已清零无结果自动排除计数）。" : $"已恢复 {changedCount} 部影片的缺少字幕检查。")
                : "所选影片当前不在字幕忽略列表中。");

        return new(changedCount > 0, changedCount, sorted.Length, sorted, msg);
    }

    public static async Task<HardcodedSubtitleMarkResult> UpdateHardcodedSubtitleMovieIdsAsync(
        string databasePath,
        IReadOnlyList<long> movieIds,
        bool hardcoded,
        CancellationToken token = default)
    {
        long[] targetIds = (movieIds ?? []).Where(id => id > 0).Distinct().ToArray();
        if (targetIds.Length == 0) {
            await using var readDb = await OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);
            HashSet<long> existing = await ReadHardcodedSubtitleMovieIdsAsync(readDb, token);
            return new(false, 0, 0, existing.Count, "未选择有效影片。");
        }

        await using SqliteConnection connection = await OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);
        await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(token);

        HashSet<long> current = await ReadHardcodedSubtitleMovieIdsAsync(connection, token, transaction);
        long changedCount = 0;
        var newlyMarked = new List<long>();
        var unmarkedIds = new List<long>();
        long? touchedSubtitleTagId = null;
        bool hasTagsAndLinks = await SqlitePriority.TableExistsAsync(connection, "Tags", token, transaction)
            && await SqlitePriority.TableExistsAsync(connection, "MovieTags", token, transaction);
        bool hasExclusions = await SqlitePriority.TableExistsAsync(connection, "MovieTagExclusions", token, transaction);
        bool hasTagSortCache = await SqlitePriority.TableExistsAsync(connection, "TagSortCache", token, transaction);

        if (hardcoded) {
            var validIds = new HashSet<long>();
            await using (SqliteCommand checkCmd = connection.CreateCommand()) {
                checkCmd.Transaction = transaction;
                checkCmd.CommandText = "SELECT Id FROM Movies WHERE Id IN (SELECT value FROM json_each($ids))";
                checkCmd.Parameters.AddWithValueSafe("$ids", JsonSerializer.Serialize(targetIds));
                await using SqliteDataReader reader = await checkCmd.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) validIds.Add(reader.GetInt64(0));
            }
            foreach (long id in targetIds) {
                if (validIds.Contains(id) && current.Add(id)) {
                    changedCount++;
                    newlyMarked.Add(id);
                }
            }
            // Attach existing "字幕" tag so badges/filters/browser extension immediately reflect HasSubtitle=true.
            if (validIds.Count > 0 && hasTagsAndLinks) {
                string now = DateTimeOffset.UtcNow.ToString("O");
                string tagName = FilenameSuffixTagService.SubtitleTag;
                string normalizedTag = tagName.Trim().ToLowerInvariant();
                long? tagId = null;
                await using (SqliteCommand findTag = connection.CreateCommand()) {
                    findTag.Transaction = transaction;
                    findTag.CommandText = "SELECT Id FROM Tags WHERE Name=$name OR NormalizedName=$norm LIMIT 1";
                    findTag.Parameters.AddWithValueSafe("$name", tagName);
                    findTag.Parameters.AddWithValueSafe("$norm", normalizedTag);
                    object? found = await findTag.ExecuteScalarAsync(token);
                    if (found is not null && found != DBNull.Value) tagId = Convert.ToInt64(found);
                }
                if (tagId is null) {
                    bool hasCatCol = await SqlitePriority.ColumnExistsAsync(connection, "Tags", "CategoryId", token, transaction);
                    long? catId = null;
                    if (hasCatCol && await SqlitePriority.TableExistsAsync(connection, "TagCategories", token, transaction)) {
                        await using SqliteCommand findCat = connection.CreateCommand();
                        findCat.Transaction = transaction;
                        findCat.CommandText = "SELECT Id FROM TagCategories WHERE Name=$name LIMIT 1";
                        findCat.Parameters.AddWithValueSafe("$name", FilenameSuffixTagService.SubtitleCategory);
                        object? catObj = await findCat.ExecuteScalarAsync(token);
                        if (catObj is not null && catObj != DBNull.Value) catId = Convert.ToInt64(catObj);
                    }
                    await using SqliteCommand insTag = connection.CreateCommand();
                    insTag.Transaction = transaction;
                    if (hasCatCol && catId.HasValue) {
                        insTag.CommandText = "INSERT INTO Tags(Name,NormalizedName,Source,CategoryId,CreatedAt,UpdatedAt) VALUES($name,$norm,'User',$cat,$now,$now); SELECT last_insert_rowid();";
                        insTag.Parameters.AddWithValueSafe("$cat", catId.Value);
                    } else {
                        insTag.CommandText = "INSERT INTO Tags(Name,NormalizedName,Source,CreatedAt,UpdatedAt) VALUES($name,$norm,'User',$now,$now); SELECT last_insert_rowid();";
                    }
                    insTag.Parameters.AddWithValueSafe("$name", tagName);
                    insTag.Parameters.AddWithValueSafe("$norm", normalizedTag);
                    insTag.Parameters.AddWithValueSafe("$now", now);
                    object? inserted = await insTag.ExecuteScalarAsync(token);
                    if (inserted is not null && inserted != DBNull.Value) tagId = Convert.ToInt64(inserted);
                }
                if (tagId.HasValue) {
                    touchedSubtitleTagId = tagId.Value;
                    foreach (long id in validIds) {
                        await using SqliteCommand linkCmd = connection.CreateCommand();
                        linkCmd.Transaction = transaction;
                        linkCmd.CommandText = "INSERT OR IGNORE INTO MovieTags(MovieId, TagId, CreatedAt) VALUES($m, $t, $now)";
                        linkCmd.Parameters.AddWithValueSafe("$m", id);
                        linkCmd.Parameters.AddWithValueSafe("$t", tagId.Value);
                        linkCmd.Parameters.AddWithValueSafe("$now", now);
                        await linkCmd.ExecuteNonQueryAsync(token);
                        if (hasExclusions) {
                            await using SqliteCommand clrExcl = connection.CreateCommand();
                            clrExcl.Transaction = transaction;
                            clrExcl.CommandText = "DELETE FROM MovieTagExclusions WHERE MovieId=$m AND TagId=$t";
                            clrExcl.Parameters.AddWithValueSafe("$m", id);
                            clrExcl.Parameters.AddWithValueSafe("$t", tagId.Value);
                            await clrExcl.ExecuteNonQueryAsync(token);
                        }
                    }
                }
            }
            if (newlyMarked.Count > 0)
                await RemoveSubtitleCooldownEntriesAsync(connection, transaction, newlyMarked, token);
        } else {
            foreach (long id in targetIds) {
                if (current.Remove(id)) {
                    changedCount++;
                    unmarkedIds.Add(id);
                }
            }
            // When cancelling "自带字幕", also remove the auto-attached exact "字幕" tag if the movie has
            // no real file-level, sidecar, managed, or cloud subtitle so badges and SubtitleCat sync heal immediately.
            if (unmarkedIds.Count > 0 && hasTagsAndLinks) {
                long? subTagId = null;
                await using (SqliteCommand findTag = connection.CreateCommand()) {
                    findTag.Transaction = transaction;
                    findTag.CommandText = "SELECT Id FROM Tags WHERE Name=$name LIMIT 1";
                    findTag.Parameters.AddWithValueSafe("$name", FilenameSuffixTagService.SubtitleTag);
                    object? found = await findTag.ExecuteScalarAsync(token);
                    if (found is not null && found != DBNull.Value) subTagId = Convert.ToInt64(found);
                }
                if (subTagId.HasValue) {
                    foreach (long id in unmarkedIds) {
                        bool hasRealSub = await FilenameSuffixTagService.MovieHasRealFileOrExternalSubtitleAsync(
                            connection, transaction, id, token);
                        if (!hasRealSub) {
                            await using SqliteCommand delCmd = connection.CreateCommand();
                            delCmd.Transaction = transaction;
                            delCmd.CommandText = "DELETE FROM MovieTags WHERE MovieId=$m AND TagId=$t";
                            delCmd.Parameters.AddWithValueSafe("$m", id);
                            delCmd.Parameters.AddWithValueSafe("$t", subTagId.Value);
                            if (await delCmd.ExecuteNonQueryAsync(token) > 0)
                                touchedSubtitleTagId = subTagId.Value;
                        }
                    }
                }
            }
        }

        long[] sorted = current.OrderBy(id => id).ToArray();
        if (changedCount > 0) {
            await SqliteQueryHelpers.WriteSettingAsync(
                connection, transaction, HardcodedSubtitleMovieIdsSettingKey, JsonSerializer.Serialize(sorted), "json", token: token);

            if (touchedSubtitleTagId.HasValue && hasTagSortCache) {
                await using SqliteCommand cacheCmd = connection.CreateCommand();
                cacheCmd.Transaction = transaction;
                cacheCmd.CommandText = "DELETE FROM TagSortCache WHERE TagId=$t";
                cacheCmd.Parameters.AddWithValueSafe("$t", touchedSubtitleTagId.Value);
                await cacheCmd.ExecuteNonQueryAsync(token);
            }

            foreach (long id in hardcoded ? newlyMarked : unmarkedIds)
                await FilenameSuffixTagService.ReconcileMovieEditionsAndPrimaryAsync(connection, transaction, id, token);

            await transaction.CommitAsync(token);
        } else {
            await transaction.RollbackAsync(token);
        }

        string msg = hardcoded
            ? (changedCount > 0 ? $"已标记 {changedCount} 部影片为自带字幕（后续不再自动补全字幕）。" : "所选影片已标记为自带字幕。")
            : (changedCount > 0 ? $"已取消 {changedCount} 部影片的自带字幕标记。" : "所选影片未设置自带字幕标记。");
        return new(changedCount > 0, changedCount, 0, sorted.Length, msg);
    }

    private static async Task<SqliteConnection> OpenAsync(string databasePath, SqliteOpenMode mode, CancellationToken token)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = databasePath,
            Mode = mode,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString());
        await connection.OpenAsync(token);
        await SqlitePriority.ConfigureConnectionAsync(connection, mode, token);
        return connection;
    }
}
