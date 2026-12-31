using LocalMediaManager.Bridge;
using static BridgeHttpHelpers;

internal static class PublicAccessEndpoints
{
    internal static void MapPublicAccessEndpoints(this WebApplication app)
    {
        app.MapGet("/api/access-lock/status", async (HttpContext context, AccessLockService service, PublicCinemaService publicCinema, CancellationToken token) => {
            AccessLockStatusDto status = service.Status(context);
            bool hasPublicCinema = (status.CamouflageEnabled || !status.Locked)
                && await publicCinema.HasEnabledPublicLibraryAsync(token);
            return Results.Ok(status with { HasPublicCinemaLibrary = hasPublicCinema });
        });
        app.MapPost("/api/access-lock/unlock", (AccessLockUnlockCommand command, HttpContext context, AccessLockService service) => {
            AccessLockResultDto result = service.Unlock(command, context);
            return result.Success ? Results.Ok(result) : Results.Json(result, statusCode: result.RetryAfterSeconds > 0 ? StatusCodes.Status429TooManyRequests : StatusCodes.Status401Unauthorized);
        });
        app.MapPost("/api/access-lock/configure", (AccessLockCommand command, HttpContext context, AccessLockService service) => {
            AccessLockResultDto result = service.Configure(command, context);
            return result.Success
                ? Results.Ok(result)
                : Results.Json(result, statusCode: result.RetryAfterSeconds > 0 ? StatusCodes.Status429TooManyRequests : StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/access-lock/disable", (AccessLockDisableCommand command, HttpContext context, AccessLockService service) => {
            AccessLockResultDto result = service.Disable(command.CurrentPassword, context);
            return result.Success
                ? Results.Ok(result)
                : Results.Json(result, statusCode: result.RetryAfterSeconds > 0 ? StatusCodes.Status429TooManyRequests : StatusCodes.Status401Unauthorized);
        });
        app.MapPost("/api/access-lock/reset", (AccessLockResetCommand command, HttpContext context, AccessLockService service) => {
            AccessLockResultDto result = service.Reset(command, context);
            return result.Success ? Results.Ok(result) : Results.Json(result, statusCode: result.RetryAfterSeconds > 0 ? StatusCodes.Status429TooManyRequests : StatusCodes.Status401Unauthorized);
        });
        app.MapPost("/api/access-lock/idle-auto-lock", (AccessLockIdleAutoLockCommand command, HttpContext context, AccessLockService service) => {
            AccessLockResultDto result = service.SetIdleAutoLock(command.Enabled, context);
            return result.Success ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/access-lock/camouflage", (AccessLockCamouflageCommand command, HttpContext context, AccessLockService service) => {
            AccessLockResultDto result = service.SetCamouflage(command.Enabled, context);
            return result.Success ? Results.Ok(result) : Results.Json(result, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/access-lock/lock", (HttpContext context, AccessLockService service) => Results.Ok(service.Lock(context)));
        app.MapPost("/api/access-lock/lock-all", (HttpContext context, AccessLockService service) => Results.Ok(service.LockAllDevices(context)));

        // Strictly isolated Public Cinema Space read + playback API surface.
        // Allowed only when unlocked OR when CamouflageEnabled is active; every handler
        // independently enforces Libraries.IsEnabled = 1 AND Libraries.IsPublicSpace = 1.
        app.MapGet("/api/public-cinema/overview", async (PublicCinemaService publicCinema, CancellationToken token) =>
            Results.Ok(await publicCinema.GetOverviewAsync(token)));

        app.MapGet("/api/public-cinema/movies", async (string? query, string? genre, long? actorId, long? libraryId,
            string? resolution, string? sort, int? page, int? pageSize, PublicCinemaService publicCinema, CancellationToken token) =>
            Results.Ok(await publicCinema.ListMoviesAsync(query, genre, actorId, libraryId, resolution, sort, page ?? 1, pageSize ?? 24, token)));

        app.MapGet("/api/public-cinema/movies/{movieId:long}", async (long movieId, PublicCinemaService publicCinema, CancellationToken token) => {
            PublicCinemaMovieDetailDto? detail = await publicCinema.GetMovieDetailAsync(movieId, token);
            return detail is null ? Results.NotFound(new { code = "NOT_FOUND", message = "影片不存在。" }) : Results.Ok(detail);
        });

        app.MapGet("/api/public-cinema/actors", async (string? query, PublicCinemaService publicCinema, CancellationToken token) =>
            Results.Ok(await publicCinema.ListActorsAsync(query, token)));

        app.MapGet("/api/public-cinema/genres", async (PublicCinemaService publicCinema, CancellationToken token) =>
            Results.Ok(await publicCinema.ListGenresAsync(token)));

        app.MapGet("/api/public-cinema/images/{movieId:long}/primary", async (long movieId, string? variant, string? source,
            HttpContext context, PublicCinemaService publicCinema, ImageAssetService images, CancellationToken token) => {
            if (!await publicCinema.IsPublicMovieAsync(movieId, token)) return Results.NotFound();
            ImageAssetContent? content = await images.ResolveMovieAsync(movieId, variant ?? "original", source, token);
            return content is null ? Results.NotFound() : CachedImageResult(context, content, longCache: false, accessLockEnabled: true);
        });

        app.MapGet("/api/public-cinema/image-assets/{imageId:long}/content", async (long imageId, string? variant,
            HttpContext context, PublicCinemaService publicCinema, ImageAssetService images, CancellationToken token) => {
            if (!await publicCinema.IsPublicImageAssetAsync(imageId, token)) return Results.NotFound();
            ImageAssetContent? content = await images.ResolveAssetAsync(imageId, variant, token);
            return content is null ? Results.NotFound() : CachedImageResult(context, content, longCache: false, accessLockEnabled: true);
        });

        app.MapGet("/api/public-cinema/actors/{actorId:long}/image", async (long actorId, string? variant,
            HttpContext context, PublicCinemaService publicCinema, ImageAssetService images, CancellationToken token) => {
            if (!await publicCinema.IsPublicActorAsync(actorId, token)) return Results.NotFound();
            ImageAssetContent? content = await images.ResolveActorAsync(actorId, variant, token);
            return content is null ? Results.NotFound() : CachedImageResult(context, content, longCache: false, accessLockEnabled: true);
        });

        app.MapGet("/api/public-cinema/movies/{movieId:long}/stream-ticket", async (long movieId, long? mediaFileId,
            HttpContext context, PublicCinemaService publicCinema, ResourceAccessTicketService tickets,
            AdaptivePlaybackHlsService adaptiveHls, VideoSubtitleService subtitles,
            PlaybackSettingsService playbackSettings, CancellationToken token) => {
            PublicCinemaPlayableFile? file = await publicCinema.ResolvePlayablePublicFileAsync(movieId, mediaFileId, token);
            if (file is null)
                return Results.NotFound(new { code = "NOT_FOUND", message = "未找到可播放的公开影片。" });

            PublicCinemaPlaybackPrefsDto publicPrefs = new();
            try {
                PlaybackSettingsDto ps = await playbackSettings.ReadAsync(token);
                publicPrefs = new(
                    ps.SeekForwardSeconds,
                    ps.SeekBackwardSeconds,
                    ps.DefaultMuted,
                    ps.RememberVolume,
                    ps.Volume,
                    ps.PlaybackRate,
                    ps.RememberProgress,
                    ps.SubtitleFontSize,
                    ps.DefaultMode);
            } catch { }

            ResourceAccessTicket streamTicket = tickets.Issue(file.MediaFileId);
            string escapedTicket = Uri.EscapeDataString(streamTicket.Token);
            var subtitleTracks = new List<PublicCinemaSubtitleTrackDto>();
            try {
                VideoSubtitleListDto subList = await subtitles.ListAsync(movieId, file.MediaFileId, token);
                if (subList.Items.Count > 0) {
                    ResourceAccessTicket subTicket = tickets.Issue(movieId, "subtitle", TimeSpan.FromMinutes(30), "subtitle");
                    string escapedSubTicket = Uri.EscapeDataString(subTicket.Token);
                    foreach (VideoSubtitleTrackDto track in subList.Items) {
                        subtitleTracks.Add(new(
                            track.Index,
                            track.Label,
                            track.Language,
                            track.Format,
                            $"/api/videos/{movieId}/subtitles/{track.Index}/content?mediaFileId={file.MediaFileId}&ticket={escapedSubTicket}"));
                    }
                }
            } catch { }

            if (file.IsRemoteCloud) {
                return Results.Ok(new PublicCinemaStreamTicketDto(
                    streamTicket.Token,
                    streamTicket.ExpiresAt,
                    $"/api/media/{file.MediaFileId}/stream?ticket={escapedTicket}",
                    "direct",
                    null,
                    null,
                    0,
                    null,
                    file.ResolutionHeight > 0 ? file.ResolutionHeight : null,
                    true,
                    file.MediaFileId,
                    subtitleTracks,
                    publicPrefs));
            }

            if (string.IsNullOrWhiteSpace(file.FilePath) || !File.Exists(file.FilePath) || !IsVideoFile(file.FilePath))
                return Results.NotFound(new { code = "LOCAL_FILE_MISSING", message = "影片文件当前不可访问，请检查存储目录连接。" });

            tickets.SetStreamFile(streamTicket.Token, file.MediaFileId, file.FilePath, VideoContentType(file.FilePath));
            PlaybackPlanDto plan = new("direct", 0, null, false, true);
            try { plan = await adaptiveHls.ProbePlaybackPlanAsync(file.FilePath, token, context.Request.Headers.UserAgent.ToString()); } catch { }
            int resolvedHeight = file.ResolutionHeight > 0 ? file.ResolutionHeight : (plan.VideoHeight ?? 0);
            string hlsBase = $"/api/videos/{movieId}/media-files/{file.MediaFileId}/stream/hls/index.m3u8";
            string streamBase = BuildStreamEndpointPath($"/api/videos/{movieId}/media-files/{file.MediaFileId}/stream", file.FilePath);
            return Results.Ok(new PublicCinemaStreamTicketDto(
                streamTicket.Token,
                streamTicket.ExpiresAt,
                $"{streamBase}?ticket={escapedTicket}",
                plan.Mode,
                plan.Mode is not ("direct" or "direct-stream") ? $"{hlsBase}?ticket={escapedTicket}" : null,
                $"{hlsBase}?ticket={escapedTicket}&mode=transcode",
                plan.DurationSeconds,
                plan.RepairReason,
                resolvedHeight > 0 ? resolvedHeight : null,
                false,
                file.MediaFileId,
                subtitleTracks,
                publicPrefs));
        });

        app.MapPost("/api/public-cinema/hls/stop", (PlaybackHlsStopCommand? command, AdaptivePlaybackHlsService adaptiveHls, CompatVideoStreamService compatStream) => {
            int stopped = adaptiveHls.StopSessions(command?.Ticket) + compatStream.StopSessions(command?.Ticket);
            return Results.Ok(new { stopped });
        });
        app.MapGet("/api/settings/direct-web", (DirectWebAccessService service) => Results.Ok(service.Status()));
        app.MapPut("/api/settings/direct-web", (DirectWebAccessUpdateCommand command, DirectWebAccessService service) =>
            Results.Ok(service.SetEnabled(command.Enabled)));

        app.MapPost("/api/remote-auth/pairing-requests", async (RemotePairingCreateCommand command, RemoteDeviceAuthService auth, CancellationToken token) =>
            Results.Ok(await auth.CreatePairingRequestAsync(command.DeviceName, token)));
        app.MapGet("/api/remote-auth/pairing-requests", async (int? limit, RemoteDeviceAuthService auth, CancellationToken token) => Results.Ok(await auth.GetPairingHistoryAsync(limit ?? 50, token)));
        app.MapGet("/api/remote-auth/pairing-requests/pending", async (RemoteDeviceAuthService auth, CancellationToken token) => Results.Ok(await auth.GetPendingPairingsAsync(token)));
        app.MapPost("/api/remote-auth/pairing-requests/{pairingId}/approve", async (string pairingId, RemoteDeviceAuthService auth, CancellationToken token) => { await auth.ApprovePairingAsync(pairingId, true, token); return Results.Ok(); });
        app.MapPost("/api/remote-auth/pairing-requests/{pairingId}/reject", async (string pairingId, RemoteDeviceAuthService auth, CancellationToken token) => { await auth.ApprovePairingAsync(pairingId, false, token); return Results.Ok(); });
        app.MapPost("/api/remote-auth/pairing-requests/{pairingId}/complete", async (string pairingId, RemotePairingCompleteCommand command, RemoteDeviceAuthService auth, CancellationToken token) => Results.Ok(await auth.CompletePairingAsync(pairingId, command.DeviceCode, token)));
        app.MapPost("/api/remote-auth/token/refresh", async (RemoteRefreshCommand command, RemoteDeviceAuthService auth, CancellationToken token) => Results.Ok(await auth.RefreshAsync(command.RefreshToken, token)));
        app.MapGet("/api/remote-auth/devices", async (RemoteDeviceAuthService auth, CancellationToken token) => Results.Ok(await auth.ListDevicesAsync(token)));
        app.MapPost("/api/remote-auth/devices/{deviceId}/revoke", async (string deviceId, RemoteDeviceAuthService auth, CancellationToken token) => { await auth.RevokeDeviceAsync(deviceId, token); return Results.Ok(); });
    }
}
