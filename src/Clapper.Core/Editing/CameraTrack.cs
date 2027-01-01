using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>The round camera in a frame, in pixels of that frame. A size of zero is not there.</summary>
public readonly record struct CameraCircle(double CenterX, double CenterY, double Size);

/// <summary>From <paramref name="Start"/> on the camera is at <paramref name="Circle"/>; it takes <paramref name="Ease"/> seconds to get there.</summary>
public readonly record struct CameraStop(double Start, double Ease, CameraCircle Circle);

/// <summary>A stretch of the video in which the camera fills the frame.</summary>
public readonly record struct FullCamera(double Start, double End, double FadeIn, double FadeOut);

/// <summary>
/// The way of the camera through the finished video, in output time: where the round picture stands,
/// when it glides somewhere else, and when the camera takes the whole frame. The export and the
/// preview both read it, so they show the same.
/// </summary>
public sealed class CameraTrack
{
    /// <summary>As a share of the shorter side of the frame.</summary>
    public const double SmallestSize = 0.08;

    private const double GlideSeconds = 0.6;
    private const double FadeSeconds = 0.3;
    private const double HomeSize = 0.25;
    private const double Margin = 0.04;
    private const double Epsilon = 0.05;

    private CameraTrack(IReadOnlyList<CameraStop> stops, IReadOnlyList<FullCamera> full) => (Stops, Full) = (stops, full);

    /// <summary>In order; the first one starts at 0.</summary>
    public IReadOnlyList<CameraStop> Stops { get; }

    public IReadOnlyList<FullCamera> Full { get; }

    /// <summary>The circle in a corner of the frame.</summary>
    public static CameraCircle Corner(bool right, bool bottom, double width, double height)
    {
        var shortSide = Math.Min(width, height);
        var inset = shortSide * (Margin + HomeSize / 2);
        return new CameraCircle(right ? width - inset : inset, bottom ? height - inset : inset, shortSide * HomeSize);
    }

    /// <summary>
    /// Fits a region of the recording into a frame of any shape. Close to an edge stays close to that
    /// edge, so a place chosen on a wide screen also works in an upright video.
    /// </summary>
    public static CameraCircle Fit(EditRegion region, double sourceWidth, double sourceHeight, double width, double height)
    {
        var box = region.Clamped();
        var diameter = Math.Min(box.Width * sourceWidth, box.Height * sourceHeight);
        var size = Math.Clamp(diameter / Math.Min(sourceWidth, sourceHeight), SmallestSize, 1) * Math.Min(width, height);
        return new CameraCircle(
            Along(box.X + box.Width / 2, sourceWidth, width),
            Along(box.Y + box.Height / 2, sourceHeight, height),
            size);

        double Along(double center, double sourceLength, double length)
        {
            var room = sourceLength - diameter;
            var share = room < 1 ? 0.5 : Math.Clamp((center * sourceLength - diameter / 2) / room, 0, 1);
            return size / 2 + share * (length - size);
        }
    }

    /// <param name="edits">Edits of the take; only accepted camera edits count.</param>
    /// <param name="segments">The render plan, which says when in the video a moment of the take plays.</param>
    /// <param name="home">Where the camera is when no edit says otherwise.</param>
    /// <param name="source">Size of the recording.</param>
    /// <param name="frame">Size of the frame the circles are for.</param>
    public static CameraTrack Compile(
        IEnumerable<EditProposal> edits, IReadOnlyList<RenderSegment> segments, CameraCircle home, (double Width, double Height) source, (double Width, double Height) frame)
    {
        var duration = segments.Sum(s => s.OutputDuration);
        var placements = edits
            .Where(e => e is { Kind: EditKind.Camera, Status: EditStatus.Accepted } && e.End > e.Start)
            .Where(e => segments.Count > 0 && e.TakeId == segments[0].TakeId)
            .Select(e => (
                Edit: e,
                Start: TimelineCompiler.MapToOutputTime(segments, e.Start),
                End: TimelineCompiler.MapToOutputTime(segments, e.End)))
            .Where(p => p.End - p.Start >= Epsilon) // all of it was cut away
            .OrderBy(p => p.Edit.Start)
            .ToList();

        var states = new List<(double Start, bool IsFull, CameraCircle Circle)>();
        foreach (var at in placements.SelectMany(p => new[] { p.Start, p.End }).Append(0).Distinct().Order().Where(t => t < duration - Epsilon))
        {
            var active = placements.Where(p => at >= p.Start && at < p.End).ToList();
            var isFull = active.Count > 0 && active[^1].Edit.Camera == CameraLook.Full;

            // Behind a full camera the circle waits where it was, or would be.
            var under = active.LastOrDefault(p => p.Edit.Camera != CameraLook.Full).Edit;
            var circle = under switch
            {
                null => home,
                { Camera: CameraLook.Hidden } => default,
                { Region: { } region } => Fit(region, source.Width, source.Height, frame.Width, frame.Height),
                _ => home,
            };
            states.Add((at, isFull, circle));
        }

        return states.Count == 0
            ? new CameraTrack([new CameraStop(0, 0, home)], [])
            : new CameraTrack(Glide(states), Fades(states, duration));
    }

    private static List<CameraStop> Glide(List<(double Start, bool IsFull, CameraCircle Circle)> states)
    {
        var stops = new List<CameraStop>();
        for (var i = 0; i < states.Count; i++)
        {
            var (start, _, circle) = states[i];
            if (circle.Size == 0)
            {
                // It shrinks where it is, and grows where it appears.
                var near = stops.Count > 0 ? stops[^1].Circle : states.Skip(i).Select(s => s.Circle).FirstOrDefault(c => c.Size > 0);
                circle = near with { Size = 0 };
            }
            else if (stops.Count > 0 && stops[^1].Circle.Size == 0)
            {
                stops.Add(new CameraStop(start, 0, circle with { Size = 0 }));
            }

            if (stops.Count > 0 && stops[^1].Circle == circle)
            {
                continue;
            }

            // Nobody sees it move behind a full camera; it just is there when that fades out.
            var covered = i > 0 && states[i - 1].IsFull;
            var early = covered ? Math.Min(FadeSeconds, (start - states[i - 1].Start) / 2) : 0;
            stops.Add(new CameraStop(start - early, covered || i == 0 ? 0 : GlideSeconds, circle));
        }

        for (var i = 0; i < stops.Count - 1; i++)
        {
            stops[i] = stops[i] with { Ease = Math.Clamp(stops[i + 1].Start - stops[i].Start, 0, stops[i].Ease) };
        }

        return stops;
    }

    private static List<FullCamera> Fades(List<(double Start, bool IsFull, CameraCircle Circle)> states, double duration)
    {
        var full = new List<FullCamera>();
        for (var i = 0; i < states.Count; i++)
        {
            if (!states[i].IsFull)
            {
                continue;
            }

            var start = states[i].Start;
            while (i + 1 < states.Count && states[i + 1].IsFull)
            {
                i++;
            }

            // At the very beginning and the very end there is nothing to fade from or to.
            var end = i + 1 < states.Count ? states[i + 1].Start : duration;
            var fade = Math.Min(FadeSeconds, (end - start) / 2);
            full.Add(new FullCamera(start, end, start < Epsilon ? 0 : fade, end > duration - Epsilon ? 0 : fade));
        }

        return full;
    }

    /// <summary>Where the circle is at a moment of the finished video.</summary>
    /// <param name="time">Seconds into the finished video.</param>
    /// <param name="settled">True for a picture that stands still: show where the camera is going, not the way there.</param>
    public CameraCircle CircleAt(double time, bool settled = false)
    {
        var index = Stops.Count - 1;
        while (index > 0 && Stops[index].Start > time)
        {
            index--;
        }

        var (start, ease, to) = Stops[index];
        if (index == 0 || settled || ease <= 0)
        {
            return to;
        }

        var from = Stops[index - 1].Circle;
        var linear = Math.Clamp((time - start) / ease, 0, 1);
        var progress = linear * linear * (3 - 2 * linear);
        return new CameraCircle(
            from.CenterX + (to.CenterX - from.CenterX) * progress,
            from.CenterY + (to.CenterY - from.CenterY) * progress,
            from.Size + (to.Size - from.Size) * progress);
    }

    /// <summary>How much of the full camera is visible at a moment of the finished video, 0 to 1.</summary>
    public double FullAt(double time, bool settled = false)
    {
        foreach (var (start, end, fadeIn, fadeOut) in Full)
        {
            if (time >= start && time < end)
            {
                var visible = 1.0;
                visible = fadeIn > 0 ? Math.Min(visible, (time - start) / fadeIn) : visible;
                visible = fadeOut > 0 ? Math.Min(visible, (end - time) / fadeOut) : visible;
                return settled ? 1 : Math.Clamp(visible, 0, 1);
            }
        }

        return 0;
    }
}
