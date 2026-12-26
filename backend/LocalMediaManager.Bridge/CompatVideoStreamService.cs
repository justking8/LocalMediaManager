using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace LocalMediaManager.Bridge;

public sealed class CompatVideoStreamService(
    FfmpegLocator locator,
    FfmpegPluginSettingsService pluginSettings,
    HardwareTranscodeService? hardwareTranscode = null)
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> activeSessions = new(StringComparer.Ordinal);

    public static string[] BuildDirectStreamFfmpegArguments(
        string videoPath,
        double startSeconds,
        bool copyAudio = false)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
            throw new ArgumentException("视频文件路径不能为空。", nameof(videoPath));

        double safeStart = double.IsFinite(startSeconds) && startSeconds > 0
            ? Math.Min(startSeconds, 86_400d)
            : 0d;

        var args = new List<string>(28) {
            "-hide_banner",
            "-loglevel", "error",
            "-fflags", "+genpts+discardcorrupt",
        };
        if (safeStart > 0.5) {
            args.Add("-ss");
            args.Add(safeStart.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.AddRange([
            "-i", videoPath,
            "-map", "0:v:0",
            "-map", "0:a:0?",
            "-sn",
            "-dn",
            "-avoid_negative_ts", "make_zero",
            "-c:v", "copy",
        ]);

        if (copyAudio) {
            args.AddRange(["-c:a", "copy"]);
            string ext = Path.GetExtension(videoPath).ToLowerInvariant();
            if (ext is ".ts" or ".m2ts" or ".mts" or ".aac")
                args.AddRange(["-bsf:a", "aac_adtstoasc"]);
        } else {
            args.AddRange(["-c:a", "aac", "-ac", "2", "-b:a", "192k"]);
        }

        args.AddRange([
            "-movflags", "frag_keyframe+empty_moov+default_base_moof",
            "-f", "mp4",
            "pipe:1",
        ]);
        return [.. args];
    }

    public static string[] BuildFfmpegArguments(
        string videoPath,
        double startSeconds,
        int threadCount,
        string? vaapiDevice = null,
        bool capSoftwareTo720p = false,
        HardwareEncoderSelection? hardwareEncoder = null)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
            throw new ArgumentException("视频文件路径不能为空。", nameof(videoPath));

        double safeStart = double.IsFinite(startSeconds) && startSeconds > 0
            ? Math.Min(startSeconds, 86_400d)
            : 0d;
        int safeThreads = Math.Clamp(threadCount, 1, 16);
        HardwareEncoderSelection? effectiveHw = hardwareEncoder
            ?? (!string.IsNullOrWhiteSpace(vaapiDevice)
                ? new HardwareEncoderSelection("vaapi", "h264_vaapi", vaapiDevice, "VAAPI")
                : null);
        bool useVaapi = effectiveHw is { Backend: "vaapi" } && !string.IsNullOrWhiteSpace(effectiveHw.DevicePath);

        var args = new List<string>(36);
        if (useVaapi) {
            args.Add("-init_hw_device");
            args.Add($"vaapi=va:{effectiveHw!.DevicePath!}");
            args.Add("-filter_hw_device");
            args.Add("va");
        }
        if (safeStart > 0.5) {
            args.Add("-ss");
            args.Add(safeStart.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.AddRange([
            "-hide_banner",
            "-loglevel", "error",
            "-fflags", "+genpts+discardcorrupt",
            "-i", videoPath,
            "-map", "0:v:0",
            "-map", "0:a:0?",
            "-sn",
            "-dn",
        ]);

        if (useVaapi) {
            args.AddRange([
                "-vf", "yadif=0:-1:1,scale=trunc(iw/2)*2:trunc(ih/2)*2,format=nv12,hwupload",
                "-fps_mode", "vfr",
                "-enc_time_base", "1/90000",
                "-video_track_timescale", "90000",
                "-c:v", "h264_vaapi",
                "-profile:v", "main",
                "-bf", "0",
                "-qp", "22",
                "-g", "15",
            ]);
        } else if (effectiveHw is { Backend: "nvenc" or "qsv" or "amf" }) {
            args.AddRange([
                "-vf", "yadif=0:-1:1,scale=trunc(iw/2)*2:trunc(ih/2)*2,format=nv12",
                "-fps_mode", "vfr",
                "-enc_time_base", "1/90000",
                "-video_track_timescale", "90000",
                "-c:v", effectiveHw.EncoderName,
                "-bf", "0",
                "-g", "15",
            ]);
            if (effectiveHw.Backend == "nvenc")
                args.AddRange(["-preset", "p4", "-rc", "vbr", "-cq", "23"]);
            else if (effectiveHw.Backend == "qsv")
                args.AddRange(["-preset", "veryfast", "-global_quality", "23"]);
            else
                args.AddRange(["-quality", "speed", "-rc", "cqp", "-qp_i", "23", "-qp_p", "23"]);
        } else {
            string scaleExpr = capSoftwareTo720p
                ? "scale=w='max(2,trunc(iw*min(1,720/ih)/2)*2)':h='max(2,trunc(ih*min(1,720/ih)/2)*2)':flags=fast_bilinear"
                : "scale=trunc(iw/2)*2:trunc(ih/2)*2";
            args.AddRange([
                "-vf", $"yadif=0:-1:1,{scaleExpr},format=yuv420p",
                "-fps_mode", "vfr",
                "-enc_time_base", "1/90000",
                "-video_track_timescale", "90000",
                "-c:v", "libx264",
                "-preset", "veryfast",
                "-tune", "zerolatency",
                "-bf", "0",
                "-crf", capSoftwareTo720p ? "24" : "21",
            ]);
            if (capSoftwareTo720p) {
                args.AddRange(["-maxrate", "2800k", "-bufsize", "5600k"]);
            }
            args.AddRange([
                "-g", "15",
                "-keyint_min", "15",
                "-sc_threshold", "0",
                "-threads", safeThreads.ToString(CultureInfo.InvariantCulture),
            ]);
        }

        args.AddRange([
            "-c:a", "aac",
            "-ac", "2",
            "-b:a", "192k",
            "-movflags", "frag_keyframe+empty_moov+default_base_moof",
            "-f", "mp4",
            "pipe:1",
        ]);
        return [.. args];
    }

    public async Task<string?> ResolveExecutableAsync(CancellationToken token)
    {
        string? configured = null;
        try {
            FfmpegPluginSettingsDto dto = await pluginSettings.ReadAsync(token);
            configured = dto.ExecutablePath;
        } catch (OperationCanceledException) {
            throw;
        } catch {
            // Fallback cleanly to locator probe defaults if settings DB is unavailable.
        }
        FfmpegLookupResult lookup = locator.Locate(configured);
        return lookup.Found && !string.IsNullOrWhiteSpace(lookup.Path) ? lookup.Path : null;
    }

    public async Task StreamDirectAsync(
        HttpContext context,
        string sessionKey,
        string videoPath,
        double startSeconds,
        bool copyAudio,
        CancellationToken requestAborted)
    {
        string? ffmpegPath = await ResolveExecutableAsync(requestAborted);
        if (ffmpegPath is null) {
            context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await context.Response.WriteAsJsonAsync(new {
                code = "FFMPEG_NOT_FOUND",
                message = "未检测到 FFmpeg，请先在「设置 → 插件」安装 FFmpeg 后再使用原画直通播放，或点击「外部打开」。",
            }, requestAborted);
            return;
        }

        string safeSessionKey = string.IsNullOrWhiteSpace(sessionKey) ? Guid.NewGuid().ToString("N") : sessionKey;
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        activeSessions.AddOrUpdate(
            safeSessionKey,
            sessionCts,
            (_, previous) => {
                try { previous.Cancel(); } catch { }
                return sessionCts;
            });

        Process? activeProcess = null;
        using CancellationTokenRegistration cancelReg = sessionCts.Token.Register(() => TryKillProcess(Volatile.Read(ref activeProcess)));
        try {
            byte[] buffer = new byte[64 * 1024];
            var startInfo = new ProcessStartInfo {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in BuildDirectStreamFfmpegArguments(videoPath, startSeconds, copyAudio))
                startInfo.ArgumentList.Add(arg);

            Process proc = Process.Start(startInfo)
                ?? throw new InvalidOperationException("未能启动 FFmpeg 原画直通进程。");
            try { if (!proc.HasExited) proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            Volatile.Write(ref activeProcess, proc);
            if (sessionCts.IsCancellationRequested) {
                TryKillProcess(proc);
                sessionCts.Token.ThrowIfCancellationRequested();
            }
            try { proc.StandardInput.Close(); } catch { }

            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            Stream stdout = proc.StandardOutput.BaseStream;
            int firstRead = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), sessionCts.Token);
            if (firstRead == 0) {
                TryKillProcess(proc);
                string lastStderr = "";
                try { lastStderr = (await stderrTask.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Trim(); } catch { }
                if (!context.Response.HasStarted && !sessionCts.IsCancellationRequested) {
                    context.Response.StatusCode = StatusCodes.Status502BadGateway;
                    string reason = string.IsNullOrWhiteSpace(lastStderr)
                        ? "视频原画直通未能输出流，请尝试使用外部播放器打开。"
                        : $"视频原画直通失败：{lastStderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()}";
                    await context.Response.WriteAsJsonAsync(new { code = "DIRECT_STREAM_FAILED", message = reason }, CancellationToken.None);
                }
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "video/mp4";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-LMM-Playback-Mode"] = "direct-stream";
            context.Response.Headers["X-LMM-Hardware-Accel"] = "copy";
            context.Response.Headers["Accept-Ranges"] = "none";
            context.Response.Headers["X-Accel-Buffering"] = "no";

            await context.Response.Body.WriteAsync(buffer.AsMemory(0, firstRead), sessionCts.Token);
            await context.Response.Body.FlushAsync(sessionCts.Token);
            while (true) {
                int read = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), sessionCts.Token);
                if (read == 0) break;
                await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), sessionCts.Token);
                await context.Response.Body.FlushAsync(sessionCts.Token);
            }
        } catch (OperationCanceledException) {
            // Client aborted, seeked, or closed player.
        } catch (IOException) when (sessionCts.IsCancellationRequested || requestAborted.IsCancellationRequested) {
            // Broken pipe when client closed socket.
        } finally {
            activeSessions.TryRemove(new KeyValuePair<string, CancellationTokenSource>(safeSessionKey, sessionCts));
            Process? toDispose = Interlocked.Exchange(ref activeProcess, null);
            TryKillProcess(toDispose);
            toDispose?.Dispose();
        }
    }

    public async Task StreamAsync(
        HttpContext context,
        string sessionKey,
        string videoPath,
        double startSeconds,
        CancellationToken requestAborted)
    {
        string? ffmpegPath = await ResolveExecutableAsync(requestAborted);
        if (ffmpegPath is null) {
            context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await context.Response.WriteAsJsonAsync(new {
                code = "FFMPEG_NOT_FOUND",
                message = "未检测到 FFmpeg，请先在「设置 → 插件」安装 FFmpeg 后再开启防抖兼容模式，或点击「外部打开」用本地播放器播放。",
            }, requestAborted);
            return;
        }

        string safeSessionKey = string.IsNullOrWhiteSpace(sessionKey) ? Guid.NewGuid().ToString("N") : sessionKey;
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        activeSessions.AddOrUpdate(
            safeSessionKey,
            sessionCts,
            (_, previous) => {
                try { previous.Cancel(); } catch { }
                return sessionCts;
            });

        HardwareEncoderSelection? hardwareEncoder = hardwareTranscode is null
            ? null
            : await hardwareTranscode.ResolveActiveEncoderAsync(ffmpegPath, sessionCts.Token);
        bool cap720p = hardwareTranscode is not null
            && await hardwareTranscode.ShouldCapSoftwareTo720pAsync(sessionCts.Token);

        Process? activeProcess = null;
        using CancellationTokenRegistration cancelReg = sessionCts.Token.Register(() => TryKillProcess(Volatile.Read(ref activeProcess)));
        try {
            int threads = AdaptivePlaybackHlsService.ResolveSoftwareThreadCount(Environment.ProcessorCount);
            byte[] buffer = new byte[64 * 1024];
            int firstRead = 0;
            HardwareEncoderSelection? activeHw = hardwareEncoder;
            string lastStderr = "";

            for (int attempt = 0; attempt < 2; attempt++) {
                var startInfo = new ProcessStartInfo {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (string arg in BuildFfmpegArguments(videoPath, startSeconds, threads, activeHw?.DevicePath, cap720p, activeHw))
                    startInfo.ArgumentList.Add(arg);

                Process candidate = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("未能启动 FFmpeg 兼容播放进程。");
                try { if (!candidate.HasExited) candidate.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                Volatile.Write(ref activeProcess, candidate);
                if (sessionCts.IsCancellationRequested) {
                    TryKillProcess(candidate);
                    sessionCts.Token.ThrowIfCancellationRequested();
                }
                try { candidate.StandardInput.Close(); } catch { }

                Task<string> stderrTask = candidate.StandardError.ReadToEndAsync(CancellationToken.None);
                Stream stdout = candidate.StandardOutput.BaseStream;
                bool isHwAttempt = activeHw is not null;
                using CancellationTokenSource? firstReadCts = isHwAttempt
                    ? CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token)
                    : null;
                firstReadCts?.CancelAfter(TimeSpan.FromSeconds(15));
                CancellationToken firstReadToken = firstReadCts?.Token ?? sessionCts.Token;

                try {
                    firstRead = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), firstReadToken);
                } catch (OperationCanceledException) when (isHwAttempt && !sessionCts.IsCancellationRequested) {
                    firstRead = 0;
                }

                if (firstRead > 0) {
                    context.Response.Headers["X-LMM-Hardware-Accel"] = isHwAttempt ? activeHw!.Backend : "software";
                    break;
                }

                TryKillProcess(candidate);
                try { await candidate.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None); } catch { }
                try { lastStderr = (await stderrTask.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Trim(); } catch { }
                Volatile.Write(ref activeProcess, null);
                candidate.Dispose();

                // Transparently retry with CPU software transcoding if hardware encoder failed or stalled before emitting bytes.
                if (isHwAttempt && !sessionCts.IsCancellationRequested) {
                    activeHw = null;
                    continue;
                }
                break;
            }

            Process? winningProcess = Volatile.Read(ref activeProcess);
            if (firstRead == 0 || winningProcess is null) {
                if (!context.Response.HasStarted && !sessionCts.IsCancellationRequested) {
                    context.Response.StatusCode = StatusCodes.Status502BadGateway;
                    string reason = string.IsNullOrWhiteSpace(lastStderr)
                        ? "防抖兼容转码未能输出视频流，请尝试使用外部播放器打开。"
                        : $"防抖兼容转码失败：{lastStderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()}";
                    await context.Response.WriteAsJsonAsync(new { code = "COMPAT_TRANSCODE_FAILED", message = reason }, CancellationToken.None);
                }
                return;
            }
            Stream activeStdout = winningProcess.StandardOutput.BaseStream;

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "video/mp4";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-LMM-Playback-Mode"] = "compat-transcode";
            context.Response.Headers["Accept-Ranges"] = "none";
            context.Response.Headers["X-Accel-Buffering"] = "no";

            await context.Response.Body.WriteAsync(buffer.AsMemory(0, firstRead), sessionCts.Token);
            await context.Response.Body.FlushAsync(sessionCts.Token);
            while (true) {
                int read = await activeStdout.ReadAsync(buffer.AsMemory(0, buffer.Length), sessionCts.Token);
                if (read == 0) break;
                await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), sessionCts.Token);
                await context.Response.Body.FlushAsync(sessionCts.Token);
            }
        } catch (OperationCanceledException) {
            // Client aborted, seeked to a new timestamp, or switched back to original stream.
        } catch (IOException) when (sessionCts.IsCancellationRequested || requestAborted.IsCancellationRequested) {
            // Broken pipe when client closed socket.
        } finally {
            activeSessions.TryRemove(new KeyValuePair<string, CancellationTokenSource>(safeSessionKey, sessionCts));
            Process? toDispose = Interlocked.Exchange(ref activeProcess, null);
            TryKillProcess(toDispose);
            toDispose?.Dispose();
        }
    }

    public int StopSessions(string? sessionKey = null)
    {
        int stopped = 0;
        bool stopAll = string.IsNullOrWhiteSpace(sessionKey);
        foreach (var pair in activeSessions) {
            if (!stopAll && !string.Equals(pair.Key, sessionKey, StringComparison.Ordinal))
                continue;
            if (activeSessions.TryRemove(pair.Key, out CancellationTokenSource? cts)) {
                try { cts.Cancel(); } catch { }
                stopped++;
            }
        }
        return stopped;
    }

    private static void TryKillProcess(Process? process)
    {
        if (process is null) return;
        try {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        } catch {
            // Ignore races with already-exited child processes.
        }
    }
}
