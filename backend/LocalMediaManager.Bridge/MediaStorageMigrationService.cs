using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace LocalMediaManager.Bridge;

/// <summary>Copies only LMM-managed resources when the MediaStorage root changes.</summary>
internal sealed class MediaStorageMigrationService
{
    private static readonly HashSet<string> ManagedSubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt"
    };

    public sealed record MigrationSummary(int CopiedFiles, int UpdatedRows, int SkippedMissingFiles);

    internal sealed record PathRow(string Table, string KeyColumn, string Column, long Id, string Path, string MatchedRoot, string RelativePath);

    internal sealed record CopyPlanItem(string SourcePath, string DestinationPath, long Bytes);

    internal sealed record MigrationPlan(
        IReadOnlyList<PathRow> Rows,
        IReadOnlyList<CopyPlanItem> FilesToCopy,
        int SkippedMissingFiles,
        long TotalBytes,
        string NormalizedNewPhysical,
        string EffectiveDbTarget);

    private const int StreamBufferBytes = 256 * 1024;
    private const long YieldIntervalBytes = 2L * 1024 * 1024;

    public Task<MigrationSummary> MigrateAsync(SqliteConnection connection, SqliteTransaction transaction, string oldRoot, string newRoot, CancellationToken token) =>
        MigrateAsync(connection, transaction, [oldRoot], newRoot, targetDbRoot: null, token);

    internal async Task<MigrationPlan> BuildPlanAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<string> oldRoots,
        string newPhysicalRoot,
        string? targetDbRoot,
        CancellationToken token)
    {
        string normalizedNewPhysical = NormalizeRoot(newPhysicalRoot);
        string effectiveDbTarget = string.IsNullOrWhiteSpace(targetDbRoot)
            ? normalizedNewPhysical
            : NormalizeTargetDbRoot(targetDbRoot);
        List<string> normalizedOldRoots = oldRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(NormalizeRoot)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(root => root.Length)
            .ToList();
        if (normalizedOldRoots.Count == 0)
            return new([], [], 0, 0, normalizedNewPhysical, effectiveDbTarget);
        if (normalizedOldRoots.Count == 1
            && string.Equals(normalizedOldRoots[0], normalizedNewPhysical, StringComparison.OrdinalIgnoreCase)
            && string.Equals(normalizedOldRoots[0], effectiveDbTarget, StringComparison.OrdinalIgnoreCase))
            return new([], [], 0, 0, normalizedNewPhysical, effectiveDbTarget);

        List<PathRow> rows = await ReadRowsAsync(connection, transaction, normalizedOldRoots, token);
        List<(string SourcePath, string RelativePath)> subtitleFiles = ReadManagedSubtitleFiles(normalizedOldRoots, normalizedNewPhysical);
        var filesToCopy = new List<CopyPlanItem>();
        var processedPhysicalPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skippedMissing = 0;
        long totalBytes = 0;

        foreach (PathRow row in rows)
        {
            token.ThrowIfCancellationRequested();
            string physicalDest = Path.Combine(normalizedNewPhysical, row.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            string? physicalSource = ResolvePhysicalSource(row.Path, row.RelativePath, normalizedOldRoots);
            if (physicalSource is null)
            {
                skippedMissing++;
                continue;
            }
            if (string.Equals(Path.GetFullPath(physicalSource), Path.GetFullPath(physicalDest), StringComparison.OrdinalIgnoreCase))
                continue;
            if (processedPhysicalPairs.Add(physicalDest))
            {
                long size = TryGetFileLength(physicalSource);
                filesToCopy.Add(new(physicalSource, physicalDest, size));
                totalBytes += size;
            }
        }
        foreach ((string subtitleSource, string relativePath) in subtitleFiles)
        {
            token.ThrowIfCancellationRequested();
            string physicalDest = Path.Combine(normalizedNewPhysical, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (string.Equals(Path.GetFullPath(subtitleSource), Path.GetFullPath(physicalDest), StringComparison.OrdinalIgnoreCase))
                continue;
            if (processedPhysicalPairs.Add(physicalDest))
            {
                long size = TryGetFileLength(subtitleSource);
                filesToCopy.Add(new(subtitleSource, physicalDest, size));
                totalBytes += size;
            }
        }

        return new(rows, filesToCopy, skippedMissing, totalBytes, normalizedNewPhysical, effectiveDbTarget);
    }

    public async Task<MigrationSummary> MigrateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<string> oldRoots,
        string newPhysicalRoot,
        string? targetDbRoot,
        CancellationToken token)
    {
        MigrationPlan plan = await BuildPlanAsync(connection, transaction, oldRoots, newPhysicalRoot, targetDbRoot, token);
        if (plan.Rows.Count == 0 && plan.FilesToCopy.Count == 0)
            return new(0, 0, plan.SkippedMissingFiles);

        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int copiedFiles = 0;
        try
        {
            foreach (CopyPlanItem item in plan.FilesToCopy)
            {
                if (await CopyStreamVerifiedAsync(item.SourcePath, item.DestinationPath, created, null, null, token))
                    copiedFiles++;
            }
            int updatedRows = await ApplyDatabaseUpdatesAsync(connection, transaction, plan.Rows, plan.EffectiveDbTarget, token);
            return new(copiedFiles, updatedRows, plan.SkippedMissingFiles);
        }
        catch
        {
            CleanupCreatedFiles(created);
            throw;
        }
    }

    internal static async Task<int> ApplyDatabaseUpdatesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<PathRow> rows,
        string effectiveDbTarget,
        CancellationToken token)
    {
        int updatedRows = 0;
        foreach (PathRow row in rows)
        {
            string dbDestination = CombineTargetDbPath(effectiveDbTarget, row.RelativePath);
            if (!string.Equals(row.Path, dbDestination, StringComparison.Ordinal))
            {
                await UpdateAsync(connection, transaction, row, dbDestination, token);
                updatedRows++;
            }
        }
        return updatedRows;
    }

    internal static void CleanupCreatedFiles(IEnumerable<string> createdPaths)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in createdPaths.OrderByDescending(value => value.Length))
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir)) dirs.Add(dir);
            }
            catch { }
        }
        foreach (string dir in dirs.OrderByDescending(value => value.Length))
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir, recursive: false);
            }
            catch { }
        }
    }

    internal static async Task<long> ComputeDirectoryBytesSafeAsync(string? root, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return 0;
        long total = 0;
        int visited = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string current = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(current).EnumerateFileSystemInfos(); }
            catch { continue; }
            foreach (FileSystemInfo entry in entries)
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null)
                    continue;
                if (entry is DirectoryInfo subDir)
                {
                    stack.Push(subDir.FullName);
                }
                else if (entry is FileInfo fi)
                {
                    try { total += fi.Length; } catch { }
                    visited++;
                    if (visited % 256 == 0)
                        await Task.Yield();
                }
            }
        }
        return total;
    }

    private static long TryGetFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private static string? ResolvePhysicalSource(string rowPath, string relativePath, IReadOnlyList<string> oldRoots)
    {
        try
        {
            if (File.Exists(rowPath)) return rowPath;
        }
        catch { }
        string osRel = relativePath.Replace('/', Path.DirectorySeparatorChar);
        foreach (string root in oldRoots)
        {
            try
            {
                string candidate = Path.Combine(root, osRel);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static List<(string SourcePath, string RelativePath)> ReadManagedSubtitleFiles(IReadOnlyList<string> oldRoots, string excludeRoot)
    {
        var files = new List<(string SourcePath, string RelativePath)>();
        var seenRelative = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in oldRoots)
        {
            if (string.Equals(root, excludeRoot, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Directory.Exists(root)) continue;
            IEnumerable<DirectoryInfo> movieDirs;
            try { movieDirs = new DirectoryInfo(root).EnumerateDirectories(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (DirectoryInfo movieDir in movieDirs)
            {
                if (movieDir.Name.StartsWith('.')) continue;
                if ((movieDir.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                AddManagedSubtitleFiles(root, movieDir, files, seenRelative);
                DirectoryInfo subDir = new(Path.Combine(movieDir.FullName, "subtitles"));
                if (subDir.Exists && (subDir.Attributes & FileAttributes.ReparsePoint) == 0)
                    AddManagedSubtitleFiles(root, subDir, files, seenRelative);
            }
        }
        return files;
    }

    private static void AddManagedSubtitleFiles(string root, DirectoryInfo directory, List<(string SourcePath, string RelativePath)> files, HashSet<string> seenRelative)
    {
        try
        {
            foreach (FileInfo file in directory.EnumerateFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.LinkTarget is not null) continue;
                if (!ManagedSubtitleExtensions.Contains(file.Extension)) continue;
                string rel = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
                if (seenRelative.Add(rel))
                    files.Add((file.FullName, rel));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<List<PathRow>> ReadRowsAsync(SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyList<string> roots, CancellationToken token)
    {
        var rows = new List<PathRow>();
        await ReadTableAsync("Movies", "Id", "NfoPath");
        await ReadTableAsync("Images", "Id", "FilePath");
        await ReadTableAsync("NfoDocuments", "Id", "FilePath");
        await ReadTableAsync("ImageCacheEntries", "Id", "CachePath");
        await ReadTableAsync("ImageCacheEntries", "Id", "SourceImagePath");
        await ReadTableAsync("GeneratedCoverInfo", "MovieId", "GeneratedCoverPath");
        return rows;

        async Task ReadTableAsync(string table, string keyColumn, string column)
        {
            if (!await TableExistsAsync(table)) return;
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT {keyColumn}, {column} FROM {table} WHERE trim(COALESCE({column},''))<>''";
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                if (reader.IsDBNull(1)) continue;
                string path = reader.GetString(1);
                if (TryMatchOldRoot(path, roots, out string matchedRoot, out string relativePath))
                    rows.Add(new(table, keyColumn, column, reader.GetInt64(0), path, matchedRoot, relativePath));
            }
        }

        Task<bool> TableExistsAsync(string table) => SqlitePriority.TableExistsAsync(connection, table, token, transaction);
    }

    private static async Task UpdateAsync(SqliteConnection connection, SqliteTransaction transaction, PathRow row, string destination, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE {row.Table} SET {row.Column}=$path WHERE {row.KeyColumn}=$id AND {row.Column}=$old";
        command.Parameters.AddWithValueSafe("$path", destination);
        command.Parameters.AddWithValueSafe("$old", row.Path);
        command.Parameters.AddWithValueSafe("$id", row.Id);
        await command.ExecuteNonQueryAsync(token);
    }

    internal static async Task<bool> CopyStreamVerifiedAsync(
        string source,
        string destination,
        ISet<string> created,
        Action<long>? onBytesCopied,
        Func<CancellationToken, Task>? yieldHook,
        CancellationToken token)
    {
        if (!File.Exists(source)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
        {
            if (!await FilesEqualStreamAsync(source, destination, yieldHook, token))
                throw new IOException($"媒体资源迁移目标已存在且内容不同：{destination}");
            onBytesCopied?.Invoke(TryGetFileLength(source));
            return false;
        }

        byte[] sourceHash;
        byte[] buffer = new byte[StreamBufferBytes];
        long sinceYield = 0;
        string tempDest = destination + $".lmm-mig-{Guid.NewGuid():N}.tmp";
        try
        {
            using (IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, StreamBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(tempDest, FileMode.CreateNew, FileAccess.Write, FileShare.None, StreamBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
                {
                    hasher.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    onBytesCopied?.Invoke(read);
                    sinceYield += read;
                    if (sinceYield >= YieldIntervalBytes)
                    {
                        sinceYield = 0;
                        if (yieldHook is not null) await yieldHook(token);
                    }
                }
                await output.FlushAsync(token);
                sourceHash = hasher.GetHashAndReset();
            }

            byte[] destHash = await ComputeFileSha256StreamAsync(tempDest, buffer, yieldHook, token);
            if (!CryptographicOperations.FixedTimeEquals(sourceHash, destHash))
                throw new IOException($"媒体资源迁移校验失败：{source}");

            File.Move(tempDest, destination);
            created.Add(destination);
            return true;
        }
        catch
        {
            try { if (File.Exists(tempDest)) File.Delete(tempDest); } catch { }
            throw;
        }
    }

    internal static async Task<bool> FilesEqualStreamAsync(
        string left,
        string right,
        Func<CancellationToken, Task>? yieldHook,
        CancellationToken token)
    {
        FileInfo leftInfo = new(left);
        FileInfo rightInfo = new(right);
        if (!leftInfo.Exists || !rightInfo.Exists || leftInfo.Length != rightInfo.Length) return false;
        byte[] buffer = new byte[StreamBufferBytes];
        byte[] leftHash = await ComputeFileSha256StreamAsync(left, buffer, yieldHook, token);
        byte[] rightHash = await ComputeFileSha256StreamAsync(right, buffer, yieldHook, token);
        return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
    }

    private static async Task<byte[]> ComputeFileSha256StreamAsync(
        string path,
        byte[] buffer,
        Func<CancellationToken, Task>? yieldHook,
        CancellationToken token)
    {
        long sinceYield = 0;
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, StreamBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
            sinceYield += read;
            if (sinceYield >= YieldIntervalBytes)
            {
                sinceYield = 0;
                if (yieldHook is not null) await yieldHook(token);
            }
        }
        return hasher.GetHashAndReset();
    }

    private static bool TryMatchOldRoot(string path, IReadOnlyList<string> roots, out string matchedRoot, out string relativePath)
    {
        matchedRoot = string.Empty;
        relativePath = string.Empty;
        string normalizedPosix = path.Replace('\\', '/');
        foreach (string root in roots)
        {
            // Match direct POSIX root (important for Linux container paths and cross-platform tests)
            string rootPosix = root.Replace('\\', '/').TrimEnd('/');
            if (root.StartsWith('/') && !root.StartsWith("//")
                && normalizedPosix.StartsWith(rootPosix + "/", StringComparison.OrdinalIgnoreCase))
            {
                string rel = normalizedPosix[(rootPosix.Length + 1)..];
                if (!string.IsNullOrWhiteSpace(rel) && !rel.Split('/').Any(seg => seg is "." or ".."))
                {
                    matchedRoot = root;
                    relativePath = rel;
                    return true;
                }
            }
            if (IsUnderRoot(path, root))
            {
                string rel = Path.GetRelativePath(root, Path.GetFullPath(path)).Replace('\\', '/');
                if (!string.IsNullOrWhiteSpace(rel) && rel != "." && !rel.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(rel))
                {
                    matchedRoot = root;
                    relativePath = rel;
                    return true;
                }
            }
        }
        return false;
    }

    private static string CombineTargetDbPath(string dbRoot, string relativePath)
    {
        if (dbRoot.StartsWith('/') && !dbRoot.StartsWith("//"))
            return $"{dbRoot.TrimEnd('/')}/{relativePath.Replace('\\', '/').TrimStart('/')}";
        return Path.Combine(dbRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private static bool IsUnderRoot(string path, string root)
    {
        try
        {
            string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullRoot = NormalizeRoot(root);
            return full.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) || full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string NormalizeTargetDbRoot(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//"))
            return trimmed.TrimEnd('/');
        return NormalizeRoot(trimmed);
    }

    private static string NormalizeRoot(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.StartsWith('/') && !trimmed.StartsWith("//") && OperatingSystem.IsWindows())
            return Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
