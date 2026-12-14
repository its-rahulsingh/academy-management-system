using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Academy.Api.Data;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Academy.Api.Infrastructure.Push;

/// <summary>A login a notification goes to, and for a parent the child it is about.</summary>
public sealed record Recipient(Guid UserId, Guid? StudentId = null);

/// <summary>
/// Writes notifications as part of the caller's save: each one shows under the login's bell and, once saved, is pushed
/// to the login's phones by <see cref="PushDispatchService"/>. Also finds who should get a message about a student.
/// </summary>
public sealed class Notifier(AcademyDbContext db)
{
    public void Send(IEnumerable<Recipient> to, string kind, string title, string body, string? link)
    {
        title = Clip(title, NotificationLimits.MaxTitle);
        body = Clip(body, NotificationLimits.MaxBody);
        var added = false;
        foreach (var r in to.DistinctBy(r => (r.UserId, r.StudentId)))
        {
            db.Notifications.Add(new Notification { UserId = r.UserId, StudentId = r.StudentId, Kind = kind, Title = title, Body = body, Link = link });
            added = true;
        }
        if (!added) return;
        db.SavedChanges -= WakeSender;
        db.SavedChanges += WakeSender;
    }

    private static void WakeSender(object? sender, SavedChangesEventArgs e) => PushWakeUp.Notify();

    private static string Clip(string text, int max)
    {
        text = text.Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    /// <summary>The student logins of these students. (The School Edition adds their parents' logins here.)</summary>
    public async Task<List<Recipient>> StudentsAndParentsAsync(IReadOnlyCollection<Guid> studentIds, CancellationToken ct) =>
        studentIds.Count == 0 ? [] : await db.Users.AsNoTracking()
            .Where(u => u.Active && u.StudentId != null && studentIds.Contains(u.StudentId.Value))
            .Select(u => new Recipient(u.Id, u.StudentId))
            .ToListAsync(ct);

    public Task<List<Recipient>> StudentAndParentsAsync(Guid studentId, CancellationToken ct) => StudentsAndParentsAsync([studentId], ct);

    /// <summary>The teacher logins of these teachers.</summary>
    public async Task<List<Recipient>> FacultyAsync(IReadOnlyCollection<Guid> facultyIds, CancellationToken ct) =>
        facultyIds.Count == 0 ? [] : await db.Users.AsNoTracking()
            .Where(u => u.Active && u.FacultyId != null && facultyIds.Contains(u.FacultyId.Value))
            .Select(u => new Recipient(u.Id, null))
            .ToListAsync(ct);

    /// <summary>Office logins (not teachers, students or parents) whose role has <paramref name="permission"/>.</summary>
    public async Task<List<Recipient>> OfficeAsync(string permission, CancellationToken ct)
    {
        var roles = Roles.Tenant.Where(r => RolePermissions.Has(r, permission)).ToList();
        return await db.Users.AsNoTracking().Where(u => u.Active && roles.Contains(u.Role)).Select(u => new Recipient(u.Id, null)).ToListAsync(ct);
    }
}

/// <summary>Wakes the push sender as soon as a request has saved notifications, like <see cref="EmailWakeUp"/> does for mail.</summary>
public static class PushWakeUp
{
    private static readonly SemaphoreSlim Signal = new(0, 1);

    public static void Notify()
    {
        if (Signal.CurrentCount > 0) return;
        try { Signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    public static Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) => Signal.WaitAsync(timeout, ct);
}

/// <summary>
/// Where phone notifications are sent from. Android goes through Firebase Cloud Messaging, iPhone straight to Apple (APNs).
/// Both are optional: without them notifications still show under the bell. Values may be given as they are or base64-encoded.
/// </summary>
public sealed class PushOptions
{
    public const string Section = "Push";

    /// <summary>The Firebase service account key file (JSON), for Android.</summary>
    public string FirebaseServiceAccount { get; set; } = "";
    /// <summary>The APNs auth key (.p8 file contents), its key id, the Apple team id and the app's bundle id, for iPhone.</summary>
    public string ApnsKey { get; set; } = "";
    public string ApnsKeyId { get; set; } = "";
    public string ApnsTeamId { get; set; } = "";
    public string ApnsBundleId { get; set; } = "";
    /// <summary>True for apps installed from Xcode (development); false for TestFlight and the App Store.</summary>
    public bool ApnsSandbox { get; set; }

    public static string Decode(string value)
    {
        value = value.Trim();
        if (value.Length == 0 || value.StartsWith('{') || value.StartsWith("-----", StringComparison.Ordinal)) return value;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value)); }
        catch (FormatException) { return value; }
    }
}

public sealed record PushMessage(Guid Id, string Title, string Body, string? Link, Guid? StudentId);

public enum PushOutcome { Sent, BadToken, Failed }

public interface IPushSender
{
    string Platform { get; }
    bool IsConfigured { get; }
    Task<PushOutcome> SendAsync(string token, PushMessage message, CancellationToken ct);
}

internal static class Jwt
{
    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Base64Url(object value) => Base64Url(JsonSerializer.SerializeToUtf8Bytes(value));
}

/// <summary>Android: Firebase Cloud Messaging (HTTP v1), signed in with the service account.</summary>
public sealed class FcmPushSender(HttpClient http, IOptions<PushOptions> options, ILogger<FcmPushSender> logger) : IPushSender
{
    private readonly ServiceAccount? account = ServiceAccount.Parse(PushOptions.Decode(options.Value.FirebaseServiceAccount), logger);
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static (string Token, DateTime ExpiresUtc)? cached;

    public string Platform => "android";
    public bool IsConfigured => account is not null;

    public async Task<PushOutcome> SendAsync(string token, PushMessage message, CancellationToken ct)
    {
        if (account is null) return PushOutcome.Failed;
        var body = new
        {
            message = new
            {
                token,
                notification = new { title = message.Title, body = message.Body },
                data = Data(message),
                android = new { priority = "high", notification = new { sound = "default", tag = message.Id.ToString("N") } }
            }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{account.ProjectId}/messages:send")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return PushOutcome.Sent;
        var error = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.NotFound || error.Contains("UNREGISTERED", StringComparison.Ordinal)
            || (response.StatusCode == HttpStatusCode.BadRequest && error.Contains("registration token", StringComparison.OrdinalIgnoreCase)))
            return PushOutcome.BadToken;
        if (response.StatusCode == HttpStatusCode.Unauthorized) cached = null;
        logger.LogWarning("Firebase refused a notification: {Status} {Error}", (int)response.StatusCode, error.Length > 300 ? error[..300] : error);
        return PushOutcome.Failed;
    }

    internal static Dictionary<string, string> Data(PushMessage message)
    {
        var data = new Dictionary<string, string> { ["id"] = message.Id.ToString() };
        if (message.Link is not null) data["link"] = message.Link;
        if (message.StudentId is { } student) data["studentId"] = student.ToString();
        return data;
    }

    /// <summary>An OAuth access token for the service account, reused until shortly before it expires.</summary>
    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        if (cached is { } c && c.ExpiresUtc > DateTime.UtcNow.AddMinutes(5)) return c.Token;
        await TokenLock.WaitAsync(ct);
        try
        {
            if (cached is { } again && again.ExpiresUtc > DateTime.UtcNow.AddMinutes(5)) return again.Token;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var unsigned = Jwt.Base64Url(new { alg = "RS256", typ = "JWT" }) + "." + Jwt.Base64Url(new
            {
                iss = account!.ClientEmail, scope = "https://www.googleapis.com/auth/firebase.messaging",
                aud = account.TokenUri, iat = now, exp = now + 3600
            });
            using var rsa = RSA.Create();
            rsa.ImportFromPem(account.PrivateKey);
            var assertion = unsigned + "." + Jwt.Base64Url(rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using var response = await http.PostAsync(account.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = assertion
            }), ct);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
            var token = json?["access_token"]?.GetValue<string>() ?? throw new InvalidOperationException("Firebase sign-in returned no access token.");
            var seconds = json["expires_in"]?.GetValue<int>() ?? 3600;
            cached = (token, DateTime.UtcNow.AddSeconds(seconds));
            return token;
        }
        finally { TokenLock.Release(); }
    }

    private sealed record ServiceAccount(string ProjectId, string ClientEmail, string PrivateKey, string TokenUri)
    {
        public static ServiceAccount? Parse(string json, ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var node = JsonNode.Parse(json)!;
                string Get(string name) => node[name]?.GetValue<string>() ?? throw new InvalidOperationException($"The service account has no {name}.");
                return new ServiceAccount(Get("project_id"), Get("client_email"), Get("private_key"),
                    node["token_uri"]?.GetValue<string>() ?? "https://oauth2.googleapis.com/token");
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                logger.LogError("Push__FirebaseServiceAccount is not a Firebase service account key: {Error}", ex.Message);
                return null;
            }
        }
    }
}

/// <summary>iPhone: Apple Push Notification service, with a token-based (.p8) key.</summary>
public sealed class ApnsPushSender(HttpClient http, IOptions<PushOptions> options, ILogger<ApnsPushSender> logger) : IPushSender
{
    private readonly PushOptions settings = options.Value;
    private readonly string key = PushOptions.Decode(options.Value.ApnsKey);
    private static (string Token, DateTime MadeUtc)? cached;

    public string Platform => "ios";
    public bool IsConfigured => key.Length > 0 && settings.ApnsKeyId.Length > 0 && settings.ApnsTeamId.Length > 0 && settings.ApnsBundleId.Length > 0;

    public async Task<PushOutcome> SendAsync(string token, PushMessage message, CancellationToken ct)
    {
        if (!IsConfigured) return PushOutcome.Failed;
        var payload = new JsonObject
        {
            ["aps"] = new JsonObject { ["alert"] = new JsonObject { ["title"] = message.Title, ["body"] = message.Body }, ["sound"] = "default" }
        };
        foreach (var (name, value) in FcmPushSender.Data(message)) payload[name] = value;
        var host = settings.ApnsSandbox ? "api.sandbox.push.apple.com" : "api.push.apple.com";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/3/device/{token}")
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("bearer", ProviderToken());
        request.Headers.Add("apns-topic", settings.ApnsBundleId);
        request.Headers.Add("apns-push-type", "alert");
        request.Headers.Add("apns-collapse-id", message.Id.ToString("N"));
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return PushOutcome.Sent;
        var error = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.Gone || error.Contains("BadDeviceToken", StringComparison.Ordinal) || error.Contains("Unregistered", StringComparison.Ordinal))
            return PushOutcome.BadToken;
        if (error.Contains("ExpiredProviderToken", StringComparison.Ordinal)) cached = null;
        logger.LogWarning("Apple refused a notification: {Status} {Error}", (int)response.StatusCode, error);
        return PushOutcome.Failed;
    }

    /// <summary>Apple wants a fresh signed token at least hourly, but not more than every 20 minutes.</summary>
    private string ProviderToken()
    {
        if (cached is { } c && c.MadeUtc > DateTime.UtcNow.AddMinutes(-40)) return c.Token;
        var unsigned = Jwt.Base64Url(new { alg = "ES256", kid = settings.ApnsKeyId }) + "."
            + Jwt.Base64Url(new { iss = settings.ApnsTeamId, iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(key);
        var token = unsigned + "." + Jwt.Base64Url(ecdsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256));
        cached = (token, DateTime.UtcNow);
        return token;
    }
}

/// <summary>
/// Pushes saved notifications to the phones of their logins. Runs when a request has just saved some, and at the
/// scheduled runs (retries and clean-up), so a quiet academy causes no database queries. Safe on several servers at once.
/// </summary>
public sealed class PushDispatchService(IServiceScopeFactory scopes, ILogger<PushDispatchService> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private const int MaxAttempts = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var woken = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (woken) await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                int handled;
                do
                {
                    await using var scope = scopes.CreateAsyncScope();
                    handled = await DispatchBatchAsync(scope.ServiceProvider, stoppingToken);
                } while (handled == BatchSize);
                if (!woken)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await CleanUpAsync(scope.ServiceProvider.GetRequiredService<AcademyDbContext>(), stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Push dispatch failed");
            }
            woken = await PushWakeUp.WaitAsync(QuietSchedule.UntilNextRun(DateTime.UtcNow), stoppingToken);
        }
    }

    public static async Task<int> DispatchBatchAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AcademyDbContext>();
        var logger = services.GetRequiredService<ILogger<PushDispatchService>>();
        var senders = services.GetServices<IPushSender>().Where(s => s.IsConfigured).ToDictionary(s => s.Platform);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var batch = await db.Notifications
                .FromSql($"""
                    select * from notifications
                    where push = 'Pending' and created_at_utc > now() - interval '1 day'
                    order by created_at_utc
                    limit {BatchSize}
                    for update skip locked
                    """)
                .IgnoreQueryFilters()
                .ToListAsync(ct);
            if (batch.Count == 0) return 0;
            var userIds = batch.Select(n => n.UserId).Distinct().ToList();
            var devices = await db.PushDevices.Where(d => userIds.Contains(d.UserId)).ToListAsync(ct);

            foreach (var n in batch)
            {
                var targets = devices.Where(d => d.UserId == n.UserId && db.Entry(d).State != EntityState.Deleted).ToList();
                if (targets.Count == 0) { n.Push = PushStatus.NoDevice; continue; }
                var reachable = targets.Where(d => senders.ContainsKey(d.Platform)).ToList();
                if (reachable.Count == 0) { n.Push = PushStatus.Off; continue; }

                n.PushAttempts++;
                var message = new PushMessage(n.Id, n.Title, n.Body, n.Link, n.StudentId);
                var sent = false;
                foreach (var device in reachable)
                {
                    PushOutcome outcome;
                    try { outcome = await senders[device.Platform].SendAsync(device.Token, message, ct); }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CryptographicException or InvalidOperationException)
                    {
                        logger.LogWarning("Push to a {Platform} phone failed: {Error}", device.Platform, ex.Message);
                        outcome = PushOutcome.Failed;
                    }
                    if (outcome == PushOutcome.Sent) sent = true;
                    else if (outcome == PushOutcome.BadToken) db.PushDevices.Remove(device);
                }
                n.Push = sent ? PushStatus.Sent
                    : reachable.All(d => db.Entry(d).State == EntityState.Deleted) ? PushStatus.NoDevice
                    : n.PushAttempts >= MaxAttempts ? PushStatus.Failed : PushStatus.Pending;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            // Rows left waiting for a retry would be picked again at once; stop and let the next run retry them.
            return batch.Any(n => n.Push == PushStatus.Pending) ? 0 : batch.Count;
        });
    }

    /// <summary>Old notifications are dropped after six months, phones not seen for four months are forgotten.</summary>
    private static async Task CleanUpAsync(AcademyDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await db.Notifications.IgnoreQueryFilters().Where(n => n.Push == PushStatus.Pending && n.CreatedAtUtc < now.AddDays(-1))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Push, PushStatus.Failed), ct);
        await db.Notifications.IgnoreQueryFilters().Where(n => n.CreatedAtUtc < now.AddDays(-183)).ExecuteDeleteAsync(ct);
        await db.PushDevices.Where(d => d.LastSeenAtUtc < now.AddDays(-120)).ExecuteDeleteAsync(ct);
    }
}
