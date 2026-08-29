using Mod2Heartbeat.Core.Conversion;
using Mod2Heartbeat.Core.Heartbeat;
using Mod2Heartbeat.Core.Intermediate;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Tests;

public class ConversionTests
{
    private static IntermediateSong UnpackExample()
    {
        var mod = TestData.ExampleMod();
        return new ModUnpacker().Unpack(mod, "chip_075.mod");
    }

    [Fact]
    public void UnpackerResamplesSamplesTo44100Hz()
    {
        var song = UnpackExample();

        Assert.Equal(3, song.Samples.Count);
        foreach (var sample in song.Samples)
        {
            Assert.Equal(HeartbeatFormat.NominalSampleRate, sample.SampleRate);
            Assert.True(sample.HasData);
        }

        // 138 MOD bytes at 8287 Hz become roughly 138 * 44100 / 8287 frames.
        var first = song.Samples[0];
        Assert.InRange(first.Pcm.Length, 730, 740);
        Assert.True(first.IsLooped);
        Assert.InRange(first.LoopStart, 50, 56);
    }

    [Fact]
    public void UnpackerGivesEverySampleItsOwnFileName()
    {
        var song = UnpackExample();
        var names = song.Samples.Select(s => s.FileName).ToArray();

        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.EndsWith(".wav", n, StringComparison.Ordinal));
    }

    [Fact]
    public void UnpackerFallsBackToSampleNumberedFileNames()
    {
        var mod = new ModFile
        {
            Title = "t",
            Channels = 4,
            FormatTag = "M.K.",
            Order = [0],
            RestartPosition = 0,
            Patterns = [new ModPattern(64, 4)],
            Samples =
            [
                new ModSample
                {
                    Name = "***",
                    Length = 4,
                    FineTune = 0,
                    Volume = 64,
                    RepeatStart = 0,
                    RepeatLength = 0,
                    Data = [1, 2, 3, 4],
                },
            ],
        };

        var song = new ModUnpacker().Unpack(mod, "t.mod");

        Assert.Equal("sample0.wav", song.Samples[0].FileName);
    }

    [Fact]
    public void ModMessageIsCollectedAsTheDescription()
    {
        var song = UnpackExample();

        Assert.Equal(4, song.Description.Count);
        Assert.Contains(song.Description, l => l.Contains("chipped by", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(song.Description, l => l.Contains("16/02-1995", StringComparison.Ordinal));
    }

    [Fact]
    public void AuthorIsGuessedFromTheModMessage()
    {
        Assert.Equal("a2", UnpackExample().Author);
    }

    [Theory]
    [InlineData("music by zoltar", "zoltar")]
    [InlineData("*** composed by: The Dude ***", "The Dude")]
    [InlineData("nothing here at all", "")]
    public void AuthorHeuristicHandlesCommonCreditLines(string line, string expected)
    {
        var mod = new ModFile
        {
            Title = string.Empty,
            Channels = 4,
            FormatTag = "M.K.",
            Order = [0],
            RestartPosition = 0,
            Patterns = [new ModPattern(64, 4)],
            Samples =
            [
                new ModSample { Name = line, Length = 0, FineTune = 0, Volume = 64, RepeatStart = 0, RepeatLength = 0, Data = [] },
            ],
        };

        Assert.Equal(expected, new ModUnpacker().Unpack(mod, "t.mod").Author);
    }

    [Fact]
    public void DescriptionAndAuthorReachTheHeartbeatSong()
    {
        var source = UnpackExample();
        var heartbeat = new SongConverter().Convert(source);

        Assert.Equal("a2", heartbeat.Author);

        var notepad = heartbeat.Notepad.Split('\n');
        Assert.True(notepad.Length <= 25);
        Assert.All(notepad, l => Assert.True(l.Length <= 40));
        foreach (string line in source.Description)
        {
            Assert.Contains(notepad, l => l == line);
        }
    }

    [Fact]
    public void ExplicitAuthorOptionWins()
    {
        var heartbeat = new SongConverter(new ConversionOptions { Author = "me" }).Convert(UnpackExample());

        Assert.Equal("me", heartbeat.Author);
    }

    [Fact]
    public void ConvertsTheExampleModuleIntoAPlayableSong()
    {
        var song = UnpackExample();
        var converter = new SongConverter();
        var heartbeat = converter.Convert(song);

        // Two Heartbeat rows per MOD row, so every 64 row MOD pattern becomes two patterns.
        Assert.Equal(2, converter.Report.Subdivision);
        Assert.Equal(14, heartbeat.Patterns.Count);
        Assert.Equal(250, heartbeat.Bpm);
        Assert.InRange(heartbeat.Slots.Count, 3, HeartbeatFormat.MaxSampleSlots);

        // Sequencer: eight positions of two patterns each, then the loop marker.
        Assert.Equal(0xFF, heartbeat.SequencerPatterns[16]);
        for (int i = 0; i < 16; i++)
        {
            Assert.InRange(heartbeat.SequencerPatterns[i], 1, heartbeat.Patterns.Count);
        }

        // Only the four used Ultimate Audio channels are audible, SIDs stay silent.
        Assert.Equal(0x0F, heartbeat.SequencerUltMutes[0]);
        Assert.Equal(0x00, heartbeat.SequencerSidMutes[0]);

        // The first pattern of the song starts with C-1 on channel 1.
        var (note, value) = heartbeat.Patterns[0].Get(0, HeartbeatFormat.UltimateAudioColumn(0));
        Assert.Equal(HeartbeatFormat.NoteC4 - 12, note);
        Assert.InRange(value, 1, heartbeat.Slots.Count);
    }

    [Fact]
    public void OneRowPerModRowCanBeForced()
    {
        var converter = new SongConverter(new ConversionOptions { Subdivision = 1 });
        var heartbeat = converter.Convert(UnpackExample());

        Assert.Equal(1, converter.Report.Subdivision);
        Assert.Equal(7, heartbeat.Patterns.Count);
        Assert.Equal(125, heartbeat.Bpm);
        Assert.Equal(0xFF, heartbeat.SequencerPatterns[8]);
    }

    [Fact]
    public void EveryEmittedNoteStaysInsideThePlayerFrequencyTable()
    {
        var heartbeat = new SongConverter().Convert(UnpackExample());

        foreach (var pattern in heartbeat.Patterns)
        {
            for (int ch = 0; ch < HeartbeatFormat.UltimateAudioChannels; ch++)
            {
                int lastSlot = 0;
                for (int row = 0; row < HeartbeatFormat.PatternRows; row++)
                {
                    var (note, value) = pattern.Get(row, HeartbeatFormat.UltimateAudioColumn(ch));
                    if (note is < HeartbeatFormat.MinNote or > HeartbeatFormat.MaxNote)
                    {
                        continue;
                    }

                    // Value 0 is a tied note, which keeps the sound of the previous note.
                    if (value > 0)
                    {
                        lastSlot = value;
                    }

                    if (lastSlot == 0)
                    {
                        continue;
                    }

                    var slot = heartbeat.Slots[lastSlot - 1];
                    int linear = note + HeartbeatFormat.NoteFrequencyBias + slot.NotePitch;
                    Assert.InRange(linear, 0, HeartbeatFormat.MaxLinearNote);
                }
            }
        }
    }

    [Fact]
    public void OnlyDefinedTrackCommandsAreEmitted()
    {
        var heartbeat = new SongConverter().Convert(UnpackExample());

        foreach (var pattern in heartbeat.Patterns)
        {
            for (int row = 0; row < HeartbeatFormat.PatternRows; row++)
            {
                for (int ch = 0; ch < HeartbeatFormat.UltimateAudioChannels; ch++)
                {
                    byte note = pattern.Get(row, HeartbeatFormat.UltimateAudioColumn(ch)).Note;
                    if (note >= 0x80)
                    {
                        Assert.InRange(note, HeartbeatFormat.CmdPan, HeartbeatFormat.CmdKillExt);
                    }
                }

                byte command = pattern.Get(row, HeartbeatFormat.CommandColumn).Note;
                if (command != 0)
                {
                    Assert.InRange(command, HeartbeatFormat.CmdPan, HeartbeatFormat.CmdKillExt);
                }
            }
        }
    }

    [Fact]
    public void VolumeSlidesAndVibratoBecomeTrackCommands()
    {
        var converter = new SongConverter();
        var heartbeat = converter.Convert(UnpackExample());

        // The example module is full of volume slides and vibrato, which now survive as commands.
        Assert.True(converter.Report.Commands > 100, $"only {converter.Report.Commands} commands were emitted");

        var used = new HashSet<byte>();
        foreach (var pattern in heartbeat.Patterns)
        {
            for (int row = 0; row < HeartbeatFormat.PatternRows; row++)
            {
                for (int ch = 0; ch < HeartbeatFormat.UltimateAudioChannels; ch++)
                {
                    byte note = pattern.Get(row, HeartbeatFormat.UltimateAudioColumn(ch)).Note;
                    if (note >= 0x80)
                    {
                        used.Add(note);
                    }
                }
            }
        }

        Assert.Contains((byte)HeartbeatFormat.CmdVolume, used);
        Assert.Contains((byte)HeartbeatFormat.CmdFineTune, used);
    }

    [Theory]
    [InlineData(125, 6, 125)]
    [InlineData(125, 3, 250)]
    [InlineData(125, 12, 63)]  // clamped to the 64 BPM minimum after rounding
    public void ConvertsModTempoAndSpeedToHeartbeatBpm(int tempo, int speed, int expected)
    {
        var song = UnpackExample();
        song.Bpm = tempo;
        song.Speed = speed;

        int bpm = new SongConverter(new ConversionOptions { Subdivision = 1 }).Convert(song).Bpm;

        Assert.Equal(Math.Max(64, expected), bpm);
    }

    [Fact]
    public void SubdivisionIsDroppedWhenTheTempoWouldNotFit()
    {
        var song = UnpackExample();
        song.Speed = 3;   // 250 bpm, doubling would exceed the 319 bpm limit

        var converter = new SongConverter();
        var heartbeat = converter.Convert(song);

        Assert.Equal(1, converter.Report.Subdivision);
        Assert.Equal(250, heartbeat.Bpm);
    }

    [Fact]
    public void SetVolumeBecomesASampleSlotCopyThatSharesTheSampleData()
    {
        var heartbeat = new SongConverter().Convert(UnpackExample());

        var groups = heartbeat.Slots.GroupBy(s => s.Data).Where(g => g.Count() > 1).ToList();
        Assert.NotEmpty(groups);
        foreach (var group in groups)
        {
            Assert.True(group.Select(s => s.Volume).Distinct().Count() > 1);
        }
    }

    [Fact]
    public void AmigaPanningSpreadsTheChannels()
    {
        var heartbeat = new SongConverter(new ConversionOptions { AmigaPanning = true })
            .Convert(UnpackExample());

        Assert.Contains(heartbeat.Slots, s => s.Pan < 8);
        Assert.Contains(heartbeat.Slots, s => s.Pan > 8);
    }

    [Fact]
    public void KeepsTheBusiestChannelsWhenThereAreTooMany()
    {
        // Spread the example over the odd channels of an eight channel song, so the even ones are
        // empty and the converter has to drop one of them rather than a channel that plays notes.
        var song = UnpackExample();
        var widened = new List<IntermediatePattern>();
        foreach (var pattern in song.Patterns)
        {
            var target = new IntermediatePattern(pattern.Rows, 8);
            for (int row = 0; row < pattern.Rows; row++)
            {
                for (int ch = 0; ch < pattern.Channels; ch++)
                {
                    target[row, (ch * 2) + 1] = pattern[row, ch];
                }
            }

            widened.Add(target);
        }

        song.Patterns.Clear();
        song.Patterns.AddRange(widened);
        song.Channels = 8;

        var converter = new SongConverter();
        var heartbeat = converter.Convert(song);

        Assert.Contains(converter.Report.Warnings, w => w.Contains("channel(s) 7") && w.Contains("8 channels"));
        Assert.Equal(0x7F, heartbeat.SequencerUltMutes[0]);
    }

    [Fact]
    public void SampleOffsetsBecomeCroppedOneShotCopies()
    {
        var song = UnpackExample();
        var played = new HashSet<int>();
        foreach (var p in song.Patterns)
        {
            for (int row = 0; row < p.Rows; row++)
            {
                for (int ch = 0; ch < p.Channels; ch++)
                {
                    var cell = p[row, ch];
                    if (cell.Note >= 0 && cell.Sample > 0 && cell.Effect is not (0x03 or 0x05))
                    {
                        played.Add(cell.Sample);
                    }
                }
            }
        }

        var sample = song.Samples
            .Where(s => s.HasData && played.Contains(s.Id))
            .OrderByDescending(s => s.Pcm.Length)
            .First();
        sample.LoopStart = -1;
        sample.LoopEnd = -1;
        sample.Pcm = new short[40000];

        double ratio = sample.SampleRate / sample.SourceRate;
        const int parameter = 4;

        // Give every trigger of one sample a 9xx offset.
        bool placed = false;
        foreach (var pattern in song.Patterns)
        {
            for (int row = 0; row < pattern.Rows; row++)
            {
                for (int ch = 0; ch < pattern.Channels; ch++)
                {
                    var cell = pattern[row, ch];
                    if (cell.Note < 0 || cell.Sample != sample.Id || cell.Effect is 0x03 or 0x05)
                    {
                        continue;
                    }

                    cell.Effect = 0x09;
                    cell.Parameter = parameter;
                    pattern[row, ch] = cell;
                    placed = true;
                }
            }
        }

        Assert.True(placed, "the example has no plain note to put a sample offset on");

        var heartbeat = new SongConverter().Convert(song);
        int expected = (int)Math.Round(parameter * 256 * ratio) * 2;
        var cropped = heartbeat.Slots.Where(s => s.LoopMode == 3).ToList();

        Assert.NotEmpty(cropped);
        Assert.All(cropped, s =>
        {
            Assert.Equal(expected, s.LoopStart);
            Assert.True(s.LoopEnd > s.LoopStart);
        });
    }

    [Fact]
    public void ALongSlideStaysInTuneWhenTheBaseNoteIsRebased()
    {
        var song = UnpackExample();
        var sample = song.Samples.First(s => s.HasData);

        // One channel, one note, then a downward portamento that runs far past the +-2 semitone
        // range of the Fi command, so the converter has to re-base with tied notes.
        var pattern = new IntermediatePattern(64, song.Channels);
        pattern[0, 0] = new IntermediateCell { Note = 36, Sample = sample.Id, Effect = 0, Parameter = 0 };
        for (int row = 1; row < 64; row++)
        {
            pattern[row, 0] = new IntermediateCell { Note = -1, Effect = 0x02, Parameter = 12 };
        }

        song.Patterns.Clear();
        song.Patterns.Add(pattern);
        song.Order.Clear();
        song.Order.Add(0);

        var converter = new SongConverter();
        var heartbeat = converter.Convert(song);
        int subdivision = converter.Report.Subdivision;

        var reference = new ModPlayback(song, new ConversionReport(), subdivision, false)
        {
            Tempo = song.Bpm,
            Speed = song.Speed,
        }.Play(pattern);

        double worst = 0;
        int note = 0;
        int fine = 0;
        int slotFine = 0;
        for (int row = 0; row < reference.Length; row++)
        {
            var cell = heartbeat.Patterns[row / HeartbeatFormat.PatternRows]
                .Get(row % HeartbeatFormat.PatternRows, HeartbeatFormat.UltimateAudioColumn(0));

            if (cell.Note is > 0 and < 0x80)
            {
                note = cell.Note;
                if (cell.Value > 0)
                {
                    slotFine = heartbeat.Slots[cell.Value - 1].FineTune;
                    fine = slotFine;
                }
            }
            else if (cell.Note == HeartbeatFormat.CmdFineTune)
            {
                fine = (sbyte)cell.Value;
            }

            if (note == 0)
            {
                continue;
            }

            double played = note + ((fine - slotFine) / 64.0);
            double wanted = ModUnpacker.HeartbeatNote(0) + reference.Frames[row, 0].Pitch;
            worst = Math.Max(worst, Math.Abs(played - wanted));
        }

        Assert.True(worst < 1.0, $"the slide drifts {worst:0.00} semitone(s) out of tune");
    }

    [Fact]
    public void BuildsAnImageThatFitsTheReuLayout()
    {
        var heartbeat = new SongConverter().Convert(UnpackExample());
        byte[] image = HeartbeatWriter.Build(heartbeat);

        Assert.Equal(0, image.Length % HeartbeatFormat.BankSize);
        Assert.True(image.Length >= HeartbeatFormat.FirstSampleBank * HeartbeatFormat.BankSize);

        foreach (var slot in heartbeat.Slots)
        {
            Assert.InRange(slot.Data.Bank, HeartbeatFormat.FirstSampleBank, HeartbeatFormat.MaxSampleBank);
            Assert.True((slot.Data.Bank * HeartbeatFormat.BankSize) + slot.Data.ByteLength <= image.Length);
        }
    }

    [Fact]
    public void TheFirstSequencerStepPointsAtAPatternWithNotesOnItsFirstRow()
    {
        var heartbeat = new SongConverter().Convert(UnpackExample());
        byte[] image = HeartbeatWriter.Build(heartbeat);

        int pattern = heartbeat.SequencerPatterns[0];
        Assert.InRange(pattern, 1, HeartbeatFormat.MaxPatterns);

        int row0 = HeartbeatFormat.PatternAddress(pattern);
        bool note = false;
        for (int channel = 0; channel < HeartbeatFormat.UltimateAudioChannels; channel++)
        {
            byte value = image[row0 + HeartbeatFormat.UltimateAudioColumn(channel)];
            if (value is > 0 and < 0x80)
            {
                note = true;
            }
        }

        Assert.True(note, $"pattern {pattern} has no note on row 0");
    }

    [Fact]
    public void CorrectionCommandsOnlyUseTheSupportedTrackCommands()
    {
        var heartbeat = new SongConverter().Convert(UnpackExample());

        var used = new HashSet<byte>();
        foreach (var pattern in heartbeat.Patterns)
        {
            for (int row = 0; row < HeartbeatFormat.PatternRows; row++)
            {
                for (int channel = 0; channel < HeartbeatFormat.UltimateAudioChannels; channel++)
                {
                    byte value = pattern.Data[(row * HeartbeatFormat.RowBytes)
                        + HeartbeatFormat.UltimateAudioColumn(channel)];
                    if (value >= 0x80)
                    {
                        used.Add(value);
                    }
                }
            }
        }

        Assert.NotEmpty(used);
        Assert.All(used, c => Assert.Contains((int)c, new[]
        {
            HeartbeatFormat.CmdVolume, HeartbeatFormat.CmdFineTune, HeartbeatFormat.CmdPan,
        }));
    }
}
