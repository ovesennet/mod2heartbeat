using System.Buffers.Binary;
using System.Text;

namespace Mod2Heartbeat.Core.Audio;

/// <summary>Minimal reader/writer for 16 bit mono PCM RIFF WAVE files.</summary>
public static class WavFile
{
    public static void Write(string path, short[] samples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);

        int dataBytes = samples.Length * 2;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);

        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());

        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);           // PCM
        writer.Write((short)1);           // mono
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);     // byte rate
        writer.Write((short)2);           // block align
        writer.Write((short)16);          // bits per sample

        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);
        writer.Flush();

        if (BitConverter.IsLittleEndian)
        {
            stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<short>(samples));
        }
        else
        {
            foreach (short sample in samples)
            {
                writer.Write(sample);
            }
        }
    }

    public static (short[] Samples, int SampleRate) Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 ||
            Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException($"'{path}' is not a RIFF WAVE file.");
        }

        int channels = 0;
        int sampleRate = 0;
        int bitsPerSample = 0;
        int format = 0;
        short[]? samples = null;

        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            string chunkId = Encoding.ASCII.GetString(bytes, offset, 4);
            int chunkSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
            int body = offset + 8;
            if (chunkSize < 0 || body + chunkSize > bytes.Length)
            {
                chunkSize = bytes.Length - body;
            }

            if (chunkId == "fmt ")
            {
                format = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body, 2));
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(body + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body + 14, 2));
            }
            else if (chunkId == "data")
            {
                int count = chunkSize / 2;
                samples = new short[count];
                for (int i = 0; i < count; i++)
                {
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body + (i * 2), 2));
                }
            }

            offset = body + chunkSize + (chunkSize & 1);
        }

        if (samples is null || sampleRate <= 0)
        {
            throw new InvalidDataException($"'{path}' contains no usable PCM data.");
        }

        if (format != 1 || bitsPerSample != 16 || channels != 1)
        {
            throw new InvalidDataException(
                $"'{path}' must be 16 bit mono PCM (found format {format}, {bitsPerSample} bit, {channels} channels).");
        }

        return (samples, sampleRate);
    }
}
