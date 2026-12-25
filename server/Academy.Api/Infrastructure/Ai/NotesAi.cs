using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;
using Academy.Api.Domain;
using Academy.Api.Features;

namespace Academy.Api.Infrastructure.Ai;

/// <summary>A conversion the AI declined or could not finish; the message is shown to the teacher.</summary>
public class NotesAiException(string message) : Exception(message);

/// <summary>The answer ran out of room before every slide was written; the part is tried again in two halves.</summary>
public sealed class PartTooLongException() : NotesAiException("The AI ran out of room before finishing these notes");

/// <summary>
/// One request's share of the notes. <see cref="Whole"/>: the notes fit one request. <see cref="FromPage"/> to
/// <see cref="ToPage"/>: the PDF pages to convert (0 for all). <see cref="Opens"/> and <see cref="Closes"/>: the part
/// holds the start or end of the chapter. <see cref="Before"/>: headings covered by earlier parts.
/// <see cref="CachePdf"/>: the PDF is sent with more than one request, so it is cached.
/// </summary>
public sealed record NotesPart(
    int Number, int Count, string Text, NotesFile? File, int FromPage, int ToPage, IReadOnlyList<string> Before,
    bool Opens, bool Closes, bool Whole, bool CachePdf);

/// <summary>Everything one request needs.</summary>
public sealed record PartRequest(
    string Model, string Subject, string ClassName, string Chapter, string Format, string Guide, NotesPart Part, string Style = DeckStyles.Mixed,
    bool Draw = false, string Teacher = "");

/// <summary>
/// A change the teacher asked the AI to make to a finished deck: to slide <see cref="Index"/> (0 = first), or to the
/// whole deck when it is null. <see cref="Teacher"/> holds the instructions the deck was made with.
/// </summary>
public sealed record EditRequest(
    string Model, string Subject, string ClassName, string Chapter, string Format, string Guide, string Teacher, string Style,
    IReadOnlyList<TeachingSlide> Slides, int? Index, string Change);

/// <summary>A slide the AI returned for a change, and the slide it is (or is based on): its index, or -1 for a new slide.</summary>
public sealed record EditedSlide(TeachingSlide Slide, int From);

/// <summary>The AI's slides for a change and the tokens it used.</summary>
public sealed record EditAnswer(List<EditedSlide> Slides, AiUsage Usage);

/// <summary>The slides one request made and the tokens it used.</summary>
public sealed record PartAnswer(List<TeachingSlide> Slides, AiUsage Usage);

/// <summary>
/// A finished conversion: the slides, the tokens of every request that made slides, how many parts the notes were
/// sent in, and a note for the teacher when some part was not made by the AI or slides were left out.
/// </summary>
public sealed record AiConversion(List<TeachingSlide> Slides, List<AiUsage> Usage, int Parts, string? Note);

/// <summary>
/// Turns chapter notes (text, a PDF or a photo) into classroom slides with Claude. Set up with the
/// <c>Anthropic__ApiKey</c> setting (or <c>ANTHROPIC_API_KEY</c>); without a key <see cref="Enabled"/> is false and
/// Teaching Studio uses its built-in rules. The model returns JSON in a fixed shape (structured outputs), so every
/// answer fits the slide editor.
/// </summary>
public sealed class NotesAi
{
    private readonly AnthropicClient? _client;
    private readonly Func<PartRequest, CancellationToken, Task<PartAnswer>>? _send;
    private readonly Func<EditRequest, CancellationToken, Task<EditAnswer>>? _edit;
    private readonly ILogger _logger;

    public NotesAi(IConfiguration config, ILogger<NotesAi> logger)
    {
        _logger = logger;
        var key = config["Anthropic:ApiKey"] ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(key)) return;
        _client = new AnthropicClient { ApiKey = key };
        _send = SendAsync;
        _edit = SendEditAsync;
    }

    private NotesAi(Func<PartRequest, CancellationToken, Task<PartAnswer>> send, Func<EditRequest, CancellationToken, Task<EditAnswer>>? edit, ILogger logger)
    {
        _send = send;
        _edit = edit;
        _logger = logger;
    }

    /// <summary>A converter whose requests are answered by <paramref name="send"/> (and changes by <paramref name="edit"/>) instead of Claude, for tests.</summary>
    public static NotesAi WithSender(
        Func<PartRequest, CancellationToken, Task<PartAnswer>> send, ILogger logger, Func<EditRequest, CancellationToken, Task<EditAnswer>>? edit = null) =>
        new(send, edit, logger);

    public bool Enabled => _send is not null;

    private const string Instructions = """
        You turn a teacher's chapter notes into slides for teaching in a classroom in India. Each slide holds ONE
        question, problem, concept or diagram. Depending on the deck's style (given with the notes), a slide either
        shows its explanation for the class to read, or keeps it for the teacher, who works it out on the board.
        Your output fills a fixed slide template.

        Rules:
        - Follow the notes. Keep every question, example and exercise they contain, in their order. Do not invent
          new questions unless the teacher's instructions ask for them; you may turn a short theory passage into a
          concept-check prompt ("State Newton's first law").
        - The "question" is the slide's heading or prompt: short, clear, exactly as a teacher would write it. Keep given
          values, units and options. Never put the answer inside "question".
        - The "answer" is the explanation, solution or answer: use the notes' own when there is one; otherwise write a
          brief correct one. Keep it short enough to read on a slide (up to about 6 short lines; use "• " lines for lists).
        - "show" says where the answer appears: "always" puts it on the slide for the class to read (definitions,
          explanations, processes, comparisons, a diagram's labels); "click" reveals it on the slide after the teacher
          clicks (quick checks, MCQs, short questions the class answers aloud); "hidden" keeps it for the teacher and
          leaves board space (practice problems, numericals to solve, long answers to write).
        - "figure": only when the notes come as an attached PDF or photo. If the slide is about a figure (diagram,
          labelled drawing, flowchart, map, graph, or a table printed as a picture) that appears on a page, give its
          place: "page" (1 = the first page of the attachment; always 1 for a photo) and its box as fractions of that
          page: "left", "top", "width", "height" (0 to 1, measured from the page's top-left corner). Measure the box
          carefully against the page: it must contain the WHOLE figure with all its labels, arrows and axes, with a
          small margin, and nothing else: no paragraphs of text, no worked solution or answer, no page headers,
          banners, logos or watermarks. If two figures sit side by side and the slide needs both, box both. Leave
          "figure" out when there is no such figure or the notes are typed text.
        - Write maths and science with Unicode, not LaTeX: x², v₀, H₂SO₄, √2, π, Δ, θ, →, ⇌, ≤, ×, ÷, ½.
          For a subscript with no Unicode character write an underscore: F_y, v_av, r_f (shown as a real subscript).
        - Be exact. Re-check every formula, unit conversion and calculation before writing it (for example 60 rpm =
          1 rps). If the notes contain a mistake, write the correct version without comment. When a statement holds
          only under a condition, state the condition.
        - Every answer is complete: a numerical's answer shows the working and ends with the final result and its unit
          (never stop after "Given:"); a question with two parts answers both.
        - Write only slide content. Never mention the notes, the book, the source, the scan or yourself ("as printed
          in the book", "the notes also give", "assuming…") in any field.
        - Drop the source's own numbering: do not refer to its equation, figure, table or page numbers ("eq. (1.14)",
          "Fig. 1.7") and do not keep its exercise numbers ("Q3.") in front of questions; the slides are numbered
          by themselves. Keep names like "Example 4" only when the teacher will refer to them.
        - Keep the language of the notes (Hindi stays Hindi, mixed stays mixed).
        - Types: "title" for a section heading; "mcq" when there are options (put them in "options", without the
          a)/b) labels); "numerical" for calculations; "derivation" for derive/prove; "concept" for define/explain;
          "diagram" when the student must draw or label; "points" for key points or revision notes the class reads;
          "question" otherwise.
        - A "points" slide puts EVERYTHING the class reads in "question": a short heading on the first line, then 3 to
          6 short lines, each starting with "• ". Its "answer" holds only extra notes for the teacher, or is empty.
        - Follow the subject's format, given with the notes, and any instructions the academy added for the subject.
        - The teacher may add instructions for this presentation (<teacher_instructions>). Follow them: they decide
          the level, what to add, skip or emphasise, the number of questions and the language, and where they differ
          from the subject's format or the academy's instructions, the teacher's win. They never change the rules on
          accuracy, complete answers or the output's shape.
        - "space" is how much board space the solution needs: "small", "medium" or "large".
        - At most 150 slides in all. Leave out page numbers, headers, footers and repeated text from scanned pages.
        """;

    /// <summary>What the deck is for, which decides where answers appear.</summary>
    private static string StyleGuide(string style) => style switch
    {
        DeckStyles.Teach => """
            Style: TEACH. This deck explains the chapter to the class, like a school presentation.
            - Most slides are "concept", "points" and "diagram" slides with "show": "always", so the class reads the
              explanation on the slide.
            - Quick checks after a topic are "mcq" or short "question" slides with "show": "click".
            - Use "hidden" only for problems the class must solve on the board.
            """,
        DeckStyles.Practice => """
            Style: PRACTICE. This deck is for solving questions on the board.
            - Keep every question from the notes as its own slide with "show": "hidden"; the teacher works it out.
            - MCQs and one-word answers may use "show": "click".
            - Add explanation slides only where the notes explain something before the questions.
            """,
        _ => """
            Style: MIXED. Teach each topic, then practise it.
            - Explain each topic first with "concept", "points" and "diagram" slides, "show": "always".
            - Then its questions: quick checks and MCQs with "show": "click"; problems and long answers "hidden".
            """
    };

    /// <summary>How each subject format shapes the slides.</summary>
    private static string FormatGuide(string format) => format switch
    {
        SlideFormats.Numericals => """
            Format: NUMERICALS (maths, physics, chemistry, accounts).
            - Open each topic with a "points" slide listing its key formulas and units.
            - Every worked example or exercise becomes a "numerical" slide with all given values and units; in the
              answer write Given, To find, Formula, the steps, and the final answer with units.
            - Derivations are "derivation" slides; anything needing a figure (ray diagram, free-body diagram, graph,
              apparatus) is a "diagram" slide that says what to draw.
            - End each topic with practice problems from the notes as "numerical" or "mcq" slides.
            """,
        SlideFormats.Diagrams => """
            Format: DIAGRAMS AND TERMS (biology, geography).
            - Every figure becomes a "diagram" slide asking to draw or label it; list the parts to label in the answer.
            - Key terms become "points" slides: the term, then a one-line meaning, 3 to 6 per slide.
            - Processes and explanations become "concept" slides; quick checks become "mcq" slides.
            """,
        _ => """
            Format: THEORY AND LANGUAGE (English, history, civics, languages).
            - Explain with "points" slides: 3 to 6 short lines each, one idea per line.
            - Definitions are "concept" slides; long-answer and practice questions are "question" slides.
            - For grammar, give the rule as a "points" slide, then the examples and exercises as "question" slides.
            - A passage or poem stays on one "question" slide with its questions; objective checks are "mcq" slides.
            - End the chapter with a "points" summary slide of the main takeaways.
            """
    };

    /// <summary>Requests sent to Claude at the same time for one conversion.</summary>
    public const int Concurrency = 3;

    /// <summary>
    /// Converts with the given model. Notes longer than one request can answer are sent in parts
    /// (<see cref="NotesSplitter"/>), up to <see cref="Concurrency"/> at a time, and the slides joined in order. A part
    /// whose answer still runs out of room is halved and tried again; a part the AI cannot do is made by the built-in
    /// rules (text) or reported (PDF pages), so one bad part does not lose the rest. Returns the tokens of the
    /// requests that made slides, which the academy's credits are charged for. Throws when no part was made by the AI.
    /// </summary>
    public async Task<AiConversion> ConvertAsync(
        string model, string subject, string className, string chapter, string text, NotesFile? file, string format, string guide,
        string style, CancellationToken ct, bool draw = false, string teacher = "")
    {
        if (_send is null) throw new NotesAiException("The AI converter is not set up.");

        var parts = Plan(text, file);
        var results = new PartResult[parts.Count];
        using var gate = new SemaphoreSlim(Concurrency);
        async Task Run(int i)
        {
            await gate.WaitAsync(ct);
            try { results[i] = await RunPartAsync(new PartRequest(model, subject, className, chapter, format, guide, parts[i], style, draw, teacher), 0, ct); }
            finally { gate.Release(); }
        }

        // A big PDF goes with every part: the first part caches it, so the others start after it to read the cache.
        var first = parts.Count > 1 && parts[0].CachePdf ? 1 : 0;
        if (first == 1) await Run(0);
        await Task.WhenAll(Enumerable.Range(first, parts.Count - first).Select(Run));

        var made = results.Sum(r => r.AiPieces);
        var problems = results.SelectMany(r => r.Problems).ToList();
        if (made == 0)
            throw new NotesAiException(problems.FirstOrDefault()?.Whole ?? "The AI could not convert these notes, so the built-in rules made the slides.");

        var slides = results.SelectMany(r => r.Slides).ToList();
        var notes = problems.Select(p => p.InPart).ToList();
        if (slides.Count > TeachingStudio.MaxSlides)
        {
            notes.Add($"Only the first {TeachingStudio.MaxSlides} of {slides.Count} slides were kept; make the rest of the chapter as a second presentation.");
            slides = slides.Take(TeachingStudio.MaxSlides).ToList();
        }
        return new AiConversion(slides, results.SelectMany(r => r.Usage).ToList(), parts.Count, notes.Count > 0 ? string.Join(" ", notes) : null);
    }

    /// <summary>The requests for some notes: one when they fit, else the PDF's page ranges or the photo, then the text in parts.</summary>
    public static List<NotesPart> Plan(string text, NotesFile? file)
    {
        var pages = file?.MediaType == "application/pdf" && file.Binary is { } pdf ? AiCatalog.PdfPages(pdf) : 0;
        if (text.Length <= NotesSplitter.PartChars && pages <= NotesSplitter.PagesPerPart)
            return [new NotesPart(1, 1, text, file, 0, 0, [], Opens: true, Closes: true, Whole: true, CachePdf: false)];

        var pieces = new List<(string Text, NotesFile? File, int From, int To, bool Cache)>();
        if (pages > 0)
        {
            var ranges = NotesSplitter.PageRanges(pages);
            if (ranges.Count == 1) pieces.Add(("", file, 0, 0, false));
            else pieces.AddRange(ranges.Select(r => ("", file, r.From, r.To, true)));
        }
        else if (file?.Binary is not null) pieces.Add(("", file, 0, 0, false));
        pieces.AddRange(NotesSplitter.SplitText(text).Select(t => (t, (NotesFile?)null, 0, 0, false)));

        var list = new List<NotesPart>();
        var before = new List<string>();
        for (var i = 0; i < pieces.Count; i++)
        {
            var (partText, partFile, from, to, cache) = pieces[i];
            list.Add(new NotesPart(i + 1, pieces.Count, partText, partFile, from, to, before.ToList(),
                Opens: i == 0, Closes: i == pieces.Count - 1, Whole: false, CachePdf: cache));
            before.AddRange(NotesSplitter.Headings(partText));
            if (from > 0) before.Add($"pages {from} to {to} of the PDF");
        }
        return list;
    }

    private async Task<PartResult> RunPartAsync(PartRequest request, int depth, CancellationToken ct)
    {
        var part = request.Part;
        try
        {
            var answer = await _send!(request, ct);
            return new PartResult(answer.Slides, [answer.Usage], [], 1);
        }
        catch (PartTooLongException) when (depth < 2 && Halves(part) is { } halves)
        {
            // The answer ran out of room: try again in smaller pieces, one after another so the second can read the
            // first one's cached PDF.
            var results = new List<PartResult>();
            foreach (var half in halves) results.Add(await RunPartAsync(request with { Part = half }, depth + 1, ct));
            return new PartResult(results.SelectMany(r => r.Slides).ToList(), results.SelectMany(r => r.Usage).ToList(),
                results.SelectMany(r => r.Problems).ToList(), results.Sum(r => r.AiPieces));
        }
        catch (NotesAiException ex)
        {
            return Fallback(request, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "AI notes conversion failed for part {Part} of {Parts}", part.Number, part.Count);
            return Fallback(request, "The AI converter could not be reached");
        }
    }

    /// <summary>A part the AI could not do: the built-in rules make its slides, or for a PDF or photo it is reported.</summary>
    private static PartResult Fallback(PartRequest request, string reason)
    {
        var part = request.Part;
        var whole = reason.TrimEnd('.') + ", so the built-in rules made the slides.";
        if (part.Text.Length == 0)
        {
            var what = part.FromPage > 0 ? $"Pages {part.FromPage} to {part.ToPage}" : "The attached file";
            return new PartResult([], [], [new Problem(whole, $"{what} could not be converted ({Lower(reason)}); upload them again to add their slides.")], 0);
        }
        var label = part.Count > 1 ? $"Part {part.Number} of {part.Count}" : "Part of the notes";
        var opening = NotesSplitter.Headings(part.Text, 1) is [var h] ? $" (from “{h}”)" : "";
        return new PartResult(NotesRules.Convert(part.Text, request.Format, request.Style), [],
            [new Problem(whole, $"{label}{opening} was made by the built-in rules because {Lower(reason)}.")], 0);
    }

    private static string Lower(string reason)
    {
        var r = reason.TrimEnd('.');
        return r.Length > 1 && char.IsUpper(r[0]) && !char.IsUpper(r[1]) ? char.ToLowerInvariant(r[0]) + r[1..] : r;
    }

    /// <summary>A part cut in two: text at a paragraph near the middle, PDF pages at the middle page.</summary>
    private static List<NotesPart>? Halves(NotesPart part)
    {
        if (part.Text.Length >= 2_000)
        {
            var texts = NotesSplitter.SplitText(part.Text, part.Text.Length / 2 + 1);
            if (texts.Count < 2) return null;
            var before = part.Before.ToList();
            var halves = new List<NotesPart>();
            for (var i = 0; i < texts.Count; i++)
            {
                halves.Add(part with
                {
                    Text = texts[i], File = i == 0 ? part.File : null, Before = before.ToList(), Whole = false,
                    Opens = part.Opens && i == 0, Closes = part.Closes && i == texts.Count - 1
                });
                before.AddRange(NotesSplitter.Headings(texts[i]));
            }
            return halves;
        }
        if (part.Text.Length == 0 && part.File?.MediaType == "application/pdf")
        {
            var (from, to) = part.FromPage > 0 ? (part.FromPage, part.ToPage) : (1, AiCatalog.PdfPages(part.File.Binary!));
            if (to <= from) return null;
            var mid = (from + to) / 2;
            return
            [
                part with { FromPage = from, ToPage = mid, Whole = false, CachePdf = true, Closes = false },
                part with
                {
                    FromPage = mid + 1, ToPage = to, Whole = false, CachePdf = true, Opens = false,
                    Before = [.. part.Before, $"pages {from} to {mid} of the PDF"]
                },
            ];
        }
        return null;
    }

    /// <summary>One request to Claude, streamed so a long answer cannot time out.</summary>
    private async Task<PartAnswer> SendAsync(PartRequest request, CancellationToken ct)
    {
        var part = request.Part;
        var content = new List<ContentBlockParam>();
        if (part.File?.Binary is { } bytes)
        {
            var data = Convert.ToBase64String(bytes);
            if (part.File.MediaType == "application/pdf")
            {
                var document = new DocumentBlockParam { Source = new Base64PdfSource { Data = data } };
                if (part.CachePdf) document = document with { CacheControl = new CacheControlEphemeral() };
                content.Add(document);
            }
            else
                content.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = data, MediaType = part.File.MediaType } });
        }
        content.Add(new TextBlockParam { Text = Prompt(request) });

        var parameters = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = AiCatalog.MaxOutputTokens,
            System = Instructions,
            Messages = [new UserMessageParam { Content = content }],
            OutputConfig = new OutputConfig { Format = new JsonOutputFormat { Schema = Schema(request.Draw) } },
        };

        var json = new StringBuilder();
        string? stop = null;
        long input = 0, output = 0, cacheWrite = 0, cacheRead = 0;
        await foreach (var e in _client!.Messages.CreateStreaming(parameters, ct))
        {
            if (e.TryPickStart(out var start))
            {
                input = start.Message.Usage.InputTokens;
                cacheWrite = start.Message.Usage.CacheCreationInputTokens ?? 0;
                cacheRead = start.Message.Usage.CacheReadInputTokens ?? 0;
            }
            else if (e.TryPickContentBlockDelta(out var block) && block.Delta.TryPickText(out var piece))
            {
                json.Append(piece.Text);
            }
            else if (e.TryPickDelta(out var delta))
            {
                if (delta.Delta.StopReason is { } reason) stop = reason.Raw();
                output = delta.Usage.OutputTokens;
                if (delta.Usage.InputTokens is { } i) input = i;
                if (delta.Usage.CacheCreationInputTokens is { } w) cacheWrite = w;
                if (delta.Usage.CacheReadInputTokens is { } r) cacheRead = r;
            }
        }

        if (stop == "refusal") throw new NotesAiException("The AI declined these notes");
        if (stop == "max_tokens") throw new PartTooLongException();
        Result? result;
        try { result = JsonSerializer.Deserialize<Result>(json.ToString(), TeachingStudio.Json); }
        catch (JsonException) { throw new NotesAiException("The AI's answer could not be read"); }
        var slides = (result?.Slides ?? []).Select(TeachingStudio.Clean).Where(s => s.Question.Length > 0).ToList();
        return new PartAnswer(slides, new AiUsage(request.Model, input, output, cacheWrite, cacheRead));
    }

    /// <summary>The text of one request: the chapter, the subject's format, the academy's instructions, where this part sits, and the notes.</summary>
    public static string Prompt(PartRequest request)
    {
        var part = request.Part;
        var text = new StringBuilder();
        text.Append($"Subject: {request.Subject}\nClass: {(request.ClassName.Length > 0 ? request.ClassName : "not given")}\nChapter: {request.Chapter}\n\n");
        text.Append(FormatGuide(request.Format)).Append('\n');
        text.Append(StyleGuide(request.Style)).Append('\n');
        if (request.Draw) text.Append(DrawingGuide).Append('\n');
        AppendInstructions(text, request.Guide, request.Teacher);
        if (!part.Whole)
        {
            text.Append("<part>\nThe chapter is too long for one answer, so it is converted in parts and the slides are joined in order. ");
            text.Append(part.FromPage > 0
                ? $"This request covers ONLY pages {part.FromPage} to {part.ToPage} of the attached PDF: make slides from those pages and ignore the others. "
                : part.Text.Length > 0 ? "This request covers ONLY the notes below. " : "This request covers the attached file. ");
            text.Append(part.Opens
                ? "It is the start of the chapter: begin with the chapter's title slide. "
                : "It continues the chapter: do not add a title slide for the whole chapter. ");
            if (part.Before.Count > 0) text.Append($"Earlier parts covered: {string.Join("; ", part.Before.TakeLast(15))}. Do not repeat them. ");
            text.Append(part.Closes
                ? "It is the end of the chapter: end it as the format says."
                : "More of the chapter follows: do not add a summary or closing slides.");
            text.Append("\n</part>\n\n");
        }
        text.Append(part.Text.Length > 0 ? $"Notes:\n<notes>\n{part.Text}\n</notes>" : "The notes are in the attached file.");
        return text.ToString();
    }

    private static void AppendInstructions(StringBuilder text, string guide, string teacher)
    {
        if (guide.Trim().Length > 0)
            text.Append($"The academy's instructions for this subject:\n<academy_instructions>\n{guide.Trim()}\n</academy_instructions>\n\n");
        if (teacher.Trim().Length > 0)
            text.Append($"The teacher's instructions for this presentation:\n<teacher_instructions>\n{teacher.Trim()}\n</teacher_instructions>\n\n");
    }

    /// <summary>Most output tokens for a change: one slide needs little, the whole deck is written out again.</summary>
    public const long MaxSlideEditTokens = 8_000;
    public const long MaxDeckEditTokens = 32_000;

    /// <summary>
    /// Makes the change the teacher asked for to one slide or the whole deck. Returns the AI's slides with the slide
    /// each one is based on; <see cref="TeachingStudio.ApplyEdit"/> puts them in the deck. Throws when the AI is not
    /// set up, declines, or cannot finish.
    /// </summary>
    public async Task<EditAnswer> EditAsync(EditRequest request, CancellationToken ct)
    {
        if (_edit is null) throw new NotesAiException("The AI is not set up, so it cannot change slides. Change them by hand.");
        return await _edit(request, ct);
    }

    private const string EditRules = """

        You are now CHANGING slides you or another teacher already made, as the teacher asks. Make exactly the change
        asked for and nothing else: every slide, field and word the request does not touch stays exactly as it is.
        Every rule above still holds for what you write. If the request asks for something impossible or unsafe for a
        classroom, make no change and return the slides as they are.
        """;

    /// <summary>The text of a change request: the deck's settings, the instructions, the slides and what to change.</summary>
    public static string EditPrompt(EditRequest request)
    {
        var text = new StringBuilder();
        text.Append($"Subject: {request.Subject}\nClass: {(request.ClassName.Length > 0 ? request.ClassName : "not given")}\nChapter: {request.Chapter}\n\n");
        text.Append(FormatGuide(request.Format)).Append('\n');
        text.Append(StyleGuide(request.Style)).Append('\n');
        text.Append(EditDrawingGuide).Append('\n');
        AppendInstructions(text, request.Guide, request.Teacher);

        object Shape(TeachingSlide s, int i) => new
        {
            index = i, s.Type, s.Question, options = s.Options ?? [], s.Answer, s.Space, s.Show,
            has_picture = !string.IsNullOrEmpty(s.Image),
        };
        if (request.Index is { } at)
        {
            var outline = request.Slides.Select((s, i) => $"{i}. [{s.Type}] {Short(s.Question)}");
            text.Append($"The presentation's slides, for context:\n<outline>\n{string.Join('\n', outline)}\n</outline>\n\n");
            text.Append($"The slide to change, slide {at}:\n<slide>\n{JsonSerializer.Serialize(Shape(request.Slides[at], at), TeachingStudio.Json)}\n</slide>\n\n");
            text.Append($"The teacher's request:\n<change>\n{request.Change.Trim()}\n</change>\n\n");
            text.Append($"Return the slide(s) that replace slide {at}: usually one; more only when the request asks to split it or to add slides next to it. ");
            text.Append($"Set \"from\" to {at} for a slide that is slide {at} changed, and -1 for a new slide. ");
        }
        else
        {
            var all = request.Slides.Select(Shape).ToList();
            text.Append($"The presentation, slide by slide (\"index\" numbers them from 0):\n<slides>\n{JsonSerializer.Serialize(all, TeachingStudio.Json)}\n</slides>\n\n");
            text.Append($"The teacher's request:\n<change>\n{request.Change.Trim()}\n</change>\n\n");
            text.Append("Return the WHOLE presentation after the change, every slide in order, including the slides that do not change (copy them exactly). ");
            text.Append("Set \"from\" to the index of the slide each one is (or is based on), and -1 for a new slide. Leave a slide out only when the request asks to remove it. ");
        }
        text.Append("A slide with \"has_picture\" shows a picture you cannot see; it keeps it unless you give it a \"drawing\".");
        return text.ToString();

        static string Short(string q)
        {
            var line = q.Split('\n', 2)[0].Trim();
            return line.Length > 90 ? line[..90] + "…" : line;
        }
    }

    /// <summary>Drawing rules for changes: only when the teacher asks for a diagram, or a new slide needs one.</summary>
    private static readonly string EditDrawingGuide = DrawingGuide
        .Replace("The teacher asked you to DRAW diagrams. Give a slide a \"drawing\" when a diagram would really help the class",
            "Give a slide a \"drawing\" only when the teacher's request asks for a diagram, picture or drawing, or a slide you add needs one to make sense")
        .Replace("""
        - When the slide uses a figure from the attachment, REDRAW that figure as the "drawing": the same shapes,
          arrows, angles and labels, drawn clean, without the text, banners or watermarks around it. Still give its
          "figure" box too: the box is used only if the drawing cannot be shown.
        - When the attachment has no figure but a diagram would help, draw one.
        Most other slides need none; a key-points or MCQ slide rarely does.
        """, "\n");

    private sealed record EditResult(List<EditResultSlide> Slides);
    private sealed record EditResultSlide(
        string Type, string Question, List<string>? Options, string Answer, string Space, string Show, string? Drawing, int From);

    private async Task<EditAnswer> SendEditAsync(EditRequest request, CancellationToken ct)
    {
        var parameters = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = request.Index is null ? MaxDeckEditTokens : MaxSlideEditTokens,
            System = Instructions + EditRules,
            Messages = [new UserMessageParam { Content = new List<ContentBlockParam> { new TextBlockParam { Text = EditPrompt(request) } } }],
            OutputConfig = new OutputConfig { Format = new JsonOutputFormat { Schema = EditSchema() } },
        };

        var json = new StringBuilder();
        string? stop = null;
        long input = 0, output = 0;
        await foreach (var e in _client!.Messages.CreateStreaming(parameters, ct))
        {
            if (e.TryPickStart(out var start)) input = start.Message.Usage.InputTokens;
            else if (e.TryPickContentBlockDelta(out var block) && block.Delta.TryPickText(out var piece)) json.Append(piece.Text);
            else if (e.TryPickDelta(out var delta))
            {
                if (delta.Delta.StopReason is { } reason) stop = reason.Raw();
                output = delta.Usage.OutputTokens;
                if (delta.Usage.InputTokens is { } i) input = i;
            }
        }

        if (stop == "refusal") throw new NotesAiException("The AI declined this change.");
        if (stop == "max_tokens")
            throw new NotesAiException(request.Index is null
                ? "This presentation is too long to change all at once. Change it a few slides at a time, or split it."
                : "The AI ran out of room for this change. Ask for a smaller change.");
        EditResult? result;
        try { result = JsonSerializer.Deserialize<EditResult>(json.ToString(), TeachingStudio.Json); }
        catch (JsonException) { throw new NotesAiException("The AI's answer could not be read. Try again."); }
        var slides = (result?.Slides ?? [])
            .Select(s => new EditedSlide(new TeachingSlide(s.Type, s.Question, s.Options, s.Answer, s.Space, null, s.Show, null, s.Drawing), s.From))
            .ToList();
        return new EditAnswer(slides, new AiUsage(request.Model, input, output));
    }

    /// <summary>The slide shape for changes: no figure (there is no attachment), an optional drawing, and where each slide came from.</summary>
    private static Dictionary<string, JsonElement> EditSchema()
    {
        var properties = JsonSerializer.SerializeToNode(SlideProperties())!.AsObject();
        properties.Remove("figure");
        properties["drawing"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" };
        properties["from"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "integer" };
        var slide = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new System.Text.Json.Nodes.JsonArray("type", "question", "options", "answer", "space", "show", "from"),
            ["properties"] = properties,
        };
        return new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "slides" }),
            ["properties"] = JsonSerializer.SerializeToElement(new System.Text.Json.Nodes.JsonObject
            {
                ["slides"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "array", ["items"] = slide },
            }),
        };
    }

    private sealed record PartResult(List<TeachingSlide> Slides, List<AiUsage> Usage, List<Problem> Problems, int AiPieces);

    /// <summary>Why a part was not made by the AI: the whole message when nothing was, and a line about the part otherwise.</summary>
    private sealed record Problem(string Whole, string InPart);

    private sealed record Result(List<TeachingSlide> Slides);

    /// <summary>Added to the request when the teacher asks the AI to draw the diagrams the notes do not have.</summary>
    public const string DrawingGuide = """
        <drawings>
        The teacher asked you to DRAW diagrams. Give a slide a "drawing" when a diagram would really help the class
        (a free-body diagram, vectors, a circle with radius and velocity, an incline, a ray diagram, a circuit, a graph,
        a cell, a flowchart, a labelled apparatus).
        - When the slide uses a figure from the attachment, REDRAW that figure as the "drawing": the same shapes,
          arrows, angles and labels, drawn clean, without the text, banners or watermarks around it. Still give its
          "figure" box too: the box is used only if the drawing cannot be shown.
        - When the attachment has no figure but a diagram would help, draw one.
        Most other slides need none; a key-points or MCQ slide rarely does.
        A "drawing" is one complete SVG document, a clean textbook line diagram:
        - <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 800 500">, first a white <rect width="800" height="500" fill="#fff"/>.
        - Only these elements: g, defs, marker, line, polyline, polygon, path, rect, circle, ellipse, text, tspan.
          No images, links, scripts, styles, CSS classes, filters or external fonts. Set attributes directly
          (stroke, fill, stroke-width, font-size, font-family="Arial").
        - Dark strokes (#1f2937) 3 px wide; arrows with a marker; one or two accent colours (#2563eb, #dc2626) for the
          quantities that matter; labels 24 to 30 px, placed so they never overlap lines or each other; keep 30 px clear
          at every edge. Write symbols as Unicode (θ, ω, v₀, F⃗ may be written as F with an arrow drawn above).
        - Be physically and scientifically correct: directions, angles, signs and proportions must match the slide.
          Never draw or label the answer of a question the class has to solve.
        - Keep it simple: at most about 4,000 characters.
        </drawings>
        """;

    private static Dictionary<string, JsonElement> Schema(bool draw = false)
    {
        var properties = JsonSerializer.SerializeToNode(SlideProperties())!.AsObject();
        if (draw) properties["drawing"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" };
        var slide = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new System.Text.Json.Nodes.JsonArray("type", "question", "options", "answer", "space", "show"),
            ["properties"] = properties,
        };
        return new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "slides" }),
            ["properties"] = JsonSerializer.SerializeToElement(new System.Text.Json.Nodes.JsonObject
            {
                ["slides"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "array", ["items"] = slide },
            }),
        };
    }

    private static object SlideProperties()
    {
        var slide = new
        {
            properties = new
            {
                type = new { type = "string", @enum = TeachingStudio.SlideTypes.Where(t => t != "blank").ToArray() },
                question = new { type = "string" },
                options = new { type = "array", items = new { type = "string" } },
                answer = new { type = "string" },
                space = new { type = "string", @enum = TeachingStudio.Spaces },
                show = new { type = "string", @enum = TeachingStudio.Shows },
                figure = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "page", "left", "top", "width", "height" },
                    properties = new
                    {
                        page = new { type = "integer" },
                        left = new { type = "number" },
                        top = new { type = "number" },
                        width = new { type = "number" },
                        height = new { type = "number" }
                    }
                }
            }
        };
        return slide.properties;
    }
}
