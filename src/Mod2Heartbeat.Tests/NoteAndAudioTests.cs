using Mod2Heartbeat.Core.Audio;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Tests;

public class NoteAndAudioTests
{
    [Theory]
    [InlineData(856, 12)]  // C-1
    [InlineData(428, 24)]  // C-2
    [InlineData(214, 36)]  // C-3
    [InlineData(113, 47)]  // B-3
    [InlineData(0, -1)]
    public void MapsAmigaPeriodsToNotes(int period, int expected) =>
        Assert.Equal(expected, ModNotes.PeriodToNote(period, 0));

    [Fact]
    public void MiddleRateMatchesTheAmigaClock() =>
        Assert.Equal(8287.14, ModNotes.MiddleRate, 2);

    [Theory]
    [InlineData(24, "C-2")]
    [InlineData(25, "C#2")]
    [InlineData(47, "B-3")]
    public void FormatsAndParsesNoteNames(int index, string name)
    {
        Assert.Equal(name, ModNotes.NoteName(index));
        Assert.Equal(index, ModNotes.ParseNoteName(name));
    }

    [Fact]
    public void ParsesEmptyNote() => Assert.Equal(-1, ModNotes.ParseNoteName("---"));

    [Fact]
    public void FinetuneShiftsThePeriodTable()
    {
        Assert.True(ModNotes.PeriodOf(24, 7) < ModNotes.PeriodOf(24, 0));
        Assert.True(ModNotes.PeriodOf(24, -8) > ModNotes.PeriodOf(24, 0));
    }

    [Fact]
    public void ResamplingScalesTheLength()
    {
        var source = new sbyte[100];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = (sbyte)(Math.Sin(i / 8.0) * 100);
        }

        Assert.Equal(200, Resampler.Resample(source, 2.0).Length);
        Assert.Equal(50, Resampler.Resample(source, 0.5).Length);
    }

    [Fact]
    public void ResamplingByOnePreservesTheSignalScaledTo16Bit()
    {
        sbyte[] source = [0, 64, -64, 127, -128];
        short[] result = Resampler.Resample(source, 1.0);

        Assert.Equal(new short[] { 0, 16384, -16384, 32512, -32768 }, result);
    }

    [Fact]
    public void ResamplingPreservesAmplitude()
    {
        var source = new sbyte[512];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = (sbyte)(Math.Sin(i / 20.0) * 100);
        }

        short[] result = Resampler.Resample(source, 5.3218);
        int peak = result.Skip(64).Take(result.Length - 128).Max(Math.Abs);

        Assert.InRange(peak, 100 * 256 * 0.9, 100 * 256 * 1.1);
    }

    [Fact]
    public void WavFilesRoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".wav");
        try
        {
            short[] samples = [0, 1000, -1000, short.MaxValue, short.MinValue];
            WavFile.Write(path, samples, 44100);

            (short[] read, int rate) = WavFile.Read(path);

            Assert.Equal(44100, rate);
            Assert.Equal(samples, read);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
