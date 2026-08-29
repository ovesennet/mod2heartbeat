using System.Text;

namespace Mod2Heartbeat.Core.Mod;

/// <summary>Reads Amiga MOD files (15 and 31 sample variants, 1-8 channels).</summary>
public static class ModReader
{
    public const int PatternRows = 64;

    public static ModFile Read(string path) => Read(File.ReadAllBytes(path));

    public static ModFile Read(byte[] data)
    {
        if (data.Length < 600)
        {
            throw new ModFormatException("File is too small to be an Amiga MOD file.");
        }

        string tag = data.Length >= 1084 ? Encoding.ASCII.GetString(data, 1080, 4) : string.Empty;
        int channels = ChannelsFromTag(tag, out bool has31Samples);

        int sampleCount = has31Samples ? 31 : 15;
        int headerSize = 20 + (sampleCount * 30) + 1 + 1 + 128 + (has31Samples ? 4 : 0);

        string title = ReadString(data, 0, 20);

        var headers = new (int Length, int FineTune, int Volume, int RepeatStart, int RepeatLength, string Name)[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            int o = 20 + (i * 30);
            string name = ReadString(data, o, 22);
            int length = ReadBigEndianWord(data, o + 22) * 2;
            int fineTune = data[o + 24] & 0x0F;
            if (fineTune > 7)
            {
                fineTune -= 16;
            }

            int volume = Math.Clamp((int)data[o + 25], 0, 64);
            int repeatStart = ReadBigEndianWord(data, o + 26) * 2;
            int repeatLength = ReadBigEndianWord(data, o + 28) * 2;
            headers[i] = (length, fineTune, volume, repeatStart, repeatLength, name);
        }

        int songLength = Math.Clamp((int)data[20 + (sampleCount * 30)], 1, 128);
        int restart = data[20 + (sampleCount * 30) + 1];

        int orderOffset = 20 + (sampleCount * 30) + 2;
        var rawOrder = new int[128];
        int highestPattern = 0;
        for (int i = 0; i < 128; i++)
        {
            rawOrder[i] = data[orderOffset + i];
            highestPattern = Math.Max(highestPattern, rawOrder[i]);
        }

        int patternCount = highestPattern + 1;
        int patternSize = PatternRows * channels * 4;

        var patterns = new List<ModPattern>(patternCount);
        for (int p = 0; p < patternCount; p++)
        {
            var pattern = new ModPattern(PatternRows, channels);
            int baseOffset = headerSize + (p * patternSize);
            for (int row = 0; row < PatternRows; row++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int o = baseOffset + (row * channels * 4) + (ch * 4);
                    if (o + 3 >= data.Length)
                    {
                        continue;
                    }

                    int b0 = data[o];
                    int b1 = data[o + 1];
                    int b2 = data[o + 2];
                    int b3 = data[o + 3];
                    int sample = (b0 & 0xF0) | (b2 >> 4);
                    int period = ((b0 & 0x0F) << 8) | b1;
                    pattern[row, ch] = new ModCell(sample, period, b2 & 0x0F, b3);
                }
            }

            patterns.Add(pattern);
        }

        var samples = new List<ModSample>(sampleCount);
        int sampleDataOffset = headerSize + (patternCount * patternSize);
        for (int i = 0; i < sampleCount; i++)
        {
            var h = headers[i];
            int available = Math.Max(0, Math.Min(h.Length, data.Length - sampleDataOffset));
            var pcm = new sbyte[available];
            for (int j = 0; j < available; j++)
            {
                pcm[j] = unchecked((sbyte)data[sampleDataOffset + j]);
            }

            sampleDataOffset += h.Length;

            int repeatStart = Math.Min(h.RepeatStart, available);
            int repeatLength = Math.Min(h.RepeatLength, Math.Max(0, available - repeatStart));

            samples.Add(new ModSample
            {
                Name = h.Name,
                Length = available,
                FineTune = h.FineTune,
                Volume = h.Volume,
                RepeatStart = repeatStart,
                RepeatLength = repeatLength,
                Data = pcm,
            });
        }

        return new ModFile
        {
            Title = title,
            Channels = channels,
            Samples = samples,
            Patterns = patterns,
            Order = rawOrder.Take(songLength).ToArray(),
            RestartPosition = restart,
            FormatTag = string.IsNullOrWhiteSpace(tag) ? "SoundTracker" : tag,
        };
    }

    private static int ChannelsFromTag(string tag, out bool has31Samples)
    {
        has31Samples = true;
        switch (tag)
        {
            case "M.K.":
            case "M!K!":
            case "M&K!":
            case "N.T.":
            case "FLT4":
            case "4CHN":
                return 4;
            case "6CHN":
                return 6;
            case "8CHN":
            case "OCTA":
            case "CD81":
            case "FLT8":
                return 8;
            case "2CHN":
                return 2;
        }

        // "xxCH" / "xCHN" style tags used by multi channel trackers.
        if (tag.Length == 4 && char.IsAsciiDigit(tag[0]) && char.IsAsciiDigit(tag[1]) && tag[2] == 'C' && tag[3] == 'H')
        {
            return ((tag[0] - '0') * 10) + (tag[1] - '0');
        }

        if (tag.Length == 4 && char.IsAsciiDigit(tag[0]) && tag[1..] == "CHN")
        {
            return tag[0] - '0';
        }

        has31Samples = false;
        return 4;
    }

    private static string ReadString(byte[] data, int offset, int length)
    {
        int end = offset + Math.Min(length, Math.Max(0, data.Length - offset));
        var sb = new StringBuilder();
        for (int i = offset; i < end; i++)
        {
            byte b = data[i];
            if (b == 0)
            {
                break;
            }

            sb.Append(b is >= 32 and < 127 ? (char)b : ' ');
        }

        return sb.ToString().TrimEnd();
    }

    private static int ReadBigEndianWord(byte[] data, int offset) =>
        offset + 1 < data.Length ? (data[offset] << 8) | data[offset + 1] : 0;
}

public sealed class ModFormatException : Exception
{
    public ModFormatException(string message)
        : base(message)
    {
    }
}
