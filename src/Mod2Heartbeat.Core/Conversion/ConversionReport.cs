namespace Mod2Heartbeat.Core.Conversion;

/// <summary>Options controlling the MOD to Heartbeat Soundtracker conversion.</summary>
public sealed class ConversionOptions
{
    /// <summary>Reproduce the hard left/right/right/left panning of the Amiga hardware.</summary>
    public bool AmigaPanning { get; init; }

    /// <summary>Author written into the song header. Null keeps the author found in the source song.</summary>
    public string? Author { get; init; }

    /// <summary>
    /// Heartbeat rows per MOD row. 2 doubles the resolution of the effect conversion, null picks
    /// the best value that still fits the pattern, position and tempo limits.
    /// </summary>
    public int? Subdivision { get; init; }
}

/// <summary>Collects everything the user should know about a conversion.</summary>
public sealed class ConversionReport
{
    private readonly List<string> _warnings = [];
    private readonly Dictionary<string, int> _droppedEffects = [];

    public IReadOnlyList<string> Warnings => _warnings;

    public IReadOnlyDictionary<string, int> DroppedEffects => _droppedEffects;

    public int Patterns { get; set; }

    public int SampleSlots { get; set; }

    public int VolumeVariants { get; set; }

    public int SequencerSteps { get; set; }

    /// <summary>Heartbeat rows per MOD row.</summary>
    public int Subdivision { get; set; } = 1;

    /// <summary>Track commands emitted to follow volume, pitch and panning over time.</summary>
    public int Commands { get; set; }

    /// <summary>Output rows where the emitted pitch is more than a quarter semitone off.</summary>
    public int PitchErrorRows { get; set; }

    /// <summary>Output rows where a channel is playing at all (the denominator for the above).</summary>
    public int PlayingRows { get; set; }

    /// <summary>Worst pitch difference in semitones between the module and the emitted song.</summary>
    public double MaxPitchError { get; set; }

    public int ImageBytes { get; set; }

    public void Warn(string message)
    {
        if (!_warnings.Contains(message))
        {
            _warnings.Add(message);
        }
    }

    public void DropEffect(int effect, int parameter)
    {
        string name = EffectName(effect, parameter);
        _droppedEffects[name] = _droppedEffects.GetValueOrDefault(name) + 1;
    }

    private static string EffectName(int effect, int parameter) => effect switch
    {
        0x0 => "0xy arpeggio",
        0x1 => "1xx portamento up",
        0x2 => "2xx portamento down",
        0x3 => "3xx tone portamento",
        0x4 => "4xy vibrato",
        0x5 => "5xy tone portamento + volume slide",
        0x6 => "6xy vibrato + volume slide",
        0x7 => "7xy tremolo",
        0x8 => "8xx set panning",
        0x9 => "9xx sample offset",
        0xA => "Axy volume slide",
        0xB => "Bxx position jump",
        0xC => "Cxx set volume",
        0xD => "Dxx pattern break",
        0xE => $"E{parameter >> 4:X1}x extended",
        _ => "Fxx set speed/tempo",
    };
}
