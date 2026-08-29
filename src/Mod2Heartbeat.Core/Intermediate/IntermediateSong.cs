namespace Mod2Heartbeat.Core.Intermediate;

using Mod2Heartbeat.Core.Mod;

/// <summary>One sample of the intermediate song, backed by a 16 bit mono PCM wav file.</summary>
public sealed class IntermediateSample
{
    /// <summary>1 based sample number as used by the pattern data.</summary>
    public required int Id { get; init; }

    /// <summary>Wav file name, relative to the intermediate song file.</summary>
    public required string FileName { get; set; }

    /// <summary>Original MOD sample name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Default volume 0-64.</summary>
    public int Volume { get; set; } = 64;

    /// <summary>Panning 0-15, 8 is centre.</summary>
    public int Pan { get; set; } = 8;

    /// <summary>Loop start in sample frames, -1 when the sample does not loop.</summary>
    public int LoopStart { get; set; } = -1;

    /// <summary>Loop end (exclusive) in sample frames, -1 when the sample does not loop.</summary>
    public int LoopEnd { get; set; } = -1;

    public bool IsLooped => LoopStart >= 0 && LoopEnd > LoopStart;

    /// <summary>Decoded PCM data, loaded from <see cref="FileName"/>.</summary>
    public short[] Pcm { get; set; } = [];

    public int SampleRate { get; set; } = Heartbeat.HeartbeatFormat.NominalSampleRate;

    /// <summary>
    /// Playback rate of the original 8-bit sample the wav was resampled from. Together with
    /// <see cref="SampleRate"/> it gives the resample ratio, which turns a MOD byte offset
    /// (effect <c>9xx</c>) into a frame offset in the wav.
    /// </summary>
    public double SourceRate { get; set; } = ModNotes.MiddleRate;

    public bool HasData => Pcm.Length > 0;
}

/// <summary>A pattern cell in MOD terms: note index, sample number and MOD effect.</summary>
public struct IntermediateCell
{
    /// <summary>Note index, 0 = C-0 .. 71 = B-5, -1 = no note.</summary>
    public int Note;

    /// <summary>Sample number 1-31, 0 = none.</summary>
    public int Sample;

    /// <summary>MOD effect number 0-15.</summary>
    public int Effect;

    /// <summary>MOD effect parameter 0-255.</summary>
    public int Parameter;

    public readonly bool HasEffect => Effect != 0 || Parameter != 0;

    public readonly bool IsEmpty => Note < 0 && Sample == 0 && !HasEffect;
}

public sealed class IntermediatePattern
{
    public IntermediatePattern(int rows, int channels)
    {
        Rows = rows;
        Channels = channels;
        Cells = new IntermediateCell[rows * channels];
        for (int i = 0; i < Cells.Length; i++)
        {
            Cells[i].Note = -1;
        }
    }

    public int Rows { get; }

    public int Channels { get; }

    public IntermediateCell[] Cells { get; }

    public IntermediateCell this[int row, int channel]
    {
        get => Cells[(row * Channels) + channel];
        set => Cells[(row * Channels) + channel] = value;
    }
}

/// <summary>
/// Editable, tracker like representation of a song, sitting between the MOD file and the
/// Heartbeat Soundtracker REU image.
/// </summary>
public sealed class IntermediateSong
{
    public string Title { get; set; } = string.Empty;

    /// <summary>Author, guessed from the MOD message when the module names one.</summary>
    public string Author { get; set; } = string.Empty;

    /// <summary>
    /// Free text the module carries as metadata. MOD files have no message chunk, so authors
    /// traditionally write their greetings, credits and ascii art into the names of empty samples.
    /// </summary>
    public List<string> Description { get; } = [];

    public string Source { get; set; } = string.Empty;

    public int Channels { get; set; } = 4;

    public int Rows { get; set; } = 64;

    /// <summary>MOD tempo in BPM (default 125).</summary>
    public int Bpm { get; set; } = 125;

    /// <summary>MOD speed in ticks per row (default 6).</summary>
    public int Speed { get; set; } = 6;

    /// <summary>Order index the song loops back to.</summary>
    public int Restart { get; set; }

    public List<IntermediateSample> Samples { get; } = [];

    public List<int> Order { get; } = [];

    public List<IntermediatePattern> Patterns { get; } = [];

    public IntermediateSample? FindSample(int id) => Samples.FirstOrDefault(s => s.Id == id);
}
