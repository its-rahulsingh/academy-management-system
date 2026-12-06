using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Academy.Api.Domain;
using Academy.Api.Features;
using Academy.Api.Infrastructure.Ai;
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

    /// <summary>Puts the academy on a new plan with the given AI credits, models and top-up pack.</summary>
    private static async Task<JsonNode> AiPlanAsync(TestAcademy academy, int? credits, string tiers, int topUpCredits = 0, decimal topUpPrice = 0)
    {
        var code = $"ai{Guid.NewGuid():N}"[..12];
        Assert.Equal(HttpStatusCode.Created, (await academy.Owner.PostAsJsonAsync("/api/platform/plans",
            new { code, name = "AI plan", price = 499, interval = "Monthly", aiCreditsPerMonth = credits, aiTiers = tiers, aiTopUpCredits = topUpCredits, aiTopUpPrice = topUpPrice })).StatusCode);
        var plan = (await academy.Owner.GetJsonAsync("/api/platform/plans")).AsArray().Single(p => p!["code"]!.GetValue<string>() == code)!;
        await academy.Factory.WithDbAsync(async db =>
        {
            var subscription = await db.Subscriptions.IgnoreQueryFilters().SingleAsync(s => s.TenantId == academy.Id);
            subscription.PlanId = plan["id"]!.GetValue<Guid>();
            return await db.SaveChangesAsync();
        });
        return plan;
    }

    private static Task<Guid> AdminIdAsync(TestAcademy academy) =>
        academy.Factory.WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.TenantId == academy.Id && u.Role == "SuperAdmin").Select(u => u.Id).FirstAsync());

    [Fact]
    public async Task AI_credits_come_from_the_plan_and_each_model_costs_what_Claude_charges()
    {
        var academy = await factory.NewAcademyAsync();
        var plan = await AiPlanAsync(academy, 100, "quick,balanced");
        Assert.Equal(100, plan["aiCreditsPerMonth"]!.GetValue<int>());
        Assert.Equal("quick,balanced", plan["aiTiers"]!.GetValue<string>());
        // A top-up pack needs both its credits and its price.
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Owner.PutAsJsonAsync($"/api/platform/plans/{plan["id"]}",
            new { code = plan["code"]!.GetValue<string>(), name = "AI plan", price = 499, interval = "Monthly", aiCreditsPerMonth = 100, aiTopUpCredits = 500 })).StatusCode);

        var status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.Equal(100, status["credits"]!["monthly"]!.GetValue<int>());
        Assert.Equal(100m, status["credits"]!["available"]!.GetValue<decimal>());
        Assert.Equal("balanced", status["defaultTier"]!.GetValue<string>());
        var tiers = status["tiers"]!.AsArray();
        Assert.False(tiers.Single(t => t!["key"]!.GetValue<string>() == "best")!["allowed"]!.GetValue<bool>());
        Assert.True(status["canManage"]!.GetValue<bool>());

        // The estimate grows with the notes and with the model.
        var small = await (await academy.Admin.PostAsJsonAsync("/api/teaching/estimate", new { chars = 6000, pdfPages = 0, photo = false })).ReadJsonAsync();
        var pdf = await (await academy.Admin.PostAsJsonAsync("/api/teaching/estimate", new { chars = 0, pdfPages = 20, photo = false })).ReadJsonAsync();
        Assert.True(small["quick"]!.GetValue<decimal>() < small["balanced"]!.GetValue<decimal>());
        Assert.True(small["balanced"]!.GetValue<decimal>() < small["best"]!.GetValue<decimal>());
        Assert.True(pdf["best"]!.GetValue<decimal>() > small["best"]!.GetValue<decimal>());

        // Pricing: 1 credit is ₹1 at ₹88 a dollar. Opus 5.5: 10,000 in and 5,000 out = $0.14 = ₹12.32.
        var catalog = new AiCatalog(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.Equal(12.32m, catalog.Credits(AiCatalog.Find("best")!, 10_000, 5_000));
        // Haiku costs more per token past 100K input tokens.
        Assert.True(catalog.Credits(AiCatalog.Find("quick")!, 100_001, 0) > 4 * catalog.Credits(AiCatalog.Find("quick")!, 100_000, 0));
        Assert.Equal(0.01m, catalog.Credits(AiCatalog.Find("quick")!, 1, 1)); // never free

        // A hold reserves the estimate; the charge is what Claude really used, the rest goes back.
        var admin = await AdminIdAsync(academy);
        var balanced = AiCatalog.Find("balanced")!;
        var charged = await factory.AsAcademyUserAsync(academy.Id, admin, async (_, credits) =>
        {
            var hold = await credits.HoldAsync(balanced, 30, "Laws of Motion", default);
            Assert.True(hold.Ok);
            Assert.Equal(70m, (await credits.BalanceAsync(null, default)).Available);
            return await credits.ChargeAsync(hold.HoldId!.Value, balanced, new AiUsage("claude-sonnet-5-5", 20_000, 10_000), catalog, default);
        });
        Assert.Equal(12.32m, charged); // Sonnet 5.5: 20,000 × $2 + 10,000 × $10 per million = $0.14
        status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.Equal(87.7m, status["credits"]!["available"]!.GetValue<decimal>());
        Assert.Equal(12.3m, status["credits"]!["teacherUsed"]!.GetValue<decimal>());

        // A failed conversion gives the whole hold back.
        await factory.AsAcademyUserAsync(academy.Id, admin, async (_, credits) =>
        {
            var hold = await credits.HoldAsync(balanced, 40, "Optics", default);
            await credits.RefundAsync(hold.HoldId!.Value, "AI did not finish", default);
            return 0;
        });
        Assert.Equal(87.7m, (await academy.Admin.GetJsonAsync("/api/teaching/status"))["credits"]!["available"]!.GetValue<decimal>());

        // The ledger, the billing page and the owner all see the same numbers.
        var billing = await academy.Admin.GetJsonAsync("/api/billing");
        Assert.Equal(12.3m, billing["aiCredits"]!["monthlyUsed"]!.GetValue<decimal>());
        Assert.Equal(100, billing["subscription"]!["aiCreditsPerMonth"]!.GetValue<int>());
        var owner = await academy.Owner.GetJsonAsync($"/api/platform/tenants/{academy.Id}");
        var month = owner["ai"]!["thisMonth"]!.AsArray().Single()!;
        Assert.Equal(1, month["conversions"]!.GetValue<int>());
        Assert.Equal(0.14m, month["costUsd"]!.GetValue<decimal>());
        Assert.Contains(owner["ai"]!["recent"]!.AsArray(), e => e!["kind"]!.GetValue<string>() == "Refund");

        // Another academy's credits are its own.
        var other = await factory.NewAcademyAsync();
        Assert.Equal(0m, (await other.Admin.GetJsonAsync("/api/teaching/status"))["credits"]!["teacherUsed"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Teachers_converting_at_once_cannot_spend_the_same_credits()
    {
        var academy = await factory.NewAcademyAsync();
        await AiPlanAsync(academy, 100, "quick,balanced,best");
        var admin = await AdminIdAsync(academy);
        var best = AiCatalog.Find("best")!;
        var holds = await Task.WhenAll(Enumerable.Range(0, 6).Select(n =>
            factory.AsAcademyUserAsync(academy.Id, admin, (_, credits) => credits.HoldAsync(best, 30, $"Chapter {n}", default))));
        Assert.Equal(3, holds.Count(h => h.Ok));
        Assert.All(holds.Where(h => !h.Ok), h => Assert.Equal(AiCreditService.LowCode, h.Code));
    }

    [Fact]
    public async Task The_last_conversion_may_go_over_and_the_rest_comes_off_next_month()
    {
        var academy = await factory.NewAcademyAsync();
        await AiPlanAsync(academy, 50, "quick,balanced,best", topUpCredits: 200, topUpPrice: 199);
        var admin = await AdminIdAsync(academy);
        var catalog = new AiCatalog(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var best = AiCatalog.Find("best")!;

        // The estimate (45) fits the 50 left, but the chapter turns out longer: it finishes, and 50 + debt is used.
        await factory.AsAcademyUserAsync(academy.Id, admin, async (_, credits) =>
        {
            var hold = await credits.HoldAsync(best, 45, "Long chapter", default);
            Assert.True(hold.Ok);
            return await credits.ChargeAsync(hold.HoldId!.Value, best, new AiUsage("claude-opus-5-5", 100_000, 16_000), catalog, default);
        });
        var status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        var debt = status["credits"]!["debt"]!.GetValue<decimal>();
        Assert.True(debt > 0);
        Assert.True(status["credits"]!["available"]!.GetValue<decimal>() < 0);
        // Admins were warned once.
        Assert.Equal(1, await factory.WithDbAsync(db => db.EmailMessages.IgnoreQueryFilters().CountAsync(m => m.TenantId == academy.Id && m.Category == "AiCredits")));

        // Nothing more can be held; the teacher is told what is left and offered the free rules (UseAi = false still works).
        var refused = await factory.AsAcademyUserAsync(academy.Id, admin, (_, credits) => credits.HoldAsync(AiCatalog.Find("quick")!, 0.5m, "More", default));
        Assert.False(refused.Ok);
        Assert.Contains("used all", refused.Message);
        var rules = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new { title = "Free", subject = "Physics", notes = PhysicsNotes, useAi = false });
        Assert.Equal(HttpStatusCode.OK, rules.StatusCode);

        // A new month: last month's use is gone, the debt comes off the new allowance.
        await factory.WithDbAsync(async db =>
        {
            var account = await db.AiCreditAccounts.IgnoreQueryFilters().SingleAsync(a => a.TenantId == academy.Id);
            account.MonthStartUtc = account.MonthStartUtc.AddMonths(-1);
            return await db.SaveChangesAsync();
        });
        status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.Equal(0m, status["credits"]!["debt"]!.GetValue<decimal>());
        Assert.Equal(decimal.Round(debt, 1), status["credits"]!["monthlyUsed"]!.GetValue<decimal>());
        Assert.Equal(decimal.Round(50 - debt, 1), status["credits"]!["available"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Academies_buy_top_ups_owners_grant_credits_and_admins_cap_each_teacher()
    {
        var academy = await factory.NewAcademyAsync();
        await AiPlanAsync(academy, 0, "quick", topUpCredits: 200, topUpPrice: 199);
        // A plan without monthly AI: no AI at all until credits are bought.
        Assert.Equal(0m, (await academy.Admin.GetJsonAsync("/api/teaching/status"))["credits"]!["available"]!.GetValue<decimal>());

        // Buying a pack raises one invoice (a second click returns the same one); paying it adds the credits.
        var bought = await (await academy.Admin.PostAsync("/api/billing/ai-credits", null)).ReadJsonAsync();
        var again = await (await academy.Admin.PostAsync("/api/billing/ai-credits", null)).ReadJsonAsync();
        Assert.Equal(bought["id"]!.GetValue<Guid>(), again["id"]!.GetValue<Guid>());
        var invoice = (await academy.Admin.GetJsonAsync("/api/billing"))["invoices"]!.AsArray().Single(i => i!["aiCredits"] is not null)!;
        Assert.Equal(199m, invoice["amount"]!.GetValue<decimal>());
        Assert.Equal(HttpStatusCode.OK, (await academy.Owner.PostAsJsonAsync($"/api/platform/invoices/{bought["id"]}/mark-paid", new { method = "Bank Transfer" })).StatusCode);
        var billing = await academy.Admin.GetJsonAsync("/api/billing");
        Assert.Equal(200m, billing["aiCredits"]!["topUp"]!.GetValue<decimal>());
        // Paying for credits does not move the plan's period.
        Assert.Equal(billing["subscription"]!["currentPeriodEnd"]!.GetValue<string>(),
            (await academy.Owner.GetJsonAsync($"/api/platform/tenants/{academy.Id}"))["subscription"]!["currentPeriodEnd"]!.GetValue<string>());

        // The owner gives 50 more.
        Assert.Equal(HttpStatusCode.OK, (await academy.Owner.PostAsJsonAsync($"/api/platform/tenants/{academy.Id}/ai-credits", new { credits = 50, note = "Welcome gift" })).StatusCode);
        Assert.Equal(250m, (await academy.Admin.GetJsonAsync("/api/teaching/status"))["credits"]!["available"]!.GetValue<decimal>());
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Owner.PostAsJsonAsync($"/api/platform/tenants/{academy.Id}/ai-credits", new { credits = 0 })).StatusCode);

        // Admins cap each teacher at 20 a month and pick the model teachers start with.
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync("/api/teaching/ai-settings", new { defaultTier = "huge" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync("/api/teaching/ai-settings", new { defaultTier = "quick", teacherMonthlyCap = 20 })).StatusCode);
        var status = await academy.Admin.GetJsonAsync("/api/teaching/status");
        Assert.Equal(20, status["credits"]!["teacherCap"]!.GetValue<int>());
        Assert.Equal("quick", status["defaultTier"]!.GetValue<string>());
        var admin = await AdminIdAsync(academy);
        var capped = await factory.AsAcademyUserAsync(academy.Id, admin, (_, credits) => credits.HoldAsync(AiCatalog.Find("quick")!, 25, "Big", default));
        Assert.Equal(AiCreditService.CapCode, capped.Code);

        // Staff outside Teaching Studio cannot change the AI settings.
        var staff = await academy.NewUserAsync("Staff");
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsJsonAsync("/api/teaching/ai-settings", new { defaultTier = "best" })).StatusCode);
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
    public async Task A_class_keeps_the_teachers_writing_and_students_see_it_only_once_shared()
    {
        var academy = await factory.NewAcademyAsync();
        var class11 = await academy.NewCourseAsync("Class 11");
        var asha = await academy.NewStudentAsync(class11, 10000, "Asha Rao");
        var email = $"asha-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{asha}/login", new { email, password = "pass1" })).StatusCode);
        var portal = factory.NewBrowser();
        await portal.LoginAsync(academy.Code, email, "pass1");

        var id = await NewDeckAsync(academy);
        var session = await (await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/sessions", new { })).ReadJsonAsync();
        var sid = session["id"]!.GetValue<Guid>();
        Assert.False(session["shared"]!.GetValue<bool>());
        var url = $"/api/teaching/decks/{id}/sessions/{sid}";

        // Writing is saved slide by slide (0 is the cover); points are rounded and kept on the slide, odd values cleaned.
        var stroke = new { tool = "pen", color = "#FFFFFF", size = 0.0028, points = new[] { 0.123456, 0.5, 0.2, 1.9, 0.3 } };
        var saved = await (await academy.Admin.PutAsJsonAsync($"{url}/ink/2", new { strokes = new object[] { stroke, new { tool = "laser", color = "red", size = 9, points = new[] { 0.1, 0.1 } } } })).ReadJsonAsync();
        Assert.Equal(1, saved["inkSlides"]!.GetValue<int>());
        await academy.Admin.PutAsJsonAsync($"{url}/ink/0", new { strokes = new[] { stroke } });
        var full = await academy.Admin.GetJsonAsync(url);
        Assert.Equal(2, full["session"]!["inkSlides"]!.GetValue<int>());
        var ink = full["ink"]!["2"]!.AsArray();
        Assert.Equal(2, ink.Count);
        Assert.Equal(new[] { 0.1235, 0.5, 0.2, 1.05 }, ink[0]!["points"]!.AsArray().Select(p => p!.GetValue<double>()));
        Assert.Equal("#ffffff", ink[0]!["color"]!.GetValue<string>());
        Assert.Equal("pen", ink[1]!["tool"]!.GetValue<string>());
        Assert.Equal(0.08, ink[1]!["size"]!.GetValue<double>());
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync($"{url}/ink/999", new { strokes = new[] { stroke } })).StatusCode);

        // The class keeps the slides as they were taught, even after the deck is edited.
        var deck = await academy.Admin.GetJsonAsync($"/api/teaching/decks/{id}");
        await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}", new
        {
            title = "Renamed", subject = "Physics", className = "", pattern = "SOLVE", accent = "#f3c86b", theme = "Dark",
            slides = new[] { new { type = "question", question = "Only one now", answer = "", space = "medium" } }
        });
        full = await academy.Admin.GetJsonAsync(url);
        Assert.Equal(deck["title"]!.GetValue<string>(), full["deck"]!["title"]!.GetValue<string>());
        Assert.Equal(deck["slides"]!.AsArray().Count, full["deck"]!["slides"]!.AsArray().Count);

        // An empty slide is removed.
        Assert.Equal(1, (await (await academy.Admin.PutAsJsonAsync($"{url}/ink/0", new { strokes = Array.Empty<object>() })).ReadJsonAsync())["inkSlides"]!.GetValue<int>());

        // Students see nothing until the deck is published and the class shared; answers stay private unless shared.
        await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = new[] { class11 }, shareAnswers = false });
        Assert.Empty((await portal.GetJsonAsync($"/api/me/student/notes/{id}"))["classes"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await portal.GetAsync($"/api/me/student/notes/{id}/classes/{sid}")).StatusCode);
        Assert.True((await (await academy.Admin.PutAsJsonAsync(url, new { title = "Batch A", shared = true })).ReadJsonAsync())["shared"]!.GetValue<bool>());
        var classes = (await portal.GetJsonAsync($"/api/me/student/notes/{id}"))["classes"]!.AsArray();
        Assert.Equal("Batch A", Assert.Single(classes)!["title"]!.GetValue<string>());
        var seen = await portal.GetJsonAsync($"/api/me/student/notes/{id}/classes/{sid}");
        Assert.Equal(2, seen["ink"]!["2"]!.AsArray().Count);
        Assert.All(seen["deck"]!["slides"]!.AsArray(), s => Assert.Equal("", s!["answer"]!.GetValue<string>()));
        Assert.Contains(full["deck"]!["slides"]!.AsArray(), s => s!["answer"]!.GetValue<string>() != ""); // the teacher's copy keeps them
        // Students cannot write.
        Assert.Equal(HttpStatusCode.Forbidden, (await portal.PutAsJsonAsync($"{url}/ink/1", new { strokes = new[] { stroke } })).StatusCode);

        // Another academy cannot reach the class.
        var other = await factory.NewAcademyAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.PutAsJsonAsync($"{url}/ink/1", new { strokes = new[] { stroke } })).StatusCode);

        // Deleting the class, or the deck, removes the writing.
        var second = (await (await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/sessions", new { })).ReadJsonAsync())["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.DeleteAsync(url)).StatusCode);
        Assert.Single((await academy.Admin.GetJsonAsync($"/api/teaching/decks/{id}/sessions")).AsArray());
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.DeleteAsync($"/api/teaching/decks/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await academy.Admin.GetAsync($"/api/teaching/decks/{id}/sessions/{second}")).StatusCode);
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

        hub.Command(user, deck, "next", null, null, TwoSlides);
        Assert.True(phone.Reader.TryRead(out _)); // its own join
        Assert.True(phone.Reader.TryRead(out var fromBoard));
        Assert.Equal(1, fromBoard.Slide);

        phone.Dispose();
        Assert.True(board.Reader.TryRead(out _)); // the "next"
        Assert.True(board.Reader.TryRead(out var gone));
        Assert.Equal(0, gone.Remotes);
        Assert.Equal(1, hub.Command(Guid.NewGuid(), deck, "next", null, null, TwoSlides)!.Slide); // a separate room
    }

    private static readonly List<TeachingSlide> TwoSlides = [new("concept", "One", Answer: "a"), new("concept", "Two", Answer: "b")];

    [Fact]
    public void A_show_on_click_slide_reveals_its_answer_before_moving_on()
    {
        var hub = new TeachingLiveHub();
        var (user, deck) = (Guid.NewGuid(), Guid.NewGuid());
        List<TeachingSlide> slides = [new("mcq", "Pick one", ["a", "b"], "a", Show: "click"), new("concept", "Next", Answer: "x", Show: "always")];

        var cover = hub.Command(user, deck, "next", null, null, slides)!;          // cover -> slide 1, answer hidden
        Assert.Equal((1, false), (cover.Slide, cover.Revealed));
        var reveal = hub.Command(user, deck, "next", null, null, slides)!;         // same slide, answer shown
        Assert.Equal((1, true), (reveal.Slide, reveal.Revealed));
        var hide = hub.Command(user, deck, "prev", null, null, slides)!;           // back hides it first
        Assert.Equal((1, false), (hide.Slide, hide.Revealed));
        hub.Command(user, deck, "next", null, null, slides);
        var moved = hub.Command(user, deck, "next", null, null, slides)!;          // then on to slide 2
        Assert.Equal((2, false), (moved.Slide, moved.Revealed));
        Assert.False(hub.Command(user, deck, "reveal", null, true, slides)!.Revealed); // nothing to reveal on an "always" slide
    }
}
