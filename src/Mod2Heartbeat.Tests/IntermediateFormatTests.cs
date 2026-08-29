using Mod2Heartbeat.Core.Conversion;
using Mod2Heartbeat.Core.Intermediate;

namespace Mod2Heartbeat.Tests;

public class IntermediateFormatTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mod2hb_" + Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void SongFileAndWavFilesAreWritten()
    {
        var song = new ModUnpacker().Unpack(TestData.ExampleMod(), "chip_075.mod");
        ModUnpacker.Save(song, _directory);

        Assert.True(File.Exists(Path.Combine(_directory, IntermediateTextFormat.SongFileName)));
        foreach (var sample in song.Samples)
        {
            var file = new FileInfo(Path.Combine(_directory, sample.FileName));
            Assert.True(file.Exists);
            Assert.Equal(44 + (sample.Pcm.Length * 2), file.Length);
        }
    }

    [Fact]
    public void SongRoundTripsThroughTheTextFormat()
    {
        var original = new ModUnpacker().Unpack(TestData.ExampleMod(), "chip_075.mod");
        ModUnpacker.Save(original, _directory);

        var reloaded = IntermediateTextFormat.Read(Path.Combine(_directory, IntermediateTextFormat.SongFileName));

        Assert.Equal(original.Title, reloaded.Title);
        Assert.Equal(original.Author, reloaded.Author);
        Assert.Equal(original.Description, reloaded.Description);
        Assert.Equal(original.Channels, reloaded.Channels);
        Assert.Equal(original.Bpm, reloaded.Bpm);
        Assert.Equal(original.Speed, reloaded.Speed);
        Assert.Equal(original.Order, reloaded.Order);
        Assert.Equal(original.Patterns.Count, reloaded.Patterns.Count);
        Assert.Equal(original.Samples.Count, reloaded.Samples.Count);

        for (int s = 0; s < original.Samples.Count; s++)
        {
            Assert.Equal(original.Samples[s].Id, reloaded.Samples[s].Id);
            Assert.Equal(original.Samples[s].Volume, reloaded.Samples[s].Volume);
            Assert.Equal(original.Samples[s].LoopStart, reloaded.Samples[s].LoopStart);
            Assert.Equal(original.Samples[s].LoopEnd, reloaded.Samples[s].LoopEnd);
            Assert.Equal(original.Samples[s].Pcm, reloaded.Samples[s].Pcm);
        }

        for (int p = 0; p < original.Patterns.Count; p++)
        {
            for (int row = 0; row < original.Patterns[p].Rows; row++)
            {
                for (int ch = 0; ch < original.Channels; ch++)
                {
                    var a = original.Patterns[p][row, ch];
                    var b = reloaded.Patterns[p][row, ch];
                    Assert.Equal((a.Note, a.Sample, a.Effect, a.Parameter), (b.Note, b.Sample, b.Effect, b.Parameter));
                }
            }
        }
    }

    [Fact]
    public void EditedSongFileIsHonoured()
    {
        var original = new ModUnpacker().Unpack(TestData.ExampleMod(), "chip_075.mod");
        ModUnpacker.Save(original, _directory);

        string path = Path.Combine(_directory, IntermediateTextFormat.SongFileName);
        string text = File.ReadAllText(path)
            .Replace("Title: chip_075", "Title: edited", StringComparison.Ordinal)
            .Replace("Speed: 6", "Speed: 3", StringComparison.Ordinal);
        File.WriteAllText(path, text);

        var reloaded = IntermediateTextFormat.Read(path);
        var heartbeat = new SongConverter().Convert(reloaded);

        Assert.Equal("edited", heartbeat.Title);
        Assert.Equal(250, heartbeat.Bpm);
    }

    [Fact]
    public void EditedDescriptionIsPreservedIncludingLayout()
    {
        var original = new ModUnpacker().Unpack(TestData.ExampleMod(), "chip_075.mod");
        ModUnpacker.Save(original, _directory);

        string path = Path.Combine(_directory, IntermediateTextFormat.SongFileName);
        string text = File.ReadAllText(path).Replace(
            "[Description]" + Environment.NewLine,
            "[Description]" + Environment.NewLine + "   greetings to all" + Environment.NewLine,
            StringComparison.Ordinal);
        File.WriteAllText(path, text);

        var reloaded = IntermediateTextFormat.Read(path);

        Assert.Equal("   greetings to all", reloaded.Description[0]);
        Assert.Equal(original.Description.Count + 1, reloaded.Description.Count);
    }

    [Fact]
    public void MissingSampleFileIsReported()
    {
        var original = new ModUnpacker().Unpack(TestData.ExampleMod(), "chip_075.mod");
        ModUnpacker.Save(original, _directory);

        File.Delete(Path.Combine(_directory, original.Samples[0].FileName));

        Assert.Throws<FileNotFoundException>(() =>
            IntermediateTextFormat.Read(Path.Combine(_directory, IntermediateTextFormat.SongFileName)));
    }
}
