using System.Globalization;
using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>One slide, or whatever a chapter shows, with what was said to it.</summary>
/// <param name="Title">The chapter; null for what comes before the first one, or when there are none.</param>
/// <param name="At">When it begins in the finished video.</param>
/// <param name="PictureAt">The moment of the take that shows it best.</param>
/// <param name="Paragraphs">What was said and not cut.</param>
public sealed record HandoutSection(string? Title, double At, double PictureAt, IReadOnlyList<string> Paragraphs);

/// <summary>
/// A lecture to read: every slide with the words that belong to it, as one web page with the pictures
/// inside, so it can be uploaded, sent or printed as it is.
/// </summary>
public static class Handout
{
    /// <summary>Points appear one by one; shortly before the slide goes, all of them are there.</summary>
    private const double BeforeItGoes = 1.5;

    /// <summary>A scrap between two cuts is no good moment for a picture.</summary>
    private const double Scrap = 1;

    private const double PauseForParagraph = 2;
    private const int LongParagraph = 500;

    private static readonly HashSet<string> RightToLeft = new(StringComparer.OrdinalIgnoreCase) { "ar", "fa", "he", "ps", "sd", "ur", "yi" };

    /// <summary>Divides a take at its chapters. What was cut is in neither the text nor the pictures. Pure function.</summary>
    public static IReadOnlyList<HandoutSection> Sections(
        Transcript? transcript, IReadOnlyList<RenderSegment> segments, IReadOnlyList<(double At, string Title)> chapters)
    {
        var starts = chapters.OrderBy(c => c.At).Select(c => (c.At, Title: (string?)c.Title)).ToList();
        if (starts.Count == 0 || starts[0].At > 0)
        {
            starts.Insert(0, (0, null));
        }

        var spoken = transcript is null ? [] : Kept(transcript, segments).ToList();
        var sections = new List<HandoutSection>();
        for (var i = 0; i < starts.Count; i++)
        {
            var (from, title) = starts[i];
            var until = i + 1 < starts.Count ? starts[i + 1].At : double.MaxValue;
            if (PictureMoment(segments, from, until) is { } moment)
            {
                sections.Add(new HandoutSection(title, TimelineCompiler.MapToOutputTime(segments, from), moment,
                    Paragraphs(spoken.Where(s => s.Middle >= from && s.Middle < until))));
            }
        }

        return sections;
    }

    private readonly record struct Spoken(double Start, double End, string Text)
    {
        /// <summary>People start to speak before the slide is there, or the other way around; most of the sentence decides.</summary>
        public double Middle => (Start + End) / 2;
    }

    private static IEnumerable<Spoken> Kept(Transcript transcript, IReadOnlyList<RenderSegment> segments)
    {
        foreach (var sentence in Sentences.Split(transcript))
        {
            var words = sentence.Words.Where(w => segments.Any(s => Middle(w) >= s.SourceStart && Middle(w) < s.SourceEnd)).ToList();
            if (words.Count > 0)
            {
                var text = Writing.Join(words.Select(w => w.Text));
                yield return new Spoken(words[0].Start, words[^1].End,
                    words[0] == sentence.Words[0] ? text : char.ToUpperInvariant(text[0]) + text[1..]); // "Um, and" became "and"
            }
        }

        static double Middle(TranscriptWord word) => (word.Start + word.End) / 2;
    }

    private static IReadOnlyList<string> Paragraphs(IEnumerable<Spoken> sentences)
    {
        var paragraphs = new List<List<string>>();
        var (end, length) = (0.0, 0);
        foreach (var sentence in sentences)
        {
            if (paragraphs.Count == 0 || sentence.Start - end > PauseForParagraph || length > LongParagraph)
            {
                paragraphs.Add([]);
                length = 0;
            }

            paragraphs[^1].Add(sentence.Text);
            length += Writing.Width(sentence.Text);
            end = sentence.End;
        }

        return [.. paragraphs.Select(Writing.Join)];
    }

    /// <summary>Null when nothing of this part is left in the video.</summary>
    private static double? PictureMoment(IReadOnlyList<RenderSegment> segments, double from, double until)
    {
        var left = segments
            .Select(s => (Start: Math.Max(s.SourceStart, from), End: Math.Min(s.SourceEnd, until)))
            .Where(s => s.End - s.Start > 0.05)
            .ToList();
        if (left.Count == 0)
        {
            return null;
        }

        var (start, end) = left.Any(s => s.End - s.Start >= Scrap) ? left.Last(s => s.End - s.Start >= Scrap) : left.MaxBy(s => s.End - s.Start);
        return Math.Round(Math.Max((start + end) / 2, end - BeforeItGoes), 3);
    }

    /// <summary>The page. It loads nothing from anywhere, and can neither run a script nor call home.</summary>
    /// <param name="pictures">A JPEG for each section, or null where there is none.</param>
    public static string ToHtml(string title, string? language, IReadOnlyList<HandoutSection> sections, IReadOnlyList<byte[]?> pictures)
    {
        var page = new StringBuilder("<!DOCTYPE html>\n");
        var known = language is { Length: > 0 } && language.All(c => char.IsAsciiLetter(c) || c == '-') && language != "auto" ? language : null;
        page.Append("<html").Append(known is null ? "" : $" lang=\"{known}\"");
        page.Append(known is not null && RightToLeft.Contains(known.Split('-')[0]) ? " dir=\"rtl\"" : "").Append(">\n<head>\n<meta charset=\"utf-8\">\n");
        page.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\">\n");
        page.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        page.Append("<title>").Append(Escape(title)).Append("</title>\n<style>").Append(Style).Append("</style>\n</head>\n<body>\n<main>\n");
        page.Append("<h1>").Append(Escape(title)).Append("</h1>\n");

        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            page.Append("<section>\n");
            if (pictures[i] is { } picture)
            {
                page.Append("<img alt=\"").Append(Escape(section.Title ?? title)).Append("\" src=\"data:image/jpeg;base64,")
                    .Append(Convert.ToBase64String(picture)).Append("\">\n");
            }

            if (section.Title is not null)
            {
                page.Append("<h2>").Append(Escape(section.Title)).Append(" <time>").Append(Clock(section.At)).Append("</time></h2>\n");
            }

            foreach (var paragraph in section.Paragraphs)
            {
                page.Append("<p>").Append(Escape(paragraph)).Append("</p>\n");
            }

            page.Append("</section>\n");
        }

        return page.Append("</main>\n</body>\n</html>\n").ToString();
    }

    private const string Style = """

        :root { color-scheme: light dark; --text: #1d1d1f; --quiet: #6e6e73; --back: #fff; --line: #d2d2d7; }
        @media (prefers-color-scheme: dark) { :root { --text: #f5f5f7; --quiet: #a1a1a6; --back: #1c1c1e; --line: #3a3a3c; } }
        body { margin: 0; background: var(--back); color: var(--text); font: 1.0625rem/1.6 -apple-system, "Segoe UI", system-ui, sans-serif; }
        main { max-width: 46rem; margin: 0 auto; padding: 3.5rem 1.25rem; }
        h1 { font-size: 2.25rem; line-height: 1.2; margin: 0 0 2.5rem; }
        h2 { font-size: 1.375rem; line-height: 1.3; margin: 1.25rem 0 .5rem; }
        time { font-size: .875rem; font-weight: 400; color: var(--quiet); margin-inline-start: .375rem; font-variant-numeric: tabular-nums; }
        section { margin: 0 0 3.5rem; }
        img { display: block; width: 100%; height: auto; border-radius: .75rem; box-shadow: 0 0 0 1px var(--line); }
        p { margin: .75rem 0 0; }
        img + p { margin-top: 1.25rem; }
        @page { margin: 18mm; }
        @media print {
          :root { --text: #000; --quiet: #555; --back: #fff; --line: #ccc; }
          body { font-size: 10.5pt; }
          main { max-width: none; padding: 0; }
          section { margin-bottom: 10mm; }
          img { max-width: 130mm; break-inside: avoid; break-after: avoid; }
          h1, h2 { break-after: avoid; }
          p { orphans: 3; widows: 3; }
        }

        """;

    private static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
