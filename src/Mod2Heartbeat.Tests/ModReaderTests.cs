using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Tests;

public class ModReaderTests
{
    [Fact]
    public void ReadsTheExampleModule()
    {
        var mod = TestData.ExampleMod();

        Assert.Equal("M.K.", mod.FormatTag);
        Assert.Equal("chip_075", mod.Title);
        Assert.Equal(4, mod.Channels);
        Assert.Equal(7, mod.Patterns.Count);
        Assert.Equal(new[] { 1, 2, 0, 3, 6, 6, 4, 5 }, mod.Order);
        Assert.Equal(31, mod.Samples.Count);
        Assert.Equal(3, mod.Samples.Count(s => s.HasData));
    }

    [Fact]
    public void ReadsSampleHeaders()
    {
        var mod = TestData.ExampleMod();
        var first = mod.Samples[0];

        Assert.Equal("_-=8> chipped by <8=-", first.Name);
        Assert.Equal(138, first.Length);
        Assert.Equal(64, first.Volume);
        Assert.Equal(0, first.FineTune);
        Assert.Equal(10, first.RepeatStart);
        Assert.Equal(128, first.RepeatLength);
        Assert.True(first.IsLooped);
    }

    [Fact]
    public void ReadsPatternCells()
    {
        var mod = TestData.ExampleMod();
        var cell = mod.Patterns[1][0, 0];

        Assert.Equal(4, cell.SampleNumber);
        Assert.Equal(0x04, cell.Effect);
        Assert.Equal(0x82, cell.Parameter);
        Assert.Equal(12, ModNotes.PeriodToNote(cell.Period, 0)); // C-1
    }

    [Fact]
    public void RejectsGarbage() =>
        Assert.Throws<ModFormatException>(() => ModReader.Read(new byte[16]));
}
