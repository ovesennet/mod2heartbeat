using Mod2Heartbeat.Cli;
using Mod2Heartbeat.Core.Heartbeat;
using Mod2Heartbeat.Core.Intermediate;

namespace Mod2Heartbeat.Tests;

[Collection("cli")]
public class CommandLineTests : IDisposable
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

    private static (int ExitCode, string Out, string Error) Run(params string[] args)
    {
        var previousOut = Console.Out;
        var previousError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            int exitCode = Program.Main(args);
            return (exitCode, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    [Theory]
    [InlineData((object)(new string[0]))]
    [InlineData((object)(new[] { "only-one" }))]
    [InlineData((object)(new[] { "one", "two", "three" }))]
    public void WrongNumberOfArgumentsPrintsUsageAndFails(string[] args)
    {
        var (exitCode, _, error) = Run(args);

        Assert.Equal(1, exitCode);
        Assert.Contains("Usage:", error, StringComparison.Ordinal);
        Assert.Contains("Written by Arctic Retro 2026", error, StringComparison.Ordinal);
        Assert.Contains("mod2hb <input_file_path> <output_file_path>", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public void HelpFlagPrintsTheExtendedHelp(string flag)
    {
        var (exitCode, output, _) = Run(flag);

        Assert.Equal(0, exitCode);
        Assert.Contains("Usage:", output, StringComparison.Ordinal);
        Assert.Contains("Written by Arctic Retro 2026. This program is open source.", output, StringComparison.Ordinal);
        Assert.Contains("What survives the conversion", output, StringComparison.Ordinal);
        Assert.Contains("song.txt", output, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownOptionFails()
    {
        var (exitCode, _, error) = Run("--nope", "a", "b");

        Assert.Equal(1, exitCode);
        Assert.Contains("Unknown option", error, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingInputFileFails()
    {
        var (exitCode, _, error) = Run(Path.Combine(_directory, "nothing.mod"), Path.Combine(_directory, "out.reu"));

        Assert.Equal(1, exitCode);
        Assert.Contains("neither an existing file nor an existing folder", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertsAModuleAndLeavesTheUnpackedFilesBehind()
    {
        string output = Path.Combine(_directory, "chip.reu");

        var (exitCode, text, _) = Run(TestData.ExampleModPath, output);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(output));

        string unpacked = Path.Combine(_directory, "chip_unpacked");
        Assert.True(File.Exists(Path.Combine(unpacked, IntermediateTextFormat.SongFileName)));
        Assert.NotEmpty(Directory.GetFiles(unpacked, "*.wav"));
        Assert.Contains("Unpacked to", text, StringComparison.Ordinal);

        // The image is a valid Heartbeat song.
        byte[] image = File.ReadAllBytes(output);
        Assert.Equal(0, image.Length % HeartbeatFormat.BankSize);
        Assert.Equal(
            HeartbeatFormat.Signature,
            System.Text.Encoding.ASCII.GetString(image, 0, HeartbeatFormat.Signature.Length));
    }

    [Fact]
    public void ReconvertsFromTheUnpackedSongFile()
    {
        string first = Path.Combine(_directory, "chip.reu");
        Assert.Equal(0, Run(TestData.ExampleModPath, first).ExitCode);

        string songFile = Path.Combine(_directory, "chip_unpacked", IntermediateTextFormat.SongFileName);
        string second = Path.Combine(_directory, "again.reu");

        var (exitCode, text, _) = Run(songFile, second);

        Assert.Equal(0, exitCode);
        Assert.Contains("Reading unpacked song", text, StringComparison.Ordinal);
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
    }

    [Fact]
    public void WorkDirectoryOptionIsHonoured()
    {
        string work = Path.Combine(_directory, "elsewhere");
        var (exitCode, _, _) = Run(TestData.ExampleModPath, Path.Combine(_directory, "chip.reu"), "--work-dir", work);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(Path.Combine(work, IntermediateTextFormat.SongFileName)));
    }

    [Fact]
    public void ConvertsAFolderRecursivelyAndMirrorsTheStructure()
    {
        string input = Path.Combine(_directory, "in");
        string nested = Path.Combine(input, "chip", "tunes");
        Directory.CreateDirectory(nested);
        File.Copy(TestData.ExampleModPath, Path.Combine(input, "first.mod"));
        File.Copy(TestData.ExampleModPath, Path.Combine(nested, "second.mod"));
        File.WriteAllText(Path.Combine(input, "readme.txt"), "not a module");

        string output = Path.Combine(_directory, "out");
        var (exitCode, text, _) = Run(input, output);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(Path.Combine(output, "first.reu")));
        Assert.True(File.Exists(Path.Combine(output, "chip", "tunes", "second.reu")));
        Assert.Contains("Converted 2 of 2 module(s)", text, StringComparison.Ordinal);

        // No intermediate files are left behind.
        Assert.Empty(Directory.GetFiles(output, "*.wav", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(output, "*.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public void FolderConversionCanKeepTheUnpackedFiles()
    {
        string input = Path.Combine(_directory, "in");
        Directory.CreateDirectory(input);
        File.Copy(TestData.ExampleModPath, Path.Combine(input, "first.mod"));

        string output = Path.Combine(_directory, "out");
        var (exitCode, _, _) = Run(input, output, "--keep-unpacked");

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(
            Path.Combine(output, "first_unpacked", IntermediateTextFormat.SongFileName)));
    }

    [Fact]
    public void FolderConversionRunsInParallelByDefaultAndCanBeSerialised()
    {
        string input = Path.Combine(_directory, "in");
        Directory.CreateDirectory(input);
        for (int i = 0; i < 6; i++)
        {
            File.Copy(TestData.ExampleModPath, Path.Combine(input, $"tune{i}.mod"));
        }

        string parallel = Path.Combine(_directory, "parallel");
        string serial = Path.Combine(_directory, "serial");

        Assert.Equal(0, Run(input, parallel).ExitCode);
        Assert.Equal(0, Run(input, serial, "--jobs", "1").ExitCode);

        for (int i = 0; i < 6; i++)
        {
            byte[] a = File.ReadAllBytes(Path.Combine(parallel, $"tune{i}.reu"));
            byte[] b = File.ReadAllBytes(Path.Combine(serial, $"tune{i}.reu"));

            Assert.Equal(a.Length, b.Length);

            // The only permitted difference is the save timestamp in the song data.
            int dates = HeartbeatFormat.SongDataAddress + HeartbeatFormat.DateStrings;
            for (int j = 0; j < a.Length; j++)
            {
                if (j < dates || j >= dates + 64)
                {
                    Assert.Equal(b[j], a[j]);
                }
            }
        }
    }

    [Fact]
    public void JobsMustBeAtLeastOne()
    {
        var (exitCode, _, error) = Run("a", "b", "--jobs", "0");

        Assert.Equal(1, exitCode);
        Assert.Contains("--jobs needs at least 1 thread", error, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderConversionReportsWhenThereIsNothingToConvert()
    {
        string input = Path.Combine(_directory, "empty");
        Directory.CreateDirectory(input);

        var (exitCode, _, error) = Run(input, Path.Combine(_directory, "out"));

        Assert.Equal(1, exitCode);
        Assert.Contains("no .mod files found", error, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderConversionKeepsGoingAfterABrokenModule()
    {
        string input = Path.Combine(_directory, "in");
        Directory.CreateDirectory(input);
        File.Copy(TestData.ExampleModPath, Path.Combine(input, "good.mod"));
        File.WriteAllBytes(Path.Combine(input, "broken.mod"), new byte[64]);

        string output = Path.Combine(_directory, "out");
        var (exitCode, text, error) = Run(input, output);

        Assert.Equal(1, exitCode);
        Assert.True(File.Exists(Path.Combine(output, "good.reu")));
        Assert.Contains("Converted 1 of 2 module(s)", text, StringComparison.Ordinal);
        Assert.Contains("broken.mod", error, StringComparison.Ordinal);
        Assert.Contains("Why 1 module(s) failed:", error, StringComparison.Ordinal);
        Assert.Contains("not an Amiga MOD module", error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailingSingleFileConversionExplainsWhy()
    {
        string input = Path.Combine(_directory, "broken.mod");
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(input, new byte[64]);

        var (exitCode, _, error) = Run(input, Path.Combine(_directory, "out.reu"));

        Assert.Equal(1, exitCode);
        Assert.Contains("File is too small to be an Amiga MOD file.", error, StringComparison.Ordinal);
        Assert.Contains("not an Amiga MOD module", error, StringComparison.Ordinal);
    }
}
