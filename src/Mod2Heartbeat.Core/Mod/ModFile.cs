namespace Mod2Heartbeat.Core.Mod;

/// <summary>One sample header of an Amiga MOD file plus its raw signed 8 bit data.</summary>
public sealed class ModSample
{
    public required string Name { get; init; }

    /// <summary>Length in bytes.</summary>
    public required int Length { get; init; }

    /// <summary>Finetune, -8..7 in 1/8th semitone steps.</summary>
    public required int FineTune { get; init; }

    /// <summary>Default volume, 0..64.</summary>
    public required int Volume { get; init; }

    /// <summary>Repeat start in bytes.</summary>
    public required int RepeatStart { get; init; }

    /// <summary>Repeat length in bytes.</summary>
    public required int RepeatLength { get; init; }

    /// <summary>Signed 8 bit sample data.</summary>
    public required sbyte[] Data { get; init; }

    public bool HasData => Data.Length > 2;

    public bool IsLooped => RepeatLength > 2 && RepeatStart + RepeatLength <= Data.Length;
}

/// <summary>A single note cell of a MOD pattern.</summary>
public readonly record struct ModCell(int SampleNumber, int Period, int Effect, int Parameter)
{
    public bool IsEmpty => SampleNumber == 0 && Period == 0 && Effect == 0 && Parameter == 0;
}

public sealed class ModPattern
{
    public ModPattern(int rows, int channels)
    {
        Rows = rows;
        Channels = channels;
        Cells = new ModCell[rows * channels];
    }

    public int Rows { get; }

    public int Channels { get; }

    public ModCell[] Cells { get; }

    public ModCell this[int row, int channel]
    {
        get => Cells[(row * Channels) + channel];
        set => Cells[(row * Channels) + channel] = value;
    }
}

public sealed class ModFile
{
    public required string Title { get; init; }

    public required int Channels { get; init; }

    public required IReadOnlyList<ModSample> Samples { get; init; }

    public required IReadOnlyList<ModPattern> Patterns { get; init; }

    /// <summary>Pattern order, one entry per used song position.</summary>
    public required IReadOnlyList<int> Order { get; init; }

    /// <summary>Restart position from the MOD header (may be out of range, then treated as 0).</summary>
    public required int RestartPosition { get; init; }

    public required string FormatTag { get; init; }
}
