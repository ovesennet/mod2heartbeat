namespace Mod2Heartbeat.Core.Audio;

/// <summary>Band limited resampling of 8 bit Amiga sample data to 16 bit PCM.</summary>
public static class Resampler
{
    private const int BaseTaps = 16;

    /// <summary>
    /// Resamples signed 8 bit data by <paramref name="ratio"/> output samples per input sample
    /// using a Blackman windowed sinc kernel, and scales the result to signed 16 bit.
    /// </summary>
    public static short[] Resample(sbyte[] source, double ratio)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ratio <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ratio));
        }

        if (source.Length == 0)
        {
            return [];
        }

        int outLength = Math.Max(1, (int)Math.Round(source.Length * ratio));
        var result = new short[outLength];

        // Nearest neighbour is exact and much faster when nothing has to change.
        if (Math.Abs(ratio - 1.0) < 1e-9)
        {
            for (int i = 0; i < outLength && i < source.Length; i++)
            {
                result[i] = (short)(source[i] * 256);
            }

            return result;
        }

        double cutoff = Math.Min(1.0, ratio);
        int taps = (int)Math.Ceiling(BaseTaps / cutoff);
        taps = Math.Clamp(taps, BaseTaps, 128);

        for (int i = 0; i < outLength; i++)
        {
            double position = i / ratio;
            int center = (int)Math.Floor(position);
            double fraction = position - center;

            double sum = 0.0;
            double weightSum = 0.0;
            for (int k = -taps + 1; k <= taps; k++)
            {
                double x = k - fraction;
                double window = Blackman(x, taps);
                if (window == 0.0)
                {
                    continue;
                }

                double weight = Sinc(cutoff * x) * cutoff * window;
                int index = Math.Clamp(center + k, 0, source.Length - 1);
                sum += source[index] * weight;
                weightSum += weight;
            }

            double value = weightSum > 1e-9 ? sum / weightSum : 0.0;
            result[i] = (short)Math.Clamp(Math.Round(value * 256.0), short.MinValue, short.MaxValue);
        }

        return result;
    }

    private static double Sinc(double x)
    {
        if (Math.Abs(x) < 1e-12)
        {
            return 1.0;
        }

        double pix = Math.PI * x;
        return Math.Sin(pix) / pix;
    }

    private static double Blackman(double x, int taps)
    {
        double n = Math.Abs(x);
        if (n > taps)
        {
            return 0.0;
        }

        double t = (x + taps) / (2.0 * taps);
        return 0.42 - (0.5 * Math.Cos(2.0 * Math.PI * t)) + (0.08 * Math.Cos(4.0 * Math.PI * t));
    }
}
