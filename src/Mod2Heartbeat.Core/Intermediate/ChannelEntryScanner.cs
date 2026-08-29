namespace Mod2Heartbeat.Core.Intermediate;

/// <summary>
/// Works out which sample every channel is holding when a pattern starts.
/// <para>
/// A MOD cell may play a note without naming a sample, in which case the channel keeps whatever it
/// last had, even across a pattern boundary. Patterns are converted one at a time, so the entry
/// state has to be reconstructed by walking the order list once. A pattern that is used more than
/// once is seeded from its first use, because Heartbeat shares identical patterns and a pattern can
/// only be converted one way.
/// </para>
/// </summary>
public static class ChannelEntryScanner
{
    /// <summary>
    /// Returns, per pattern index, the sample each channel holds when that pattern starts, or
    /// <c>null</c> for patterns the order never reaches. Entry 0 means "nothing yet".
    /// </summary>
    /// <param name="order">Playback order, as pattern indices.</param>
    /// <param name="patternCount">Number of patterns in the song.</param>
    /// <param name="channels">Number of channels.</param>
    /// <param name="rowsOf">Row count of a pattern.</param>
    /// <param name="sampleAt">Sample number of a cell (pattern, row, channel), 0 when the cell names none.</param>
    public static int[]?[] Scan(
        IReadOnlyList<int> order,
        int patternCount,
        int channels,
        Func<int, int> rowsOf,
        Func<int, int, int, int> sampleAt)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(rowsOf);
        ArgumentNullException.ThrowIfNull(sampleAt);

        var entry = new int[]?[patternCount];
        var current = new int[channels];

        foreach (int index in order)
        {
            if (index < 0 || index >= patternCount)
            {
                continue;
            }

            entry[index] ??= (int[])current.Clone();

            int rows = rowsOf(index);
            for (int row = 0; row < rows; row++)
            {
                for (int ch = 0; ch < channels; ch++)
                {
                    int sample = sampleAt(index, row, ch);
                    if (sample > 0)
                    {
                        current[ch] = sample;
                    }
                }
            }
        }

        return entry;
    }

    /// <summary>Scans an unpacked song, whose cells already carry their sample numbers.</summary>
    public static int[]?[] Scan(IntermediateSong song)
    {
        ArgumentNullException.ThrowIfNull(song);

        return Scan(
            song.Order,
            song.Patterns.Count,
            song.Channels,
            index => song.Patterns[index].Rows,
            (index, row, ch) =>
            {
                var pattern = song.Patterns[index];
                return ch < pattern.Channels ? pattern[row, ch].Sample : 0;
            });
    }
}
