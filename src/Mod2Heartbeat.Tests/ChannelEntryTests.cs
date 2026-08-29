using Mod2Heartbeat.Core.Conversion;
using Mod2Heartbeat.Core.Heartbeat;
using Mod2Heartbeat.Core.Intermediate;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Tests;

/// <summary>
/// A MOD channel keeps its sample across pattern boundaries, so a note that names no sample plays
/// whatever the channel last had. Patterns are converted one at a time, so that state has to be
/// reconstructed from the order list.
/// </summary>
public class ChannelEntryTests
{
    [Fact]
    public void EntryScannerCarriesTheSampleOfThePreviousPattern()
    {
        var song = new IntermediateSong { Channels = 2 };
        song.Order.AddRange([0, 1]);
        song.Patterns.Add(new IntermediatePattern(4, 2));
        song.Patterns.Add(new IntermediatePattern(4, 2));
        song.Patterns[0][1, 0] = new IntermediateCell { Note = 24, Sample = 3 };
        song.Patterns[0][2, 1] = new IntermediateCell { Note = 24, Sample = 5 };

        var entry = ChannelEntryScanner.Scan(song);

        Assert.Equal([0, 0], entry[0]!);
        Assert.Equal([3, 5], entry[1]!);
    }

    [Fact]
    public void UnpackerUsesTheFinetuneOfTheCarriedSample()
    {
        // Finetune -8 is a full semitone down, so the same period rounds to a different note
        // depending on whether the carried sample is taken into account.
        var mod = BuildModule(fineTune: -8);
        var song = new ModUnpacker().Unpack(mod, "test");

        Assert.Equal(24, song.Patterns[0][0, 0].Note);
        Assert.Equal(24, song.Patterns[1][0, 0].Note);
    }

    [Fact]
    public void PlaybackSeedsChannelsWithTheCarriedSample()
    {
        var song = BuildSong();
        var engine = new ModPlayback(song, new ConversionReport(), subdivision: 1, amigaPanning: false);

        var withoutCarry = engine.Play(song.Patterns[1], null);
        var withCarry = engine.Play(song.Patterns[1], [1, 0, 0, 0]);

        Assert.True(withoutCarry.Frames[0, 0].Silent);
        Assert.False(withCarry.Frames[0, 0].Silent);
        Assert.True(withCarry.Frames[0, 0].Trigger);
        Assert.Equal(1, withCarry.Frames[0, 0].Sample);
    }

    [Fact]
    public void ConverterKeepsNotesThatRelyOnASampleFromAnEarlierPattern()
    {
        var song = BuildSong();
        var converter = new SongConverter();
        var heartbeat = converter.Convert(song);

        Assert.DoesNotContain(converter.Report.Warnings, w => w.Contains("without a usable sample"));

        // Both positions play the same note with the same sample, so the two MOD patterns convert
        // to the same Heartbeat pattern and the sequencer plays it twice.
        int stepsPerPosition = converter.Report.Subdivision;
        Assert.Equal(heartbeat.SequencerPatterns[0], heartbeat.SequencerPatterns[stepsPerPosition]);
        var (note, sound) = heartbeat.Patterns[heartbeat.SequencerPatterns[0] - 1]
            .Get(0, HeartbeatFormat.UltimateAudioColumn(0));
        Assert.NotEqual(0, note);
        Assert.NotEqual(0, sound);
    }

    private static ModFile BuildModule(int fineTune)
    {
        var samples = new List<ModSample>();
        for (int i = 0; i < 31; i++)
        {
            samples.Add(new ModSample
            {
                Name = $"sample {i + 1}",
                Length = i == 0 ? 512 : 0,
                FineTune = i == 0 ? fineTune : 0,
                Volume = 64,
                RepeatStart = 0,
                RepeatLength = 0,
                Data = i == 0 ? new sbyte[512] : [],
            });
        }

        int period = (int)Math.Round(ModNotes.PeriodOf(24, fineTune));
        var first = new ModPattern(64, 4);
        first[0, 0] = new ModCell(1, period, 0, 0);
        var second = new ModPattern(64, 4);
        second[0, 0] = new ModCell(0, period, 0, 0);

        return new ModFile
        {
            Title = "carry",
            Channels = 4,
            Samples = samples,
            Patterns = [first, second],
            Order = [0, 1],
            RestartPosition = 0,
            FormatTag = "M.K.",
        };
    }

    private static IntermediateSong BuildSong()
    {
        var song = new IntermediateSong { Channels = 4, Rows = 64 };
        song.Samples.Add(new IntermediateSample
        {
            Id = 1,
            FileName = "sample1.wav",
            Pcm = new short[1024],
        });

        song.Order.AddRange([0, 1]);
        song.Patterns.Add(new IntermediatePattern(64, 4));
        song.Patterns.Add(new IntermediatePattern(64, 4));
        song.Patterns[0][0, 0] = new IntermediateCell { Note = 24, Sample = 1 };
        song.Patterns[1][0, 0] = new IntermediateCell { Note = 24, Sample = 0 };

        return song;
    }
}
