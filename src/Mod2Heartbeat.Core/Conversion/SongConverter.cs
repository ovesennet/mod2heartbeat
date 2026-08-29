using System.Globalization;
using System.Text;
using Mod2Heartbeat.Core.Heartbeat;
using Mod2Heartbeat.Core.Intermediate;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Core.Conversion;

/// <summary>
/// Converts the editable intermediate song into a Heartbeat Soundtracker song.
/// <para>
/// Heartbeat has no effect column: a pattern cell holds either a note or one track command. The
/// converter therefore plays the MOD tick by tick (see <see cref="ModPlayback"/>), and on every row
/// where a channel has no note it emits the single command that best corrects the difference
/// between what the MOD would sound like and what the Heartbeat channel is currently doing:
/// <c>Vo</c> for volume, <c>Fi</c> for pitch (finetune, +/- 2 semitones in 1/64 semitone steps),
/// <c>Pa</c> for panning, and a tied note (note without a sample number) to re-base the pitch when
/// a slide travels further than <c>Fi</c> reaches.
/// </para>
/// </summary>
public sealed class SongConverter
{
    private const string DefaultAuthor = "Converted with mod2hb";

    /// <summary>Volume quantisation used for sample slot copies, the rest is corrected with Vo.</summary>
    private const int SlotVolumeStep = 4;

    /// <summary>Pitch error that is worth spending a command on, in 1/64 semitones.</summary>
    private const int PitchThreshold = 4;

    /// <summary>
    /// How a pitch error in 1/64 semitones compares with a volume error in Heartbeat volume units
    /// when only one of them can be corrected on a row. Being out of tune is more objectionable
    /// than being slightly too loud, so half a volume unit per 1/64 semitone: a quarter of a
    /// semitone (16 units) then outweighs a volume error of 8.
    /// </summary>
    private const double PitchWeight = 0.5;

    /// <summary>
    /// Heartbeat loop mode 3: play from LoopStart to LoopEnd once, without looping. Used to
    /// reproduce the MOD sample offset effect (9xx) with a copy of the sample.
    /// </summary>
    private const int CroppedOneShot = 3;

    private readonly ConversionOptions _options;
    private ConversionReport _report = new();

    /// <summary>False after a retry that gave up sample offsets to fit the pattern limit.</summary>
    private bool _useOffsets = true;

    /// <summary>Source channels that are converted, in output order. See <see cref="ChooseChannels"/>.</summary>
    private int[] _channels = [];

    public SongConverter(ConversionOptions? options = null) => _options = options ?? new ConversionOptions();

    public ConversionReport Report => _report;

    private readonly record struct SlotKey(int Sample, int Volume, int Pan, int Offset);

    /// <summary>What the Heartbeat channel is currently doing, so corrections can be computed.</summary>
    private struct ChannelState
    {
        public int Volume;
        public int Pan;
        public int FineTune;
        public int SlotFineTune;
        public double BaseNote;
        public bool Playing;
    }

    public HeartbeatSong Convert(IntermediateSong source)
    {
        ArgumentNullException.ThrowIfNull(source);

        try
        {
            return ConvertCore(source);
        }
        catch (PatternOverflowException) when (_useOffsets)
        {
            // Offset copies of a sample make otherwise identical patterns differ, so they can push
            // a song over the pattern limit. Losing the effect is better than losing the song.
            _useOffsets = false;
            _report = new ConversionReport();
            var song = ConvertCore(source);
            _report.Warn("Sample offsets (9xx) were dropped so that the song fits into "
                + $"{HeartbeatFormat.MaxPatterns} patterns.");
            return song;
        }
    }

    private HeartbeatSong ConvertCore(IntermediateSong source)
    {
        if (source.Channels < 1)
        {
            throw new InvalidOperationException("The song has no channels.");
        }

        if (source.Order.Count == 0)
        {
            throw new InvalidOperationException("The song has an empty pattern order.");
        }

        var patternOrder = BuildPatternOrder(source, out var patternMap);
        int subdivision = ChooseSubdivision(source, patternOrder.Count);
        _report.Subdivision = subdivision;
        _channels = ChooseChannels(source, patternOrder);

        var song = new HeartbeatSong
        {
            Title = Truncate(source.Title, 31),
            Author = Truncate(
                _options.Author ?? (string.IsNullOrWhiteSpace(source.Author) ? DefaultAuthor : source.Author), 31),
            DefaultPatternLength = HeartbeatFormat.PatternRows,
            Bpm = ComputeBpm(source.Bpm, source.Speed, subdivision),
        };

        for (int i = 0; i < song.ChannelNames.Length; i++)
        {
            song.ChannelNames[i] = i < _channels.Length ? $"Track {_channels[i] + 1}" : "-";
        }

        var entryTempo = ScanEntryTempo(source);
        var entrySamples = ChannelEntryScanner.Scan(source);
        var playbacks = new Dictionary<int, PatternPlayback>();
        foreach (int index in patternOrder)
        {
            var (tempo, speed) = entryTempo.GetValueOrDefault(index, (source.Bpm, source.Speed));
            var engine = new ModPlayback(source, _report, subdivision, _options.AmigaPanning)
            {
                Tempo = tempo,
                Speed = speed,
            };

            playbacks[index] = engine.Play(source.Patterns[index], entrySamples[index]);
        }

        var slots = AllocateSlots(source, patternOrder, playbacks, song);

        bool needsPatternLength = patternOrder
            .Any(index => ChunkLengths(playbacks[index].Length).Any(l => l != HeartbeatFormat.PatternRows));

        var chunkMap = new Dictionary<int, List<int>>();
        var byContent = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (int index in patternOrder)
        {
            var chunks = EmitPattern(source, playbacks[index], slots, subdivision, needsPatternLength);
            var numbers = new List<int>(chunks.Count);
            foreach (var chunk in chunks)
            {
                string key = System.Convert.ToBase64String(chunk.Data);
                if (byContent.TryGetValue(key, out int existing))
                {
                    numbers.Add(existing);
                    continue;
                }

                song.Patterns.Add(chunk);
                byContent[key] = song.Patterns.Count;
                numbers.Add(song.Patterns.Count);
            }

            chunkMap[index] = numbers;
        }

        if (song.Patterns.Count > HeartbeatFormat.MaxPatterns)
        {
            throw new PatternOverflowException(
                $"The song needs {song.Patterns.Count} patterns, Heartbeat Soundtracker supports " +
                $"{HeartbeatFormat.MaxPatterns}.");
        }

        BuildSequencer(source, song, patternMap, patternOrder, chunkMap);

        song.Notepad = BuildNotepad(source, song);

        _report.Patterns = song.Patterns.Count;
        _report.SampleSlots = song.Slots.Count;

        return song;
    }

    /// <summary>
    /// Two Heartbeat rows per MOD row double the resolution of every effect and give a free cell
    /// next to every note, at the price of twice the patterns, steps and BPM.
    /// </summary>
    private int ChooseSubdivision(IntermediateSong source, int patterns)
    {
        int wanted = _options.Subdivision ?? 2;
        if (wanted <= 1)
        {
            return 1;
        }

        int bpm = ComputeBpm(source.Bpm, source.Speed, 1);
        int rowsPerPattern = source.Patterns.Take(1).Select(p => p.Rows).FirstOrDefault(HeartbeatFormat.PatternRows);
        int chunks = Math.Max(1, (rowsPerPattern * 2) / HeartbeatFormat.PatternRows);

        if (source.Speed < 2)
        {
            _report.Warn("Speed 1 leaves no room for a second row per MOD row, using one row per MOD row.");
            return 1;
        }

        if (bpm * 2 > HeartbeatFormat.MaxBpm)
        {
            _report.Warn(
                $"{bpm * 2} bpm would be over the {HeartbeatFormat.MaxBpm} bpm limit, " +
                "using one Heartbeat row per MOD row.");
            return 1;
        }

        if (patterns * chunks > HeartbeatFormat.MaxPatterns)
        {
            _report.Warn(
                $"{patterns} patterns do not fit twice into the {HeartbeatFormat.MaxPatterns} pattern limit, " +
                "using one Heartbeat row per MOD row. Effects are followed at half the resolution.");
            return 1;
        }

        if (source.Order.Count * chunks >= HeartbeatFormat.MaxSequencerSteps - 1)
        {
            _report.Warn(
                "The song has too many positions to double them, using one Heartbeat row per MOD row.");
            return 1;
        }

        return 2;
    }

    /// <summary>
    /// Picks the source channels to convert. Heartbeat has 7 Ultimate Audio channels, so a module
    /// with more keeps the 7 busiest ones — dropping the sparsest channels loses the least music.
    /// Dropped channels are still played by the effect engine, so their tempo changes, pattern
    /// breaks and position jumps still apply.
    /// </summary>
    private int[] ChooseChannels(IntermediateSong source, List<int> patternOrder)
    {
        if (source.Channels <= HeartbeatFormat.UltimateAudioChannels)
        {
            return [.. Enumerable.Range(0, source.Channels)];
        }

        var notes = new int[source.Channels];
        foreach (int index in patternOrder)
        {
            var pattern = source.Patterns[index];
            for (int row = 0; row < pattern.Rows; row++)
            {
                for (int ch = 0; ch < pattern.Channels && ch < notes.Length; ch++)
                {
                    if (pattern[row, ch].Note >= 0)
                    {
                        notes[ch]++;
                    }
                }
            }
        }

        int[] kept = [.. Enumerable.Range(0, source.Channels)
            .OrderByDescending(ch => notes[ch])
            .ThenBy(ch => ch)
            .Take(HeartbeatFormat.UltimateAudioChannels)
            .Order()];

        var dropped = Enumerable.Range(0, source.Channels).Except(kept).ToList();
        int lost = dropped.Sum(ch => notes[ch]);
        int total = notes.Sum();

        _report.Warn(
            $"The song has {source.Channels} channels and Heartbeat Soundtracker has " +
            $"{HeartbeatFormat.UltimateAudioChannels}, so channel(s) " +
            $"{string.Join(", ", dropped.Select(ch => ch + 1))} were dropped: " +
            $"{lost} of {total} notes ({(total == 0 ? 0 : 100.0 * lost / total):0.#}%) are missing.");

        return kept;
    }

    /// <summary>Tempo and speed at the first use of every pattern, following the order.</summary>
    private static Dictionary<int, (int Tempo, int Speed)> ScanEntryTempo(IntermediateSong source)
    {
        var result = new Dictionary<int, (int, int)>();
        int tempo = source.Bpm;
        int speed = source.Speed;

        foreach (int index in source.Order)
        {
            if (index < 0 || index >= source.Patterns.Count)
            {
                continue;
            }

            result.TryAdd(index, (tempo, speed));

            var pattern = source.Patterns[index];
            for (int row = 0; row < pattern.Rows; row++)
            {
                for (int ch = 0; ch < pattern.Channels; ch++)
                {
                    var cell = pattern[row, ch];
                    if (cell.Effect != 0x0F || cell.Parameter == 0)
                    {
                        continue;
                    }

                    if (cell.Parameter < 0x20)
                    {
                        speed = cell.Parameter;
                    }
                    else
                    {
                        tempo = cell.Parameter;
                    }
                }
            }
        }

        return result;
    }

    private static IEnumerable<int> ChunkLengths(int rows)
    {
        for (int start = 0; start < rows; start += HeartbeatFormat.PatternRows)
        {
            yield return Math.Min(HeartbeatFormat.PatternRows, rows - start);
        }
    }

    /// <summary>Turns one played source pattern into one or more 64 row Heartbeat patterns.</summary>
    private List<HeartbeatPattern> EmitPattern(
        IntermediateSong source,
        PatternPlayback playback,
        SlotTable slots,
        int subdivision,
        bool needsPatternLength)
    {
        var lengths = ChunkLengths(playback.Length).ToList();
        var chunks = lengths.Select(_ => new HeartbeatPattern()).ToList();

        if (needsPatternLength)
        {
            for (int i = 0; i < chunks.Count; i++)
            {
                chunks[i].Set(0, HeartbeatFormat.CommandColumn, HeartbeatFormat.CmdPatternLength, lengths[i]);
            }
        }

        foreach (var (row, value) in playback.TempoChanges)
        {
            if (row >= playback.Length)
            {
                continue;
            }

            int bpm = ComputeBpm(value.Tempo, value.Speed, subdivision);
            var chunk = chunks[row / HeartbeatFormat.PatternRows];
            int local = row % HeartbeatFormat.PatternRows;
            if (chunk.Get(local, HeartbeatFormat.CommandColumn).Note != 0)
            {
                _report.Warn("A tempo change collided with the pattern length command and was dropped.");
                continue;
            }

            chunk.Set(local, HeartbeatFormat.CommandColumn, HeartbeatFormat.CmdBpmTempo, bpm - HeartbeatFormat.MinBpm);
        }

        for (int i = 0; i < _channels.Length; i++)
        {
            EmitChannel(source, playback, slots, chunks, _channels[i], i);
        }

        return chunks;
    }

    private void EmitChannel(
        IntermediateSong source,
        PatternPlayback playback,
        SlotTable slots,
        List<HeartbeatPattern> chunks,
        int channel,
        int outputChannel)
    {
        int column = HeartbeatFormat.UltimateAudioColumn(outputChannel);
        var state = new ChannelState { Volume = -1, Pan = -1 };

        for (int row = 0; row < playback.Length; row++)
        {
            var frame = playback.Frames[row, channel];
            var chunk = chunks[row / HeartbeatFormat.PatternRows];
            int local = row % HeartbeatFormat.PatternRows;

            if (frame.Trigger)
            {
                EmitNote(source, slots, chunk, local, column, frame, ref state, channel);
                continue;
            }

            if (!state.Playing || frame.Silent)
            {
                continue;
            }

            EmitCorrection(chunk, local, column, frame, ref state);
            MeasurePitch(frame, state);
        }
    }

    /// <summary>Records how far the emitted song ends up from the module, in semitones.</summary>
    private void MeasurePitch(ChannelFrame frame, ChannelState state)
    {
        if (!state.Playing || frame.Silent)
        {
            return;
        }

        double played = state.BaseNote + ((state.FineTune - state.SlotFineTune) / 64.0);
        double error = Math.Abs(frame.Pitch - played);

        _report.PlayingRows++;
        if (error > 0.25)
        {
            _report.PitchErrorRows++;
        }

        _report.MaxPitchError = Math.Max(_report.MaxPitchError, error);
    }

    private void EmitNote(
        IntermediateSong source,
        SlotTable slots,
        HeartbeatPattern chunk,
        int row,
        int column,
        ChannelFrame frame,
        ref ChannelState state,
        int channel)
    {
        if (frame.Sample <= 0 || !slots.HasSample(frame.Sample))
        {
            _report.Warn($"A note without a usable sample was dropped (channel {channel + 1}).");
            return;
        }

        var key = new SlotKey(frame.Sample, QuantiseVolume(frame.Volume), frame.Pan, OffsetOf(source, frame));
        int slot = slots.Resolve(key);
        var definition = slots.Definition(slot);

        if (frame.Offset > 0 && definition.LoopMode != CroppedOneShot)
        {
            _report.DropEffect(0x09, Math.Min(255, frame.Offset / 256));
        }

        int note = Math.Clamp(
            ModUnpacker.HeartbeatNote(frame.TriggerNote), HeartbeatFormat.MinNote, HeartbeatFormat.MaxNote);
        chunk.Set(row, column, note, slot);

        state.Volume = definition.Volume;
        state.Pan = definition.Pan;
        state.SlotFineTune = definition.FineTune;
        state.FineTune = definition.FineTune;
        state.BaseNote = frame.TriggerNote;
        state.Playing = true;
    }

    /// <summary>
    /// Emits the one command that fixes the largest audible difference between the MOD and the
    /// Heartbeat channel: volume, pitch or panning.
    /// </summary>
    private void EmitCorrection(
        HeartbeatPattern chunk,
        int row,
        int column,
        ChannelFrame frame,
        ref ChannelState state)
    {
        int wantedVolume = ScaleVolume(frame.Volume);
        int wantedPan = Math.Clamp(frame.Pan, 0, 15);
        int wantedFine = (int)Math.Round(((frame.Pitch - state.BaseNote) * 64.0) + state.SlotFineTune);

        // A slide that runs past the finetune range needs a tied note to move the base pitch. The
        // player keeps the current finetune across a tied note, so the new note has to absorb it.
        if (wantedFine is < -127 or > 127)
        {
            double carried = (state.FineTune - state.SlotFineTune) / 64.0;
            int rebase = (int)Math.Round(frame.Pitch - carried);
            int note = Math.Clamp(
                ModUnpacker.HeartbeatNote(rebase), HeartbeatFormat.MinNote, HeartbeatFormat.MaxNote);
            chunk.Set(row, column, note, 0);
            state.BaseNote = rebase;
            _report.Commands++;
            return;
        }

        int volumeError = Math.Abs(wantedVolume - state.Volume);
        int pitchError = Math.Abs(wantedFine - state.FineTune);
        int panError = Math.Abs(wantedPan - state.Pan);

        double volumeScore = volumeError;
        double pitchScore = pitchError >= PitchThreshold ? pitchError * PitchWeight : 0;
        double panScore = panError * 3.0;

        if (volumeScore <= 0 && pitchScore <= 0 && panScore <= 0)
        {
            return;
        }

        if (volumeScore >= pitchScore && volumeScore >= panScore)
        {
            chunk.Set(row, column, HeartbeatFormat.CmdVolume, wantedVolume);
            state.Volume = wantedVolume;
        }
        else if (pitchScore >= panScore)
        {
            chunk.Set(row, column, HeartbeatFormat.CmdFineTune, (byte)(sbyte)wantedFine);
            state.FineTune = wantedFine;
        }
        else
        {
            chunk.Set(row, column, HeartbeatFormat.CmdPan, wantedPan);
            state.Pan = wantedPan;
        }

        _report.Commands++;
    }

    private static int QuantiseVolume(int volume) =>
        Math.Clamp((int)(Math.Round(volume / (double)SlotVolumeStep) * SlotVolumeStep), 0, 64);

    /// <summary>Distinct patterns in order of first use, with a map from source index to slot.</summary>
    private List<int> BuildPatternOrder(IntermediateSong source, out Dictionary<int, int> patternMap)
    {
        var order = new List<int>();
        patternMap = [];
        var byContent = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (int index in source.Order)
        {
            if (index < 0 || index >= source.Patterns.Count)
            {
                _report.Warn($"Order entry references missing pattern {index}, it was skipped.");
                continue;
            }

            if (patternMap.ContainsKey(index))
            {
                continue;
            }

            string key = PatternKey(source.Patterns[index]);
            if (byContent.TryGetValue(key, out int existing))
            {
                patternMap[index] = existing;
                continue;
            }

            patternMap[index] = index;
            byContent[key] = index;
            order.Add(index);
        }

        if (order.Count == 0)
        {
            throw new InvalidOperationException("The pattern order does not reference any pattern.");
        }

        return order;
    }

    private static string PatternKey(IntermediatePattern pattern)
    {
        var sb = new StringBuilder(pattern.Cells.Length * 6);
        foreach (var cell in pattern.Cells)
        {
            sb.Append(cell.Note).Append(',')
              .Append(cell.Sample).Append(',')
              .Append(cell.Effect).Append(',')
              .Append(cell.Parameter).Append(';');
        }

        return sb.ToString();
    }

    private SlotTable AllocateSlots(
        IntermediateSong source,
        List<int> patternOrder,
        Dictionary<int, PatternPlayback> playbacks,
        HeartbeatSong song)
    {
        var usage = new Dictionary<SlotKey, int>();
        foreach (int index in patternOrder)
        {
            var playback = playbacks[index];
            for (int row = 0; row < playback.Length; row++)
            {
                for (int i = 0; i < _channels.Length; i++)
                {
                    int ch = _channels[i];
                    if (ch >= playback.Channels)
                    {
                        continue;
                    }

                    var frame = playback.Frames[row, ch];
                    if (!frame.Trigger || frame.Sample <= 0 ||
                        source.FindSample(frame.Sample) is not { HasData: true })
                    {
                        continue;
                    }

                    var key = new SlotKey(
                        frame.Sample, QuantiseVolume(frame.Volume), frame.Pan, OffsetOf(source, frame));
                    usage[key] = usage.GetValueOrDefault(key) + 1;
                }
            }
        }

        var data = new Dictionary<int, HeartbeatSampleData>();
        foreach (var sample in source.Samples.Where(s => s.HasData))
        {
            data[sample.Id] = new HeartbeatSampleData
            {
                Name = sample.Name,
                Pcm = sample.Pcm,
            };
        }

        var table = new SlotTable();
        var allocated = new Dictionary<SlotKey, int>();

        // Every used sample gets its most frequent combination first.
        foreach (var group in usage.GroupBy(u => u.Key.Sample).OrderBy(g => g.Key))
        {
            var best = group.OrderByDescending(g => g.Value).First().Key;
            allocated[best] = AddSlot(song, source, data, best);
        }

        int budget = HeartbeatFormat.MaxSampleSlots - allocated.Count;
        foreach (var entry in usage
                     .Where(u => !allocated.ContainsKey(u.Key))
                     .OrderByDescending(u => u.Value)
                     .Take(Math.Max(0, budget)))
        {
            allocated[entry.Key] = AddSlot(song, source, data, entry.Key);
        }

        _report.VolumeVariants = allocated.Count - allocated.Keys.Select(k => k.Sample).Distinct().Count();

        foreach (var key in usage.Keys)
        {
            if (allocated.TryGetValue(key, out int slot))
            {
                table.Add(key, slot, song.Slots[slot - 1]);
                continue;
            }

            var fallback = allocated.Keys
                .Where(k => k.Sample == key.Sample)
                .OrderBy(k => (Math.Abs(k.Offset - key.Offset) / 256 * 8) +
                              (Math.Abs(k.Volume - key.Volume) * 4) + Math.Abs(k.Pan - key.Pan))
                .First();
            table.Add(key, allocated[fallback], song.Slots[allocated[fallback] - 1]);
        }

        foreach (int sampleId in allocated.Keys.Select(k => k.Sample).Distinct())
        {
            table.MarkSampleUsed(sampleId);
        }

        return table;
    }

    private static int AddSlot(
        HeartbeatSong song,
        IntermediateSong source,
        Dictionary<int, HeartbeatSampleData> data,
        SlotKey key)
    {
        var sample = source.FindSample(key.Sample)!;
        double semitones = 12.0 * Math.Log2((double)HeartbeatFormat.NominalSampleRate / sample.SampleRate);
        int pitch = (int)Math.Round(semitones);
        int fine = (int)Math.Round((semitones - pitch) * 64.0);

        var slot = new HeartbeatSampleSlot
        {
            Name = SlotName(sample, key),
            Data = data[key.Sample],
            Volume = ScaleVolume(key.Volume),
            Pan = key.Pan,
            NotePitch = pitch,
            FineTune = Math.Clamp(fine, -127, 127),
        };

        if (key.Offset > 0)
        {
            // A cropped one-shot plays from LoopStart to LoopEnd without looping, which is how
            // the MOD sample offset effect (9xx) is reproduced.
            slot.LoopMode = CroppedOneShot;
            slot.LoopStart = OffsetFrames(sample, key.Offset) * 2;
            slot.LoopEnd = sample.Pcm.Length * 2;
        }
        else if (sample.IsLooped)
        {
            slot.LoopMode = 1;
            slot.LoopStart = sample.LoopStart * 2;
            slot.LoopEnd = sample.LoopEnd * 2;
        }

        song.Slots.Add(slot);
        return song.Slots.Count;
    }

    /// <summary>
    /// Returns the MOD byte offset a trigger should start at, or 0 when the offset cannot be
    /// reproduced: looped samples keep their loop, and offsets past the end play from the start.
    /// </summary>
    private int OffsetOf(IntermediateSong source, ChannelFrame frame)
    {
        if (frame.Offset <= 0 || !_useOffsets)
        {
            return 0;
        }

        var sample = source.FindSample(frame.Sample);
        if (sample is null || !sample.HasData || sample.IsLooped)
        {
            return 0;
        }

        int frames = OffsetFrames(sample, frame.Offset);
        return frames <= 0 || frames >= sample.Pcm.Length - 1 ? 0 : frame.Offset;
    }

    private static int OffsetFrames(IntermediateSample sample, int modBytes) =>
        (int)Math.Round(modBytes * (sample.SampleRate / sample.SourceRate));

    private static string SlotName(IntermediateSample sample, SlotKey key)
    {
        string name = sample.Name.Trim();
        if (name.Length == 0)
        {
            name = $"Sample {sample.Id}";
        }

        string suffix = key.Offset > 0
            ? $" @{key.Offset / 256:X2}"
            : key.Volume == sample.Volume && key.Pan == sample.Pan
                ? string.Empty
                : $" {key.Volume}";

        int max = 15 - suffix.Length;
        if (name.Length > max)
        {
            name = name[..max];
        }

        return name + suffix;
    }

    private void BuildSequencer(
        IntermediateSong source,
        HeartbeatSong song,
        Dictionary<int, int> patternMap,
        List<int> patternOrder,
        Dictionary<int, List<int>> chunkMap)
    {
        byte mutes = (byte)((1 << _channels.Length) - 1);
        for (int i = 0; i < HeartbeatFormat.MaxSequencerSteps; i++)
        {
            song.SequencerUltMutes[i] = mutes;
            song.SequencerSidMutes[i] = 0x00;
        }

        int step = 0;
        var stepOfPosition = new int[source.Order.Count];

        for (int position = 0; position < source.Order.Count; position++)
        {
            stepOfPosition[position] = step;
            int index = source.Order[position];
            if (!patternMap.TryGetValue(index, out int canonical) || !chunkMap.TryGetValue(canonical, out var numbers))
            {
                continue;
            }

            foreach (int number in numbers)
            {
                if (step >= HeartbeatFormat.MaxSequencerSteps - 2)
                {
                    _report.Warn("The song is longer than 254 sequencer steps and was truncated.");
                    break;
                }

                song.SequencerPatterns[step] = (byte)number;
                song.SequencerTranspose[step] = 0;
                step++;
            }
        }

        int loopPosition = source.Restart;
        int jumpTarget = FindPositionJump(source);
        if (jumpTarget >= 0)
        {
            loopPosition = jumpTarget;
        }

        int loopStep = loopPosition >= 0 && loopPosition < stepOfPosition.Length ? stepOfPosition[loopPosition] : 0;

        song.SequencerPatterns[step] = 0xFF;
        song.SequencerTranspose[step] = (byte)(loopStep < step ? loopStep : 0);
        _report.SequencerSteps = step;
    }

    private static int FindPositionJump(IntermediateSong source)
    {
        int lastIndex = source.Order[^1];
        if (lastIndex < 0 || lastIndex >= source.Patterns.Count)
        {
            return -1;
        }

        var pattern = source.Patterns[lastIndex];
        for (int row = 0; row < pattern.Rows; row++)
        {
            for (int ch = 0; ch < pattern.Channels; ch++)
            {
                if (pattern[row, ch].Effect == 0x0B)
                {
                    return pattern[row, ch].Parameter;
                }
            }
        }

        return -1;
    }

    private string BuildNotepad(IntermediateSong source, HeartbeatSong song)
    {
        const int width = 40;
        const int height = 25;
        var lines = new List<string>
        {
            Truncate(song.Title, width),
            new('-', Math.Min(width, Math.Max(3, song.Title.Length))),
        };

        if (!string.IsNullOrWhiteSpace(song.Author))
        {
            lines.Add(Truncate("by " + song.Author, width));
        }

        lines.Add("converted from amiga mod with mod2hb");
        if (!string.IsNullOrWhiteSpace(source.Source))
        {
            lines.Add(Truncate("source: " + source.Source, width));
        }

        lines.Add(string.Create(CultureInfo.InvariantCulture,
            $"{source.Channels} channels, {source.Order.Count} positions, {song.Bpm} bpm"));

        // The module message, which is what the MOD author actually wrote.
        var description = source.Description
            .Select(l => Truncate(l.TrimEnd(), width))
            .ToList();
        while (description.Count > 0 && description[^1].Trim().Length == 0)
        {
            description.RemoveAt(description.Count - 1);
        }

        if (description.Count > 0)
        {
            lines.Add(string.Empty);
            lines.AddRange(description);
        }

        // Whatever room is left goes to the sample list.
        if (lines.Count + 2 < height)
        {
            lines.Add(string.Empty);
            lines.Add("samples:");
            foreach (var slot in song.Slots)
            {
                if (lines.Count >= height)
                {
                    break;
                }

                lines.Add(Truncate(slot.Name, width));
            }
        }

        if (lines.Count > height)
        {
            lines.RemoveRange(height, lines.Count - height);
        }

        return string.Join('\n', lines);
    }

    public static int ComputeBpm(int modTempo, int modSpeed, int subdivision)
    {
        int speed = Math.Max(1, modSpeed);
        double bpm = modTempo * 6.0 * Math.Max(1, subdivision) / speed;
        return (int)Math.Clamp(Math.Round(bpm), HeartbeatFormat.MinBpm, HeartbeatFormat.MaxBpm);
    }

    private static int ScaleVolume(int modVolume) => Math.Clamp(((Math.Clamp(modVolume, 0, 64) * 63) + 32) / 64, 0, 63);

    private static string Truncate(string value, int length) =>
        string.IsNullOrEmpty(value) ? string.Empty : (value.Length <= length ? value : value[..length]);

    private sealed class PatternOverflowException(string message) : InvalidOperationException(message);

    private sealed class SlotTable
    {
        private readonly Dictionary<SlotKey, int> _map = [];
        private readonly Dictionary<int, HeartbeatSampleSlot> _slots = [];
        private readonly HashSet<int> _samples = [];

        public void Add(SlotKey key, int slot, HeartbeatSampleSlot definition)
        {
            _map[key] = slot;
            _slots[slot] = definition;
        }

        public void MarkSampleUsed(int sampleId) => _samples.Add(sampleId);

        public bool HasSample(int sampleId) => _samples.Contains(sampleId);

        public int Resolve(SlotKey key) => _map.TryGetValue(key, out int slot) ? slot : 0;

        public HeartbeatSampleSlot Definition(int slot) => _slots[slot];
    }
}
