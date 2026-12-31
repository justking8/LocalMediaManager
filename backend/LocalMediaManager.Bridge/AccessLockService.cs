using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalMediaManager.Bridge;

public sealed record AccessLockCommand(string Password, string ConfirmPassword, string SecurityQuestion,
    string SecurityAnswer, string? CurrentPassword = null, string? Mode = null);
public sealed record AccessLockUnlockCommand(string Password, bool Remember = false);
public sealed record AccessLockResetCommand(string SecurityAnswer, string NewPassword, string ConfirmPassword);
public sealed record AccessLockDisableCommand(string? CurrentPassword);
public sealed record AccessLockIdleAutoLockCommand(bool Enabled);
public sealed record AccessLockCamouflageCommand(bool Enabled);
public sealed record AccessLockStatusDto(bool Enabled, bool Locked, string? SecurityQuestion, int RemainingAttempts, int RetryAfterSeconds,
    bool Remembered = false, bool IdleAutoLockEnabled = true, bool CamouflageEnabled = false,
    int FailedAttemptsSinceLastUnlock = 0, string? LastFailedAttemptUtc = null,
    bool HasPublicCinemaLibrary = false);
public sealed record AccessLockResultDto(bool Success, bool Locked, string Message, int RemainingAttempts = 0, int RetryAfterSeconds = 0,
    string? AccessToken = null, int PreviousFailedAttempts = 0, string? LastFailedAttemptUtc = null);

/// <summary>Single-password access lock. The server never returns the password
/// or security answer; both are PBKDF2-hashed with independent random salts.</summary>
public sealed class AccessLockService
{
    public const string CookieName = "lmm_access_unlock";
    private const int Iterations = 120_000;
    private static readonly TimeSpan RememberLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan NonRememberedIdleLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan NonRememberedExtendedLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(5);
    private const int MaxFailures = 5;

    private readonly string configPath;
    private readonly string sessionsPath;
    private readonly ResourceAccessTicketService? tickets;
    private readonly object sync = new();
    private readonly Dictionary<string, DateTimeOffset> sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> rememberedSessions = new(StringComparer.Ordinal);
    private LockConfig? config;
    private bool configCorrupted;
    private int failures;
    private DateTimeOffset blockedUntil;

    public AccessLockService(string databasePath, ResourceAccessTicketService? tickets = null)
    {
        this.tickets = tickets;
        string directory = Path.GetDirectoryName(Path.GetFullPath(databasePath)) ?? AppContext.BaseDirectory;
        configPath = Path.Combine(directory, "access-lock.json");
        sessionsPath = Path.Combine(directory, "access-lock-sessions.json");
        if (string.Equals(Environment.GetEnvironmentVariable("LMM_RESET_ACCESS_LOCK"), "1", StringComparison.Ordinal))
            TryDeleteConfig();
        (config, configCorrupted) = Load();
        LoadRememberedSessions();
    }

    public string ConfigPath => configPath;
    public bool IsEnabled { get { lock (sync) return configCorrupted || config?.Enabled == true; } }
    public bool IsCorrupted { get { lock (sync) return configCorrupted; } }
    public bool IdleAutoLockEnabled { get { lock (sync) return EffectiveIdleAutoLockEnabled(); } }
    public bool CamouflageEnabled { get { lock (sync) return !configCorrupted && config?.Enabled == true && config.CamouflageEnabled == true; } }

    public AccessLockStatusDto Status(HttpContext context)
    {
        lock (sync) {
            bool enabled = configCorrupted || config?.Enabled == true;
            int remaining = RemainingAttempts();
            string? question = configCorrupted
                ? "访问密码锁配置已损坏，已进入安全锁定；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。"
                : (enabled ? config!.SecurityQuestion : null);
            (bool unlocked, bool remembered) = EvaluateSession(context, slideNonRemembered: false);
            bool camouflage = !configCorrupted && enabled && config?.CamouflageEnabled == true;
            int pendingFailed = unlocked && !configCorrupted ? (config?.FailedAttemptsSinceLastUnlock ?? 0) : 0;
            string? pendingFailedUtc = unlocked && !configCorrupted ? config?.LastFailedAttemptUtc?.ToString("O") : null;
            return new(enabled, enabled && !unlocked, question,
                remaining, RemainingCooldownSeconds(),
                Remembered: enabled && unlocked && remembered,
                IdleAutoLockEnabled: EffectiveIdleAutoLockEnabled(),
                CamouflageEnabled: camouflage,
                FailedAttemptsSinceLastUnlock: pendingFailed,
                LastFailedAttemptUtc: pendingFailedUtc);
        }
    }

    public bool IsExtensionCamouflageActive(HttpContext context)
    {
        lock (sync) {
            if (configCorrupted || config?.Enabled != true || config.CamouflageEnabled != true)
                return false;
            if (EvaluateSession(context, slideNonRemembered: false).Unlocked)
                return false;
            // On local Windows Desktop (direct loopback without reverse-proxy headers),
            // WebView2 and external Chrome do not share HttpOnly cookies; honor an active
            // in-memory unlocked session on loopback while still masking whenever locked.
            bool proxied = context.Request.Headers.ContainsKey("X-Forwarded-For")
                || context.Request.Headers.ContainsKey("X-Real-IP");
            System.Net.IPAddress? remoteIp = context.Connection.RemoteIpAddress;
            if (!proxied && remoteIp is not null && System.Net.IPAddress.IsLoopback(remoteIp) && HasActiveInMemorySessionLocked())
                return false;
            return true;
        }
    }

    private bool HasActiveInMemorySessionLocked()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (DateTimeOffset expires in sessions.Values) {
            if (expires > now) return true;
        }
        return false;
    }

    public bool IsUnlocked(HttpContext context)
    {
        lock (sync) {
            return EvaluateSession(context, slideNonRemembered: true).Unlocked;
        }
    }

    public bool IsPublicCinemaAllowed(HttpContext context)
    {
        lock (sync) {
            if (EvaluateSession(context, slideNonRemembered: false).Unlocked)
                return true;
            return !configCorrupted && config?.Enabled == true && config.CamouflageEnabled == true;
        }
    }

    private (bool Unlocked, bool Remembered) EvaluateSession(HttpContext context, bool slideNonRemembered)
    {
        if (configCorrupted) return (false, false);
        if (config?.Enabled != true) return (true, false);
        // DEC-027: Never accept access tokens from URL query strings.
        // Same-origin Web/fnOS uses the HttpOnly cookie; cross-origin Desktop fetch uses X-LMM-Access-Token header.
        string? token = context.Request.Headers["X-LMM-Access-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(token))
            context.Request.Cookies.TryGetValue(CookieName, out token);
        if (string.IsNullOrWhiteSpace(token)) return (false, false);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string key = HashToken(token);
        bool isRemembered = rememberedSessions.TryGetValue(key, out DateTimeOffset rememberedExpires);
        if (isRemembered && rememberedExpires <= now) {
            rememberedSessions.Remove(key);
            sessions.Remove(token);
            SaveRememberedSessions();
            return (false, false);
        }
        if (sessions.TryGetValue(token, out DateTimeOffset expires)) {
            if (expires <= now) { sessions.Remove(token); return (false, false); }
            if (!isRemembered && slideNonRemembered)
                sessions[token] = now.Add(NonRememberedSessionLifetime());
            return (true, isRemembered);
        }
        if (!isRemembered) return (false, false);
        sessions[token] = rememberedExpires;
        return (true, true);
    }

    public AccessLockResultDto SetIdleAutoLock(bool enabled, HttpContext context)
    {
        lock (sync) {
            if (configCorrupted)
                return new(false, true, "访问密码锁配置已损坏，无法修改自动锁定设置；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。", 0, 0);
            LockConfig current = config ?? new LockConfig(false, "", "", "", "", "", true);
            config = current with { IdleAutoLockEnabled = enabled };
            Save(config);
            return new(true, false, enabled ? "已开启无操作 30 分钟自动锁定。" : "已关闭无操作 30 分钟自动锁定。");
        }
    }

    public AccessLockResultDto SetCamouflage(bool enabled, HttpContext context)
    {
        lock (sync) {
            if (configCorrupted)
                return new(false, true, "访问密码锁配置已损坏，无法修改伪装模式；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。", 0, 0);
            if (enabled && config?.Enabled != true)
                return new(false, false, "请先开启访问密码锁，再启用隐私伪装模式。");
            LockConfig current = config ?? new LockConfig(false, "", "", "", "", "", EffectiveIdleAutoLockEnabled());
            config = current with { CamouflageEnabled = enabled };
            Save(config);
            return new(true, false, enabled
                ? "已开启隐私伪装模式（伪装界面中 2 秒内连点左上角图标 3 下解锁）。"
                : "已关闭隐私伪装模式。");
        }
    }

    private bool EffectiveIdleAutoLockEnabled() => config?.IdleAutoLockEnabled ?? true;
    private TimeSpan NonRememberedSessionLifetime() =>
        EffectiveIdleAutoLockEnabled() ? NonRememberedIdleLifetime : NonRememberedExtendedLifetime;

    public AccessLockResultDto Configure(AccessLockCommand command, HttpContext context)
    {
        string normalizedMode = (command.Mode ?? "").Trim().ToLowerInvariant();
        if (normalizedMode is not ("" or "both" or "password" or "security"))
            return Fail("不支持的修改模式。", context);

        lock (sync) {
            if (configCorrupted)
                return new(false, true, "访问密码锁配置已损坏，无法修改；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。", 0, 0);

            bool alreadyEnabled = config?.Enabled == true;
            string effectiveMode = alreadyEnabled && normalizedMode is "password" or "security"
                ? normalizedMode
                : "both";

            string password = (command.Password ?? "").Trim();
            string confirmPassword = (command.ConfirmPassword ?? "").Trim();
            string question = (command.SecurityQuestion ?? "").Trim();
            string answer = (command.SecurityAnswer ?? "").Trim();

            if (effectiveMode is "both" or "password") {
                if (password.Length is < 4 or > 200) return Fail("访问密码长度需为 4 到 200 个字符。", context);
                if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
                    return Fail("两次输入的访问密码不一致。", context);
            }
            if (effectiveMode is "both" or "security") {
                if (question.Length is < 2 or > 120) return Fail("请选择或填写密保问题。", context);
                if (answer.Length is < 1 or > 200) return Fail("请填写密保答案。", context);
            }

            if (alreadyEnabled) {
                if (blockedUntil > DateTimeOffset.UtcNow)
                    return new(false, true, $"尝试次数过多，请在 {RemainingCooldownSeconds()} 秒后重试。", 0, RemainingCooldownSeconds());
                if (!VerifyPassword(command.CurrentPassword)) {
                    RecordVerificationFailure();
                    return new(false, true, "当前访问密码不正确，无法修改密码锁。", RemainingAttempts(), RemainingCooldownSeconds());
                }
            }

            if (effectiveMode == "password") {
                string salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
                config = config! with { PasswordSalt = salt, PasswordHash = Hash(password, salt) };
                configCorrupted = false;
                Save(config);
                ClearSessions();
                ClearCookie(context);
                failures = 0;
                blockedUntil = default;
                return new(true, true, "访问密码已更新，请使用新密码重新解锁。");
            }

            if (effectiveMode == "security") {
                string answerSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
                config = config! with { SecurityQuestion = question, AnswerSalt = answerSalt, AnswerHash = Hash(answer, answerSalt) };
                configCorrupted = false;
                Save(config);
                failures = 0;
                blockedUntil = default;
                return new(true, false, "找回密保已更新，当前访问密码保持不变。");
            }

            string newSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            string newAnswerSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            bool preserveIdleAutoLock = EffectiveIdleAutoLockEnabled();
            bool preserveCamouflage = alreadyEnabled && config?.CamouflageEnabled == true;
            config = new LockConfig(true, newSalt, Hash(password, newSalt), question, newAnswerSalt, Hash(answer, newAnswerSalt),
                preserveIdleAutoLock, preserveCamouflage, 0, null);
            configCorrupted = false;
            Save(config);
            ClearSessions();
            ClearCookie(context);
            failures = 0;
            blockedUntil = default;
            return new(true, true, alreadyEnabled ? "访问密码与密保已更新，请重新解锁。" : "访问密码锁已开启，请重新解锁。");
        }
    }

    public AccessLockResultDto Disable(string? currentPassword, HttpContext context)
    {
        lock (sync) {
            if (configCorrupted)
                return new(false, true, "访问密码锁配置已损坏，无法关闭；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。", 0, 0);
            if (config?.Enabled == true) {
                if (blockedUntil > DateTimeOffset.UtcNow)
                    return new(false, true, $"尝试次数过多，请在 {RemainingCooldownSeconds()} 秒后重试。", 0, RemainingCooldownSeconds());
                if (!VerifyPassword(currentPassword)) {
                    RecordVerificationFailure();
                    return new(false, true, "当前访问密码不正确，无法关闭密码锁。", RemainingAttempts(), RemainingCooldownSeconds());
                }
            }
            bool preserveIdleAutoLock = EffectiveIdleAutoLockEnabled();
            config = new LockConfig(false, "", "", "", "", "", preserveIdleAutoLock, false, 0, null);
            configCorrupted = false;
            Save(config);
            ClearSessions();
            ClearCookie(context);
            failures = 0;
            blockedUntil = default;
            return new(true, false, "访问密码锁已关闭。");
        }
    }

    public AccessLockResultDto Unlock(AccessLockUnlockCommand command, HttpContext context)
    {
        lock (sync) {
            if (configCorrupted)
                return new(false, true, "访问密码锁配置已损坏，已进入安全锁定；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。", 0, 0);
            if (config?.Enabled != true) return new(true, false, "访问密码锁未开启。");
            if (blockedUntil > DateTimeOffset.UtcNow)
                return new(false, true, $"尝试次数过多，请在 {RemainingCooldownSeconds()} 秒后重试。", 0, RemainingCooldownSeconds());
            if (!VerifyPassword(command.Password)) {
                RecordVerificationFailure(persistAttempt: true);
                return new(false, true, "访问密码不正确。", RemainingAttempts(), RemainingCooldownSeconds());
            }
            failures = 0; blockedUntil = default;
            int previousFailed = config.FailedAttemptsSinceLastUnlock;
            string? lastFailedIso = config.LastFailedAttemptUtc?.ToString("O");
            if (previousFailed > 0 || config.LastFailedAttemptUtc is not null) {
                config = config with { FailedAttemptsSinceLastUnlock = 0, LastFailedAttemptUtc = null };
                Save(config);
            }
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            DateTimeOffset expires = DateTimeOffset.UtcNow.Add(command.Remember ? RememberLifetime : NonRememberedSessionLifetime());
            sessions[token] = expires;
            if (command.Remember) {
                rememberedSessions[HashToken(token)] = expires;
                SaveRememberedSessions();
            }
            SetCookie(context, token, command.Remember);
            return new(true, false, "已解锁。", AccessToken: token, PreviousFailedAttempts: previousFailed, LastFailedAttemptUtc: lastFailedIso);
        }
    }

    public AccessLockResultDto Reset(AccessLockResetCommand command, HttpContext context)
    {
        lock (sync) {
            if (configCorrupted)
                return new(false, true, "访问密码锁配置已损坏，无法通过密保重置；请使用环境变量 LMM_RESET_ACCESS_LOCK=1 重置。", 0, 0);
            if (config?.Enabled != true) return new(true, false, "访问密码锁未开启。");
            if (blockedUntil > DateTimeOffset.UtcNow)
                return new(false, true, $"尝试次数过多，请在 {RemainingCooldownSeconds()} 秒后重试。", 0, RemainingCooldownSeconds());
            string answer = (command.SecurityAnswer ?? "").Trim();
            if (!FixedEquals(Hash(answer, config.AnswerSalt), config.AnswerHash)) {
                RecordVerificationFailure(persistAttempt: true);
                return new(false, true, "密保答案不正确。", RemainingAttempts(), RemainingCooldownSeconds());
            }
            string password = (command.NewPassword ?? "").Trim();
            if (password.Length is < 4 or > 200) return Fail("新访问密码长度需为 4 到 200 个字符。", context);
            if (!string.Equals(password, (command.ConfirmPassword ?? "").Trim(), StringComparison.Ordinal))
                return Fail("两次输入的新密码不一致。", context);
            int previousFailed = config.FailedAttemptsSinceLastUnlock;
            string? lastFailedIso = config.LastFailedAttemptUtc?.ToString("O");
            string salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            config = config with { PasswordSalt = salt, PasswordHash = Hash(password, salt), FailedAttemptsSinceLastUnlock = 0, LastFailedAttemptUtc = null };
            Save(config);
            ClearSessions();
            failures = 0; blockedUntil = default;
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            sessions[token] = DateTimeOffset.UtcNow.Add(NonRememberedSessionLifetime());
            SetCookie(context, token, false);
            return new(true, false, "密码已重置并解锁。", AccessToken: token, PreviousFailedAttempts: previousFailed, LastFailedAttemptUtc: lastFailedIso);
        }
    }

    public AccessLockResultDto Lock(HttpContext context)
    {
        lock (sync) {
            string? token = context.Request.Headers["X-LMM-Access-Token"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(token))
                context.Request.Cookies.TryGetValue(CookieName, out token);
            if (!string.IsNullOrWhiteSpace(token)) {
                sessions.Remove(token);
                if (rememberedSessions.Remove(HashToken(token))) SaveRememberedSessions();
            }
            tickets?.InvalidateAll();
            LibraryCacheVersion.BumpMetadata();
            ClearCookie(context);
            return new(true, configCorrupted || config?.Enabled == true, "已锁定。");
        }
    }

    public AccessLockResultDto LockAllDevices(HttpContext context)
    {
        lock (sync) {
            ClearSessions();
            ClearCookie(context);
            return new(true, configCorrupted || config?.Enabled == true, "已锁定并注销全部已记住设备，所有设备需重新输入密码。");
        }
    }

    private void RecordVerificationFailure(bool persistAttempt = false)
    {
        failures++;
        if (failures >= MaxFailures) {
            blockedUntil = DateTimeOffset.UtcNow.Add(FailureWindow);
            failures = 0;
        }
        if (persistAttempt && !configCorrupted && config?.Enabled == true) {
            config = config with {
                FailedAttemptsSinceLastUnlock = Math.Min(999, config.FailedAttemptsSinceLastUnlock + 1),
                LastFailedAttemptUtc = DateTimeOffset.UtcNow,
            };
            try { Save(config); } catch { /* best effort persist */ }
        }
    }

    private bool VerifyPassword(string? password) =>
        !configCorrupted
        && config?.Enabled == true
        && !string.IsNullOrWhiteSpace(config.PasswordSalt)
        && !string.IsNullOrWhiteSpace(config.PasswordHash)
        && FixedEquals(Hash((password ?? "").Trim(), config.PasswordSalt), config.PasswordHash);

    private int RemainingAttempts() => blockedUntil > DateTimeOffset.UtcNow ? 0 : Math.Max(0, MaxFailures - failures);
    private int RemainingCooldownSeconds() => blockedUntil > DateTimeOffset.UtcNow ? Math.Max(1, (int)Math.Ceiling((blockedUntil - DateTimeOffset.UtcNow).TotalSeconds)) : 0;

    private static AccessLockResultDto Fail(string message, HttpContext context) => new(false, true, message);

    private static string Hash(string value, string salt) =>
        Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(value), Convert.FromBase64String(salt), Iterations, HashAlgorithmName.SHA256, 32));
    private static bool FixedEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));

    private static void SetCookie(HttpContext context, string token, bool remember)
    {
        context.Response.Cookies.Append(CookieName, token, new CookieOptions {
            HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps,
            MaxAge = remember ? RememberLifetime : null, Path = "/",
        });
    }
    private static void ClearCookie(HttpContext context) => context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });

    private void Save(LockConfig value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        string temp = configPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(temp, configPath, true);
    }

    private (LockConfig? Config, bool Corrupted) Load()
    {
        if (!File.Exists(configPath)) return (null, false);
        try {
            LockConfig? parsed = JsonSerializer.Deserialize<LockConfig>(File.ReadAllText(configPath));
            if (parsed is null) {
                Console.Error.WriteLine("AccessLock config file deserialized to null; failing closed. Set LMM_RESET_ACCESS_LOCK=1 to recover.");
                return (null, true);
            }
            if (parsed.Enabled && (string.IsNullOrWhiteSpace(parsed.PasswordSalt) || string.IsNullOrWhiteSpace(parsed.PasswordHash))) {
                Console.Error.WriteLine("AccessLock config file is missing password hash/salt; failing closed. Set LMM_RESET_ACCESS_LOCK=1 to recover.");
                return (null, true);
            }
            return (parsed, false);
        } catch (Exception error) {
            Console.Error.WriteLine($"AccessLock config file failed to load ({error.GetType().Name}); failing closed. Set LMM_RESET_ACCESS_LOCK=1 to recover.");
            return (null, true);
        }
    }
    private void TryDeleteConfig()
    {
        try { if (File.Exists(configPath)) File.Delete(configPath); } catch { }
        try { if (File.Exists(sessionsPath)) File.Delete(sessionsPath); } catch { }
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private void ClearSessions()
    {
        sessions.Clear();
        rememberedSessions.Clear();
        tickets?.InvalidateAll();
        LibraryCacheVersion.BumpMetadata();
        SaveRememberedSessions();
    }

    private void LoadRememberedSessions()
    {
        try {
            if (!File.Exists(sessionsPath)) return;
            foreach (RememberedSession item in JsonSerializer.Deserialize<List<RememberedSession>>(File.ReadAllText(sessionsPath)) ?? []) {
                if (item.ExpiresAt > DateTimeOffset.UtcNow) rememberedSessions[item.TokenHash] = item.ExpiresAt;
            }
        } catch { rememberedSessions.Clear(); }
    }

    private void SaveRememberedSessions()
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(sessionsPath)!);
            string temp = sessionsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(
                rememberedSessions.Select(pair => new RememberedSession(pair.Key, pair.Value)).ToList()), new UTF8Encoding(false));
            File.Move(temp, sessionsPath, true);
        } catch { }
    }

    private sealed record RememberedSession(string TokenHash, DateTimeOffset ExpiresAt);

    private sealed record LockConfig(bool Enabled, string PasswordSalt, string PasswordHash, string SecurityQuestion,
        string AnswerSalt, string AnswerHash, bool? IdleAutoLockEnabled = null, bool? CamouflageEnabled = null,
        int FailedAttemptsSinceLastUnlock = 0, DateTimeOffset? LastFailedAttemptUtc = null);
}
