namespace Mod2Heartbeat.Core.Mod;

/// <summary>Amiga period tables and period to note conversion.</summary>
public static class ModNotes
{
    /// <summary>Number of semitones covered by the extended note table (C-0 .. B-5).</summary>
    public const int NoteCount = 72;

    /// <summary>Index of C-2 (Amiga period 428) in the extended note table.</summary>
    public const int MiddleNoteIndex = 24;

    /// <summary>Amiga replay clock (PAL).</summary>
    public const double PalClock = 7093789.2;

    /// <summary>Playback rate of period 428 (MOD note C-2), 8287.14 Hz.</summary>
    public const double MiddleRate = PalClock / (428.0 * 2.0);

    private static readonly string[] NoteNames =
        ["C-", "C#", "D-", "D#", "E-", "F-", "F#", "G-", "G#", "A-", "A#", "B-"];

    /// <summary>Untuned Amiga periods for octave 1 (C-1 .. B-1).</summary>
    private static readonly int[] Octave1 =
        [856, 808, 762, 720, 678, 640, 604, 570, 538, 508, 480, 453];

    private static readonly double[] BasePeriods = BuildBasePeriods();

    /// <summary>Playback rate in Hz of the given note index when the sample is untuned.</summary>
    public static double RateOf(int noteIndex) => MiddleRate * Math.Pow(2.0, (noteIndex - MiddleNoteIndex) / 12.0);

    /// <summary>Nominal period of a note index for a sample with the given finetune.</summary>
    public static double PeriodOf(int noteIndex, int fineTune)
    {
        noteIndex = Math.Clamp(noteIndex, 0, NoteCount - 1);
        return BasePeriods[noteIndex] * Math.Pow(2.0, -fineTune / 96.0);
    }

    /// <summary>Maps an Amiga period to the closest note index, or -1 when there is no note.</summary>
    public static int PeriodToNote(int period, int fineTune)
    {
        if (period <= 0)
        {
            return -1;
        }

        double target = Math.Log2(period);
        int best = -1;
        double bestDistance = double.MaxValue;
        for (int i = 0; i < NoteCount; i++)
        {
            double distance = Math.Abs(target - Math.Log2(PeriodOf(i, fineTune)));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return best;
    }

    public static string NoteName(int noteIndex) =>
        noteIndex < 0 || noteIndex >= NoteCount
            ? "---"
            : NoteNames[noteIndex % 12] + (noteIndex / 12).ToString();

    /// <summary>Parses "C-2" style note names back into a note index, -1 for "---".</summary>
    public static int ParseNoteName(string text)
    {
        text = text.Trim();
        if (text.Length < 3 || text[0] == '-' || text[0] == '.')
        {
            return -1;
        }

        string name = text[..2].ToUpperInvariant();
        int semitone = Array.IndexOf(NoteNames, name);
        if (semitone < 0)
        {
            // Accept "C#" written as "CD" style variants and flats.
            return -1;
        }

        if (!int.TryParse(text.AsSpan(2, 1), out int octave))
        {
            return -1;
        }

        int index = (octave * 12) + semitone;
        return index is >= 0 and < NoteCount ? index : -1;
    }

    private static double[] BuildBasePeriods()
    {
        var periods = new double[NoteCount];
        for (int i = 0; i < NoteCount; i++)
        {
            int octave = i / 12;
            int semitone = i % 12;
            periods[i] = Octave1[semitone] * Math.Pow(2.0, 1 - octave);
        }

        return periods;
    }
}
