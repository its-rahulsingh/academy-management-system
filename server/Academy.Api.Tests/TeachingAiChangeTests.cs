using System.Net;
using System.Net.Http.Json;
using Academy.Api.Domain;
using Academy.Api.Features;
using Academy.Api.Infrastructure.Ai;
using Academy.Api.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Academy.Api.Tests;

/// <summary>
/// Teachers tell the AI what they want when making slides, and ask it to change a slide or the whole deck afterwards.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class TeachingAiChangeTests(AppFactory factory)
{
    private const string Picture = "data:image/png;base64,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 800 500\"><rect width=\"800\" height=\"500\" fill=\"#fff\"/><line x1=\"10\" y1=\"10\" x2=\"90\" y2=\"90\" stroke=\"#000\"/></svg>";

    private static List<TeachingSlide> Deck() =>
    [
        new("title", "Motion"),
        new("concept", "What is displacement?", null, "Shortest path from start to end.", Show: "always", Image: Picture),
        new("numerical", "A car goes 4 m east and 3 m north. Find the displacement.", null, "5 m", "large"),
    ];

    [Fact]
    public void The_teachers_instructions_go_to_the_ai_after_the_academys()
    {
        var part = NotesAi.Plan("Q1. Define speed.", null)[0];
        var plain = NotesAi.Prompt(new PartRequest("m", "Physics", "", "Motion", SlideFormats.Numericals, "Use SI units.", part));
        Assert.DoesNotContain("<teacher_instructions>", plain);

        var prompt = NotesAi.Prompt(new PartRequest("m", "Physics", "", "Motion", SlideFormats.Numericals, "Use SI units.", part, Teacher: "JEE level. Add 5 MCQs at the end."));
        Assert.Contains("<teacher_instructions>\nJEE level. Add 5 MCQs at the end.\n</teacher_instructions>", prompt);
        Assert.True(prompt.IndexOf("<academy_instructions>", StringComparison.Ordinal) < prompt.IndexOf("<teacher_instructions>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Conversion_passes_the_instructions_to_every_part()
    {
        var seen = new System.Collections.Concurrent.ConcurrentBag<string>();
        var ai = NotesAi.WithSender((request, _) =>
        {
            seen.Add(request.Teacher);
            return Task.FromResult(new PartAnswer([new TeachingSlide("question", "Q")], new AiUsage(request.Model, 10, 5)));
        }, NullLogger.Instance);
        await ai.ConvertAsync("m", "Physics", "", "Motion", "Q1. a", null, SlideFormats.Numericals, "", DeckStyles.Mixed, default, teacher: "Simple English");
        Assert.Equal(["Simple English"], seen);
    }

    [Fact]
    public void A_slide_change_sends_that_slide_with_an_outline_and_a_deck_change_sends_every_slide()
    {
        var one = NotesAi.EditPrompt(new EditRequest("m", "Physics", "Class 11", "Motion", SlideFormats.Numericals, "", "JEE level", DeckStyles.Mixed,
            Deck(), 2, "Make it simpler"));
        Assert.Contains("<outline>", one);
        Assert.Contains("1. [concept] What is displacement?", one);
        Assert.Contains("\"index\":2", one);
        Assert.DoesNotContain("\"index\":1", one);
        Assert.Contains("<change>\nMake it simpler\n</change>", one);
        Assert.Contains("<teacher_instructions>\nJEE level\n</teacher_instructions>", one);
        // Pictures are not sent, only that a slide has one; drawing is only on request.
        Assert.DoesNotContain("base64", one);
        Assert.Contains("only when the teacher's request asks for a diagram", one);
        Assert.DoesNotContain("REDRAW", one);

        var all = NotesAi.EditPrompt(new EditRequest("m", "Physics", "", "Motion", SlideFormats.Numericals, "", "", DeckStyles.Mixed,
            Deck(), null, "Add 2 MCQs at the end"));
        Assert.Contains("\"index\":0", all);
        Assert.Contains("\"has_picture\":true", all);
        Assert.Contains("Return the WHOLE presentation", all);
        Assert.DoesNotContain("<teacher_instructions>", all);
    }

    [Fact]
    public void A_changed_slide_keeps_its_picture_and_a_split_adds_a_new_slide_after_it()
    {
        var deck = Deck();
        var (slides, marks, removed) = TeachingStudio.ApplyEdit(deck, 1,
        [
            new(new TeachingSlide("concept", "What is displacement?", null, "The straight line from start to end, with direction.", Show: "always"), 1),
            new(new TeachingSlide("question", "Is displacement a vector?", null, "Yes", Show: "click"), -1),
        ]);
        Assert.Equal(4, slides.Count);
        Assert.Equal(["same", "changed", "new", "same"], marks);
        Assert.Equal(0, removed);
        Assert.Equal(Picture, slides[1].Image);
        Assert.Null(slides[2].Image);
        Assert.Equal(deck[2], slides[3]);
    }

    [Fact]
    public void A_deck_change_can_reorder_remove_add_and_redraw()
    {
        var deck = Deck();
        var (slides, marks, removed) = TeachingStudio.ApplyEdit(deck, null,
        [
            new(deck[0], 0),
            new(deck[2], 2),
            new(new TeachingSlide("concept", "What is displacement?", null, "Shortest path from start to end.", Show: "always", Drawing: Svg), 1),
            new(new TeachingSlide("mcq", "Which is a vector?", ["Speed", "Velocity"], "Velocity", Show: "click"), -1),
            // The same slide twice: the copy counts as new, not as the slide again.
            new(deck[0], 0),
        ]);
        Assert.Equal(["title", "numerical", "concept", "mcq", "title"], slides.Select(s => s.Type));
        Assert.Equal(["same", "same", "changed", "new", "new"], marks);
        Assert.Equal(0, removed);
        // A new drawing replaces the picture; the browser turns it into the slide's picture.
        Assert.Null(slides[2].Image);
        Assert.Equal(Svg, slides[2].Drawing);

        var (fewer, fewerMarks, gone) = TeachingStudio.ApplyEdit(deck, null, [new(deck[0], 0), new(deck[1], 1)]);
        Assert.Equal(2, fewer.Count);
        Assert.Equal(1, gone);
        Assert.Equal(["same", "same"], fewerMarks);
        Assert.Equal(Picture, fewer[1].Image);
    }

    [Fact]
    public async Task Instructions_are_saved_with_the_deck_and_changes_need_the_ai()
    {
        var academy = await factory.NewAcademyAsync();
        var made = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            title = "Motion", subject = "Physics", notes = "Q1. Define speed.\nAns: Distance per unit time.", useAi = false,
            instructions = "  JEE level, simple English  "
        });
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        var deck = (await made.ReadJsonAsync())["deck"]!;
        var id = deck["id"]!.GetValue<Guid>();
        Assert.Equal("JEE level, simple English", deck["instructions"]!.GetValue<string>());

        var tooLong = await academy.Admin.PostAsJsonAsync("/api/teaching/decks", new
        {
            title = "Motion", subject = "Physics", notes = "Q1. a", useAi = false, instructions = new string('x', TeachingDeck.MaxInstructionsLength + 1)
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        // Saving can change the instructions; leaving them out keeps them.
        var body = new { title = "Motion", subject = "Physics", slides = deck["slides"], instructions = "NEET level" };
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}", body)).StatusCode);
        Assert.Equal("NEET level", (await academy.Admin.GetJsonAsync($"/api/teaching/decks/{id}"))["instructions"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await academy.Admin.PutAsJsonAsync($"/api/teaching/decks/{id}", new { title = "Motion", subject = "Physics", slides = deck["slides"] })).StatusCode);
        Assert.Equal("NEET level", (await academy.Admin.GetJsonAsync($"/api/teaching/decks/{id}"))["instructions"]!.GetValue<string>());

        // A change needs words, a real slide, and the AI (not set up in tests).
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/ai-change", new { change = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/ai-change", new { change = "Simpler", slide = 99 })).StatusCode);
        var noAi = await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{id}/ai-change", new { change = "Simpler", slide = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, noAi.StatusCode);
        Assert.Contains("not set up", await noAi.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await academy.Admin.PostAsJsonAsync($"/api/teaching/decks/{Guid.NewGuid()}/ai-change", new { change = "Simpler" })).StatusCode);
    }
}
