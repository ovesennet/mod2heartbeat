using System.Text;
using System.Text.RegularExpressions;
using Mod2Heartbeat.Core.Audio;
using Mod2Heartbeat.Core.Heartbeat;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Core.Intermediate;

/// <summary>
/// Unpacks a MOD file into the editable intermediate representation: one text file describing
/// the song and one 16 bit mono PCM wav file per sample.
/// </summary>
public sealed partial class ModUnpacker
{
    /// <summary>Highest REU bank that may be used by sample data.</summary>
    private const int SampleBankBudget = HeartbeatFormat.MaxSampleBank - HeartbeatFormat.FirstSampleBank + 1;

    private readonly List<string> _warnings = [];

    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Converts a parsed MOD file into an intermediate song, resampling all samples.</summary>
    public IntermediateSong Unpack(ModFile mod, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(mod);

        var song = new IntermediateSong
        {
            Title = mod.Title,
            Source = sourceName,
            Channels = mod.Channels,
            Rows = ModReader.PatternRows,
            Bpm = 125,
            Speed = 6,
            Restart = mod.RestartPosition < mod.Order.Count ? mod.RestartPosition : 0,
        };

        song.Order.AddRange(mod.Order);
        song.Description.AddRange(ExtractDescription(mod));
        song.Author = GuessAuthor(song.Description, mod.Title);

        var entrySamples = ChannelEntryScanner.Scan(
            mod.Order,
            mod.Patterns.Count,
            mod.Channels,
            index => mod.Patterns[index].Rows,
            (index, row, ch) =>
            {
                var pattern = mod.Patterns[index];
                return ch < pattern.Channels ? pattern[row, ch].SampleNumber : 0;
            });

        for (int index = 0; index < mod.Patterns.Count; index++)
        {
            var pattern = mod.Patterns[index];
            var target = new IntermediatePattern(pattern.Rows, pattern.Channels);

            // A note without a sample number keeps the channel's current sample, and the finetune
            // of that sample decides which semitone the period rounds to.
            int[] held = new int[pattern.Channels];
            if (entrySamples[index] is { } seed)
            {
                Array.Copy(seed, held, Math.Min(seed.Length, held.Length));
            }

            for (int row = 0; row < pattern.Rows; row++)
            {
                for (int ch = 0; ch < pattern.Channels; ch++)
                {
                    var cell = pattern[row, ch];
                    if (cell.SampleNumber > 0)
                    {
                        held[ch] = cell.SampleNumber;
                    }

                    int sampleNumber = cell.SampleNumber > 0 ? cell.SampleNumber : held[ch];
                    int fineTune = sampleNumber >= 1 && sampleNumber <= mod.Samples.Count
                        ? mod.Samples[sampleNumber - 1].FineTune
                        : 0;

                    target[row, ch] = new IntermediateCell
                    {
                        Note = ModNotes.PeriodToNote(cell.Period, fineTune),
                        Sample = cell.SampleNumber,
                        Effect = cell.Effect,
                        Parameter = cell.Parameter,
                    };
                }
            }

            song.Patterns.Add(target);
        }

        var songEntry = ChannelEntryScanner.Scan(song);
        int downShift = ChooseDownShift(mod, song, songEntry);
        if (downShift > 0)
        {
            _warnings.Add(
                $"Samples do not fit into the 16 MB REU at 44100 Hz, storing them {downShift} semitone(s) " +
                "lower and compensating with the sample slot note pitch.");
        }

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < mod.Samples.Count; i++)
        {
            var source = mod.Samples[i];
            if (!source.HasData)
            {
                continue;
            }

            int pitch = Math.Min(downShift, MaxNotePitch(song, songEntry, i + 1));
            int rate = (int)Math.Round(HeartbeatFormat.NominalSampleRate / Math.Pow(2.0, pitch / 12.0));
            double sourceRate = ModNotes.MiddleRate * Math.Pow(2.0, source.FineTune / 96.0);
            double ratio = rate / sourceRate;

            short[] pcm = Resampler.Resample(source.Data, ratio);

            var sample = new IntermediateSample
            {
                Id = i + 1,
                FileName = MakeFileName(source.Name, i, usedNames),
                Name = source.Name,
                Volume = source.Volume,
                Pan = 8,
                Pcm = pcm,
                SampleRate = rate,
                SourceRate = sourceRate,
            };

            if (source.IsLooped)
            {
                sample.LoopStart = Math.Clamp((int)Math.Round(source.RepeatStart * ratio), 0, pcm.Length);
                sample.LoopEnd = Math.Clamp(
                    (int)Math.Round((source.RepeatStart + source.RepeatLength) * ratio), sample.LoopStart, pcm.Length);
                if (sample.LoopEnd - sample.LoopStart < 2)
                {
                    sample.LoopStart = -1;
                    sample.LoopEnd = -1;
                }
            }

            song.Samples.Add(sample);
        }

        return song;
    }

    /// <summary>Writes the intermediate song file and all sample wav files into a directory.</summary>
    public static void Save(IntermediateSong song, string directory)
    {
        ArgumentNullException.ThrowIfNull(song);
        Directory.CreateDirectory(directory);

        foreach (var sample in song.Samples)
        {
            WavFile.Write(Path.Combine(directory, sample.FileName), sample.Pcm, sample.SampleRate);
        }

        File.WriteAllText(Path.Combine(directory, IntermediateTextFormat.SongFileName),
            IntermediateTextFormat.Write(song), new UTF8Encoding(false));
    }

    /// <summary>
    /// Determines by how many semitones all samples have to be stored below 44100 Hz so that the
    /// sample data still fits into the REU. Returns 0 for the normal case.
    /// </summary>
    private static int ChooseDownShift(ModFile mod, IntermediateSong song, int[]?[] entrySamples)
    {
        for (int shift = 0; shift <= 29; shift++)
        {
            long banks = 0;
            for (int i = 0; i < mod.Samples.Count; i++)
            {
                var sample = mod.Samples[i];
                if (!sample.HasData)
                {
                    continue;
                }

                int pitch = Math.Min(shift, MaxNotePitch(song, entrySamples, i + 1));
                double rate = HeartbeatFormat.NominalSampleRate / Math.Pow(2.0, pitch / 12.0);
                double sourceRate = ModNotes.MiddleRate * Math.Pow(2.0, sample.FineTune / 96.0);
                long bytes = (long)Math.Round(sample.Data.Length * (rate / sourceRate)) * 2;
                banks += Math.Max(1, (bytes + HeartbeatFormat.BankSize - 1) / HeartbeatFormat.BankSize);
            }

            if (banks <= SampleBankBudget)
            {
                return shift;
            }
        }

        return 29;
    }

    /// <summary>
    /// Highest note pitch a sample slot may use without pushing any note that is played with this
    /// sample past the top of the player frequency table.
    /// </summary>
    private static int MaxNotePitch(IntermediateSong song, int[]?[] entrySamples, int sampleId)
    {
        int highest = -1;
        for (int index = 0; index < song.Patterns.Count; index++)
        {
            var pattern = song.Patterns[index];
            var lastSample = new int[pattern.Channels];
            var seed = entrySamples[index];
            if (seed is not null)
            {
                Array.Copy(seed, lastSample, Math.Min(seed.Length, lastSample.Length));
            }
            for (int row = 0; row < pattern.Rows; row++)
            {
                for (int ch = 0; ch < pattern.Channels; ch++)
                {
                    var cell = pattern[row, ch];
                    if (cell.Sample != 0)
                    {
                        lastSample[ch] = cell.Sample;
                    }

                    if (cell.Note >= 0 && lastSample[ch] == sampleId)
                    {
                        highest = Math.Max(highest, cell.Note);
                    }
                }
            }
        }

        if (highest < 0)
        {
            highest = ModNotes.NoteCount - 1;
        }

        int note = HeartbeatNote(highest);
        return Math.Max(0, HeartbeatFormat.MaxLinearNote - HeartbeatFormat.NoteFrequencyBias - note);
    }

    /// <summary>Heartbeat note value for a MOD note index (MOD C-2 becomes Heartbeat C-4).</summary>
    public static int HeartbeatNote(int noteIndex) =>
        HeartbeatFormat.NoteC4 + noteIndex - ModNotes.MiddleNoteIndex;

    /// <summary>
    /// Collects the free text a module carries. MOD has no message chunk, so authors write their
    /// credits, greetings and ascii art into the sample name fields, usually as a block that reads
    /// vertically down the whole sample list, so all names are kept in order.
    /// </summary>
    private static List<string> ExtractDescription(ModFile mod)
    {
        var lines = mod.Samples.Select(s => (s.Name ?? string.Empty).TrimEnd()).ToList();

        while (lines.Count > 0 && lines[0].Trim().Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines.All(l => l.Trim().Length == 0) ? [] : lines;
    }

    /// <summary>Picks up an author credit such as "music by someone" from the message or the title.</summary>
    private static string GuessAuthor(IReadOnlyList<string> description, string title)
    {
        var lines = StripCommonDecoration(description).Concat([title ?? string.Empty]).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            var match = AuthorPattern().Match(lines[i]);
            if (!match.Success)
            {
                continue;
            }

            string author = CleanAuthor(match.Groups[1].Value);
            if (author.Length >= 2)
            {
                return author;
            }

            // Vertical credit blocks put "... by ..." on one line and the name on the next.
            if (i + 1 < lines.Count)
            {
                string next = CleanAuthor(lines[i + 1]);
                if (next.Length >= 2 && next.Count(char.IsAsciiLetterOrDigit) >= 2)
                {
                    return next;
                }
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Removes the border that vertical credit blocks repeat on every line, so "_-=8&gt; chipped by
    /// &lt;8=-" becomes "chipped by".
    /// </summary>
    private static List<string> StripCommonDecoration(IReadOnlyList<string> lines)
    {
        var used = lines.Where(l => l.Trim().Length > 0).ToList();
        if (used.Count < 2)
        {
            return [.. lines];
        }

        int prefix = 0;
        while (prefix < used[0].Length && used.All(l => l.Length > prefix && l[prefix] == used[0][prefix]))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < used[0].Length - prefix
            && used.All(l => l.Length > prefix + suffix && l[^(suffix + 1)] == used[0][^(suffix + 1)]))
        {
            suffix++;
        }

        // Only treat it as a border, not as the actual text.
        int shortest = used.Min(l => l.Length);
        if (prefix + suffix > shortest * 3 / 5)
        {
            return [.. lines];
        }

        return lines
            .Select(l => l.Length >= prefix + suffix ? l[prefix..(l.Length - suffix)].Trim() : l.Trim())
            .ToList();
    }

    private static string CleanAuthor(string value)
    {
        string author = (value ?? string.Empty).Trim();
        int start = 0;
        while (start < author.Length && !char.IsAsciiLetterOrDigit(author[start]))
        {
            start++;
        }

        int end = author.Length;
        while (end > start && !char.IsAsciiLetterOrDigit(author[end - 1]))
        {
            end--;
        }

        author = author[start..end];
        return author.Length > 31 ? author[..31] : author;
    }

    [GeneratedRegex(
        @"(?:music|composed|written|created|made|coded|arranged|produced|chipped)?\s*\bby\b[:\s]*(.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorPattern();

    private static string MakeFileName(string name, int index, HashSet<string> used)
    {
        var sb = new StringBuilder();
        foreach (char c in name ?? string.Empty)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ' ')
            {
                sb.Append(c);
            }
        }

        string candidate = sb.ToString().Trim().Trim('.');
        while (candidate.Contains("  ", StringComparison.Ordinal))
        {
            candidate = candidate.Replace("  ", " ", StringComparison.Ordinal);
        }

        candidate = candidate.Replace(' ', '_');
        if (candidate.Length > 40)
        {
            candidate = candidate[..40];
        }

        if (candidate.Length == 0)
        {
            candidate = $"sample{index}";
        }

        string result = candidate + ".wav";
        int suffix = 2;
        while (!used.Add(result))
        {
            result = $"{candidate}_{suffix}.wav";
            suffix++;
        }

        return result;
    }
}
