using System.Runtime.InteropServices;
using PatBaumgartner.Clapper.Core.Recording;
using Xunit;

namespace PatBaumgartner.Clapper.Core.Tests;

/// <summary>Sound has to sit at its time on the clock, whatever the sound card delivers or leaves out.</summary>
public sealed class SoundTrackWriterTests : IDisposable
{
    private const int Rate = SoundTrackWriter.SampleRate;
    private const int Packet = Rate / 100; // Windows delivers 10 ms at a time

    private static readonly DateTimeOffset Zero = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private readonly MemoryStream _output = new();
    private readonly SoundTrackWriter _track;

    public SoundTrackWriterTests() => _track = new SoundTrackWriter(_output);

    public void Dispose() => _output.Dispose();

    private static DateTimeOffset At(double seconds) => Zero + TimeSpan.FromSeconds(seconds);

    private static byte[] Sound(int frames, short value = 1000)
    {
        var samples = new short[frames * SoundTrackWriter.Channels];
        Array.Fill(samples, value);
        return MemoryMarshal.AsBytes<short>(samples).ToArray();
    }

    /// <summary>The left channel of what was written.</summary>
    private short[] Written() =>
        [.. MemoryMarshal.Cast<byte, short>(_output.ToArray()).ToArray().Where((_, i) => i % SoundTrackWriter.Channels == 0)];

    [Fact]
    public void Pauses_keep_their_length()
    {
        _track.StartAt(Zero);
        _track.Write(At(2), Sound(Packet));
        _track.Write(At(5), Sound(Packet));

        var written = Written();
        Assert.Equal(5 * Rate + Packet, written.Length);
        Assert.Equal(2 * Rate, Array.FindIndex(written, s => s != 0));
        Assert.Equal(0, written[2 * Rate + Packet]);
        Assert.Equal(5 * Rate, Array.FindIndex(written, 3 * Rate, s => s != 0));
    }

    [Fact]
    public void Sound_heard_before_the_start_was_known_lands_in_the_right_place()
    {
        _track.Write(At(-0.5), Sound(Packet, 1)); // before the first frame: not in the video
        _track.Write(At(-0.005), Sound(Packet, 2)); // half of it is
        _track.Write(At(1), Sound(Packet, 3));
        Assert.Equal(0, _output.Length);

        _track.StartAt(Zero);

        var written = Written();
        Assert.Equal(Packet / 2, written.Count(s => s == 2));
        Assert.Equal(2, written[0]);
        Assert.Equal(Rate, Array.IndexOf(written, (short)3));
        Assert.DoesNotContain((short)1, written);
    }

    [Fact]
    public void Small_jitter_leaves_the_sound_alone()
    {
        _track.StartAt(Zero);
        for (var i = 0; i < 100; i++)
        {
            _track.Write(At(i * 0.01 + (i % 2 == 0 ? 0 : 0.005)), Sound(Packet));
        }

        Assert.Equal(Rate, Written().Length);
        Assert.DoesNotContain((short)0, Written());
    }

    [Theory]
    [InlineData(1.0005)]
    [InlineData(0.9995)]
    public void A_sound_card_with_a_slightly_wrong_clock_stays_in_step_without_gaps(double speed)
    {
        // 500 ppm is far more than real cards are off. After ten minutes that would be 0.3 seconds.
        _track.StartAt(Zero);
        for (var i = 0; i < 60_000; i++)
        {
            _track.Write(At(i * 0.01 * speed), Sound(Packet));
        }

        var written = Written();
        Assert.InRange(written.Length / (double)Rate, 600 * speed - 0.03, 600 * speed + 0.03);
        Assert.DoesNotContain((short)0, written);
    }

    [Fact]
    public void Silence_is_written_while_nothing_plays_and_never_twice()
    {
        _track.FillTo(At(1)); // the start is not known yet
        Assert.Equal(0, _output.Length);

        _track.StartAt(Zero);
        _track.FillTo(At(3));
        Assert.Equal(3 * Rate, Written().Length);

        _track.Write(At(2.995), Sound(Packet)); // reaches half way into what was filled
        Assert.Equal(3 * Rate + Packet / 2, Written().Length);
        Assert.Equal(3 * Rate, Array.FindIndex(Written(), s => s != 0));
    }
}
