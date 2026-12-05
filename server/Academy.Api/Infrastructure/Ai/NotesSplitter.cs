using System.Text;
using System.Text.RegularExpressions;

namespace Academy.Api.Infrastructure.Ai;

/// <summary>
/// Cuts long notes into parts the AI can convert one request at a time, so no single answer runs past the output
/// limit. Text is cut between paragraphs, preferably just before a heading, and never inside a sentence unless one
/// sentence is longer than a whole part. A PDF is cut into page ranges.
/// </summary>
public static partial class NotesSplitter
{
    /// <summary>Characters of notes per request: about 5,000 tokens in, which leaves the answer room for every question and its working.</summary>
    public const int PartChars = 15_000;

    /// <summary>PDF pages per request.</summary>
    public const int PagesPerPart = 15;

    public static int TextParts(int chars) => chars <= 0 ? 0 : (int)Math.Ceiling(chars / (double)PartChars);

    public static int PdfParts(int pages) => pages <= 0 ? 0 : (int)Math.Ceiling(pages / (double)PagesPerPart);

    /// <summary>The notes in parts of at most <paramref name="max"/> characters, in order, with nothing left out.</summary>
    public static List<string> SplitText(string text, int max = PartChars)
    {
        text = text.Replace("\r\n", "\n").Trim();
        if (text.Length == 0) return [];
        if (text.Length <= max) return [text];

        var blocks = Blank().Split(text).Select(b => b.Trim()).Where(b => b.Length > 0)
            .SelectMany(b => b.Length <= max ? [b] : Pieces(b, max));
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var block in blocks)
        {
            var size = current.Length + (current.Length > 0 ? 2 : 0) + block.Length;
            // A new part when this one is full, or early (once it is over half full) so a new topic starts a part.
            if (current.Length > 0 && (size > max || (current.Length >= max * 0.6 && IsHeading(block))))
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append("\n\n");
            current.Append(block);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    /// <summary>Page ranges (1-based, inclusive) of <see cref="PagesPerPart"/> pages each.</summary>
    public static List<(int From, int To)> PageRanges(int pages, int perPart = PagesPerPart)
    {
        var ranges = new List<(int, int)>();
        for (var from = 1; from <= pages; from += perPart) ranges.Add((from, Math.Min(pages, from + perPart - 1)));
        return ranges;
    }

    /// <summary>The headings in some notes, to tell a later part what the earlier parts covered.</summary>
    public static List<string> Headings(string text, int max = 12) =>
        Blank().Split(text.Replace("\r\n", "\n")).Select(b => b.Trim()).Where(IsHeading)
            .Select(b => b.Split('\n')[0].Trim().TrimStart('#', ' ').TrimEnd(':'))
            .Where(h => h.Length > 0).Distinct().Take(max).ToList();

    /// <summary>A block that opens with a heading: "# Optics", "Chapter 3", "2.1 Refraction", "LAWS OF MOTION", or a short title line over its text.</summary>
    internal static bool IsHeading(string block)
    {
        var first = block.Split('\n')[0].Trim();
        if (first.Length is 0 or > 80) return false;
        if (MarkedHeading().IsMatch(first)) return true;
        // Otherwise a short line that is not a sentence or a question: "2.1 Refraction", "LAWS OF MOTION", "Valves".
        var titleLike = !".,;?!".Contains(first[^1]) && first.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 8;
        if (!titleLike) return false;
        var letters = first.Where(char.IsLetter).ToArray();
        if (letters.Length >= 4 && letters.All(char.IsUpper)) return true;
        if (NumberedTitle().IsMatch(first)) return true;
        return block.Contains('\n') && char.IsUpper(first[0]);
    }

    /// <summary>A paragraph longer than a part: cut between lines, then between sentences, then between words.</summary>
    private static IEnumerable<string> Pieces(string block, int max)
    {
        var units = block.Split('\n')
            .SelectMany(line => line.Length <= max ? [line] : SentenceEnd().Split(line))
            .SelectMany(unit => unit.Length <= max ? [unit] : Words(unit, max));
        var current = new StringBuilder();
        foreach (var unit in units)
        {
            if (current.Length > 0 && current.Length + 1 + unit.Length > max)
            {
                yield return current.ToString().Trim();
                current.Clear();
            }
            if (current.Length > 0) current.Append('\n');
            current.Append(unit);
        }
        if (current.Length > 0) yield return current.ToString().Trim();
    }

    private static IEnumerable<string> Words(string text, int max)
    {
        while (text.Length > max)
        {
            var cut = text.LastIndexOf(' ', max - 1);
            if (cut <= max / 2) cut = max;
            yield return text[..cut];
            text = text[cut..].TrimStart();
        }
        if (text.Length > 0) yield return text;
    }

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex Blank();

    [GeneratedRegex(@"(?<=[.!?।])\s+")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"^(#{1,6}\s|(?i:chapter|unit|topic|section|lesson|part|exercise)\s+[\dIVXivx]+\b)")]
    private static partial Regex MarkedHeading();

    [GeneratedRegex(@"^\d+(\.\d+)*[.)]?\s+\p{Lu}")]
    private static partial Regex NumberedTitle();
}
