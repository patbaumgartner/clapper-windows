namespace PatBaumgartner.Clapper.Core.Recording;

/// <summary>
/// Writes sound to a file so that the first sample belongs to the first frame of the video and every
/// later one sits at its time on the clock. Windows delivers nothing while nothing plays, so the
/// gaps have to be filled here or everything after them would come too early.
///
/// The file is plain 16-bit stereo PCM without a header: nothing to close after a crash, and no 4 GB limit.
/// </summary>
internal sealed class SoundTrackWriter(Stream output)
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerFrame = Channels * sizeof(short);

    /// <summary>Anything later than this is a pause in the sound, not the sound card running a little slow.</summary>
    private const int GapFrames = SampleRate * 60 / 1000;

    /// <summary>How far the clocks of the sound card and the PC may drift apart before a sample is repeated or dropped.</summary>
    private const int DriftFrames = SampleRate * 10 / 1000;

    private static readonly byte[] Silence = new byte[64 * 1024];

    private readonly List<(DateTimeOffset At, byte[] Pcm)> _early = [];
    private long _frames;
    private bool _isSilent = true;

    /// <summary>The time of the first sample; null while the start of the video is not known yet.</summary>
    public DateTimeOffset? Start { get; private set; }

    /// <summary>Sets the start of the video and writes what was heard since. Sound from before it is dropped.</summary>
    public void StartAt(DateTimeOffset start)
    {
        Start = start;
        foreach (var (at, pcm) in _early)
        {
            Write(at, pcm);
        }

        _early.Clear();
    }

    /// <summary>Adds sound that began at <paramref name="at"/>. Kept in memory until the start is known.</summary>
    public void Write(DateTimeOffset at, ReadOnlySpan<byte> pcm)
    {
        if (Start is null)
        {
            _early.Add((at, pcm.ToArray()));
            return;
        }

        var late = FrameAt(at) - _frames;
        var tolerance = _isSilent ? 0 : GapFrames; // after silence nobody hears a correction, so be exact
        if (late > tolerance)
        {
            WriteSilence(late);
        }
        else if (late < -tolerance)
        {
            pcm = pcm[(int)Math.Min(-late * BytesPerFrame, pcm.Length)..];
        }
        else if (late > DriftFrames && !pcm.IsEmpty)
        {
            Append(pcm[..BytesPerFrame]); // one sample more per packet cannot be heard and catches up within seconds
        }
        else if (late < -DriftFrames && !pcm.IsEmpty)
        {
            pcm = pcm[BytesPerFrame..];
        }

        if (!pcm.IsEmpty)
        {
            Append(pcm);
            _isSilent = false;
        }
    }

    /// <summary>Fills up to <paramref name="at"/> with silence. Call it only for times no more sound can come from.</summary>
    public void FillTo(DateTimeOffset at)
    {
        if (Start is not null && FrameAt(at) - _frames is var missing && missing > GapFrames)
        {
            WriteSilence(missing);
        }
    }

    private long FrameAt(DateTimeOffset at) => (long)Math.Round((at - Start!.Value).TotalSeconds * SampleRate);

    private void WriteSilence(long frames)
    {
        for (var left = frames * BytesPerFrame; left > 0; left -= Silence.Length)
        {
            output.Write(Silence, 0, (int)Math.Min(left, Silence.Length));
        }

        _frames += frames;
        _isSilent = true;
    }

    private void Append(ReadOnlySpan<byte> pcm)
    {
        output.Write(pcm);
        _frames += pcm.Length / BytesPerFrame;
    }
}
