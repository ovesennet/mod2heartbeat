using Mod2Heartbeat.Core.Intermediate;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Core.Conversion;

/// <summary>State of one channel at one output row, averaged over the ticks that row covers.</summary>
public struct ChannelFrame
{
    /// <summary>True when the sample is (re)triggered on this row.</summary>
    public bool Trigger;

    /// <summary>MOD note index of the trigger.</summary>
    public int TriggerNote;

    /// <summary>Sample that is playing, 0 when the channel never had one.</summary>
    public int Sample;

    /// <summary>Pitch as a fractional MOD note index, averaged over the row.</summary>
    public double Pitch;

    /// <summary>
    /// Byte offset into the MOD sample the trigger starts at (effect <c>9xx</c>), 0 for the start.
    /// </summary>
    public int Offset;

    /// <summary>Volume 0-64, averaged over the row.</summary>
    public int Volume;

    /// <summary>Panning 0-15.</summary>
    public int Pan;

    /// <summary>True while no sound is playing, so nothing needs to be corrected.</summary>
    public bool Silent;
}

/// <summary>One source pattern played out into output rows.</summary>
public sealed class PatternPlayback
{
    public required ChannelFrame[,] Frames { get; init; }

    /// <summary>Number of output rows that are actually played (pattern break shortens this).</summary>
    public required int Length { get; init; }

    /// <summary>MOD tempo and speed changes, keyed by output row.</summary>
    public required Dictionary<int, (int Tempo, int Speed)> TempoChanges { get; init; }

    public int Rows => Frames.GetLength(0);

    public int Channels => Frames.GetLength(1);
}

/// <summary>
/// Plays a MOD pattern tick by tick so that all effects that change volume or pitch over time can
/// be followed. The result is sampled into <paramref name="subdivision"/> output rows per MOD row,
/// averaged over the ticks each output row covers, which keeps slides and slow vibrato and lets
/// anything faster than the output row rate average out instead of aliasing.
/// </summary>
public sealed class ModPlayback
{
    /// <summary>ProTracker sine table used by vibrato and tremolo.</summary>
    private static readonly int[] SineTable =
    [
        0, 24, 49, 74, 97, 120, 141, 161, 180, 197, 212, 224, 235, 244, 250, 253,
        255, 253, 250, 244, 235, 224, 212, 197, 180, 161, 141, 120, 97, 74, 49, 24,
    ];

    private const double MinPeriod = 113.0;
    private const double MaxPeriod = 856.0;

    private readonly IntermediateSong _song;
    private readonly ConversionReport _report;
    private readonly int _subdivision;
    private readonly bool _amigaPanning;

    public ModPlayback(IntermediateSong song, ConversionReport report, int subdivision, bool amigaPanning)
    {
        _song = song;
        _report = report;
        _subdivision = Math.Max(1, subdivision);
        _amigaPanning = amigaPanning;
    }

    /// <summary>Speed (ticks per row) at the end of the last played pattern.</summary>
    public int Speed { get; set; } = 6;

    /// <summary>Tempo (MOD BPM) at the end of the last played pattern.</summary>
    public int Tempo { get; set; } = 125;

    private sealed class Channel
    {
        public int Sample;
        public int Volume = 64;
        public int Pan = 8;
        public double Period;
        public int Note = -1;
        public double FineTuneOffset;

        /// <summary>Byte offset the current note started at (effect <c>9xx</c>).</summary>
        public int Offset;

        /// <summary>Last <c>9xx</c> parameter, which <c>900</c> repeats.</summary>
        public int LastOffset;

        public int PortaSpeed;        public int TonePortaSpeed;
        public double TonePortaTarget;
        public int VolumeSlide;

        public int VibratoSpeed;
        public int VibratoDepth;
        public int VibratoPos;
        public int TremoloSpeed;
        public int TremoloDepth;
        public int TremoloPos;

        public bool Silent = true;
    }

    public PatternPlayback Play(IntermediatePattern pattern) => Play(pattern, null);

    /// <summary>
    /// Plays one pattern tick by tick and samples the result into output rows.
    /// </summary>
    /// <param name="pattern">The pattern to play.</param>
    /// <param name="entrySamples">
    /// Sample each channel holds when the pattern starts, from <see cref="ChannelEntryScanner"/>.
    /// A note without a sample number keeps that sample instead of being dropped.
    /// </param>
    public PatternPlayback Play(IntermediatePattern pattern, IReadOnlyList<int>? entrySamples)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        int channels = pattern.Channels;
        var state = new Channel[channels];
        for (int ch = 0; ch < channels; ch++)
        {
            state[ch] = new Channel { Pan = _amigaPanning ? AmigaPan(ch) : 8 };

            int carried = entrySamples is not null && ch < entrySamples.Count ? entrySamples[ch] : 0;
            if (carried <= 0)
            {
                continue;
            }

            state[ch].Sample = carried;
            var sample = _song.FindSample(carried);
            state[ch].Volume = sample?.Volume ?? 64;
            if (sample is not null && !_amigaPanning)
            {
                state[ch].Pan = sample.Pan;
            }
        }

        int outRows = pattern.Rows * _subdivision;
        var frames = new ChannelFrame[outRows, channels];
        var tempoChanges = new Dictionary<int, (int Tempo, int Speed)>();
        int length = outRows;
        bool broken = false;

        for (int row = 0; row < pattern.Rows; row++)
        {
            int ticks = Math.Max(1, Speed);
            var volume = new int[channels][];
            var period = new double[channels][];
            var triggerTick = new int[channels];
            var triggerNote = new int[channels];

            for (int ch = 0; ch < channels; ch++)
            {
                volume[ch] = new int[ticks];
                period[ch] = new double[ticks];
                triggerTick[ch] = -1;
                triggerNote[ch] = -1;
            }

            for (int ch = 0; ch < channels; ch++)
            {
                var cell = pattern[row, ch];
                var c = state[ch];

                if (cell.Effect == 0x0F && cell.Parameter > 0)
                {
                    if (cell.Parameter < 0x20)
                    {
                        Speed = cell.Parameter;
                    }
                    else
                    {
                        Tempo = cell.Parameter;
                    }

                    tempoChanges[row * _subdivision] = (Tempo, Speed);
                }

                if (cell.Effect is 0x0B or 0x0D && !broken)
                {
                    broken = true;
                    length = Math.Min(outRows, (row + 1) * _subdivision);
                }

                RunRow(cell, c, ticks, volume[ch], period[ch], ref triggerTick[ch], ref triggerNote[ch]);
            }

            // Sample the tick trace into the output rows.
            for (int sub = 0; sub < _subdivision; sub++)
            {
                int from = ticks * sub / _subdivision;
                int to = Math.Max(from + 1, ticks * (sub + 1) / _subdivision);
                to = Math.Min(to, ticks);
                int outRow = (row * _subdivision) + sub;

                for (int ch = 0; ch < channels; ch++)
                {
                    int count = Math.Max(1, to - from);
                    long volumeSum = 0;
                    double pitchSum = 0;
                    for (int t = from; t < to; t++)
                    {
                        volumeSum += volume[ch][t];
                        pitchSum += NoteOf(period[ch][t]) + state[ch].FineTuneOffset;
                    }

                    frames[outRow, ch] = new ChannelFrame
                    {
                        Trigger = triggerTick[ch] >= from && triggerTick[ch] < to,
                        TriggerNote = triggerNote[ch],
                        Sample = state[ch].Sample,
                        Offset = state[ch].Offset,
                        Volume = (int)Math.Round(volumeSum / (double)count),
                        Pitch = pitchSum / count,
                        Pan = state[ch].Pan,
                        Silent = state[ch].Silent,
                    };
                }
            }
        }

        return new PatternPlayback { Frames = frames, Length = length, TempoChanges = tempoChanges };
    }

    private void RunRow(
        IntermediateCell cell,
        Channel c,
        int ticks,
        int[] volume,
        double[] period,
        ref int triggerTick,
        ref int triggerNote)
    {
        int effect = cell.Effect;
        int param = cell.Parameter;
        int px = param >> 4;
        int py = param & 0x0F;
        bool tonePorta = effect is 0x03 or 0x05;
        int delay = effect == 0x0E && px == 0x0D ? py : 0;
        int cut = effect == 0x0E && px == 0x0C ? py : -1;
        int retrig = effect == 0x0E && px == 0x09 && py > 0 ? py : 0;

        if (cell.Sample > 0)
        {
            c.Sample = cell.Sample;
            var sample = _song.FindSample(cell.Sample);
            c.Volume = sample?.Volume ?? 64;
            if (sample is not null && !_amigaPanning)
            {
                c.Pan = sample.Pan;
            }

            c.FineTuneOffset = 0;
        }

        if (effect == 0x09 && param != 0)
        {
            c.LastOffset = param;
        }

        if (cell.Note >= 0)
        {
            double target = ModNotes.PeriodOf(cell.Note, 0);            if (tonePorta)
            {
                c.TonePortaTarget = target;
                if (c.Note < 0)
                {
                    c.Period = target;
                    c.Note = cell.Note;
                }
            }
            else
            {
                c.Note = cell.Note;
                c.Period = target;
                c.TonePortaTarget = target;
                c.Offset = effect == 0x09 ? c.LastOffset * 256 : 0;
                triggerTick = Math.Min(delay, ticks - 1);
                triggerNote = cell.Note;
                c.Silent = c.Sample <= 0;
                c.VibratoPos = 0;
                c.TremoloPos = 0;
            }
        }

        // Row (tick 0) effects.
        switch (effect)
        {
            case 0x01:
                c.PortaSpeed = param;
                break;
            case 0x02:
                c.PortaSpeed = param;
                break;
            case 0x03 when param != 0:
                c.TonePortaSpeed = param;
                break;
            case 0x04:
                if (px != 0)
                {
                    c.VibratoSpeed = px;
                }

                if (py != 0)
                {
                    c.VibratoDepth = py;
                }

                break;
            case 0x07:
                if (px != 0)
                {
                    c.TremoloSpeed = px;
                }

                if (py != 0)
                {
                    c.TremoloDepth = py;
                }

                break;
            case 0x0C:
                c.Volume = Math.Clamp(param, 0, 64);
                break;
            case 0x08:
                c.Pan = Math.Clamp(px, 0, 15);
                break;
            case 0x0E when px == 0x01:
                c.Period = Math.Clamp(c.Period - py, MinPeriod, MaxPeriod);
                break;
            case 0x0E when px == 0x02:
                c.Period = Math.Clamp(c.Period + py, MinPeriod, MaxPeriod);
                break;
            case 0x0E when px == 0x0A:
                c.Volume = Math.Clamp(c.Volume + py, 0, 64);
                break;
            case 0x0E when px == 0x0B:
                c.Volume = Math.Clamp(c.Volume - py, 0, 64);
                break;
            case 0x0E when px == 0x05:
                c.FineTuneOffset = (py > 7 ? py - 16 : py) / 8.0;
                break;
        }

        if (effect is 0x05 or 0x06 or 0x0A)
        {
            c.VolumeSlide = param;
        }

        for (int t = 0; t < ticks; t++)
        {
            if (t > 0)
            {
                ApplyTick(c, effect, param, px, py);
            }

            if (cut >= 0 && t >= cut)
            {
                c.Volume = 0;
            }

            if (retrig > 0 && t > 0 && t % retrig == 0 && triggerTick < 0)
            {
                triggerTick = t;
                triggerNote = c.Note;
            }

            double p = c.Period;
            if (effect is 0x04 or 0x06 && c.VibratoDepth > 0)
            {
                p += VibratoDelta(c);
            }

            int v = c.Volume;
            if (effect == 0x07 && c.TremoloDepth > 0)
            {
                v = Math.Clamp(v + TremoloDelta(c), 0, 64);
            }

            // Nothing is audible before the first note of the channel.
            volume[t] = c.Silent ? 0 : v;
            period[t] = Math.Clamp(p, MinPeriod, MaxPeriod);
        }

        if (effect == 0x00 && param != 0)
        {
            _report.DropEffect(effect, param);
        }
    }

    private static void ApplyTick(Channel c, int effect, int param, int px, int py)
    {
        switch (effect)
        {
            case 0x01:
                c.Period = Math.Max(MinPeriod, c.Period - c.PortaSpeed);
                break;
            case 0x02:
                c.Period = Math.Min(MaxPeriod, c.Period + c.PortaSpeed);
                break;
            case 0x03:
            case 0x05:
                SlideToTarget(c);
                break;
        }

        if (effect is 0x04 or 0x06)
        {
            c.VibratoPos = (c.VibratoPos + c.VibratoSpeed) & 0x3F;
        }

        if (effect == 0x07)
        {
            c.TremoloPos = (c.TremoloPos + c.TremoloSpeed) & 0x3F;
        }

        if (effect is 0x05 or 0x06 or 0x0A)
        {
            int slideUp = c.VolumeSlide >> 4;
            int slideDown = c.VolumeSlide & 0x0F;
            c.Volume = slideUp > 0
                ? Math.Min(64, c.Volume + slideUp)
                : Math.Max(0, c.Volume - slideDown);
        }
    }

    private static void SlideToTarget(Channel c)
    {
        if (c.TonePortaTarget <= 0 || c.TonePortaSpeed <= 0)
        {
            return;
        }

        if (c.Period < c.TonePortaTarget)
        {
            c.Period = Math.Min(c.TonePortaTarget, c.Period + c.TonePortaSpeed);
        }
        else
        {
            c.Period = Math.Max(c.TonePortaTarget, c.Period - c.TonePortaSpeed);
        }
    }

    private static double VibratoDelta(Channel c)
    {
        int value = SineTable[c.VibratoPos & 0x1F] * c.VibratoDepth / 128;
        return c.VibratoPos < 32 ? value : -value;
    }

    private static int TremoloDelta(Channel c)
    {
        int value = SineTable[c.TremoloPos & 0x1F] * c.TremoloDepth / 64;
        return c.TremoloPos < 32 ? value : -value;
    }

    /// <summary>Fractional MOD note index of an Amiga period.</summary>
    public static double NoteOf(double period) =>
        period <= 0 ? 0 : ModNotes.MiddleNoteIndex + (12.0 * Math.Log2(428.0 / period));

    /// <summary>Hard Amiga left/right/right/left panning of a channel.</summary>
    public static int AmigaPan(int channel) => (channel % 4) is 0 or 3 ? 2 : 13;
}
