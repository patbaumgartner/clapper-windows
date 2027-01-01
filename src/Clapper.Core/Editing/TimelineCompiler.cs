using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>
/// A zoom and the full time range it was approved for. A cut or speed-up can split the zoom over
/// several segments; each keeps the whole range, so the camera move eases once instead of per piece.
/// </summary>
/// <param name="Region">Normalized frame region that ends up filling the frame.</param>
/// <param name="Start">Start of the zoom in the source take, seconds.</param>
/// <param name="End">End of the zoom in the source take, seconds.</param>
public sealed record ZoomWindow(EditRegion Region, double Start, double End)
{
    /// <summary>How long a zoom takes to move in or out, in seconds of the finished video.</summary>
    private const double EaseSeconds = 0.6;

    /// <summary>ffmpeg's zoompan refuses more than 10x.</summary>
    private const double MaxStrength = 10;

    /// <summary>
    /// Magnification once the zoom has arrived. The region always stays fully visible, so its larger
    /// side decides.
    /// </summary>
    public double Strength =>
        Math.Clamp(1 / Math.Max(Math.Max(Region.Width, Region.Height), 1 / MaxStrength), 1, MaxStrength);

    public double CenterX => Region.X + Region.Width / 2;

    public double CenterY => Region.Y + Region.Height / 2;

    /// <summary>Length of the move in seconds of the take, for a segment playing at <paramref name="speed"/>.</summary>
    public double Ease(double speed) => Math.Max(0.05, Math.Min(EaseSeconds * speed, (End - Start) / 3));

    /// <summary>How far the camera move has come at a moment of the take: 0 is the full frame, 1 the region.</summary>
    public double ProgressAt(double time, double speed)
    {
        var linear = Math.Clamp(Math.Min(time - Start, End - time) / Ease(speed), 0, 1);
        return linear * linear * (3 - 2 * linear);
    }
}

/// <summary>
/// One piece of the final video: a slice of a take played at a speed, optionally zoomed or blurred.
/// The timeline compiler turns accepted edits into an ordered list of these; the exporter renders them.
/// </summary>
/// <param name="TakeId">The take this slice comes from.</param>
/// <param name="SourceStart">Start in the source take, seconds.</param>
/// <param name="SourceEnd">End in the source take, seconds.</param>
/// <param name="Speed">Playback speed; 1 is normal, 4 means four times faster.</param>
/// <param name="Zoom">The zoom playing during this slice, if any.</param>
/// <param name="Blurs">Every frame region blurred during this slice; null when there is none.</param>
public readonly record struct RenderSegment(
    string TakeId,
    double SourceStart,
    double SourceEnd,
    double Speed,
    ZoomWindow? Zoom = null,
    IReadOnlyList<EditRegion>? Blurs = null)
{
    public double SourceDuration => SourceEnd - SourceStart;

    public double OutputDuration => SourceDuration / Speed;
}

/// <summary>
/// Compiles accepted edit proposals into render segments. The approach is interval arithmetic:
/// every edit boundary splits the take into atomic intervals, then each interval looks up which
/// edits apply to it. This stays correct no matter how edits overlap.
/// </summary>
public static class TimelineCompiler
{
    /// <summary>Slowest playback speed an edit can ask for.</summary>
    public const double MinSpeed = 0.25;

    /// <summary>Fastest playback speed an edit can ask for.</summary>
    public const double MaxSpeed = 100;

    private const double Epsilon = 0.001;

    /// <summary>
    /// Builds the render plan for one take.
    /// </summary>
    /// <param name="takeId">Take to compile.</param>
    /// <param name="takeDuration">Duration of the take in seconds.</param>
    /// <param name="acceptedEdits">All accepted edits (from other takes are ignored).</param>
    public static IReadOnlyList<RenderSegment> Compile(string takeId, double takeDuration, IEnumerable<EditProposal> acceptedEdits)
    {
        var edits = acceptedEdits
            .Where(e => e.Status == EditStatus.Accepted && string.Equals(e.TakeId, takeId, StringComparison.Ordinal))
            .Where(e => e.Kind is EditKind.Cut or EditKind.SpeedUp or EditKind.Zoom or EditKind.Blur)
            .Select(e => e with { Start = Math.Clamp(e.Start, 0, takeDuration), End = Math.Clamp(e.End, 0, takeDuration) })
            .Where(e => e.End > e.Start + Epsilon)
            .ToList();

        var boundaries = new SortedSet<double> { 0, takeDuration };
        foreach (var edit in edits)
        {
            boundaries.Add(edit.Start);
            boundaries.Add(edit.End);
        }

        var points = boundaries.ToList();
        var segments = new List<RenderSegment>();

        for (var i = 0; i < points.Count - 1; i++)
        {
            var start = points[i];
            var end = points[i + 1];
            if (end - start <= Epsilon)
            {
                continue;
            }

            var middle = (start + end) / 2;

            if (edits.Any(e => e.Kind == EditKind.Cut && Contains(e, middle)))
            {
                continue; // cut away
            }

            var speedUps = edits.Where(e => e.Kind == EditKind.SpeedUp && Contains(e, middle) && e.Speed is > 0).ToList();
            var speed = speedUps.Count == 0 ? 1.0 : Math.Clamp(speedUps.Max(e => e.Speed!.Value), MinSpeed, MaxSpeed);

            var zoom = edits.FirstOrDefault(e => e.Kind == EditKind.Zoom && e.Region is not null && Contains(e, middle));
            var blurs = edits
                .Where(e => e.Kind == EditKind.Blur && e.Region is not null && Contains(e, middle))
                .Select(e => e.Region!.Value.Clamped())
                .ToList();

            segments.Add(new RenderSegment(
                takeId,
                Round(start),
                Round(end),
                speed,
                zoom is null ? null : new ZoomWindow(zoom.Region!.Value.Clamped(), Round(zoom.Start), Round(zoom.End)),
                blurs.Count == 0 ? null : blurs));
        }

        return MergeAdjacent(segments);
    }

    /// <summary>Extracts chapter markers from accepted edits, ordered by time.</summary>
    public static IReadOnlyList<(double At, string Title)> CompileChapters(IEnumerable<EditProposal> acceptedEdits) =>
        acceptedEdits
            .Where(e => e.Status == EditStatus.Accepted && e.Kind == EditKind.Chapter && !string.IsNullOrWhiteSpace(e.Text))
            .OrderBy(e => e.Start)
            .Select(e => (e.Start, e.Text!.Trim()))
            .ToList();

    /// <summary>
    /// Maps a time in the source take to the time it lands at in the rendered output, accounting
    /// for cuts before it and speed-ups inside it. A chapter at a source time that was cut away
    /// lands on the boundary where the cut ends, so chapter markers never point into missing footage.
    /// </summary>
    public static double MapToOutputTime(IReadOnlyList<RenderSegment> segments, double sourceTime)
    {
        var output = 0.0;
        foreach (var segment in segments)
        {
            if (sourceTime <= segment.SourceStart)
            {
                return output + Math.Max(0, sourceTime - segment.SourceStart) / segment.Speed;
            }

            if (sourceTime < segment.SourceEnd)
            {
                return output + (sourceTime - segment.SourceStart) / segment.Speed;
            }

            output += segment.OutputDuration;
        }

        return output; // at or past the end of the take
    }

    /// <summary>
    /// Maps source-time chapters onto output time, keeps them ordered, merges chapters that collapse
    /// onto the same output moment (the later one wins — its content survives), and guarantees the
    /// first chapter starts at 0 so players and YouTube show a chapter list at all. No chapters in,
    /// no chapters out: an untouched video does not get a lone "Start" entry.
    /// </summary>
    public static IReadOnlyList<(double At, string Title)> MapChaptersToOutput(
        IReadOnlyList<RenderSegment> segments,
        IReadOnlyList<(double At, string Title)> chapters) =>
        TidyChapters(chapters.Select(c => (MapToOutputTime(segments, c.At), c.Title)).ToList());

    /// <summary>The second half of <see cref="MapChaptersToOutput"/>, for chapters already in output time.</summary>
    internal static IReadOnlyList<(double At, string Title)> TidyChapters(IReadOnlyList<(double At, string Title)> chapters)
    {
        if (chapters.Count == 0)
        {
            return [];
        }

        var mapped = new List<(double At, string Title)>();
        foreach (var (at, title) in chapters)
        {
            var outputAt = Math.Round(at, 3);
            if (mapped.Count > 0 && outputAt - mapped[^1].At < 0.05)
            {
                // Two chapters land on the same output moment (e.g. one was cut away): the later
                // chapter wins, because its content survives in the output.
                mapped[^1] = (outputAt, title);
                continue;
            }

            mapped.Add((outputAt, title));
        }

        if (mapped[0].At > 0.05)
        {
            mapped.Insert(0, (0, "Start"));
        }

        return mapped;
    }

    private static bool Contains(EditProposal edit, double time) => time >= edit.Start && time < edit.End;

    private static IReadOnlyList<RenderSegment> MergeAdjacent(List<RenderSegment> segments)
    {
        var merged = new List<RenderSegment>();
        foreach (var segment in segments.OrderBy(s => s.SourceStart))
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (Math.Abs(last.SourceEnd - segment.SourceStart) <= Epsilon
                    && Math.Abs(last.Speed - segment.Speed) < 0.0001
                    && last.Zoom == segment.Zoom
                    && (last.Blurs ?? []).SequenceEqual(segment.Blurs ?? []))
                {
                    merged[^1] = last with { SourceEnd = segment.SourceEnd };
                    continue;
                }
            }

            merged.Add(segment);
        }

        return merged;
    }

    private static double Round(double value) => Math.Round(value, 3);
}
