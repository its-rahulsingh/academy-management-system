using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Academy.Api.Domain;
using Academy.Api.Infrastructure.Push;
using Academy.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Academy.Api.Tests;

/// <summary>The bell, phones registering for push, notices, and pushing to phones.</summary>
[Collection(AppCollection.Name)]
public sealed class NotificationTests(AppFactory factory)
{
    /// <summary>A student with a login, signed in.</summary>
    internal static async Task<(Guid Id, HttpClient Client)> StudentLoginAsync(TestAcademy academy, Guid courseId, string name)
    {
        var id = await academy.NewStudentAsync(courseId, name: name);
        var email = $"student-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{id}/login", new { email, password = AppFactory.Password })).StatusCode);
        var client = academy.Factory.NewBrowser();
        await client.LoginAsync(academy.Code, email);
        return (id, client);
    }

    internal static async Task<JsonNode> BellAsync(HttpClient client) => await client.GetJsonAsync("/api/notifications");

    internal static IEnumerable<string> Titles(JsonNode bell) => bell["items"]!.AsArray().Select(i => i!["title"]!.GetValue<string>());

    [Fact]
    public async Task A_payment_reaches_the_students_bell_and_can_be_marked_read()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync();
        var (asha, ashaApp) = await StudentLoginAsync(academy, course, "Asha Rao");
        var (_, benApp) = await StudentLoginAsync(academy, course, "Ben Roy");

        Assert.Equal(HttpStatusCode.Created, (await academy.PayAsync(asha, 2500)).StatusCode);

        var bell = await BellAsync(ashaApp);
        Assert.Equal(1, bell["unread"]!.GetValue<int>());
        var item = bell["items"]![0]!;
        Assert.StartsWith("Payment received", item["title"]!.GetValue<string>());
        Assert.Contains("Asha Rao", item["body"]!.GetValue<string>());
        Assert.Equal("/student", item["link"]!.GetValue<string>());
        Assert.Empty(Titles(await BellAsync(benApp)));

        // Someone else cannot mark it read; its owner can.
        var id = item["id"]!.GetValue<Guid>();
        await benApp.PostAsync($"/api/notifications/{id}/read", null);
        Assert.Equal(1, (await BellAsync(ashaApp))["unread"]!.GetValue<int>());
        await ashaApp.PostAsync($"/api/notifications/{id}/read", null);
        Assert.Equal(0, (await BellAsync(ashaApp))["unread"]!.GetValue<int>());

        // A fee reminder goes to the app even without an email address.
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsync($"/api/students/{asha}/reminder", null)).StatusCode);
        var afterReminder = await BellAsync(ashaApp);
        Assert.StartsWith("Fee due", Titles(afterReminder).First());
        Assert.Equal(1, (await (await ashaApp.PostAsync("/api/notifications/read-all", null)).ReadJsonAsync())["marked"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_phone_belongs_to_the_login_that_signed_in_last()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync();
        var (_, asha) = await StudentLoginAsync(academy, course, "Asha Rao");
        var (ben, benApp) = await StudentLoginAsync(academy, course, "Ben Roy");
        var token = "phone-" + Guid.NewGuid().ToString("N");

        Assert.Equal(HttpStatusCode.BadRequest, (await asha.PutAsJsonAsync("/api/push/devices", new { token, platform = "windows" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await asha.PutAsJsonAsync("/api/push/devices", new { token = "", platform = "android" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await asha.PutAsJsonAsync("/api/push/devices", new { token, platform = "android" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await benApp.PutAsJsonAsync("/api/push/devices", new { token, platform = "android" })).StatusCode);

        var owner = await factory.WithDbAsync(db => db.PushDevices.Where(d => d.Token == token).Select(d => d.UserId).SingleAsync());
        var benUser = await factory.WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.StudentId == ben).Select(u => u.Id).SingleAsync());
        Assert.Equal(benUser, owner);

        // Signing out removes only the signed-in login's own phone.
        Assert.Equal(0, (await (await asha.PostAsJsonAsync("/api/push/devices/remove", new { token })).ReadJsonAsync())["removed"]!.GetValue<int>());
        Assert.Equal(1, (await (await benApp.PostAsJsonAsync("/api/push/devices/remove", new { token })).ReadJsonAsync())["removed"]!.GetValue<int>());
    }

    [Fact]
    public async Task Office_notices_reach_only_the_chosen_group()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync();
        var (_, student) = await StudentLoginAsync(academy, course, "Asha Rao");
        var faculty = await academy.Admin.PostAsJsonAsync("/api/faculty", new { fullName = "Ms. Rao", agreedPayout = 0 });
        var teacher = await FacultyPortalTests.PortalAsync(academy, (await faculty.ReadJsonAsync())["id"]!.GetValue<Guid>());

        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync("/api/notices", new { audience = "students", title = "", body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync("/api/notices", new { audience = "aliens", title = "Hi", body = "x" })).StatusCode);

        var sent = await academy.Admin.PostAsJsonAsync("/api/notices", new { audience = "students", title = "Holiday on Friday", body = "The academy is closed on Friday." });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        Assert.Equal(1, (await sent.ReadJsonAsync())["recipients"]!.GetValue<int>());
        Assert.Contains("Holiday on Friday", Titles(await BellAsync(student)));
        Assert.DoesNotContain("Holiday on Friday", Titles(await BellAsync(teacher)));

        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync("/api/notices", new { audience = "teachers", title = "Staff meeting", body = "4 pm today." })).StatusCode);
        Assert.Contains("Staff meeting", Titles(await BellAsync(teacher)));
        Assert.DoesNotContain("Staff meeting", Titles(await BellAsync(student)));

        var history = (await academy.Admin.GetJsonAsync("/api/notices")).AsArray();
        Assert.Equal(["Staff meeting", "Holiday on Friday"], history.Select(n => n!["title"]!.GetValue<string>()));

        // Front-desk staff, teachers and students cannot send notices.
        var staff = await academy.NewUserAsync("Staff");
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/notices", new { audience = "everyone", title = "Hi", body = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostAsJsonAsync("/api/notices", new { audience = "everyone", title = "Hi", body = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_leave_request_tells_the_office_and_the_decision_tells_the_student()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync();
        var (_, student) = await StudentLoginAsync(academy, course, "Asha Rao");
        var day = AcademyClockToday().AddDays(3);

        var asked = await student.PostAsJsonAsync("/api/me/student/leaves", new { fromDate = day, toDate = day.AddDays(1), reason = "Family wedding" });
        Assert.True(asked.IsSuccessStatusCode, await asked.Content.ReadAsStringAsync());
        Assert.Contains("Leave request: Asha Rao", Titles(await BellAsync(academy.Admin)));

        var id = (await asked.ReadJsonAsync())["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PostAsJsonAsync($"/api/leaves/{id}/decide", new { approve = true })).StatusCode);
        Assert.Contains("Leave approved", Titles(await BellAsync(student)));
    }

    private static DateOnly AcademyClockToday() => Academy.Api.Features.AcademyClock.LocalDate(DateTime.UtcNow);

    [Fact]
    public async Task Pushes_go_to_the_logins_phones_and_dead_phones_are_forgotten()
    {
        var academy = await factory.NewAcademyAsync();
        var course = await academy.NewCourseAsync();
        var (_, asha) = await StudentLoginAsync(academy, course, "Asha Rao");
        var (_, ben) = await StudentLoginAsync(academy, course, "Ben Roy");
        string good = "good-" + Guid.NewGuid().ToString("N"), dead = "dead-" + Guid.NewGuid().ToString("N");
        await asha.PutAsJsonAsync("/api/push/devices", new { token = good, platform = "android" });
        await asha.PutAsJsonAsync("/api/push/devices", new { token = dead, platform = "android" });

        var phones = (await (await asha.PostAsync("/api/notifications/test", null)).ReadJsonAsync())["phones"]!.GetValue<int>();
        Assert.Equal(2, phones);
        await ben.PostAsync("/api/notifications/test", null);

        var sender = new FakeSender(dead);
        await using var scope = factory.Services.CreateAsyncScope();
        while (await PushDispatchService.DispatchBatchAsync(new WithSender(scope.ServiceProvider, sender), CancellationToken.None) > 0) { }

        var sentToAsha = sender.Sent.Where(s => s.Token == good).ToList();
        Assert.Single(sentToAsha);
        Assert.Equal("Test notification", sentToAsha[0].Message.Title);
        var statuses = await factory.WithDbAsync(db => db.Notifications.IgnoreQueryFilters().Where(n => n.TenantId == academy.Id && n.Title == "Test notification")
            .Select(n => n.Push).ToListAsync());
        Assert.Contains(PushStatus.Sent, statuses);
        Assert.Contains(PushStatus.NoDevice, statuses);
        Assert.False(await factory.WithDbAsync(db => db.PushDevices.AnyAsync(d => d.Token == dead)));
        Assert.True(await factory.WithDbAsync(db => db.PushDevices.AnyAsync(d => d.Token == good)));
    }

    private sealed class FakeSender(string deadToken) : IPushSender
    {
        public List<(string Token, PushMessage Message)> Sent { get; } = [];
        public string Platform => "android";
        public bool IsConfigured => true;

        public Task<PushOutcome> SendAsync(string token, PushMessage message, CancellationToken ct)
        {
            if (token == deadToken) return Task.FromResult(PushOutcome.BadToken);
            lock (Sent) Sent.Add((token, message));
            return Task.FromResult(PushOutcome.Sent);
        }
    }

    /// <summary>The app's services, with the push senders swapped for a fake.</summary>
    private sealed class WithSender(IServiceProvider inner, IPushSender sender) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(IEnumerable<IPushSender>) ? new[] { sender } : inner.GetService(type);
    }
}

/// <summary>The Firebase and Apple senders, against a stand-in for their servers.</summary>
public sealed class PushSenderTests
{
    private sealed class FakeServer(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request, body));
            return respond(request, body);
        }
    }

    private static readonly PushMessage Message = new(Guid.NewGuid(), "Marks out: Unit test", "Asha scored 18 out of 25.", "/student/report-card", Guid.NewGuid());

    [Fact]
    public async Task Firebase_signs_in_with_the_service_account_then_sends_and_spots_dead_tokens()
    {
        using var rsa = RSA.Create(2048);
        var account = new JsonObject
        {
            ["type"] = "service_account", ["project_id"] = "academy-app", ["client_email"] = "push@academy-app.iam.gserviceaccount.com",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(), ["token_uri"] = "https://oauth2.googleapis.com/token"
        }.ToJsonString();
        var server = new FakeServer((request, body) =>
            request.RequestUri!.Host == "oauth2.googleapis.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "token-1", expires_in = 3600 }) }
                : body.Contains("\"dead\"")
                    ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"status":"NOT_FOUND","details":[{"errorCode":"UNREGISTERED"}]}}""") }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        // Given base64-encoded, as it may be in an environment variable.
        var options = Options.Create(new PushOptions { FirebaseServiceAccount = Convert.ToBase64String(Encoding.UTF8.GetBytes(account)) });
        var sender = new FcmPushSender(new HttpClient(server), options, NullLogger<FcmPushSender>.Instance);

        Assert.True(sender.IsConfigured);
        Assert.Equal(PushOutcome.Sent, await sender.SendAsync("live", Message, CancellationToken.None));
        Assert.Equal(PushOutcome.BadToken, await sender.SendAsync("dead", Message, CancellationToken.None));

        var signIn = server.Requests.First(r => r.Request.RequestUri!.Host == "oauth2.googleapis.com");
        var assertion = signIn.Body.Split("assertion=")[1];
        var parts = Uri.UnescapeDataString(assertion).Split('.');
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), FromBase64Url(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        var send = server.Requests.First(r => r.Request.RequestUri!.Host == "fcm.googleapis.com");
        Assert.Equal("/v1/projects/academy-app/messages:send", send.Request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer token-1", send.Request.Headers.Authorization!.ToString());
        var message = JsonNode.Parse(send.Body)!["message"]!;
        Assert.Equal("live", message["token"]!.GetValue<string>());
        Assert.Equal("Marks out: Unit test", message["notification"]!["title"]!.GetValue<string>());
        Assert.Equal("/student/report-card", message["data"]!["link"]!.GetValue<string>());
        Assert.Equal(Message.StudentId.ToString(), message["data"]!["studentId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Apple_gets_a_signed_token_and_the_apps_bundle_id()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var server = new FakeServer((_, _) => new HttpResponseMessage(HttpStatusCode.OK));
        var options = Options.Create(new PushOptions
        {
            ApnsKey = key.ExportPkcs8PrivateKeyPem(), ApnsKeyId = "KEY123", ApnsTeamId = "TEAM456", ApnsBundleId = "in.ojas.academy", ApnsSandbox = true
        });
        var sender = new ApnsPushSender(new HttpClient(server), options, NullLogger<ApnsPushSender>.Instance);

        Assert.Equal(PushOutcome.Sent, await sender.SendAsync("abc123", Message, CancellationToken.None));
        var (request, body) = server.Requests.Single();
        Assert.Equal("https://api.sandbox.push.apple.com/3/device/abc123", request.RequestUri!.ToString());
        Assert.Equal("in.ojas.academy", request.Headers.GetValues("apns-topic").Single());
        var jwt = request.Headers.Authorization!.Parameter!.Split('.');
        Assert.Contains("KEY123", Encoding.UTF8.GetString(FromBase64Url(jwt[0])));
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), FromBase64Url(jwt[2]), HashAlgorithmName.SHA256));
        Assert.Equal("Marks out: Unit test", JsonNode.Parse(body)!["aps"]!["alert"]!["title"]!.GetValue<string>());

        Assert.False(new ApnsPushSender(new HttpClient(server), Options.Create(new PushOptions()), NullLogger<ApnsPushSender>.Instance).IsConfigured);
    }

    private static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
