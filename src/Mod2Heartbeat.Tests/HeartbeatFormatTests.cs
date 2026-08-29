using System.Text;
using Mod2Heartbeat.Core.Heartbeat;

namespace Mod2Heartbeat.Tests;

public class HeartbeatFormatTests
{
    [Theory]
    [InlineData(1, 0x010000)]
    [InlineData(2, 0x011000)]
    [InlineData(64, 0x04F000)]
    public void PatternAddressesFollowThePlayerFormula(int pattern, int address) =>
        Assert.Equal(address, HeartbeatFormat.PatternAddress(pattern));

    [Fact]
    public void RowLayoutMatchesThePlayerRowBuffer()
    {
        Assert.Equal(0, HeartbeatFormat.UltimateAudioColumn(0));
        Assert.Equal(12, HeartbeatFormat.UltimateAudioColumn(6));
        Assert.Equal(14, HeartbeatFormat.SidColumn(0, 0));
        Assert.Equal(60, HeartbeatFormat.SidColumn(7, 2));
        Assert.Equal(62, HeartbeatFormat.CommandColumn);
    }

    [Fact]
    public void WriterProducesAValidImage()
    {
        var song = new HeartbeatSong { Title = "Test", Author = "Nobody", Bpm = 128 };
        var data = new HeartbeatSampleData { Name = "saw", Pcm = new short[1500] };
        song.Slots.Add(new HeartbeatSampleSlot
        {
            Name = "saw",
            Data = data,
            Volume = 40,
            Pan = 4,
            NotePitch = 3,
            FineTune = -2,
            LoopMode = 1,
            LoopStart = 100,
            LoopEnd = 3000,
        });

        var pattern = new HeartbeatPattern();
        pattern.Set(0, HeartbeatFormat.UltimateAudioColumn(0), HeartbeatFormat.NoteC4, 1);
        song.Patterns.Add(pattern);
        song.SequencerPatterns[0] = 1;
        song.SequencerPatterns[1] = 0xFF;

        byte[] image = HeartbeatWriter.Build(song);

        Assert.Equal(HeartbeatFormat.FirstSampleBank + 1, image.Length / HeartbeatFormat.BankSize);
        Assert.Equal(HeartbeatFormat.Signature, Encoding.ASCII.GetString(image, 0, 32));

        int songData = HeartbeatFormat.SongDataAddress;
        Assert.Equal(1, image[songData + HeartbeatFormat.SequencerPatterns]);
        Assert.Equal(0xFF, image[songData + HeartbeatFormat.SequencerPatterns + 1]);
        Assert.Equal(128 - 64, image[songData + HeartbeatFormat.StartingTempo]);
        Assert.Equal(64, image[songData + HeartbeatFormat.SongPatternLength]);
        Assert.Equal("Test", ReadString(image, songData + HeartbeatFormat.SongTitle, 32));

        int slot = songData + HeartbeatFormat.SampleParams;
        Assert.Equal(40, image[slot + HeartbeatFormat.SlotVolume]);
        Assert.Equal(4, image[slot + HeartbeatFormat.SlotPan]);
        Assert.Equal(3, image[slot + HeartbeatFormat.SlotNotePitch]);
        Assert.Equal(0xFE, image[slot + HeartbeatFormat.SlotFineTune]);
        Assert.Equal(HeartbeatFormat.FirstSampleBank, image[slot + HeartbeatFormat.SlotReuBank]);
        Assert.Equal(3000, ReadInt24(image, slot + HeartbeatFormat.SlotLength));
        Assert.Equal(100, ReadInt24(image, slot + HeartbeatFormat.SlotLoopA));
        Assert.Equal(3000, ReadInt24(image, slot + HeartbeatFormat.SlotLoopB));
        Assert.Equal(1, image[slot + HeartbeatFormat.SlotFlags]);

        Assert.Equal(HeartbeatFormat.NoteC4, image[HeartbeatFormat.PatternAddress(1)]);
        Assert.Equal(1, image[HeartbeatFormat.PatternAddress(1) + 1]);
    }

    [Fact]
    public void WriterSharesBanksBetweenSlotsThatUseTheSameSample()
    {
        var song = new HeartbeatSong();
        var data = new HeartbeatSampleData { Name = "shared", Pcm = new short[5] };
        song.Slots.Add(new HeartbeatSampleSlot { Name = "a", Data = data });
        song.Slots.Add(new HeartbeatSampleSlot { Name = "b", Data = data });

        byte[] image = HeartbeatWriter.Build(song);
        int slotSize = HeartbeatFormat.SampleParamSize;
        int slots = HeartbeatFormat.SongDataAddress + HeartbeatFormat.SampleParams;

        Assert.Equal(image[slots + HeartbeatFormat.SlotReuBank], image[slots + slotSize + HeartbeatFormat.SlotReuBank]);
        Assert.Equal(HeartbeatFormat.FirstSampleBank + 1, image.Length / HeartbeatFormat.BankSize);
    }

    [Fact]
    public void StreamingWriteProducesExactlyTheSameImageAsBuild()
    {
        var song = new HeartbeatSong { Title = "Stream", Author = "Nobody", Bpm = 200 };
        var pcm = new short[70000];
        for (int i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)((i * 37) - 30000);
        }

        var data = new HeartbeatSampleData { Name = "big", Pcm = pcm };
        song.Slots.Add(new HeartbeatSampleSlot { Name = "a", Data = data });
        song.Slots.Add(new HeartbeatSampleSlot { Name = "b", Data = data, Volume = 20 });
        song.Slots.Add(new HeartbeatSampleSlot
        {
            Name = "c",
            Data = new HeartbeatSampleData { Name = "small", Pcm = new short[3] },
        });

        var pattern = new HeartbeatPattern();
        pattern.Set(0, HeartbeatFormat.UltimateAudioColumn(0), HeartbeatFormat.NoteC4, 1);
        song.Patterns.Add(pattern);
        song.SequencerPatterns[0] = 1;

        byte[] expected = HeartbeatWriter.Build(song);

        string path = Path.Combine(Path.GetTempPath(), "mod2hb_" + Path.GetRandomFileName() + ".reu");
        try
        {
            long length = HeartbeatWriter.Write(song, path);

            Assert.Equal(expected.Length, length);
            Assert.Equal(expected, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Checks the documented layout against a song saved by Heartbeat Soundtracker itself.
    /// </summary>
    [Fact]
    public void ReferenceSongMatchesTheDocumentedLayout()
    {
        if (!File.Exists(TestData.ReferenceSongPath))
        {
            return;
        }

        byte[] image = File.ReadAllBytes(TestData.ReferenceSongPath);
        int songData = HeartbeatFormat.SongDataAddress;

        Assert.Equal(HeartbeatFormat.Signature, Encoding.ASCII.GetString(image, 0, 32));
        Assert.Equal(0, image.Length % HeartbeatFormat.BankSize);
        Assert.Equal("Knight Rider Theme", ReadString(image, songData + HeartbeatFormat.SongTitle, 32));
        Assert.Equal(0x40, image[songData + HeartbeatFormat.SongPatternLength]);
        Assert.Equal(0x05, image[songData + HeartbeatFormat.HardRestartTime]);
        Assert.Equal(0x00, image[songData + HeartbeatFormat.SidAddresses]);
        Assert.Equal(0xD4, image[songData + HeartbeatFormat.SidAddresses + 1]);

        // The sequencer ends with a loop marker.
        Assert.Equal(0xFF, image[songData + HeartbeatFormat.SequencerPatterns + 22]);

        // First sample slot: "Kick", bank 9, 34178 bytes, drum flag.
        int slot = songData + HeartbeatFormat.SampleParams;
        Assert.Equal("Kick", ReadString(image, slot + HeartbeatFormat.SlotName, 16));
        Assert.Equal(0x3F, image[slot + HeartbeatFormat.SlotVolume]);
        Assert.Equal(0x09, image[slot + HeartbeatFormat.SlotReuBank]);
        Assert.Equal(34178, ReadInt24(image, slot + HeartbeatFormat.SlotLength));
        Assert.Equal(0x80, image[slot + HeartbeatFormat.SlotFlags]);

        // Sample lengths are even because the data is 16 bit.
        for (int i = 0; i < HeartbeatFormat.MaxSampleSlots; i++)
        {
            int offset = slot + (i * HeartbeatFormat.SampleParamSize);
            Assert.Equal(0, ReadInt24(image, offset + HeartbeatFormat.SlotLength) % 2);
        }

        // Pattern 1 is the first non empty pattern bank.
        Assert.Contains(image.Skip(HeartbeatFormat.PatternAddress(1)).Take(0x1000), b => b != 0);
    }

    private static int ReadInt24(byte[] data, int offset) =>
        data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);

    private static string ReadString(byte[] data, int offset, int length)
    {
        int end = offset;
        while (end < offset + length && data[end] != 0)
        {
            end++;
        }

        return Encoding.ASCII.GetString(data, offset, end - offset);
    }
}
