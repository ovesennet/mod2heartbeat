using System.Runtime.InteropServices;

namespace Mod2Heartbeat.Core.Heartbeat;

/// <summary>A block of 16 bit PCM sample data placed at a 64 KB REU bank boundary.</summary>
public sealed class HeartbeatSampleData
{
    public required string Name { get; init; }

    /// <summary>
    /// Signed 16 bit PCM payload. Kept as samples rather than as a byte array so that converting
    /// a large collection does not hold two copies of every sample in memory.
    /// </summary>
    public required short[] Pcm { get; init; }

    /// <summary>Assigned REU bank, filled in by the writer.</summary>
    public int Bank { get; internal set; }

    /// <summary>Size of the payload in REU bytes.</summary>
    public int ByteLength => Pcm.Length * 2;

    public int Banks => Math.Max(1, (ByteLength + HeartbeatFormat.BankSize - 1) / HeartbeatFormat.BankSize);

    /// <summary>The payload as the little endian bytes the REU holds.</summary>
    public ReadOnlySpan<byte> AsBytes()
    {
        if (!BitConverter.IsLittleEndian)
        {
            var swapped = new byte[ByteLength];
            for (int i = 0; i < Pcm.Length; i++)
            {
                swapped[i * 2] = (byte)(Pcm[i] & 0xFF);
                swapped[(i * 2) + 1] = (byte)((Pcm[i] >> 8) & 0xFF);
            }

            return swapped;
        }

        return MemoryMarshal.AsBytes<short>(Pcm);
    }
}

/// <summary>One of the 64 sample slots. Several slots may share the same sample data.</summary>
public sealed class HeartbeatSampleSlot
{
    public required string Name { get; set; }

    public required HeartbeatSampleData Data { get; init; }

    /// <summary>0-63.</summary>
    public int Volume { get; set; } = 0x3F;

    /// <summary>0-15, 8 is centre.</summary>
    public int Pan { get; set; } = 8;

    /// <summary>Semitones added to every note played with this slot.</summary>
    public int NotePitch { get; set; }

    public int FineTune { get; set; }

    public int Portamento { get; set; }

    /// <summary>Loop point A as a byte offset into the sample data.</summary>
    public int LoopStart { get; set; }

    /// <summary>Loop point B as a byte offset into the sample data.</summary>
    public int LoopEnd { get; set; }

    public int LoopMode { get; set; }

    public bool Drum { get; set; }
}

public sealed class HeartbeatPattern
{
    public byte[] Data { get; } = new byte[HeartbeatFormat.PatternBytes];

    public void Set(int row, int column, int note, int value)
    {
        int offset = (row * HeartbeatFormat.RowBytes) + column;
        Data[offset] = (byte)note;
        Data[offset + 1] = (byte)value;
    }

    public (byte Note, byte Value) Get(int row, int column)
    {
        int offset = (row * HeartbeatFormat.RowBytes) + column;
        return (Data[offset], Data[offset + 1]);
    }
}

/// <summary>In memory model of a Heartbeat Soundtracker song.</summary>
public sealed class HeartbeatSong
{
    public string Title { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public string Notepad { get; set; } = string.Empty;

    /// <summary>64-319.</summary>
    public int Bpm { get; set; } = 125;

    public int DefaultPatternLength { get; set; } = HeartbeatFormat.PatternRows;

    public string[] ChannelNames { get; } = new string[HeartbeatFormat.UltimateAudioChannels];

    public List<HeartbeatSampleSlot> Slots { get; } = [];

    public List<HeartbeatPattern> Patterns { get; } = [];

    /// <summary>Sequencer pattern numbers, $01-$40, $00 = end, $FF = loop.</summary>
    public byte[] SequencerPatterns { get; } = new byte[HeartbeatFormat.MaxSequencerSteps];

    public byte[] SequencerTranspose { get; } = new byte[HeartbeatFormat.MaxSequencerSteps];

    public byte[] SequencerUltMutes { get; } = new byte[HeartbeatFormat.MaxSequencerSteps];

    public byte[] SequencerSidMutes { get; } = new byte[HeartbeatFormat.MaxSequencerSteps];

    public HeartbeatSong()
    {
        for (int i = 0; i < ChannelNames.Length; i++)
        {
            ChannelNames[i] = $"Ch {i + 1}";
        }
    }
}
