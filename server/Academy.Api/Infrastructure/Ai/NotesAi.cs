using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;
using Academy.Api.Features;

namespace Academy.Api.Infrastructure.Ai;

/// <summary>A conversion the AI declined or could not finish; the message is shown to the teacher.</summary>
public sealed class NotesAiException(string message) : Exception(message);

/// <summary>
/// Turns chapter notes (text, a PDF or a photo) into classroom slides with Claude. Set up with the
/// <c>Anthropic__ApiKey</c> setting (or <c>ANTHROPIC_API_KEY</c>); without a key <see cref="Enabled"/> is false and
/// Teaching Studio uses its built-in rules. The model returns JSON in a fixed shape (structured outputs), so every
/// answer fits the slide editor.
/// </summary>
public sealed class NotesAi
{
    private readonly AnthropicClient? _client;

    public NotesAi(IConfiguration config)
    {
        var key = config["Anthropic:ApiKey"] ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (!string.IsNullOrWhiteSpace(key)) _client = new AnthropicClient { ApiKey = key };
    }

    public bool Enabled => _client is not null;

    private const string Instructions = """
        You turn a teacher's chapter notes into slides for teaching in a classroom, in the style used by Indian
        coaching institutes: each slide shows ONE question, problem or concept prompt, and the teacher solves or
        explains it on the board by hand. Your output fills a fixed slide template.

        Rules:
        - Follow the notes. Keep every question, example and exercise they contain, in their order. Do not invent
          new questions; you may turn a short theory passage into a concept-check prompt ("State Newton's first law").
        - The "question" is what appears on the slide: short, clear, exactly as a teacher would write it. Keep given
          values, units and options. Do not put the answer or solution on the slide.
        - The "answer" is private to the teacher (presenter notes): the final answer, key steps or the point to make.
          Use the notes' own answer or solution when there is one; otherwise write a brief correct answer.
        - Write maths and science with Unicode, not LaTeX: x², v₀, H₂SO₄, √2, π, Δ, θ, →, ⇌, ≤, ×, ÷, ½.
        - Keep the language of the notes (Hindi stays Hindi, mixed stays mixed).
        - Types: "title" for a section heading; "mcq" when there are options (put them in "options", without the
          a)/b) labels); "numerical" for calculations; "derivation" for derive/prove; "concept" for define/explain;
          "diagram" when the student must draw or label; "question" otherwise.
        - "space" is how much board space the solution needs: "small", "medium" or "large".
        - At most 150 slides. Leave out page numbers, headers, footers and repeated text from scanned pages.
        """;

    /// <summary>Converts with the given model; also returns the tokens used, which the academy's credits are charged for.</summary>
    public async Task<(List<TeachingSlide> Slides, AiUsage Usage)> ConvertAsync(
        string model, string subject, string className, string chapter, string text, NotesFile? file, CancellationToken ct)
    {
        if (_client is null) throw new NotesAiException("The AI converter is not set up.");

        var content = new List<ContentBlockParam>();
        if (file?.Binary is { } bytes)
        {
            var data = Convert.ToBase64String(bytes);
            if (file.MediaType == "application/pdf")
                content.Add(new DocumentBlockParam { Source = new Base64PdfSource { Data = data } });
            else
                content.Add(new ImageBlockParam { Source = new Base64ImageSource { Data = data, MediaType = file.MediaType } });
        }
        content.Add(new TextBlockParam
        {
            Text = $"Subject: {subject}\nClass: {(className.Length > 0 ? className : "not given")}\nChapter: {chapter}\n\n"
                   + (text.Length > 0 ? $"Notes:\n<notes>\n{text}\n</notes>" : "The notes are in the attached file.")
        });

        var response = await _client.Messages.Create(new MessageCreateParams
        {
            Model = model,
            MaxTokens = AiCatalog.MaxOutputTokens,
            System = Instructions,
            Messages = [new UserMessageParam { Content = content }],
            OutputConfig = new OutputConfig { Format = new JsonOutputFormat { Schema = Schema() } },
        }, ct);

        if (response.StopReason == "refusal")
            throw new NotesAiException("The AI declined these notes, so the built-in rules made the slides.");
        if (response.StopReason == "max_tokens")
            throw new NotesAiException("These notes are too long to convert in one go. Split the chapter into two parts.");

        var json = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));
        Result? result;
        try { result = JsonSerializer.Deserialize<Result>(json, TeachingStudio.Json); }
        catch (JsonException) { throw new NotesAiException("The AI's answer could not be read, so the built-in rules made the slides."); }
        var slides = (result?.Slides ?? []).Select(TeachingStudio.Clean).Where(s => s.Question.Length > 0).Take(TeachingStudio.MaxSlides).ToList();
        return (slides, new AiUsage(model, response.Usage.InputTokens, response.Usage.OutputTokens));
    }

    private sealed record Result(List<TeachingSlide> Slides);

    private static Dictionary<string, JsonElement> Schema()
    {
        var slide = new
        {
            type = "object",
            additionalProperties = false,
            required = new[] { "type", "question", "options", "answer", "space" },
            properties = new
            {
                type = new { type = "string", @enum = TeachingStudio.SlideTypes.Where(t => t != "blank").ToArray() },
                question = new { type = "string" },
                options = new { type = "array", items = new { type = "string" } },
                answer = new { type = "string" },
                space = new { type = "string", @enum = TeachingStudio.Spaces }
            }
        };
        return new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "slides" }),
            ["properties"] = JsonSerializer.SerializeToElement(new { slides = new { type = "array", items = slide } }),
        };
    }
}
