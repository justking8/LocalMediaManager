using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

/// <summary>
/// Shared lightweight SQLite query helpers to avoid repeating Open/Scalar/Execute boilerplate across services.
/// </summary>
internal static class SqliteQueryHelpers
{
    public static Task<SqliteConnection> OpenReadOnlyAsync(string databasePath, CancellationToken token = default) =>
        SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadOnly, token);

    public static Task<SqliteConnection> OpenReadWriteAsync(string databasePath, CancellationToken token = default) =>
        SqlitePriority.OpenAsync(databasePath, SqliteOpenMode.ReadWrite, token);

    public static string BuildConnectionString(
        string databasePath,
        SqliteOpenMode mode = SqliteOpenMode.ReadWrite,
        SqliteCacheMode cache = SqliteCacheMode.Private) =>
        new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = mode, Cache = cache }.ToString();

    public static SqliteConnection CreateConnection(
        string databasePath,
        SqliteOpenMode mode = SqliteOpenMode.ReadWrite,
        SqliteCacheMode cache = SqliteCacheMode.Private) =>
        new(BuildConnectionString(databasePath, mode, cache));

    public static async Task<string?> ReadSettingRawAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string key,
        CancellationToken token = default)
    {
        if (!await SqlitePriority.TableExistsAsync(connection, "AppSettings", token, transaction))
            return null;
        return await ScalarTextAsync(
            connection,
            transaction,
            "SELECT ValueJson FROM AppSettings WHERE Key=$key",
            token,
            ("$key", key));
    }

    public static Task<int> WriteSettingAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string key,
        string valueJson,
        string valueType = "json",
        string? updatedAt = null,
        CancellationToken token = default) =>
        ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO AppSettings(Key,ValueJson,ValueType,UpdatedAt)
            VALUES($key,$json,$type,$at)
            ON CONFLICT(Key) DO UPDATE SET
                ValueJson=excluded.ValueJson,
                ValueType=excluded.ValueType,
                UpdatedAt=excluded.UpdatedAt
            """,
            token,
            ("$key", key),
            ("$json", valueJson),
            ("$type", valueType),
            ("$at", updatedAt ?? DateTimeOffset.UtcNow.ToString("O")));

    public static async Task<long> ScalarLongAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken token = default,
        params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        if (transaction is not null) cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in parameters)
            cmd.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
        object? result = await cmd.ExecuteScalarAsync(token);
        return result is null || result == DBNull.Value ? 0L : Convert.ToInt64(result);
    }

    public static async Task<string?> ScalarTextAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken token = default,
        params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        if (transaction is not null) cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in parameters)
            cmd.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
        object? result = await cmd.ExecuteScalarAsync(token);
        return result is null || result == DBNull.Value ? null : Convert.ToString(result);
    }

    public static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken token = default,
        params (string Name, object? Value)[] parameters)
    {
        await using SqliteCommand cmd = connection.CreateCommand();
        if (transaction is not null) cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach ((string name, object? value) in parameters)
            cmd.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync(token);
    }

    /// <summary>
    /// Single-source transactional deletion for Movies rows: always removes non-FK-cascading
    /// ExternalIds(EntityType='Movie') rows before deleting from Movies so no orphan ExternalIds remain.
    /// </summary>
    public static async Task<int> DeleteMoviesByIdsInTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyCollection<long> movieIds,
        CancellationToken token = default)
    {
        if (movieIds is null || movieIds.Count == 0) return 0;
        long[] ids = movieIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return 0;
        string idsJson = JsonSerializer.Serialize(ids);
        if (await SqlitePriority.TableExistsAsync(connection, "ExternalIds", token, transaction)) {
            await ExecuteAsync(
                connection,
                transaction,
                "DELETE FROM ExternalIds WHERE EntityType='Movie' AND EntityId IN (SELECT value FROM json_each($ids))",
                token,
                ("$ids", idsJson));
        }
        return await ExecuteAsync(
            connection,
            transaction,
            "DELETE FROM Movies WHERE Id IN (SELECT value FROM json_each($ids))",
            token,
            ("$ids", idsJson));
    }

    /// <summary>
    /// Conditional transactional deletion for Movies rows matching <paramref name="whereClause"/> (referencing alias <c>m</c>).
    /// Collects matching IDs first and delegates to <see cref="DeleteMoviesByIdsInTransactionAsync"/> so ExternalIds are cleaned atomically.
    /// </summary>
    public static async Task<(int Deleted, IReadOnlyList<long> DeletedIds)> DeleteMoviesWhereInTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string whereClause,
        CancellationToken token = default,
        params (string Name, object? Value)[] parameters)
    {
        var ids = new List<long>();
        await using (SqliteCommand sel = connection.CreateCommand()) {
            sel.Transaction = transaction;
            sel.CommandText = $"SELECT m.Id FROM Movies m WHERE {whereClause}";
            foreach ((string name, object? value) in parameters)
                sel.Parameters.AddWithValueSafe(name, value ?? DBNull.Value);
            await using SqliteDataReader reader = await sel.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) ids.Add(reader.GetInt64(0));
        }
        if (ids.Count == 0) return (0, []);
        int deleted = await DeleteMoviesByIdsInTransactionAsync(connection, transaction, ids, token);
        return (deleted, ids);
    }
}
