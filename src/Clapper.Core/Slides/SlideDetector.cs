namespace PatBaumgartner.Clapper.Core.Slides;

/// <summary>
/// Finds the moments at which another slide appears, from small grey pictures of the recording. Pure:
/// it knows nothing about video files.
/// </summary>
/// <remarks>
/// A point that is added to a slide, the mouse or a small animation also change the picture. What makes
/// a slide a new one is that the old one is gone. So it looks at what was drawn on the old slide, and
/// how much of that is not there any more.
/// </remarks>
public static class SlideDetector
{
    /// <summary>Brightness steps of 256 from which on a dot counts as another one. Compression alone stays below.</summary>
    private const int Different = 16;

    /// <summary>How far a dot must be from the background to be something that was drawn.</summary>
    private const int Drawn = 24;

    /// <summary>Share of the picture that may move while it still counts as still: a cursor, a clock.</summary>
    private const double Still = 0.01;

    private const double LeastChange = 0.02;

    private const double GoneFromOldSlide = 0.35;

    /// <summary>A slide with a video on it never gets still. After this long it counts anyway.</summary>
    private const double LongestTransition = 3;

    /// <summary>Seconds at which slides appear, the first one included.</summary>
    /// <param name="pictures">Grey pictures of the same size, one byte per dot, in order.</param>
    /// <param name="picturesPerSecond">How many of them make a second.</param>
    public static IReadOnlyList<double> Find(IEnumerable<byte[]> pictures, double picturesPerSecond)
    {
        var slides = new List<double>();
        byte[]? slide = null;
        byte[]? last = null;
        var changedAt = -1;
        var index = -1;
        foreach (var picture in pictures)
        {
            index++;
            if (slide is null || last is null)
            {
                slides.Add(0);
                (slide, last) = (picture, picture);
                continue;
            }

            var isStill = Changed(last, picture) < Still;
            last = picture;
            if (!IsAnother(slide, picture))
            {
                changedAt = -1;
                slide = isStill ? picture : slide; // what was added now belongs to the slide
                continue;
            }

            changedAt = changedAt < 0 ? index : changedAt;
            if (isStill || index - changedAt >= LongestTransition * picturesPerSecond)
            {
                slides.Add(changedAt / picturesPerSecond);
                slide = picture;
                changedAt = -1;
            }
        }

        return slides;
    }

    /// <summary>True when most of what was on the first picture is gone in the second.</summary>
    internal static bool IsAnother(byte[] before, byte[] after)
    {
        if (Changed(before, after) < LeastChange)
        {
            return false;
        }

        var (oldBackground, newBackground) = (Background(before), Background(after));
        if (Math.Abs(oldBackground - newBackground) > Drawn * 2)
        {
            return true;
        }

        var (drawn, gone) = (0, 0);
        for (var i = 0; i < before.Length; i++)
        {
            if (Math.Abs(before[i] - oldBackground) > Drawn)
            {
                drawn++;
                gone += Math.Abs(before[i] - after[i]) > Different ? 1 : 0;
            }
        }

        return drawn == 0 || gone >= drawn * GoneFromOldSlide;
    }

    private static double Changed(byte[] before, byte[] after)
    {
        var changed = 0;
        for (var i = 0; i < before.Length; i++)
        {
            changed += Math.Abs(before[i] - after[i]) > Different ? 1 : 0;
        }

        return (double)changed / before.Length;
    }

    /// <summary>The brightness most of the picture has.</summary>
    private static int Background(byte[] picture)
    {
        Span<int> counts = stackalloc int[32];
        foreach (var dot in picture)
        {
            counts[dot >> 3]++;
        }

        var most = 0;
        for (var i = 1; i < counts.Length; i++)
        {
            most = counts[i] > counts[most] ? i : most;
        }

        return (most << 3) + 4;
    }
}
