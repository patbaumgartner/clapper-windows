using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Storage;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>Tunables for the rough-cut engine. Defaults follow the way coding tutorials are recorded.</summary>
public sealed class RoughCutOptions
{
    /// <summary>Filler words removed from speech, lower case, punctuation is ignored when matching.</summary>
    public IReadOnlyList<string> Fillers { get; init; } =
    [
        "um", "uh", "uhm", "erm", "äh", "eh", "öh", "em", "ehm", "öhm", "ähm", "hm", "hmm", "mh", "mhm",
    ];

    public bool RemoveFillers { get; init; } = true;

    /// <summary>Silences at least this long are treated as pauses.</summary>
    public double PauseThresholdSeconds { get; init; } = 1.2;

    /// <summary>When a pause is cut, this much quiet air is kept on each side so words do not clip.</summary>
    public double KeepAirSeconds { get; init; } = 0.15;

    /// <summary>Silences at least this long with nothing happening are dead air and get cut outright.</summary>
    public double DeadAirThresholdSeconds { get; init; } = 4.0;

    public bool TrimLeadingDeadAir { get; init; } = true;

    public bool TrimTrailingDeadAir { get; init; } = true;

    /// <summary>Command runs at least this long are sped up instead of cut, so viewers still see the build finish.</summary>
    public bool SpeedUpBuilds { get; init; } = true;

    public double BuildSpeedFactor { get; init; } = 4.0;

    /// <summary>Commands shorter than this are never sped up.</summary>
    public double MinBuildSeconds { get; init; } = 3.0;

    /// <summary>A restart is detected when the next sentence repeats this many leading words of the previous one.</summary>
    public bool DetectRetakes { get; init; } = true;

    public int RetakeRepeatWords { get; init; } = 3;

    /// <summary>"the the" style doubles: the second copy is cut.</summary>
    public bool RemoveDoubledWords { get; init; } = true;

    /// <summary>How much slack around a filler word is kept.</summary>
    public double FillerEdgeSeconds { get; init; } = 0.05;

    /// <summary>Minimum length for any proposed cut; shorter leftovers are dropped.</summary>
    public double MinCutSeconds { get; init; } = 0.15;

    /// <summary>Propose zooms onto the places that were clicked, when the recording logged them.</summary>
    public bool ZoomOnClicks { get; init; } = true;

    /// <summary>Share of the frame a click zoom shows; 0.5 means twice as large.</summary>
    public double ClickZoomSize { get; init; } = 0.5;

    public static RoughCutOptions Default { get; } = new();
}

/// <summary>
/// The rough-cut engine: one pass over a take's transcript and event log that produces edit proposals.
/// It never applies anything; every result is a proposal the user reviews.
/// </summary>
public static class RoughCutEngine
{
    /// <summary>
    /// Runs the rough cut for a stored take and saves the proposals; returns them as saved. Without a
    /// transcript only the event log speaks: chapters, flagged retakes, build speed-ups, click zooms.
    /// </summary>
    public static IReadOnlyList<EditProposal> Run(ProjectStore store, string projectId, TakeMeta take)
    {
        var transcript = store.LoadTranscript(projectId, take.Id) ?? new Transcript();
        var events = store.LoadEvents(projectId, take.Id);
        return store.ReplaceProposals(projectId, take.Id, Propose(take.Id, transcript, events, take.DurationSeconds));
    }

    /// <summary>
    /// Proposes cuts, speed-ups and chapter hints for one take.
    /// </summary>
    /// <param name="takeId">The take the transcript and events belong to; stamped onto every proposal.</param>
    /// <param name="transcript">Word-timed transcript of the take.</param>
    /// <param name="events">Event log of the take; used to tell a build wait from dead air.</param>
    /// <param name="takeDuration">Total duration of the take in seconds.</param>
    public static IReadOnlyList<EditProposal> Propose(
        string takeId,
        Transcript transcript,
        IReadOnlyList<EventRecord> events,
        double takeDuration,
        RoughCutOptions? options = null)
    {
        var opts = options ?? RoughCutOptions.Default;
        var candidates = new List<EditProposal>();

        if (opts.RemoveFillers)
        {
            AddFillerCuts(transcript, opts, candidates);
        }

        if (opts.RemoveDoubledWords)
        {
            AddDoubledWordCuts(transcript, opts, candidates);
        }

        AddPauseAndDeadAirCuts(transcript, events, takeDuration, opts, candidates);
        AddHeadAndTailTrims(transcript, takeDuration, opts, candidates);

        if (opts.DetectRetakes)
        {
            AddRetakeCuts(transcript, opts, candidates);
        }

        AddFlaggedRetakeCuts(events, candidates);

        var resolved = Resolve(candidates, takeDuration, opts);

        // Zooms and chapters work on top of cuts and speed-ups rather than competing with them for
        // time, so they skip the overlap resolution above.
        var zooms = opts.ZoomOnClicks ? ClickZooms(events, resolved, takeDuration, opts) : [];
        var chapters = ChapterProposals(events, takeDuration);

        return resolved
            .Concat(zooms)
            .Concat(chapters)
            .Select((proposal, index) => proposal with { Id = $"rc-{index + 1:000}", TakeId = takeId })
            .ToList();
    }

    /// <summary>
    /// Groups clicks that are close in time and place into one calm camera move each. A click that is
    /// cut away or happens during a sped-up build gets none.
    /// </summary>
    private static List<EditProposal> ClickZooms(
        IReadOnlyList<EventRecord> events, IReadOnlyList<EditProposal> edits, double takeDuration, RoughCutOptions opts)
    {
        const double sameSpot = 0.2;
        const double sameMoment = 3.0;
        const double leadIn = 0.6;
        const double linger = 2.0;
        const double shortestZoom = 1.5;

        var groups = new List<List<EventRecord>>();
        foreach (var click in events.Where(e => e is { Kind: EventKind.Click, X: not null, Y: not null }).OrderBy(e => e.T))
        {
            if (edits.Any(e => click.T >= e.Start && click.T < e.End))
            {
                continue;
            }

            var last = groups.LastOrDefault()?[^1];
            if (last is not null
                && click.T - last.T <= sameMoment
                && Math.Abs(click.X!.Value - last.X!.Value) <= sameSpot
                && Math.Abs(click.Y!.Value - last.Y!.Value) <= sameSpot)
            {
                groups[^1].Add(click);
            }
            else
            {
                groups.Add([click]);
            }
        }

        var zooms = new List<EditProposal>();
        foreach (var group in groups)
        {
            var start = Math.Max(group[0].T - leadIn, zooms.LastOrDefault()?.End ?? 0);
            var end = Math.Min(group[^1].T + linger, takeDuration);
            if (end - start < shortestZoom)
            {
                continue;
            }

            var size = Math.Clamp(opts.ClickZoomSize, 0.1, 1);
            var proposal = NewProposal(EditKind.Zoom, start, end,
                group.Count == 1 ? "zoom onto the click" : $"zoom onto {group.Count} clicks in the same place", "rough-cut");
            proposal.Region = new EditRegion(
                Math.Round(Math.Clamp(group.Average(c => c.X!.Value) - size / 2, 0, 1 - size), 4),
                Math.Round(Math.Clamp(group.Average(c => c.Y!.Value) - size / 2, 0, 1 - size), 4),
                size,
                size);
            zooms.Add(proposal);
        }

        return zooms;
    }

    /// <summary>
    /// Turns <c>marker</c> events labeled "chapter" into chapter proposals — the way a user marks
    /// "Intro", "The build", "Wrap-up" while recording and gets a chapter list without any agent.
    /// </summary>
    private static IReadOnlyList<EditProposal> ChapterProposals(IReadOnlyList<EventRecord> events, double takeDuration) =>
        events
            .Where(e => e.Kind == EventKind.Marker
                && string.Equals(e.Label, "chapter", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(e.Text))
            .OrderBy(e => e.T)
            .Select(e =>
            {
                var at = Math.Clamp(e.T, 0, takeDuration);
                var proposal = NewProposal(EditKind.Chapter, at, at, $"chapter: {e.Text!.Trim()}", "user");
                proposal.Text = e.Text.Trim();
                return proposal;
            })
            .ToList();

    private static void AddFillerCuts(Transcript transcript, RoughCutOptions opts, List<EditProposal> candidates)
    {
        var fillers = new HashSet<string>(opts.Fillers, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < transcript.Words.Count; i++)
        {
            var word = transcript.Words[i];
            var normalized = Normalize(word.Text);
            if (normalized.Length == 0 || !fillers.Contains(normalized))
            {
                continue;
            }

            var start = word.Start - opts.FillerEdgeSeconds;
            var end = word.End + opts.FillerEdgeSeconds;
            ClampToNeighbors(transcript.Words, i, ref start, ref end);
            candidates.Add(NewProposal(EditKind.Cut, start, end, $"filler word: \"{word.Text}\"", "rough-cut"));
        }
    }

    private static void AddDoubledWordCuts(Transcript transcript, RoughCutOptions opts, List<EditProposal> candidates)
    {
        for (var i = 1; i < transcript.Words.Count; i++)
        {
            var previous = Normalize(transcript.Words[i - 1].Text);
            var current = Normalize(transcript.Words[i].Text);
            if (previous.Length < 2 || !string.Equals(previous, current, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var word = transcript.Words[i];
            var start = word.Start - opts.FillerEdgeSeconds;
            var end = word.End + opts.FillerEdgeSeconds;
            ClampToNeighbors(transcript.Words, i, ref start, ref end);
            candidates.Add(NewProposal(EditKind.Cut, start, end, $"doubled word: \"{word.Text}\"", "rough-cut"));
        }
    }

    private static void AddPauseAndDeadAirCuts(
        Transcript transcript,
        IReadOnlyList<EventRecord> events,
        double takeDuration,
        RoughCutOptions opts,
        List<EditProposal> candidates)
    {
        if (transcript.Words.Count == 0)
        {
            // No speech was transcribed — a silent screen take, or transcription not run yet.
            // There is no speech to protect, so every long command run is proposed as a build
            // speed-up. Pause and dead-air detection needs word timings and is skipped.
            if (opts.SpeedUpBuilds)
            {
                foreach (var record in events.Where(e => IsSpeedUpCandidate(e, opts)))
                {
                    candidates.Add(SpeedUpProposal(record, opts));
                }
            }

            return;
        }

        var gaps = transcript.FindGaps(Math.Min(opts.PauseThresholdSeconds, opts.DeadAirThresholdSeconds));

        foreach (var gap in gaps)
        {
            var buildWindows = opts.SpeedUpBuilds
                ? SpeedUpForGap(gap, events, opts).ToList()
                : [];

            foreach (var speedUp in buildWindows)
            {
                candidates.Add(speedUp);
            }

            if (buildWindows.Count > 0)
            {
                // Silence the sped-up commands do not cover is still dead air.
                foreach (var portion in UncoveredPortions(gap, buildWindows))
                {
                    if (portion.Duration >= opts.DeadAirThresholdSeconds)
                    {
                        var start = portion.Start + opts.KeepAirSeconds;
                        var end = portion.End - opts.KeepAirSeconds;
                        if (end - start >= opts.MinCutSeconds)
                        {
                            candidates.Add(NewProposal(EditKind.Cut, start, end, $"dead air around the build run: {portion.Duration:0.0}s", "rough-cut"));
                        }
                    }
                }

                continue;
            }

            if (gap.Duration >= opts.DeadAirThresholdSeconds)
            {
                var start = gap.Start + opts.KeepAirSeconds;
                var end = gap.End - opts.KeepAirSeconds;
                if (end - start >= opts.MinCutSeconds)
                {
                    candidates.Add(NewProposal(EditKind.Cut, start, end, $"dead air: {gap.Duration:0.0}s of nothing happening", "rough-cut"));
                }
            }
            else if (gap.Duration >= opts.PauseThresholdSeconds)
            {
                var start = gap.Start + opts.KeepAirSeconds;
                var end = gap.End - opts.KeepAirSeconds;
                if (end - start >= opts.MinCutSeconds)
                {
                    candidates.Add(NewProposal(EditKind.Cut, start, end, $"pause: {gap.Duration:0.0}s", "rough-cut"));
                }
            }
        }
    }

    /// <summary>The parts of <paramref name="gap"/> not covered by any speed-up window.</summary>
    private static IEnumerable<SilenceGap> UncoveredPortions(SilenceGap gap, IReadOnlyList<EditProposal> speedUps)
    {
        var portions = new List<(double Start, double End)> { (gap.Start, gap.End) };

        foreach (var speedUp in speedUps)
        {
            var next = new List<(double Start, double End)>();
            foreach (var (start, end) in portions)
            {
                if (speedUp.End <= start || speedUp.Start >= end)
                {
                    next.Add((start, end)); // no overlap
                    continue;
                }

                if (start < speedUp.Start)
                {
                    next.Add((start, speedUp.Start));
                }

                if (speedUp.End < end)
                {
                    next.Add((speedUp.End, end));
                }
            }

            portions = next;
        }

        return portions.Select(p => new SilenceGap(p.Start, p.End));
    }

    private static IEnumerable<EditProposal> SpeedUpForGap(SilenceGap gap, IReadOnlyList<EventRecord> events, RoughCutOptions opts)
    {
        foreach (var record in events)
        {
            if (!IsSpeedUpCandidate(record, opts))
            {
                continue;
            }

            var commandEnd = record.T + record.DurationMs!.Value / 1000.0;

            // Only act when the command actually covers the silence we are looking at.
            var overlap = Math.Min(commandEnd, gap.End) - Math.Max(record.T, gap.Start);
            if (overlap <= 0)
            {
                continue;
            }

            yield return SpeedUpProposal(record, opts);
        }
    }

    /// <summary>A command event worth proposing as a build speed-up: long enough, with a known duration.</summary>
    private static bool IsSpeedUpCandidate(EventRecord record, RoughCutOptions opts) =>
        record.Kind == EventKind.Command
        && record.Command is not null
        && record.DurationMs is { } durationMs
        && durationMs / 1000.0 >= opts.MinBuildSeconds;

    private static EditProposal SpeedUpProposal(EventRecord record, RoughCutOptions opts)
    {
        var durationSeconds = record.DurationMs!.Value / 1000.0;
        var speed = Math.Clamp(opts.BuildSpeedFactor, 1.01, 16.0);
        var proposal = NewProposal(
            EditKind.SpeedUp,
            record.T,
            record.T + durationSeconds,
            $"\"{TrimCommand(record.Command!)}\" ran for {durationSeconds:0.0}s — sped up {speed:0.#}x instead of cut",
            "rough-cut");
        proposal.Speed = speed;
        return proposal;
    }

    private static void AddHeadAndTailTrims(Transcript transcript, double takeDuration, RoughCutOptions opts, List<EditProposal> candidates)
    {
        if (opts.TrimLeadingDeadAir)
        {
            var leading = transcript.LeadingSilence(opts.DeadAirThresholdSeconds);
            if (leading is { } gap && gap.End - opts.KeepAirSeconds >= opts.MinCutSeconds)
            {
                candidates.Add(NewProposal(EditKind.Cut, 0, gap.End - opts.KeepAirSeconds, $"dead air at the start: {gap.Duration:0.0}s", "rough-cut"));
            }
        }

        if (opts.TrimTrailingDeadAir)
        {
            var trailing = transcript.TrailingSilence(takeDuration, opts.DeadAirThresholdSeconds);
            if (trailing is { } gap && gap.Duration - opts.KeepAirSeconds >= opts.MinCutSeconds)
            {
                candidates.Add(NewProposal(EditKind.Cut, gap.Start + opts.KeepAirSeconds, takeDuration, $"dead air at the end: {gap.Duration:0.0}s", "rough-cut"));
            }
        }
    }

    private static void AddRetakeCuts(Transcript transcript, RoughCutOptions opts, List<EditProposal> candidates)
    {
        if (!transcript.HasWordTimings)
        {
            // Without word timings we cannot say where a restart begins; skip rather than guess.
            return;
        }

        var sentences = Sentences(transcript);

        var repeat = Math.Max(2, opts.RetakeRepeatWords);
        for (var i = 1; i < sentences.Count; i++)
        {
            var previous = sentences[i - 1];
            var current = sentences[i];
            var previousTokens = Tokenize(previous.Text);
            var currentTokens = Tokenize(current.Text);
            if (previousTokens.Count < repeat || currentTokens.Count < repeat)
            {
                continue;
            }

            var sharedPrefix = currentTokens.Take(repeat)
                .SequenceEqual(previousTokens.Take(repeat), StringComparer.OrdinalIgnoreCase);

            // Pattern 1 — the do-over: the retry starts the way the failed attempt started, and goes
            // further. The attempt breaks off mid-sentence. Whisper likes to end it with a period
            // anyway; then the retry has to repeat all of it to count.
            var breaksOff = !previous.Text.TrimEnd().EndsWithAnyOf('.', '!', '?')
                || currentTokens.Take(previousTokens.Count).SequenceEqual(previousTokens, StringComparer.OrdinalIgnoreCase);
            if (sharedPrefix && currentTokens.Count > previousTokens.Count && breaksOff)
            {
                if (previous.End - previous.Start >= 0.2)
                {
                    candidates.Add(NewProposal(
                        EditKind.Cut,
                        previous.Start,
                        previous.End,
                        $"restart: \"{string.Join(' ', currentTokens.Take(repeat))}...\" is tried again right after",
                        "rough-cut"));
                }

                continue;
            }

            // Pattern 2 — the current sentence opens with the words the previous one ended with:
            // cut the fumbled tail of the previous sentence.
            if (currentTokens.Take(repeat).SequenceEqual(previousTokens.TakeLast(repeat), StringComparer.OrdinalIgnoreCase))
            {
                var wordsInPrev = transcript.Words
                    .Where(w => w.Start >= previous.Start - 0.01 && w.End <= previous.End + 0.01)
                    .ToList();
                var prevTokens = wordsInPrev.Select(w => Normalize(w.Text)).Where(t => t.Length > 0).ToList();
                if (prevTokens.Count < repeat)
                {
                    continue;
                }

                var repeatStart = wordsInPrev[prevTokens.Count - repeat].Start;
                if (previous.End - repeatStart < 0.2)
                {
                    continue;
                }

                candidates.Add(NewProposal(
                    EditKind.Cut,
                    repeatStart,
                    previous.End,
                    $"restart: \"{string.Join(' ', currentTokens.Take(repeat))}\" is said again right after",
                    "rough-cut"));
            }
        }
    }

    private static void AddFlaggedRetakeCuts(IReadOnlyList<EventRecord> events, List<EditProposal> candidates)
    {
        var marks = events
            .Where(e => e.Kind == EventKind.Marker && string.Equals(e.Label, "retake", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.T)
            .ToList();

        double? open = null;
        foreach (var mark in marks)
        {
            var kind = mark.Text?.Trim().ToLowerInvariant();
            if (kind == "start")
            {
                open ??= mark.T;
            }
            else if (kind == "end" && open is { } start && mark.T > start)
            {
                candidates.Add(NewProposal(EditKind.Cut, start, mark.T, "flagged retake", "user"));
                open = null;
            }
        }
    }

    /// <summary>
    /// Sorts candidates by start time and removes overlaps: earlier proposals win, later ones keep
    /// only their non-overlapping remainder. Everything is clamped to the take.
    /// </summary>
    private static IReadOnlyList<EditProposal> Resolve(List<EditProposal> candidates, double takeDuration, RoughCutOptions opts)
    {
        var kept = new List<EditProposal>();
        var ordered = candidates
            .Where(c => c.End > c.Start)
            .OrderBy(c => c.Start)
            .ThenBy(c => c.Kind)
            .ToList();

        foreach (var candidate in ordered)
        {
            var start = Math.Clamp(candidate.Start, 0, takeDuration);
            var end = Math.Clamp(candidate.End, 0, takeDuration);

            foreach (var existing in kept)
            {
                if (end <= existing.Start || start >= existing.End)
                {
                    continue;
                }

                // Overlap: keep the remainder outside the existing proposal.
                if (start < existing.Start)
                {
                    end = Math.Min(end, existing.Start);
                }
                else
                {
                    start = Math.Max(start, existing.End);
                }
            }

            if (candidate.Kind == EditKind.Cut ? end - start < opts.MinCutSeconds : end <= start)
            {
                continue;
            }

            kept.Add(candidate with { Start = start, End = end });
        }

        return kept;
    }

    private static EditProposal NewProposal(EditKind kind, double start, double end, string reason, string proposedBy) => new()
    {
        Id = string.Empty,
        Kind = kind,
        Start = Math.Round(Math.Max(0, start), 3),
        End = Math.Round(Math.Max(0, end), 3),
        Reason = reason,
        ProposedBy = proposedBy,
        Status = EditStatus.Proposed,
    };

    private static void ClampToNeighbors(IReadOnlyList<TranscriptWord> words, int index, ref double start, ref double end)
    {
        if (index > 0)
        {
            start = Math.Max(start, words[index - 1].End);
        }

        if (index < words.Count - 1)
        {
            end = Math.Min(end, words[index + 1].Start);
        }
    }

    internal static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static IReadOnlyList<string> Tokenize(string text) =>
        text.Split([' ', ',', '.', '!', '?', ':', ';', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Normalize)
            .Where(t => t.Length > 0)
            .ToList();

    /// <summary>
    /// The sentences of the take. Whisper's segments follow the breath, not the grammar: one can hold
    /// a failed attempt and its retry, so each is split again where its words end a sentence.
    /// </summary>
    private static List<TranscriptSegment> Sentences(Transcript transcript)
    {
        if (transcript.Segments.Count == 0)
        {
            return [.. SplitIntoSentences(transcript.Words)];
        }

        var sentences = new List<TranscriptSegment>();
        foreach (var segment in transcript.Segments)
        {
            var words = transcript.Words
                .Where(w => (w.Start + w.End) / 2 is var middle && middle >= segment.Start && middle < segment.End)
                .ToList();
            var parts = SplitIntoSentences(words);
            sentences.AddRange(parts.Count > 1 ? parts : [segment]);
        }

        return sentences;
    }

    private static IReadOnlyList<TranscriptSegment> SplitIntoSentences(IReadOnlyList<TranscriptWord> words)
    {
        var segments = new List<TranscriptSegment>();
        var start = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var endsSentence = words[i].Text.TrimEnd().EndsWithAnyOf('.', '!', '?');
            if (!endsSentence || i == start)
            {
                continue;
            }

            segments.Add(new TranscriptSegment
            {
                Start = words[start].Start,
                End = words[i].End,
                Text = string.Join(' ', words.Skip(start).Take(i - start + 1).Select(w => w.Text)),
            });
            start = i + 1;
        }

        if (start < words.Count)
        {
            segments.Add(new TranscriptSegment
            {
                Start = words[start].Start,
                End = words[^1].End,
                Text = string.Join(' ', words.Skip(start).Select(w => w.Text)),
            });
        }

        return segments;
    }

    private static string TrimCommand(string command)
    {
        var trimmed = command.Trim();
        return trimmed.Length <= 60 ? trimmed : trimmed[..57] + "...";
    }
}

internal static class StringExtensions
{
    public static bool EndsWithAnyOf(this string value, params char[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (value.EndsWith(suffix))
            {
                return true;
            }
        }

        return false;
    }
}
