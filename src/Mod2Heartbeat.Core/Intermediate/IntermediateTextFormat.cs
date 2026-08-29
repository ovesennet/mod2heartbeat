using System.Globalization;
using System.Text;
using Mod2Heartbeat.Core.Audio;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Core.Intermediate;

/// <summary>
/// Reads and writes the plain text intermediate song file. The format is deliberately simple and
/// line based so it can be edited in any text editor.
/// </summary>
public static class IntermediateTextFormat
{
    public const string SongFileName = "song.txt";

    public const string Header = "mod2hb intermediate song v1";

    private static readonly string[] EffectNames =
    [
        "0 arpeggio", "1 porta up", "2 porta down", "3 tone porta", "4 vibrato", "5 tone porta + vol slide",
        "6 vibrato + vol slide", "7 tremolo", "8 pan", "9 sample offset", "A volume slide", "B position jump",
        "C set volume", "D pattern break", "E extended", "F set speed/tempo",
    ];

    public static string Write(IntermediateSong song)
    {
        ArgumentNullException.ThrowIfNull(song);

        var sb = new StringBuilder();
        sb.AppendLine(Header);
        sb.AppendLine("# Editable unpacked song. Sample audio lives in the wav files next to this file.");
        sb.AppendLine("# Notes are MOD note names (C-0 to B-5), C-2 is Amiga period 428.");
        sb.AppendLine("# Cell layout: <note> <sample> <effect>, e.g. 'C-2 01 C20'. '---', '--' and '...' are empty.");
        sb.AppendLine();
        sb.AppendLine($"Title: {song.Title}");
        sb.AppendLine($"Author: {song.Author}");
        sb.AppendLine($"Source: {song.Source}");
        sb.AppendLine($"Channels: {song.Channels}");
        sb.AppendLine($"Rows: {song.Rows}");
        sb.AppendLine($"BPM: {song.Bpm}");
        sb.AppendLine($"Speed: {song.Speed}");
        sb.AppendLine($"Restart: {song.Restart}");
        sb.AppendLine();

        sb.AppendLine("# Free text of the module, ends at the next [section]. It becomes the notepad");
        sb.AppendLine("# page of the Heartbeat song, which shows 25 lines of 40 characters.");
        sb.AppendLine("[Description]");
        foreach (string line in song.Description)
        {
            sb.AppendLine(line);
        }

        sb.AppendLine();

        sb.AppendLine("[Samples]");
        sb.AppendLine("# id | file | volume(0-64) | pan(0-15) | loopstart | loopend | name | sourcerate");
        foreach (var sample in song.Samples)
        {
            sb.AppendLine(string.Join(" | ",
                sample.Id.ToString("00", CultureInfo.InvariantCulture),
                sample.FileName,
                sample.Volume.ToString(CultureInfo.InvariantCulture),
                sample.Pan.ToString(CultureInfo.InvariantCulture),
                sample.LoopStart.ToString(CultureInfo.InvariantCulture),
                sample.LoopEnd.ToString(CultureInfo.InvariantCulture),
                sample.Name,
                sample.SourceRate.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        sb.AppendLine();
        sb.AppendLine("[Order]");
        sb.AppendLine(string.Join(' ', song.Order));
        sb.AppendLine();

        sb.AppendLine("# MOD effects: " + string.Join(", ", EffectNames));

        for (int p = 0; p < song.Patterns.Count; p++)
        {
            var pattern = song.Patterns[p];
            sb.AppendLine();
            sb.AppendLine($"[Pattern {p}]");
            sb.Append("# row");
            for (int ch = 0; ch < pattern.Channels; ch++)
            {
                sb.Append(CultureInfo.InvariantCulture, $" | ch{ch + 1}      ");
            }

            sb.AppendLine();

            for (int row = 0; row < pattern.Rows; row++)
            {
                sb.Append(row.ToString("000", CultureInfo.InvariantCulture));
                for (int ch = 0; ch < pattern.Channels; ch++)
                {
                    sb.Append(" | ").Append(FormatCell(pattern[row, ch]));
                }

                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public static IntermediateSong Read(string path)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        string[] lines = File.ReadAllLines(path);

        var song = new IntermediateSong();
        string section = string.Empty;
        int patternIndex = -1;
        var patternRows = new List<IntermediateCell[]>();

        void FlushPattern()
        {
            if (patternIndex < 0)
            {
                return;
            }

            int rows = Math.Max(song.Rows, patternRows.Count);
            var pattern = new IntermediatePattern(rows, song.Channels);
            for (int row = 0; row < patternRows.Count && row < rows; row++)
            {
                var cells = patternRows[row];
                for (int ch = 0; ch < song.Channels && ch < cells.Length; ch++)
                {
                    pattern[row, ch] = cells[ch];
                }
            }

            while (song.Patterns.Count <= patternIndex)
            {
                song.Patterns.Add(new IntermediatePattern(rows, song.Channels));
            }

            song.Patterns[patternIndex] = pattern;
            patternRows.Clear();
        }

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            bool isSectionHeader = line.StartsWith('[') && line.EndsWith(']');

            if (section == "description" && !isSectionHeader)
            {
                if (!line.StartsWith('#'))
                {
                    song.Description.Add(rawLine.TrimEnd());
                }

                continue;
            }

            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(Header, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (isSectionHeader)
            {
                FlushPattern();
                patternIndex = -1;
                string name = line[1..^1].Trim();
                if (name.StartsWith("Pattern", StringComparison.OrdinalIgnoreCase))
                {
                    section = "pattern";
                    patternIndex = int.Parse(name[7..].Trim(), CultureInfo.InvariantCulture);
                }
                else
                {
                    section = name.ToLowerInvariant();
                }

                continue;
            }

            switch (section)
            {
                case "samples":
                    song.Samples.Add(ParseSample(line, directory));
                    break;

                case "order":
                    foreach (string token in line.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        song.Order.Add(int.Parse(token, CultureInfo.InvariantCulture));
                    }

                    break;

                case "pattern":
                    patternRows.Add(ParseRow(line, song.Channels));
                    break;

                default:
                    ParseHeaderLine(song, line);
                    break;
            }
        }

        FlushPattern();
        TrimBlankEnds(song.Description);

        if (song.Patterns.Count == 0)
        {
            throw new InvalidDataException("The intermediate song file contains no patterns.");
        }

        return song;
    }

    private static void TrimBlankEnds(List<string> lines)
    {
        while (lines.Count > 0 && lines[0].Trim().Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
    }

    private static void ParseHeaderLine(IntermediateSong song, string line)
    {
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            return;
        }

        string key = line[..colon].Trim().ToLowerInvariant();
        string value = line[(colon + 1)..].Trim();

        switch (key)
        {
            case "title":
                song.Title = value;
                break;
            case "author":
                song.Author = value;
                break;
            case "source":
                song.Source = value;
                break;
            case "channels":
                song.Channels = int.Parse(value, CultureInfo.InvariantCulture);
                break;
            case "rows":
                song.Rows = int.Parse(value, CultureInfo.InvariantCulture);
                break;
            case "bpm":
                song.Bpm = int.Parse(value, CultureInfo.InvariantCulture);
                break;
            case "speed":
                song.Speed = int.Parse(value, CultureInfo.InvariantCulture);
                break;
            case "restart":
                song.Restart = int.Parse(value, CultureInfo.InvariantCulture);
                break;
        }
    }

    private static IntermediateSample ParseSample(string line, string directory)
    {
        string[] parts = line.Split('|');
        if (parts.Length < 2)
        {
            throw new InvalidDataException($"Malformed sample line: '{line}'.");
        }

        var sample = new IntermediateSample
        {
            Id = int.Parse(parts[0].Trim(), CultureInfo.InvariantCulture),
            FileName = parts[1].Trim(),
        };

        if (parts.Length > 2)
        {
            sample.Volume = Math.Clamp(int.Parse(parts[2].Trim(), CultureInfo.InvariantCulture), 0, 64);
        }

        if (parts.Length > 3)
        {
            sample.Pan = Math.Clamp(int.Parse(parts[3].Trim(), CultureInfo.InvariantCulture), 0, 15);
        }

        if (parts.Length > 4)
        {
            sample.LoopStart = int.Parse(parts[4].Trim(), CultureInfo.InvariantCulture);
        }

        if (parts.Length > 5)
        {
            sample.LoopEnd = int.Parse(parts[5].Trim(), CultureInfo.InvariantCulture);
        }

        if (parts.Length > 6)
        {
            sample.Name = parts[6].Trim();
        }

        if (parts.Length > 7 &&
            double.TryParse(parts[7].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sourceRate) &&
            sourceRate > 0)
        {
            sample.SourceRate = sourceRate;
        }

        string wavPath = Path.Combine(directory, sample.FileName);
        if (!File.Exists(wavPath))
        {
            throw new FileNotFoundException($"Sample file '{sample.FileName}' referenced by the song file is missing.", wavPath);
        }

        (short[] pcm, int rate) = WavFile.Read(wavPath);
        sample.Pcm = pcm;
        sample.SampleRate = rate;
        sample.LoopStart = sample.LoopStart < 0 ? -1 : Math.Min(sample.LoopStart, pcm.Length);
        sample.LoopEnd = sample.LoopEnd < 0 ? -1 : Math.Min(sample.LoopEnd, pcm.Length);
        return sample;
    }

    private static IntermediateCell[] ParseRow(string line, int channels)
    {
        string[] parts = line.Split('|');
        var cells = new IntermediateCell[Math.Max(channels, parts.Length - 1)];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Note = -1;
        }

        for (int i = 1; i < parts.Length; i++)
        {
            cells[i - 1] = ParseCell(parts[i]);
        }

        return cells;
    }

    private static IntermediateCell ParseCell(string text)
    {
        var cell = new IntermediateCell { Note = -1 };
        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 0)
        {
            cell.Note = ModNotes.ParseNoteName(tokens[0]);
        }

        if (tokens.Length > 1 && tokens[1] is not ("--" or ".."))
        {
            cell.Sample = int.Parse(tokens[1], CultureInfo.InvariantCulture);
        }

        if (tokens.Length > 2 && tokens[2] is not ("..." or "---"))
        {
            string effect = tokens[2];
            cell.Effect = Convert.ToInt32(effect[..1], 16);
            cell.Parameter = Convert.ToInt32(effect[1..], 16);
        }

        return cell;
    }

    private static string FormatCell(IntermediateCell cell)
    {
        string note = cell.Note >= 0 ? ModNotes.NoteName(cell.Note) : "---";
        string sample = cell.Sample > 0 ? cell.Sample.ToString("00", CultureInfo.InvariantCulture) : "--";
        string effect = cell.HasEffect
            ? cell.Effect.ToString("X1", CultureInfo.InvariantCulture) + cell.Parameter.ToString("X2", CultureInfo.InvariantCulture)
            : "...";
        return $"{note} {sample} {effect}";
    }
}
