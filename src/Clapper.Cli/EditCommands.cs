using System.Globalization;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Slides;
using PatBaumgartner.Clapper.Core.Storage;
using PatBaumgartner.Clapper.Core.Transcription;

namespace PatBaumgartner.Clapper.Cli;

/// <summary>Edits made by hand on the command line. They are the user's own decision, so they count right away.</summary>
public static partial class CliApp
{
    private static int ListSentences(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, "sentences <projectId> [--take <id>]"));
        var take = ResolveTake(store, project, options.Value("take"));
        var plan = store.LoadPlan(project.Id).Where(e => e.TakeId == take.Id).ToList();

        foreach (var sentence in RequireSentences(store, project, take))
        {
            var cut = sentence.Words.Count(w => Sentences.IsCut(w, plan));
            var mark = cut == 0 ? " " : cut == sentence.Words.Count ? "x" : "~";
            stdout.WriteLine($"{sentence.Number,4} {mark} {Clock(sentence.Start),7}  {sentence.Text}");
        }

        stdout.WriteLine();
        stdout.WriteLine($"x is cut, ~ is cut in part. Cut more with: clapper cut {project.Id} --sentences 3,7-9");
        return 0;
    }

    private static int Cut(string[] args, TextWriter stdout)
    {
        const string usage = "cut <projectId> --sentences 3,7-9 [--restore] | cut <projectId> --from 1:10 --to 1:25";
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, usage));
        var take = ResolveTake(store, project, options.Value("take"));
        var edits = store.ListProposals(project.Id);

        EditChange change;
        if (options.Has("sentences"))
        {
            var sentences = RequireSentences(store, project, take);
            var numbers = Sentences.ParseNumbers(options.Value("sentences"));
            change = options.Has("restore")
                ? Sentences.Restore(sentences, numbers, edits, take.Id, take.DurationSeconds)
                : Sentences.Cut(sentences, numbers, edits, take.Id, take.DurationSeconds);
        }
        else if (options.Time("from") is { } from && options.Time("to") is { } to)
        {
            if (to <= from || from >= take.DurationSeconds)
            {
                throw new InvalidOperationException($"--from and --to must name a range inside the take, which is {Clock(take.DurationSeconds)} long.");
            }

            change = new EditChange([EditChange.ByUser(take.Id, EditKind.Cut, from, Math.Min(to, take.DurationSeconds))], []);
        }
        else
        {
            throw new InvalidOperationException($"Usage: clapper {usage}");
        }

        store.Apply(project.Id, change);
        var length = TimelineCompiler.Compile(take.Id, take.DurationSeconds, store.LoadPlan(project.Id)).Sum(s => s.OutputDuration);
        stdout.WriteLine(change.IsEmpty
            ? "Nothing to change."
            : $"Done. The video is now {Clock(length)} of {Clock(take.DurationSeconds)}.");
        return 0;
    }

    private static int Correct(string[] args, TextWriter stdout)
    {
        const string usage = "correct <projectId> --sentence 12 --text \"What was said.\" | correct <projectId> --replace cubernetes --with Kubernetes";
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, usage));
        var take = ResolveTake(store, project, options.Value("take"));
        var transcript = RequireTranscript(store, project, take);

        if (options.Value("replace") is { } wrong && options.Value("with") is { } right)
        {
            var (corrected, count) = Corrections.Everywhere(transcript, new Misheard(wrong, right));
            if (count > 0)
            {
                store.SaveTranscript(project.Id, take.Id, corrected);
                KnownWords.Learn(store, project.Id, new Misheard(wrong, right));
            }

            stdout.WriteLine(count == 0 ? $"“{wrong}” is nowhere in this take." : $"Corrected {count} time{(count == 1 ? string.Empty : "s")}.");
            return 0;
        }

        if (options.Value("text") is not { } text || Sentences.ParseNumbers(options.Value("sentence")) is not [var number])
        {
            throw new InvalidOperationException($"Usage: clapper {usage}");
        }

        var after = Corrections.Sentence(transcript, number, text);
        store.SaveTranscript(project.Id, take.Id, after);
        KnownWords.Learn(store, project.Id, Corrections.Find(Sentences.Split(transcript)[number - 1].Text, text));
        stdout.WriteLine($"Corrected sentence {number}. The captions of the next export say it this way.");
        return 0;
    }

    private static int Words(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, "words <projectId> [--add \"Kubernetes, ArchUnit\"] [--remove ArchUnit]"));
        KnownWords.Add(store, project.Id, KnownWords.Parse(options.Value("add")));
        project = RequireProject(store, project.Id);
        if (KnownWords.Parse(options.Value("remove")) is { Count: > 0 } removed)
        {
            KnownWords.Set(store, project, [.. (project.Words ?? []).Except(removed, StringComparer.OrdinalIgnoreCase)]);
        }

        stdout.WriteLine(project.Words is { Count: > 0 } words
            ? string.Join(", ", words)
            : $"No names or terms yet. Add some before you transcribe: clapper words {project.Id} --add \"Kubernetes, ArchUnit\"");
        return 0;
    }

    private static int Slides(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, "slides <projectId> [--take <id>]"));
        var take = ResolveTake(store, project, options.Value("take"));

        stdout.WriteLine("Looking for slides. A long take needs a few minutes…");
        var chapters = new SlideChapters(new ProcessRunner(), options.Value("ffmpeg")).Suggest(store, project.Id, take, ProgressBar());
        foreach (var chapter in chapters)
        {
            stdout.WriteLine($"  {chapter.Id}  {Clock(chapter.Start),7}  {chapter.Text}");
        }

        stdout.WriteLine(chapters.Count == 0
            ? "No new slides found."
            : $"{chapters.Count} chapters suggested. Take them with: clapper accept {project.Id} {chapters[0].Id} …  or --all");
        return 0;
    }

    private static int WriteHandout(string[] args, TextWriter stdout)
    {
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, "handout <projectId> [--take <id> | --all-takes | --takes <id>,<id>] [--out <file>.pdf|.html]"));
        if (!JoinsTakes(store, project, options, out var takeIds))
        {
            takeIds = [ResolveTake(store, project, options.Value("take")).Id];
        }

        var result = new HandoutService(ExporterFor(options)).Write(store, project.Id, takeIds, options.Value("out"), ProgressBar());
        foreach (var warning in result.Warnings)
        {
            stdout.WriteLine($"  warning: {warning}");
        }

        stdout.WriteLine($"Handout with {result.SectionCount} picture(s): {result.OutputPath}");
        if (result.SectionCount == 1)
        {
            stdout.WriteLine($"Chapters divide it. With slides, each can be one: clapper slides {project.Id}");
        }

        return 0;
    }

    private static int Camera(string[] args, TextWriter stdout)
    {
        const string usage = "camera <projectId> --at 2:30 --place bottomLeft|center|full|hidden|0.3,0.6 [--size 0.4] [--to 5:00]";
        var options = Options.Parse(args);
        var store = StoreFor(options);
        var project = RequireProject(store, options.RequirePositional(0, usage));
        var take = ResolveTake(store, project, options.Value("take"));
        if (string.IsNullOrEmpty(take.CameraFile))
        {
            throw new InvalidOperationException($"Take '{take.Id}' was recorded without a camera.");
        }

        var at = options.Time("at") ?? 0;
        var until = options.Time("to");
        if (at >= take.DurationSeconds || until <= at)
        {
            throw new InvalidOperationException($"--at and --to must name a moment inside the take, which is {Clock(take.DurationSeconds)} long.");
        }

        var (look, region) = CameraPlaces.Parse(options.Value("place") ?? throw new InvalidOperationException($"Usage: clapper {usage}"),
            options.Number("size"), take.SourceWidth, take.SourceHeight);
        var change = CameraMoves.Place(store.ListProposals(project.Id), take.Id, take.DurationSeconds, at, look, region, until);
        store.Apply(project.Id, change);

        var placed = change.Saved[^1];
        stdout.WriteLine($"{CameraPlaces.Describe(placed)} from {Clock(placed.Start)} to {Clock(placed.End)}. Take it back with: clapper undo {project.Id} {placed.Id}");
        return 0;
    }

    private static IReadOnlyList<Sentence> RequireSentences(ProjectStore store, Project project, TakeMeta take) =>
        Sentences.Split(RequireTranscript(store, project, take));

    private static Transcript RequireTranscript(ProjectStore store, Project project, TakeMeta take) =>
        store.LoadTranscript(project.Id, take.Id)
            ?? throw new InvalidOperationException($"Nobody has listened to this take yet. Run: clapper transcribe {project.Id} --take {take.Id}");

    private static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Round(seconds));
        return time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
    }
}
