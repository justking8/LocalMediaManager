using System.Diagnostics;
using System.Security.Cryptography;
using LocalMediaManager.Bridge;
using Microsoft.Data.Sqlite;

internal static class BridgeHttpHelpers
{
    internal static string ResolveInstallRoot(string baseDirectory)
    {
        string current = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        DirectoryInfo? directory = new(current);
        if (directory.Name.Equals("bridge", StringComparison.OrdinalIgnoreCase)
            && directory.Parent?.Name.Equals("resources", StringComparison.OrdinalIgnoreCase) == true
            && directory.Parent.Parent is not null)
        {
            return directory.Parent.Parent.FullName;
        }
        if (directory.Name.Equals("resources", StringComparison.OrdinalIgnoreCase)
            && directory.Parent is not null)
        {
            return directory.Parent.FullName;
        }
        return current;
    }

    internal static Task<SqliteConnection> OpenReadOnlyAsync(string databasePath) =>
        SqlitePriority.OpenReadOnlyAsync(databasePath);

    internal static IResult CachedImageResult(HttpContext context, ImageAssetContent content, bool longCache = false, bool accessLockEnabled = false)
    {
        bool diagEnabled = PerformanceDiagnosticsRuntime.Service?.Enabled == true;
        long started = diagEnabled ? Stopwatch.GetTimestamp() : 0;
        if (!ImageStatMemo.TryGet(content.Path, out long fileLength, out DateTime lastModifiedUtc, out string etag, out string lastModifiedHeader))
            return Results.NotFound();
        string? requestId = null;
        string? pathKey = null;
        if (diagEnabled)
        {
            requestId = PerformanceDiagnosticsRuntime.OperationId.Value ?? "unknown";
            pathKey = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(content.Path)))).ToLowerInvariant()[..16];
            PerformanceDiagnosticsRuntime.Service!.Record("Image", "Response", "IMAGE_FILE_OPEN", 0, "Success", null,
                new Dictionary<string, object?> { ["pathKey"] = pathKey, ["sourceBytes"] = fileLength, ["mime"] = content.ContentType, ["requestId"] = requestId, ["responsePreparation"] = "file-metadata" });
        }
        // When access lock is off and the URL carries a version fingerprint (?v=...),
        // allow the browser/WebView2 to keep the thumbnail across app/PC restarts so
        // cold startups avoid HDD random-I/O bursts. When access lock is enabled,
        // use no-store so protected images are never retained in browser disk cache.
        context.Response.Headers.CacheControl = accessLockEnabled
            ? "private, no-store"
            : (longCache ? "private, max-age=2592000" : "private, max-age=600");
        context.Response.Headers.ETag = etag;
        context.Response.Headers.LastModified = lastModifiedHeader;
        bool notModified = false;
        string ifNoneMatch = context.Request.Headers.IfNoneMatch.ToString();
        if (!string.IsNullOrWhiteSpace(ifNoneMatch)) {
            foreach (string rawTag in ifNoneMatch.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                string candidate = rawTag.StartsWith("W/", StringComparison.OrdinalIgnoreCase) ? rawTag[2..].Trim() : rawTag;
                if (candidate == "*" || string.Equals(candidate, etag, StringComparison.Ordinal)) {
                    notModified = true;
                    break;
                }
            }
        } else if (DateTimeOffset.TryParseExact(
            context.Request.Headers.IfModifiedSince.ToString(),
            "R",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal,
            out DateTimeOffset ims)) {
            long fileSeconds = lastModifiedUtc.Ticks / TimeSpan.TicksPerSecond;
            long imsSeconds = ims.UtcDateTime.Ticks / TimeSpan.TicksPerSecond;
            if (fileSeconds <= imsSeconds) notModified = true;
        }
        if (notModified)
        {
            if (diagEnabled)
                PerformanceDiagnosticsRuntime.Service!.Record("Image", "Response", "IMAGE_RESPONSE_PREPARE", Stopwatch.GetElapsedTime(started).TotalMilliseconds, "NotModified", null,
                    new Dictionary<string, object?> { ["requestId"] = requestId, ["statusCode"] = 304, ["responseBytes"] = 0L, ["pathKey"] = pathKey });
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }
        if (diagEnabled)
            PerformanceDiagnosticsRuntime.Service!.Record("Image", "Response", "IMAGE_RESPONSE_PREPARE", Stopwatch.GetElapsedTime(started).TotalMilliseconds, "Success", null,
                new Dictionary<string, object?> { ["requestId"] = requestId, ["statusCode"] = 200, ["sourceBytes"] = fileLength, ["pathKey"] = pathKey, ["transportBoundary"] = "framework-file-result", ["responseBytesAvailable"] = false });
        return Results.File(content.Path, content.ContentType, enableRangeProcessing: true);
    }

    internal static string CleanArgumentMessage(ArgumentException error)
    {
        string msg = error.Message ?? string.Empty;
        if (!string.IsNullOrEmpty(error.ParamName))
        {
            string suffix = $" (Parameter '{error.ParamName}')";
            if (msg.EndsWith(suffix, StringComparison.Ordinal))
                msg = msg[..^suffix.Length];
        }
        return msg.Trim();
    }

    internal static string ResolveDefaultDataRoot()
    {
        string? explicitRoot = Environment.GetEnvironmentVariable("LMM_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(explicitRoot)) return explicitRoot.Trim();
        string? nextRoot = Environment.GetEnvironmentVariable("LMM_NEXT_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(nextRoot)) return nextRoot.Trim();
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            return Path.Combine(localAppData, "local.media.manager", "数据");
        return Path.Combine(AppContext.BaseDirectory, "data-root");
    }

    internal static async Task<bool> MovieHasCloudMediaFileAsync(string databasePath, long movieId, CancellationToken token, long? mediaFileId = null)
    {
        if (!File.Exists(databasePath)) return false;
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath}");
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = mediaFileId is > 0
            ? """
              SELECT COALESCE(l.StorageType,'local')
                FROM MediaFiles f LEFT JOIN Libraries l ON l.Id=f.LibraryId
               WHERE f.Id=$file AND f.MovieId=$id
              """
            : $"""
              SELECT EXISTS(
                  SELECT 1 FROM MediaFiles f JOIN Libraries l ON l.Id=f.LibraryId
                   WHERE f.MovieId=$id AND f.MediaType='Video'
                     AND COALESCE(l.StorageType,'local') IN {CloudLibraryPolicy.CloudStorageSqlInList})
                AND NOT EXISTS(
                  SELECT 1 FROM MediaFiles local JOIN Libraries ll ON ll.Id=local.LibraryId
                   WHERE local.MovieId=$id AND local.MediaType='Video' AND COALESCE(ll.StorageType,'local')='local')
              """;
        command.Parameters.AddWithValueSafe("$id", movieId);
        if (mediaFileId is > 0) command.Parameters.AddWithValueSafe("$file", mediaFileId.Value);
        object? value = await command.ExecuteScalarAsync(token);
        if (mediaFileId is > 0)
            return value is string storage && CloudLibraryPolicy.IsCloud(storage);
        return Convert.ToInt64(value ?? 0) != 0;
    }

    internal static string BuildStreamEndpointPath(string baseStreamPath, string? filePath)
    {
        string ext = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".iso" or ".rmvb" or ".vob" or ".m2ts" or ".ts"
            ? $"{baseStreamPath}/video{ext}"
            : baseStreamPath;
    }

    internal static bool IsVideoFile(string path) => MediaFileExtensions.IsPlayableVideoFile(path);

    internal static string VideoContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".mov" => "video/quicktime",
        ".ts" or ".m2ts" => "video/mp2t",
        ".avi" => "video/x-msvideo",
        ".wmv" => "video/x-ms-wmv",
        ".flv" => "video/x-flv",
        ".mpg" or ".mpeg" or ".vob" => "video/mpeg",
        ".rmvb" => "application/vnd.rn-realmedia-vbr",
        ".iso" => "application/x-iso9660-image",
        _ => "application/octet-stream",
    };

}

public sealed record PlaybackSourceDto(string Type, string? Path = null, string? Url = null, long? MediaFileId = null, string? Extension = null, string? FnosHostPath = null);
public sealed record FolderCollectionCoverCommand(string Path, long MovieId);
public sealed record PlaybackRecordCommand(long MediaFileId, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string? PlayerName = null);
public sealed record StreamTicketStateCommand(string Token, long ResourceId);
public sealed record PlaybackHlsStopCommand(string? Ticket = null);
public sealed record PlaybackPositionCommand(long PositionSeconds);
public sealed record RemotePairingCreateCommand(string? DeviceName);
public sealed record RemotePairingCompleteCommand(string? DeviceCode);
public sealed record RemoteRefreshCommand(string? RefreshToken);
public sealed record ImageTicketBatchCommand(long[] Ids);
public sealed record FilenameSuffixBackfillCommand(long? LibraryId = null);
public sealed record AmaneWebSessionCommand(string? BaseUrl = null, string? ApiToken = null);
public sealed record AmaneWebSessionResult(string Mode, string TargetUrl, bool SameHost, string Message);
public sealed record ServerInfoDto(string Product, string Version, string ApiVersion, string Platform, int DatabaseSchemaVersion, IReadOnlyDictionary<string, bool> Capabilities);

internal static class AmaneWebSessionHelper
{
    public static async Task<IResult> PrepareAsync(
        AmaneWebSessionCommand? command,
        HttpContext context,
        MetadataProviderSettingsService settingsService)
    {
        AmaneSettingsDto saved = await settingsService.ReadAmaneAsync();
        string rawUrl = !string.IsNullOrWhiteSpace(command?.BaseUrl) ? command.BaseUrl!.Trim() : saved.BaseUrl.Trim();
        string rawToken = !string.IsNullOrWhiteSpace(command?.ApiToken) ? command.ApiToken!.Trim() : saved.ApiToken.Trim();
        return PrepareCore(rawUrl, rawToken, context);
    }

    internal static IResult PrepareCore(string rawUrl, string rawToken, HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)
            || rawUrl.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch))
            || !Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? target)
            || target.Scheme is not ("http" or "https")
            || string.IsNullOrWhiteSpace(target.Host)
            || !string.IsNullOrEmpty(target.UserInfo))
        {
            throw new ArgumentException("Amane 服务地址必须是没有凭据的合法 HTTP 或 HTTPS 网址。");
        }

        string cleanToken = (rawToken ?? string.Empty).Trim();
        string? requestHost = ResolveRequestHost(context);
        bool sameHost = !string.IsNullOrWhiteSpace(requestHost)
            && string.Equals(requestHost, target.Host, StringComparison.OrdinalIgnoreCase);

        if (sameHost && !string.IsNullOrEmpty(cleanToken))
        {
            context.Response.Cookies.Append("amane_token", cleanToken, new CookieOptions
            {
                Path = "/api",
                HttpOnly = true,
                SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax,
                Secure = target.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase),
                MaxAge = TimeSpan.FromDays(30),
            });
            return Results.Ok(new AmaneWebSessionResult(
                "cookie",
                target.AbsoluteUri,
                true,
                "已自动写入同主机登录会话，正在打开 Amane 网页。"));
        }

        if (!string.IsNullOrEmpty(cleanToken))
        {
            return Results.Ok(new AmaneWebSessionResult(
                "clipboard",
                target.AbsoluteUri,
                false,
                "Amane 与当前网页不在同一主机，已尝试复制 API Token，打开后粘贴即可登录。"));
        }

        return Results.Ok(new AmaneWebSessionResult(
            "open",
            target.AbsoluteUri,
            sameHost,
            "当前未填写 Amane API Token，已直接打开 Amane 网页。"));
    }

    internal static string? ResolveRequestHost(HttpContext context)
    {
        string? forwarded = context.Request.Headers["X-Forwarded-Host"].FirstOrDefault();
        string? raw = !string.IsNullOrWhiteSpace(forwarded)
            ? forwarded.Split(',')[0].Trim()
            : context.Request.Host.HasValue ? context.Request.Host.Host : null;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.StartsWith('[') && raw.Contains(']'))
        {
            int close = raw.IndexOf(']');
            return raw[..(close + 1)];
        }
        int colon = raw.IndexOf(':');
        return colon > 0 ? raw[..colon] : raw;
    }
}

public sealed record AutoNetworkDetectCommand(
    ProviderNetworkSettingsDto? Network = null,
    bool? ForceRefresh = true,
    bool? AutoSave = true);

