using System.Collections.Concurrent;
using System.Text;
using Academy.Api.Domain;
using Academy.Api.Features;
using Academy.Api.Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Academy.Api.Tests;

/// <summary>Long notes go to the AI in parts; these run without the database or Claude.</summary>
public sealed class NotesSplittingTests
{
    /// <summary>A chapter of <paramref name="topics"/> topics, each a heading and about 3,000 characters of questions.</summary>
    private static string Chapter(int topics)
    {
        var text = new StringBuilder();
        for (var t = 1; t <= topics; t++)
        {
            text.Append($"# Topic {t}\n\n");
            for (var q = 1; q <= 20; q++)
                text.Append($"Q{q}. A body of mass {q} kg in topic {t} is pushed by a force of {q * 2} N on a smooth floor. Find its acceleration.\n");
            text.Append('\n');
        }
        return text.ToString().Trim();
    }

    private static string Words(string s) => string.Join(' ', s.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void Short_notes_stay_in_one_part()
    {
        var parts = NotesAi.Plan("Q1. State Newton's first law.", null);
        var part = Assert.Single(parts);
        Assert.True(part.Whole);
        Assert.DoesNotContain("<part>", NotesAi.Prompt(new PartRequest("m", "Physics", "", "Motion", SlideFormats.Numericals, "", part)));
    }

    [Fact]
    public void Long_notes_are_cut_at_headings_with_nothing_lost()
    {
        var notes = Chapter(30);
        Assert.True(notes.Length > 3 * NotesSplitter.PartChars);

        var parts = NotesSplitter.SplitText(notes);

        Assert.True(parts.Count >= 4);
        Assert.All(parts, p => Assert.True(p.Length <= NotesSplitter.PartChars));
        Assert.All(parts, p => Assert.StartsWith("# Topic", p));
        Assert.Equal(Words(notes), Words(string.Join("\n\n", parts)));
    }

    [Fact]
    public void One_huge_paragraph_is_cut_between_sentences()
    {
        var notes = string.Concat(Enumerable.Range(1, 900).Select(i => $"Sentence number {i} explains one more idea about the chapter. "));
        Assert.True(notes.Length > 2 * NotesSplitter.PartChars);

        var parts = NotesSplitter.SplitText(notes);

        Assert.True(parts.Count >= 3);
        Assert.All(parts, p => Assert.True(p.Length <= NotesSplitter.PartChars));
        Assert.All(parts, p => Assert.EndsWith("chapter.", p));
        Assert.Equal(Words(notes), Words(string.Join(" ", parts)));
    }

    [Fact]
    public void Each_part_knows_where_it_sits_in_the_chapter()
    {
        var parts = NotesAi.Plan(Chapter(20), null);

        Assert.True(parts.Count > 1);
        Assert.True(parts[0].Opens);
        Assert.False(parts[0].Closes);
        Assert.True(parts[^1].Closes);
        Assert.Empty(parts[0].Before);
        Assert.Contains("Topic 1", parts[1].Before);

        var middle = NotesAi.Prompt(new PartRequest("m", "Physics", "Class 11", "Motion", SlideFormats.Numericals, "", parts[1]));
        Assert.Contains("do not add a title slide", middle);
        Assert.Contains("do not add a summary", middle);
        Assert.Contains("Earlier parts covered: Topic 1", middle);
        var last = NotesAi.Prompt(new PartRequest("m", "Physics", "Class 11", "Motion", SlideFormats.Numericals, "", parts[^1]));
        Assert.Contains("end of the chapter", last);
    }

    [Fact]
    public void A_long_pdf_is_sent_as_page_ranges_and_cached()
    {
        var pdf = "%PDF-1.4\n" + string.Concat(Enumerable.Range(1, 40).Select(i => $"{i} 0 obj << /Type /Page >> endobj\n"));
        var dataUrl = "data:application/pdf;base64," + Convert.ToBase64String(Encoding.Latin1.GetBytes(pdf));
        Assert.True(NotesFile.TryRead("chapter.pdf", dataUrl, out var file, out _));

        var parts = NotesAi.Plan("", file);

        Assert.Equal([(1, 15), (16, 30), (31, 40)], parts.Select(p => (p.FromPage, p.ToPage)));
        Assert.All(parts, p => Assert.True(p.CachePdf));
        Assert.Contains("ONLY pages 16 to 30", NotesAi.Prompt(new PartRequest("m", "Biology", "", "Cells", SlideFormats.Diagrams, "", parts[1])));
    }

    [Fact]
    public async Task Drawings_are_asked_for_only_when_the_teacher_says_yes()
    {
        var asked = new ConcurrentBag<bool>();
        var prompts = new ConcurrentBag<string>();
        var ai = NotesAi.WithSender((request, _) =>
        {
            asked.Add(request.Draw);
            prompts.Add(NotesAi.Prompt(request));
            return Task.FromResult(new PartAnswer([new TeachingSlide("question", "Q")], new AiUsage(request.Model, 100, 50)));
        }, NullLogger.Instance);

        await ai.ConvertAsync("m", "Physics", "", "Motion", Chapter(2), null, SlideFormats.Numericals, "", DeckStyles.Mixed, default);
        Assert.All(asked, Assert.False);
        Assert.DoesNotContain(prompts, p => p.Contains("<drawings>"));

        asked.Clear();
        prompts.Clear();
        await ai.ConvertAsync("m", "Physics", "", "Motion", Chapter(2), null, SlideFormats.Numericals, "", DeckStyles.Mixed, default, draw: true);
        Assert.All(asked, Assert.True);
        Assert.All(prompts, p => Assert.Contains("<drawings>", p));

        // Drawing costs more, so the estimate says so.
        Assert.True(AiCatalog.EstimateTokens(6_000, 0, false, draw: true).Output > AiCatalog.EstimateTokens(6_000, 0, false).Output);
    }

    [Fact]
    public void Only_plain_svg_drawings_are_kept()
    {
        const string ok = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 800 500\"><defs><marker id=\"a\"><path d=\"M0 0L6 3L0 6z\"/></marker></defs><line x1=\"10\" y1=\"10\" x2=\"90\" y2=\"90\" stroke=\"#000\" marker-end=\"url(#a)\"/><text x=\"5\" y=\"20\">F</text></svg>";
        Assert.Equal(ok, TeachingStudio.CleanDrawing(ok));
        Assert.Null(TeachingStudio.CleanDrawing("<svg><script>alert(1)</script></svg>"));
        Assert.Null(TeachingStudio.CleanDrawing("<svg><rect onload=\"alert(1)\" width=\"5\"/></svg>"));
        Assert.Null(TeachingStudio.CleanDrawing("<svg><image href=\"https://x.test/a.png\"/></svg>"));
        Assert.Null(TeachingStudio.CleanDrawing("<svg><foreignObject><div>x</div></foreignObject></svg>"));
        Assert.Null(TeachingStudio.CleanDrawing("<svg><rect fill=\"url(https://x.test/p)\" width=\"5\"/></svg>"));
        Assert.Null(TeachingStudio.CleanDrawing("not a drawing at all, just some words"));

        // A drawing goes once the slide has its picture.
        var slide = TeachingStudio.Clean(new TeachingSlide("diagram", "Draw the forces", Drawing: ok));
        Assert.Equal(ok, slide.Drawing);
        Assert.Null(TeachingStudio.Clean(slide with { Image = "data:image/png;base64," + new string('A', 40) }).Drawing);
    }

    [Fact]
    public async Task Parts_are_joined_in_order_and_their_tokens_all_charged()
    {
        var seen = new ConcurrentBag<int>();
        var ai = NotesAi.WithSender(async (request, _) =>
        {
            seen.Add(request.Part.Number);
            await Task.Delay(10 * (request.Part.Count - request.Part.Number)); // later parts finish first
            var slide = new TeachingSlide("question", $"Slide from part {request.Part.Number}");
            return new PartAnswer([slide], new AiUsage(request.Model, 1_000, 500));
        }, NullLogger.Instance);

        var result = await ai.ConvertAsync("claude-sonnet-5-5", "Physics", "", "Motion", Chapter(20), null, SlideFormats.Numericals, "", DeckStyles.Mixed, default);

        Assert.True(result.Parts > 1);
        Assert.Equal(result.Parts, seen.Count);
        Assert.Equal(Enumerable.Range(1, result.Parts).Select(n => $"Slide from part {n}"), result.Slides.Select(s => s.Question));
        Assert.Equal(result.Parts, result.Usage.Count);
        Assert.Null(result.Note);
    }

    [Fact]
    public async Task A_part_that_runs_out_of_room_is_tried_again_in_halves()
    {
        var calls = 0;
        var ai = NotesAi.WithSender((request, _) =>
        {
            Interlocked.Increment(ref calls);
            if (request.Part.Whole) throw new PartTooLongException();
            return Task.FromResult(new PartAnswer([new TeachingSlide("question", request.Part.Text[..20])], new AiUsage(request.Model, 100, 100)));
        }, NullLogger.Instance);

        // Fits one request by size, but the answer runs out of room: halved, then both halves made by the AI.
        var result = await ai.ConvertAsync("m", "Physics", "", "Motion", Chapter(4), null, SlideFormats.Numericals, "", DeckStyles.Mixed, default);

        Assert.Equal(3, calls);
        Assert.Equal(2, result.Slides.Count);
        Assert.Equal(2, result.Usage.Count);
        Assert.Null(result.Note);
    }

    [Fact]
    public async Task A_failed_part_is_made_by_the_rules_and_the_rest_kept()
    {
        var ai = NotesAi.WithSender((request, _) =>
        {
            if (request.Part.Number == 2) throw new NotesAiException("The AI declined these notes");
            return Task.FromResult(new PartAnswer([new TeachingSlide("question", "AI slide")], new AiUsage(request.Model, 100, 100)));
        }, NullLogger.Instance);

        var result = await ai.ConvertAsync("m", "Physics", "", "Motion", Chapter(20), null, SlideFormats.Numericals, "", DeckStyles.Mixed, default);

        Assert.Equal(result.Parts - 1, result.Usage.Count);
        Assert.Contains(result.Slides, s => s.Question.Contains("Find its acceleration"));
        Assert.Contains($"Part 2 of {result.Parts}", result.Note);
        Assert.Contains("built-in rules because the AI declined these notes", result.Note);
    }

    [Fact]
    public async Task When_every_part_fails_the_whole_conversion_fails()
    {
        var ai = NotesAi.WithSender((_, _) => throw new HttpRequestException("down"), NullLogger.Instance);

        var ex = await Assert.ThrowsAsync<NotesAiException>(() =>
            ai.ConvertAsync("m", "Physics", "", "Motion", Chapter(20), null, SlideFormats.Numericals, "", DeckStyles.Mixed, default));
        Assert.Contains("could not be reached", ex.Message);
    }

    [Fact]
    public void Cached_pdf_reads_cost_less_and_each_request_is_priced_alone()
    {
        var catalog = new AiCatalog(new ConfigurationBuilder().Build());
        var balanced = AiCatalog.Find("balanced")!;

        // 10,000 tokens written to the cache at 1.25×, then read twice at 0.05×.
        var cost = catalog.CostUsd(balanced, [
            new AiUsage("m", 1_000, 2_000, CacheWriteTokens: 10_000),
            new AiUsage("m", 1_000, 2_000, CacheReadTokens: 10_000),
            new AiUsage("m", 1_000, 2_000, CacheReadTokens: 10_000),
        ]);
        var expected = (3 * 1_000 * 2m + 10_000 * 2m * 1.25m + 2 * 10_000 * 2m * 0.05m + 3 * 2_000 * 10m) / 1_000_000m;
        Assert.Equal(expected, cost);
        Assert.Equal(catalog.CostUsd(balanced, 5_000, 3_000), catalog.CostUsd(balanced, [new AiUsage("m", 5_000, 3_000)]));
    }

    [Fact]
    public void The_estimate_counts_every_part()
    {
        var (_, oneOut) = AiCatalog.EstimateTokens(10_000, 0, false);
        var (bigIn, bigOut) = AiCatalog.EstimateTokens(120_000, 0, false);
        Assert.True(oneOut <= AiCatalog.MaxOutputTokens);
        Assert.True(bigOut > AiCatalog.MaxOutputTokens); // more than one answer's worth: several parts
        Assert.True(bigIn > 40_000);
    }
}
