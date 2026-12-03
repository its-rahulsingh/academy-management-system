using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Academy.Api.Domain;
using Academy.Api.Features;
using Academy.Api.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Academy.Api.Tests;

[Collection(AppCollection.Name)]
public sealed class TeachingStudioTests(AppFactory factory)
{
    private const string PhysicsNotes = """
        # Laws of Motion

        Q1. State Newton's first law of motion.
        Ans: A body stays at rest or in uniform motion unless an external force acts on it.

        Q2. A force of 10 N acts on a body of mass 2 kg. Find its acceleration.
        Solution: a = F/m = 10/2 = 5 m/s²

        3. Which of these is a vector quantity?
        a) Mass
        b) Speed
        c) Velocity
        d) Time
        Ans: c) Velocity

        Example 4: Derive the relation F = ma from Newton's second law.
        """;

    [Fact]
    public void Rules_find_questions_options_answers_and_headings()
    {
        var slides = NotesRules.Convert(PhysicsNotes);
        Assert.Equal(5, slides.Count);
        Assert.Equal("title", slides[0].Type);
        Assert.Equal("Laws of Motion", slides[0].Question);
        Assert.Equal("concept", slides[1].Type);
        Assert.Contains("rest or in uniform motion", slides[1].Answer);
        Assert.Equal("numerical", slides[2].Type);
        Assert.Equal("large", slides[2].Space);
        Assert.Equal("a = F/m = 10/2 = 5 m/s²", slides[2].Answer);
        Assert.Equal("mcq", slides[3].Type);
        Assert.Equal(["Mass", "Speed", "Velocity", "Time"], slides[3].Options);
        Assert.Equal("derivation", slides[4].Type);
        Assert.DoesNotContain(slides, s => s.Question.StartsWith("Q"));
    }

    [Fact]
    public void Notes_without_numbering_become_one_slide_per_paragraph()
    {
        var slides = NotesRules.Convert("Photosynthesis makes food in green plants.\n\nExplain the role of chlorophyll in photosynthesis.");
        Assert.Equal(2, slides.Count);
        Assert.Equal("concept", slides[1].Type);
    }

    private static string Docx(params (string Text, bool Numbered)[] paragraphs)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var body = string.Concat(paragraphs.Select(p =>
                $"<w:p>{(p.Numbered ? "<w:pPr><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr></w:pPr>" : "")}<w:r><w:t>{p.Text}</w:t></w:r></w:p>"));
            using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open(), Encoding.UTF8);
            writer.Write($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{body}</w:body></w:document>");
        }
        return "data:application/vnd.openxmlformats-officedocument.wordprocessingml.document;base64," + Convert.ToBase64String(ms.ToArray());
    }

    [Fact]
    public async Task A_teacher_converts_notes_edits_and_keeps_the_deck_private()
    {
        var academy = await factory.NewAcademyAsync();
        var status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.False(status["aiEnabled"]!.GetValue<bool>()); // no API key in tests: the built-in rules convert

        // From pasted text.
        var made = await (await academy.Admin.PostAsJsonAsync("/api/teaching/decks",
            new { title = "Laws of Motion", subject = "Physics", className = "Class 11", notes = PhysicsNotes })).ReadJsonAsync();
        var deck = made["deck"]!;
        Assert.Equal("Rules", deck["convertedBy"]!.GetValue<string>());
        Assert.Equal("QUESTION", deck["pattern"]!.GetValue<string>());
        Assert.Equal(5, deck["slides"]!.AsArray().Count);
        var id = deck["id"]!.GetValue<Guid>();

        // From a Word file whose numbering lives in list formatting, not in the text.
        var word = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            title = "Quadratic Equations", subject = "Mathematics", fileName = "quadratics.docx",
            fileDataUrl = Docx(("Solve x² − 5x + 6 = 0.", true), ("Find the roots of x² = 16.", true))
        });
        Assert.Equal(HttpStatusCode.OK, word.StatusCode);
        var wordDeck = (await word.ReadJsonAsync())["deck"]!;
        Assert.Equal("SOLVE", wordDeck["pattern"]!.GetValue<string>());
        Assert.Equal(2, wordDeck["slides"]!.AsArray().Count);
        Assert.Equal("Solve x² − 5x + 6 = 0.", wordDeck["slides"]![0]!["question"]!.GetValue<string>());

        // A PDF needs the AI converter, which isn't set up here.
        var pdf = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            title = "Scan", subject = "Biology", fileName = "scan.pdf",
            fileDataUrl = "data:application/pdf;base64," + Convert.ToBase64String("%PDF-1.4 test"u8.ToArray())
        });
        Assert.Equal(HttpStatusCode.BadRequest, pdf.StatusCode);
        Assert.Contains("AI converter", await pdf.ErrorAsync());

        // Edit: design and slides, including a blank board slide.
        var saved = await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}", new
        {
            title = "Laws of Motion", subject = "Physics", className = "Class 11", pattern = "NUMERICAL", accent = "#5a48d8", theme = "Light",
            slides = new object[]
            {
                new { type = "question", question = "State Newton's third law.", answer = "Every action has an equal and opposite reaction.", space = "medium" },
                new { type = "blank", question = "Rough work", answer = "", space = "large" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var reloaded = await academy.Admin.GetJsonAsync($"/api/teaching/decks/{id}");
        Assert.Equal("Light", reloaded["theme"]!.GetValue<string>());
        Assert.Equal("NUMERICAL", reloaded["pattern"]!.GetValue<string>());
        Assert.Equal("blank", reloaded["slides"]![1]!["type"]!.GetValue<string>());

        // A faculty member sees only their own decks; staff without Teaching Studio see nothing.
        var teacher = await academy.NewUserAsync("Admin"); // an Admin sees all decks
        Assert.Equal(2, (await teacher.GetJsonAsync("/api/teaching/decks")).AsArray().Count);
        var staff = await academy.NewUserAsync("Staff");
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/teaching/decks")).StatusCode);
        var accountant = await academy.NewUserAsync("Accountant");
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PostAsJsonAsync("/api/teaching/decks", new { title = "x", subject = "y", notes = "Q1. a\nQ2. b" })).StatusCode);

        // Another academy can't open it.
        var other = await factory.NewAcademyAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"/api/teaching/decks/{id}")).StatusCode);

        // Duplicate and delete.
        var copy = await (await academy.Admin.PostAsync($"/api/teaching/decks/{id}/duplicate", null)).ReadJsonAsync();
        Assert.EndsWith("(copy)", copy["title"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.DeleteAsync($"/api/teaching/decks/{copy["id"]}")).StatusCode);
        Assert.Equal(2, (await academy.Admin.GetJsonAsync("/api/teaching/decks")).AsArray().Count);
    }

    private static async Task<Guid> NewDeckAsync(TestAcademy academy, HttpClient? client = null) =>
        (await (await (client ?? academy.Admin).PostAsJsonAsync("/api/teaching/decks",
            new { title = "Laws of Motion", subject = "Physics", notes = PhysicsNotes })).ReadJsonAsync())["deck"]!["id"]!.GetValue<Guid>();

    [Fact]
    public async Task The_AI_allowance_comes_from_the_academys_plan()
    {
        var academy = await factory.NewAcademyAsync();
        // The test plan sets no AI limit: unlimited.
        var status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.Null(status["aiLimit"]);
        Assert.Equal(0, status["aiUsed"]!.GetValue<int>());

        // The owner sells a plan with 2 AI conversions a month and moves the academy onto it.
        var code = $"ai{Guid.NewGuid():N}"[..12];
        Assert.Equal(HttpStatusCode.Created, (await academy.Owner.PostAsJsonAsync("/api/platform/plans",
            new { code, name = "AI two", price = 499, interval = "Monthly", maxAiConversionsPerMonth = 2 })).StatusCode);
        var plan = (await academy.Owner.GetJsonAsync("/api/platform/plans")).AsArray().Single(p => p!["code"]!.GetValue<string>() == code)!;
        Assert.Equal(2, plan["maxAiConversionsPerMonth"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Owner.PutAsJsonAsync($"/api/platform/plans/{plan["id"]}",
            new { code, name = "AI two", price = 499, interval = "Monthly", maxAiConversionsPerMonth = -1 })).StatusCode);

        await factory.WithDbAsync(async db =>
        {
            var subscription = await db.Subscriptions.IgnoreQueryFilters().SingleAsync(s => s.TenantId == academy.Id);
            subscription.PlanId = plan["id"]!.GetValue<Guid>();
            // Two conversions this month, one last month (does not count). Deleting their decks gives nothing back.
            db.TeachingAiConversions.Add(new TeachingAiConversion { TenantId = academy.Id, Title = "a" });
            db.TeachingAiConversions.Add(new TeachingAiConversion { TenantId = academy.Id, Title = "b" });
            db.TeachingAiConversions.Add(new TeachingAiConversion { TenantId = academy.Id, Title = "old", CreatedAtUtc = DateTime.UtcNow.AddDays(-40) });
            return await db.SaveChangesAsync();
        });

        status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.Equal(2, status["aiLimit"]!.GetValue<int>());
        Assert.Equal(2, status["aiUsed"]!.GetValue<int>());
        var billing = await academy.Admin.GetJsonAsync("/api/billing");
        Assert.Equal(2, billing["usage"]!["aiConversions"]!.GetValue<int>());
        Assert.Equal(2, billing["subscription"]!["maxAiConversionsPerMonth"]!.GetValue<int>());

        // Another academy's usage is its own.
        var other = await factory.NewAcademyAsync();
        Assert.Equal(0, (await other.Admin.GetJsonAsync("/api/teaching/status"))["aiUsed"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_published_deck_reaches_only_its_courses_students_and_answers_stay_private_unless_shared()
    {
        var academy = await factory.NewAcademyAsync();
        var class11 = await academy.NewCourseAsync("Class 11");
        var class12 = await academy.NewCourseAsync("Class 12");
        var asha = await academy.NewStudentAsync(class11, 10000, "Asha Rao");
        var ravi = await academy.NewStudentAsync(class12, 10000, "Ravi Kumar");
        async Task<HttpClient> PortalAsync(Guid student, string name)
        {
            var email = $"{name}-{Guid.NewGuid():N}@{academy.Code}.test";
            Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{student}/login", new { email, password = "pass1" })).StatusCode);
            var browser = factory.NewBrowser();
            await browser.LoginAsync(academy.Code, email, "pass1");
            return browser;
        }
        var ashaPortal = await PortalAsync(asha, "asha");
        var raviPortal = await PortalAsync(ravi, "ravi");

        var id = await NewDeckAsync(academy);
        Assert.Empty((await ashaPortal.GetJsonAsync("/api/me/student/notes")).AsArray()); // private until published
        Assert.Equal(HttpStatusCode.NotFound, (await ashaPortal.GetAsync($"/api/me/student/notes/{id}")).StatusCode);

        var courses = (await academy.Admin.GetJsonAsync("/api/teaching/courses")).AsArray();
        Assert.Equal(2, courses.Count);
        var published = await (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = new[] { class11 }, shareAnswers = false })).ReadJsonAsync();
        Assert.NotNull(published["publishedAtUtc"]);
        Assert.Equal(class11, published["courseIds"]![0]!.GetValue<Guid>());
        Assert.Equal(1, (await academy.Admin.GetJsonAsync("/api/teaching/decks")).AsArray()[0]!["publishedCourses"]!.GetValue<int>());

        // Asha (Class 11) reads it without the answers; Ravi (Class 12) does not see it.
        var list = (await ashaPortal.GetJsonAsync("/api/me/student/notes")).AsArray();
        Assert.Single(list);
        Assert.Equal(5, list[0]!["slideCount"]!.GetValue<int>());
        var note = await ashaPortal.GetJsonAsync($"/api/me/student/notes/{id}");
        Assert.All(note["slides"]!.AsArray(), s => Assert.Equal("", s!["answer"]!.GetValue<string>()));
        Assert.Null(note["notes"]); // the teacher's source notes are not sent
        Assert.Empty((await raviPortal.GetJsonAsync("/api/me/student/notes")).AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await raviPortal.GetAsync($"/api/me/student/notes/{id}")).StatusCode);
        // Students cannot reach the studio itself.
        Assert.Equal(HttpStatusCode.Forbidden, (await ashaPortal.GetAsync($"/api/teaching/decks/{id}")).StatusCode);

        // Sharing the answers shows them.
        await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = new[] { class11, class12 }, shareAnswers = true });
        note = await ashaPortal.GetJsonAsync($"/api/me/student/notes/{id}");
        Assert.Contains(note["slides"]!.AsArray(), s => s!["answer"]!.GetValue<string>().Contains("5 m/s²"));
        Assert.Single((await raviPortal.GetJsonAsync("/api/me/student/notes")).AsArray());

        // A course from another academy is refused; an empty list makes it private again.
        var other = await factory.NewAcademyAsync();
        var foreignCourse = await other.NewCourseAsync("Elsewhere");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = new[] { foreignCourse }, shareAnswers = false })).StatusCode);
        var hidden = await (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = Array.Empty<Guid>(), shareAnswers = false })).ReadJsonAsync();
        Assert.Null(hidden["publishedAtUtc"]);
        Assert.Empty((await ashaPortal.GetJsonAsync("/api/me/student/notes")).AsArray());

        // Deleting a published deck removes it from the portal too.
        await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = new[] { class11 }, shareAnswers = false });
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.DeleteAsync($"/api/teaching/decks/{id}")).StatusCode);
        Assert.Empty((await ashaPortal.GetJsonAsync("/api/me/student/notes")).AsArray());
    }

    [Fact]
    public async Task The_board_and_the_phone_move_the_same_live_presentation()
    {
        var academy = await factory.NewAcademyAsync();
        var id = await NewDeckAsync(academy); // 5 slides + the cover

        async Task<JsonNode> Send(HttpClient client, object command)
        {
            var response = await client.PostAsJsonAsync($"/api/teaching/decks/{id}/live", command);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.ReadJsonAsync();
        }

        Assert.Equal(1, (await Send(academy.Admin, new { action = "next" }))["slide"]!.GetValue<int>());
        Assert.Equal(5, (await Send(academy.Admin, new { action = "goto", slide = 99 }))["slide"]!.GetValue<int>()); // clamped to the last slide
        Assert.Equal(5, (await Send(academy.Admin, new { action = "next" }))["slide"]!.GetValue<int>());
        Assert.True((await Send(academy.Admin, new { action = "blank" }))["blank"]!.GetValue<bool>());
        var moved = await Send(academy.Admin, new { action = "prev" });
        Assert.Equal(4, moved["slide"]!.GetValue<int>());
        Assert.False(moved["blank"]!.GetValue<bool>()); // moving shows the board again
        Assert.Equal(1, (await Send(academy.Admin, new { action = "clear" }))["clearCount"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/live", new { action = "explode" })).StatusCode);

        // The same teacher on another device (their phone) controls the same room.
        var phone = factory.NewBrowser();
        await phone.LoginAsync(academy.Code, $"admin@{academy.Code}.test");
        Assert.Equal(3, (await Send(phone, new { action = "prev" }))["slide"]!.GetValue<int>());

        // Another teacher presenting the same deck has a room of their own; other academies cannot reach it.
        var admin2 = await academy.NewUserAsync("Admin");
        Assert.Equal(1, (await Send(admin2, new { action = "next" }))["slide"]!.GetValue<int>());
        var other = await factory.NewAcademyAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/live", new { action = "next" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"/api/teaching/decks/{id}/live")).StatusCode);

        // The event stream opens with the current state.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/teaching/decks/{id}/live?role=remote");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stream = await phone.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal("text/event-stream", stream.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(timeout.Token));
        string? line;
        while ((line = await reader.ReadLineAsync(timeout.Token)) is not null && !line.StartsWith("data: ")) { }
        var first = JsonNode.Parse(line![6..])!;
        Assert.Equal(3, first["slide"]!.GetValue<int>());
        Assert.Equal(1, first["remotes"]!.GetValue<int>());
    }

    [Fact]
    public void The_live_hub_tells_every_listener_and_counts_boards_and_phones()
    {
        var hub = new TeachingLiveHub();
        var (user, deck) = (Guid.NewGuid(), Guid.NewGuid());
        using var board = hub.Join(user, deck, remote: false);
        Assert.True(board.Reader.TryRead(out var joined));
        Assert.Equal((1, 0), (joined.Boards, joined.Remotes));

        var phone = hub.Join(user, deck, remote: true);
        Assert.True(board.Reader.TryRead(out var withPhone));
        Assert.Equal(1, withPhone.Remotes);

        hub.Command(user, deck, "next", null, null, slideCount: 3);
        Assert.True(phone.Reader.TryRead(out _)); // its own join
        Assert.True(phone.Reader.TryRead(out var fromBoard));
        Assert.Equal(1, fromBoard.Slide);

        phone.Dispose();
        Assert.True(board.Reader.TryRead(out _)); // the "next"
        Assert.True(board.Reader.TryRead(out var gone));
        Assert.Equal(0, gone.Remotes);
        Assert.Equal(1, hub.Command(Guid.NewGuid(), deck, "next", null, null, 3)!.Slide); // a separate room
    }
}
