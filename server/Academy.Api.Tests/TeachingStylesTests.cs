using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Academy.Api.Domain;
using Academy.Api.Features;
using Academy.Api.Tests.Support;

namespace Academy.Api.Tests;

/// <summary>
/// Slides are not only questions: a deck can teach (explanations and diagrams on the slides), practise (answers kept
/// for the teacher) or both, and each slide says where its answer shows.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class TeachingStylesTests(AppFactory factory)
{
    private static TeachingSlide Slide(string type, string answer = "an answer") => new(type, "Q", type == "mcq" ? ["a", "b"] : null, answer);

    [Fact]
    public void Each_style_decides_where_answers_show()
    {
        // Teaching: explanations on the slide, problems revealed after a click.
        Assert.Equal("always", NotesRules.DefaultShow(Slide("concept"), DeckStyles.Teach));
        Assert.Equal("always", NotesRules.DefaultShow(Slide("question"), DeckStyles.Teach));
        Assert.Equal("click", NotesRules.DefaultShow(Slide("numerical"), DeckStyles.Teach));
        // Practice: answers stay with the teacher, except MCQs, revealed after a click.
        Assert.Equal("hidden", NotesRules.DefaultShow(Slide("concept"), DeckStyles.Practice));
        Assert.Equal("click", NotesRules.DefaultShow(Slide("mcq"), DeckStyles.Practice));
        // Mixed: explanations and diagrams on the slide, questions to solve kept back.
        Assert.Equal("always", NotesRules.DefaultShow(Slide("diagram"), DeckStyles.Mixed));
        Assert.Equal("hidden", NotesRules.DefaultShow(Slide("numerical"), DeckStyles.Mixed));
        // Nothing to show, or a slide with no answer area.
        Assert.Equal("hidden", NotesRules.DefaultShow(Slide("concept", ""), DeckStyles.Teach));
        Assert.Equal("hidden", NotesRules.DefaultShow(Slide("points"), DeckStyles.Teach));
        Assert.Equal("hidden", NotesRules.DefaultShow(Slide("title"), DeckStyles.Teach));
    }

    [Fact]
    public void The_rules_keep_numbered_questions_for_practice_unless_the_deck_teaches()
    {
        const string notes = """
            Q1. Define inertia.
            Ans: The tendency of a body to keep its state of rest or motion.

            Q2. Which is a vector?
            a) Mass
            b) Velocity
            Ans: b) Velocity
            """;
        var mixed = NotesRules.Convert(notes, SlideFormats.Theory, DeckStyles.Mixed);
        Assert.Equal(["hidden", "click"], mixed.Select(s => s.Show));
        var teach = NotesRules.Convert(notes, SlideFormats.Theory, DeckStyles.Teach);
        Assert.Equal(["always", "click"], teach.Select(s => s.Show));
    }

    [Fact]
    public void Cleaning_keeps_where_the_answer_shows_and_a_sensible_figure_box()
    {
        var figure = new SlideFigure(2, 0.1, 0.2, 0.5, 0.4);
        var kept = TeachingStudio.Clean(new TeachingSlide("diagram", "Label the heart", null, "Atria and ventricles", Show: "always", Figure: figure));
        Assert.Equal("always", kept.Show);
        Assert.Equal(figure, kept.Figure);

        // Unknown show values and title or blank slides fall back to the teacher only.
        Assert.Equal("hidden", TeachingStudio.Clean(new TeachingSlide("concept", "Q", null, "A", Show: "loud")).Show);
        Assert.Equal("hidden", TeachingStudio.Clean(new TeachingSlide("title", "Unit 1", null, "", Show: "always")).Show);

        // A box running off the page is clipped; one too small to be a figure is dropped.
        var clipped = TeachingStudio.Clean(new TeachingSlide("diagram", "Q", null, "", Figure: new SlideFigure(1, 0.8, 0.5, 0.9, 0.9)))!.Figure!;
        Assert.Equal(0.2, clipped.Width, 4);
        Assert.Equal(0.5, clipped.Height, 4);
        Assert.Null(TeachingStudio.Clean(new TeachingSlide("diagram", "Q", null, "", Figure: new SlideFigure(1, 0.1, 0.1, 0.01, 0.5))).Figure);
        Assert.Null(TeachingStudio.Clean(new TeachingSlide("diagram", "Q", null, "", Figure: new SlideFigure(0, 0.1, 0.1, 0.5, 0.5))).Figure);

        // Once the picture is cut out, the box is no longer needed.
        const string picture = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==";
        Assert.Null(TeachingStudio.Clean(new TeachingSlide("diagram", "Q", null, "", Image: picture, Figure: figure)).Figure);
    }

    [Fact]
    public async Task A_subject_sets_the_default_style_and_students_keep_explanations_shown_on_slides()
    {
        var academy = await factory.NewAcademyAsync();

        // The subject's default style is saved, listed and offered to the studio.
        var created = await academy.Admin.PostAsJsonAsync("/api/subjects", new { name = "Biology", code = "BIO", deckStyle = "teach" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var subjectId = (await created.ReadJsonAsync())["id"]!.GetValue<Guid>();
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync("/api/subjects", new { name = "Chemistry", deckStyle = "lecture" })).StatusCode);
        var options = await academy.Admin.GetJsonAsync("/api/teaching/options");
        Assert.Contains(options["subjects"]!.AsArray(), s => s!["id"]!.GetValue<Guid>() == subjectId && s["deckStyle"]!.GetValue<string>() == "teach");
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/subjects/{subjectId}", new { name = "Biology", code = "BIO", active = true, deckStyle = "practice" })).StatusCode);
        options = await academy.Admin.GetJsonAsync("/api/teaching/options");
        Assert.Contains(options["subjects"]!.AsArray(), s => s!["id"]!.GetValue<Guid>() == subjectId && s["deckStyle"]!.GetValue<string>() == "practice");

        // A style that does not exist is refused.
        var bad = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new { title = "Cells", subject = "Biology", notes = "Q1. a\nQ2. b", style = "lecture" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // A teaching deck: the explanation is on the slide, the quick check after a click, the problem for the teacher.
        var made = await (await academy.Admin.PostAsJsonAsync("/api/teaching/decks",
            new { title = "Cells", subject = "Biology", notes = "Q1. Define a cell.\nAns: The basic unit of life.\n\nQ2. Name the powerhouse of the cell.\nAns: Mitochondria", style = "teach" })).ReadJsonAsync();
        var id = made["deck"]!["id"]!.GetValue<Guid>();
        Assert.Equal("always", made["deck"]!["slides"]![0]!["show"]!.GetValue<string>());
        var saved = await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}", new
        {
            title = "Cells", subject = "Biology", className = "", pattern = "QUESTION", accent = "#5a48d8", theme = "Dark",
            slides = new object[]
            {
                new { type = "concept", question = "What is a cell?", answer = "The basic unit of life.", space = "medium", show = "always" },
                new { type = "question", question = "Powerhouse of the cell?", answer = "Mitochondria", space = "small", show = "click" },
                new { type = "numerical", question = "A cell divides every 20 min. How many after 1 h?", answer = "8", space = "large", show = "hidden" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // Published without answers: students read the explanation printed on the slide, not the other answers.
        var course = await academy.NewCourseAsync("Class 9");
        var student = await academy.NewStudentAsync(course, 10000, "Meera Shah");
        var email = $"meera-{Guid.NewGuid():N}@{academy.Code}.test";
        Assert.Equal(HttpStatusCode.Created, (await academy.Admin.PostAsJsonAsync($"/api/students/{student}/login", new { email, password = "pass1" })).StatusCode);
        var portal = factory.NewBrowser();
        await portal.LoginAsync(academy.Code, email, "pass1");
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}/publish", new { courseIds = new[] { course }, shareAnswers = false })).StatusCode);
        var slides = (await portal.GetJsonAsync($"/api/me/student/notes/{id}"))["slides"]!.AsArray();
        Assert.Equal(["The basic unit of life.", "", ""], slides.Select(s => s!["answer"]!.GetValue<string>()));
        Assert.Equal("click", slides[1]!["show"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_pdf_over_the_page_limit_is_refused_with_a_clear_message()
    {
        var academy = await factory.NewAcademyAsync();
        string Pdf(int pages) => "data:application/pdf;base64," + Convert.ToBase64String(System.Text.Encoding.Latin1.GetBytes(
            "%PDF-1.4\n" + string.Concat(Enumerable.Range(1, pages).Select(i => $"{i + 2} 0 obj << /Type /Page >> endobj\n")) + "%%EOF"));

        var tooMany = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new { title = "Scan", subject = "Biology", fileName = "scan.pdf", fileDataUrl = Pdf(101) });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("101 pages", await tooMany.ErrorAsync());

        // Within the limit it gets as far as needing the AI, which is not set up in tests.
        var fine = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new { title = "Scan", subject = "Biology", fileName = "scan.pdf", fileDataUrl = Pdf(100) });
        Assert.Contains("AI converter", await fine.ErrorAsync());
        Assert.Equal(20, (await academy.Admin.GetJsonAsync("/api/teaching/status"))["maxFileMb"]!.GetValue<int>());
    }

    [Fact]
    public void A_key_points_slide_with_its_points_in_the_answer_gets_them_back_on_the_slide()
    {
        var broken = new TeachingSlide("points", "Characteristics of circular motion", null, "• Speed may be constant\n- Velocity keeps changing\n2) Acceleration points to the centre");
        var fixedSlide = TeachingStudio.PointsOnSlide(broken);
        Assert.Equal("Characteristics of circular motion\n• Speed may be constant\n• Velocity keeps changing\n• Acceleration points to the centre", fixedSlide.Question);
        Assert.Equal("", fixedSlide.Answer);

        // A slide already carrying its points, or another type, is left alone.
        var good = new TeachingSlide("points", "Heading\n• one\n• two", null, "teacher's note");
        Assert.Same(good, TeachingStudio.PointsOnSlide(good));
        var concept = new TeachingSlide("concept", "Define torque", null, "• a\n• b");
        Assert.Same(concept, TeachingStudio.PointsOnSlide(concept));
    }

    [Fact]
    public async Task The_academy_address_and_phone_are_saved_for_slide_footers_and_checked()
    {
        var academy = await factory.NewAcademyAsync();
        var saved = await academy.Admin.PutAsJsonAsync("/api/branding/contact", new { address = "  Dahisar   East ", phone = "+91 98200 12345" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var branding = await academy.Admin.GetJsonAsync("/api/branding");
        Assert.Equal("Dahisar East", branding["shortAddress"]!.GetValue<string>());
        Assert.Equal("+91 98200 12345", branding["publicPhone"]!.GetValue<string>());

        var session = await academy.Admin.GetJsonAsync("/api/auth/session");
        Assert.Equal("Dahisar East", session["tenant"]!["address"]!.GetValue<string>());
        Assert.Equal("+91 98200 12345", session["tenant"]!["phone"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync("/api/branding/contact", new { address = "", phone = "call me" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PutAsJsonAsync("/api/branding/contact", new { address = new string('x', 81), phone = "" })).StatusCode);
    }
}
