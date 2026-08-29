using System.Text;

namespace Mod2Heartbeat.Core.Heartbeat;

/// <summary>Serialises a <see cref="HeartbeatSong"/> into a Heartbeat Soundtracker REU image.</summary>
public static class HeartbeatWriter
{
    private static readonly int[] DefaultSidAddresses =
        [0xD400, 0xD420, 0xD480, 0xD4A0, 0xD500, 0xD520, 0xD580, 0xD5A0];

    public static byte[] Build(HeartbeatSong song)
    {
        ArgumentNullException.ThrowIfNull(song);
        Validate(song);

        int imageBanks = AssignBanks(song);
        var image = new byte[imageBanks * HeartbeatFormat.BankSize];

        WriteHeaderBanks(image, song);
        WriteSamples(image, song);

        return image;
    }

    /// <summary>
    /// Writes the image straight to a file. Identical to <see cref="Build"/> followed by
    /// <see cref="File.WriteAllBytes(string, byte[])"/>, but never holds the whole image (up to
    /// 16 MB, always on the large object heap) in memory, which matters when converting a large
    /// collection in one process.
    /// </summary>
    /// <returns>The number of bytes written.</returns>
    public static long Write(HeartbeatSong song, string path)
    {
        ArgumentNullException.ThrowIfNull(song);
        Validate(song);

        int imageBanks = AssignBanks(song);

        // The signature, notepad, song data and patterns all live below the first sample bank.
        var header = new byte[HeartbeatFormat.FirstSampleBank * HeartbeatFormat.BankSize];
        WriteHeaderBanks(header, song);

        using var stream = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.SequentialScan);

        stream.Write(header, 0, header.Length);

        // AssignBanks hands out banks in slot order, so the sample data follows in that order.
        var written = new HashSet<HeartbeatSampleData>();
        var padding = new byte[1 << 16];
        foreach (var slot in song.Slots)
        {
            if (!written.Add(slot.Data))
            {
                continue;
            }

            var bytes = slot.Data.AsBytes();
            stream.Write(bytes);
            long pad = ((long)slot.Data.Banks * HeartbeatFormat.BankSize) - bytes.Length;
            while (pad > 0)
            {
                int chunk = (int)Math.Min(pad, padding.Length);
                stream.Write(padding, 0, chunk);
                pad -= chunk;
            }
        }

        long expected = (long)imageBanks * HeartbeatFormat.BankSize;
        if (stream.Position != expected)
        {
            stream.SetLength(expected);
        }

        return expected;
    }

    private static void Validate(HeartbeatSong song)
    {
        if (song.Patterns.Count > HeartbeatFormat.MaxPatterns)
        {
            throw new InvalidOperationException(
                $"Song uses {song.Patterns.Count} patterns, Heartbeat Soundtracker supports {HeartbeatFormat.MaxPatterns}.");
        }

        if (song.Slots.Count > HeartbeatFormat.MaxSampleSlots)
        {
            throw new InvalidOperationException(
                $"Song uses {song.Slots.Count} sample slots, Heartbeat Soundtracker supports {HeartbeatFormat.MaxSampleSlots}.");
        }
    }

    /// <summary>Fills everything below the first sample bank: signature, notepad, song data, patterns.</summary>
    private static void WriteHeaderBanks(byte[] image, HeartbeatSong song)
    {
        WriteAscii(image, HeartbeatFormat.SignatureAddress, HeartbeatFormat.Signature, 32);
        WriteNotepad(image, song.Notepad);
        WriteSongData(image, song);
        WritePatterns(image, song);
    }

    /// <summary>Hands out REU banks to the distinct sample data blocks and returns the image size in banks.</summary>
    private static int AssignBanks(HeartbeatSong song)
    {
        int bank = HeartbeatFormat.FirstSampleBank;
        var seen = new HashSet<HeartbeatSampleData>();

        foreach (var slot in song.Slots)
        {
            if (!seen.Add(slot.Data))
            {
                continue;
            }

            slot.Data.Bank = bank;
            bank += slot.Data.Banks;
            if (bank - 1 > HeartbeatFormat.MaxSampleBank)
            {
                throw new InvalidOperationException(
                    "Sample data does not fit into the 16 MB REU. Reduce the number or length of samples.");
            }
        }

        return Math.Max(bank, HeartbeatFormat.FirstSampleBank);
    }

    private static void WriteNotepad(byte[] image, string notepad)
    {
        for (int i = 0; i < HeartbeatFormat.NotepadSize; i++)
        {
            image[HeartbeatFormat.NotepadAddress + i] = 0x20;
        }

        int line = 0;
        foreach (string raw in (notepad ?? string.Empty).Replace("\r", string.Empty).Split('\n'))
        {
            if (line >= 25)
            {
                break;
            }

            string text = raw.Length > 40 ? raw[..40] : raw;
            for (int i = 0; i < text.Length; i++)
            {
                image[HeartbeatFormat.NotepadAddress + (line * 40) + i] = ScreenCode(text[i]);
            }

            line++;
        }
    }

    private static void WriteSongData(byte[] image, HeartbeatSong song)
    {
        int b = HeartbeatFormat.SongDataAddress;

        Array.Copy(song.SequencerPatterns, 0, image, b + HeartbeatFormat.SequencerPatterns, 256);
        Array.Copy(song.SequencerTranspose, 0, image, b + HeartbeatFormat.SequencerTranspose, 256);
        Array.Copy(song.SequencerUltMutes, 0, image, b + HeartbeatFormat.SequencerUltMutes, 256);
        Array.Copy(song.SequencerSidMutes, 0, image, b + HeartbeatFormat.SequencerSidMutes, 256);

        for (int i = 0; i < HeartbeatFormat.SidCount; i++)
        {
            WriteAscii(image, b + HeartbeatFormat.SidNames + (i * 16), $"SID {i + 1}", 16);
            image[b + HeartbeatFormat.SidVolumes + i] = 0x0F;
            image[b + HeartbeatFormat.SidTestNotes + (i * 2)] = HeartbeatFormat.NoteC4;
            image[b + HeartbeatFormat.SidTestNotes + (i * 2) + 1] = (byte)(i + 1);
            image[b + HeartbeatFormat.SidAddresses + (i * 2)] = (byte)(DefaultSidAddresses[i] & 0xFF);
            image[b + HeartbeatFormat.SidAddresses + (i * 2) + 1] = (byte)(DefaultSidAddresses[i] >> 8);
        }

        for (int i = 0; i < HeartbeatFormat.UltimateAudioChannels; i++)
        {
            WriteAscii(image, b + HeartbeatFormat.ChannelNames + (i * 8), song.ChannelNames[i] ?? string.Empty, 8);
        }

        WriteAscii(image, b + HeartbeatFormat.SongTitle, song.Title, 32);
        WriteAscii(image, b + HeartbeatFormat.SongAuthor, song.Author, 32);

        int bpm = Math.Clamp(song.Bpm, HeartbeatFormat.MinBpm, HeartbeatFormat.MaxBpm);
        image[b + HeartbeatFormat.StartingTempo] = (byte)(bpm - HeartbeatFormat.MinBpm);
        image[b + HeartbeatFormat.HardRestartTime] = 0x05;
        image[b + HeartbeatFormat.SongPatternLength] = (byte)Math.Clamp(song.DefaultPatternLength, 1, 64);
        image[b + HeartbeatFormat.HardRestartSr] = 0x0F;
        image[b + HeartbeatFormat.HardRestartAd] = 0x0F;
        image[b + HeartbeatFormat.HardRestartGateOnTime] = 0x00;
        image[b + HeartbeatFormat.HardRestartGateOnWave] = 0x01;

        string stamp = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
        for (int i = 0; i < 4; i++)
        {
            WriteAscii(image, b + HeartbeatFormat.DateStrings + (i * 16), stamp, 16);
        }

        for (int i = 0; i < song.Slots.Count; i++)
        {
            WriteSlot(image, b + HeartbeatFormat.SampleParams + (i * HeartbeatFormat.SampleParamSize), song.Slots[i]);
        }
    }

    private static void WriteSlot(byte[] image, int offset, HeartbeatSampleSlot slot)
    {
        WriteAscii(image, offset + HeartbeatFormat.SlotName, slot.Name, 16);
        image[offset + HeartbeatFormat.SlotVolume] = (byte)Math.Clamp(slot.Volume, 0, 0x3F);
        image[offset + HeartbeatFormat.SlotPan] = (byte)Math.Clamp(slot.Pan, 0, 0x0F);
        image[offset + HeartbeatFormat.SlotNotePitch] = unchecked((byte)slot.NotePitch);
        image[offset + HeartbeatFormat.SlotFineTune] = unchecked((byte)slot.FineTune);
        image[offset + HeartbeatFormat.SlotPortamento] = (byte)Math.Clamp(slot.Portamento, 0, 0xFF);
        image[offset + HeartbeatFormat.SlotReuBank] = (byte)slot.Data.Bank;
        WriteInt24(image, offset + HeartbeatFormat.SlotLength, slot.Data.ByteLength);
        WriteInt24(image, offset + HeartbeatFormat.SlotLoopA, slot.LoopStart);
        WriteInt24(image, offset + HeartbeatFormat.SlotLoopB, slot.LoopEnd);
        image[offset + HeartbeatFormat.SlotFlags] = (byte)((slot.LoopMode & 0x03) | (slot.Drum ? 0x80 : 0x00));
    }

    private static void WritePatterns(byte[] image, HeartbeatSong song)
    {
        for (int i = 0; i < song.Patterns.Count; i++)
        {
            int address = HeartbeatFormat.PatternAddress(i + 1);
            Array.Copy(song.Patterns[i].Data, 0, image, address, HeartbeatFormat.PatternBytes);
        }
    }

    private static void WriteSamples(byte[] image, HeartbeatSong song)
    {
        var written = new HashSet<HeartbeatSampleData>();

        foreach (var slot in song.Slots)
        {
            if (!written.Add(slot.Data))
            {
                continue;
            }

            slot.Data.AsBytes().CopyTo(image.AsSpan(slot.Data.Bank * HeartbeatFormat.BankSize));
        }
    }

    private static void WriteInt24(byte[] image, int offset, int value)
    {
        image[offset] = (byte)(value & 0xFF);
        image[offset + 1] = (byte)((value >> 8) & 0xFF);
        image[offset + 2] = (byte)((value >> 16) & 0xFF);
    }

    private static void WriteAscii(byte[] image, int offset, string text, int maxLength)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text ?? string.Empty);
        int count = Math.Min(bytes.Length, maxLength);
        for (int i = 0; i < count; i++)
        {
            image[offset + i] = bytes[i];
        }
    }

    /// <summary>Converts an ASCII character to a C64 screen code (lower case character set).</summary>
    internal static byte ScreenCode(char c) => c switch
    {
        >= 'a' and <= 'z' => (byte)(c - 'a' + 1),
        >= 'A' and <= 'Z' => (byte)c,
        >= ' ' and <= '?' => (byte)c,
        '@' => 0,
        '[' => 0x1B,
        ']' => 0x1D,
        _ => 0x20,
    };
}

