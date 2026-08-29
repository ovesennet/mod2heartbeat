using System.Globalization;
using Mod2Heartbeat.Core.Conversion;
using Mod2Heartbeat.Core.Heartbeat;
using Mod2Heartbeat.Core.Intermediate;
using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Cli;

// Converts Amiga ProTracker modules (.mod) into Heartbeat Soundtracker song images (.reu) for the C64 Ultimate.
// Written by Arctic Retro 2026. This program is open source
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"mod2hb: {ex.Message}");
            foreach (string line in Explain(ex))
            {
                Console.Error.WriteLine($"  {line}");
            }

            return 1;
        }
    }

    /// <summary>
    /// Turns a failure into an explanation of why the module cannot be converted and what, if
    /// anything, can be done about it. Heartbeat Soundtracker's limits are fixed by its player and
    /// its editor, so most of these are not something the converter can work around.
    /// </summary>
    private static string[] Explain(Exception ex)
    {
        string message = ex.Message;

        if (message.Contains("patterns, Heartbeat Soundtracker supports", StringComparison.Ordinal))
        {
            return
            [
                "Heartbeat Soundtracker has 64 pattern slots. mod2hb already shares every pattern",
                "that is used more than once, so this module really does contain more different",
                "patterns than the format can hold. Nothing can be left out without changing the",
                "music, so the song is skipped. Shortening the module or splitting it into two",
                "songs in a tracker first would let it through.",
            ];
        }

        if (message.Contains("sample slots", StringComparison.Ordinal))
        {
            return
            [
                "Heartbeat Soundtracker has 64 sample slots. Every volume and panning variant of a",
                "sample needs its own slot, because Heartbeat has no volume column, so a module with",
                "many samples played at many different volumes can run out of slots.",
            ];
        }

        if (message.Contains("16 MB REU", StringComparison.Ordinal))
        {
            return
            [
                "Samples are converted to 16 bit 44100 Hz and each one starts on a 64 KB REU bank",
                "boundary, so a module with very long samples can outgrow the 16 MB REU even after",
                "mod2hb stores them at a lower pitch.",
            ];
        }

        if (message.Contains("no channels", StringComparison.Ordinal) ||
            message.Contains("empty pattern order", StringComparison.Ordinal) ||
            message.Contains("does not reference any pattern", StringComparison.Ordinal))
        {
            return
            [
                "The module has no playable song data. It is either empty or damaged.",
            ];
        }

        if (ex is ModFormatException)
        {
            return
            [
                "The file is not an Amiga MOD module, or its header is damaged. Formats that only",
                "look like MOD, such as .it, .xm and .s3m, are not supported.",
            ];
        }

        if (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return
            [
                "Check the path. The first argument is the module or folder to read, the second is",
                "the .reu file or folder to write.",
            ];
        }

        if (ex is IOException or UnauthorizedAccessException)
        {
            return
            [
                "The file could not be read or written. Check that it is not open in another",
                "program and that there is room on the disk.",
            ];
        }

        return [];
    }

    /// <summary>Extensions that <see cref="Run"/> picks up when converting a whole folder.</summary>
    private static readonly string[] ModuleExtensions = [".mod"];

    private static int Run(string[] args)
    {
        var positional = new List<string>();
        string? workDirectory = null;
        string? author = null;
        bool amigaPanning = false;
        bool keepUnpacked = false;
        int jobs = Environment.ProcessorCount;
        int? subdivision = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h":
                case "--help":
                    PrintExtendedHelp();
                    return 0;
                case "--amiga-pan":
                    amigaPanning = true;
                    break;
                case "--keep-unpacked":
                    keepUnpacked = true;
                    break;
                case "--jobs":
                    jobs = int.Parse(NextArgument(args, ref i), CultureInfo.InvariantCulture);
                    if (jobs < 1)
                    {
                        throw new ArgumentException("--jobs needs at least 1 thread.");
                    }

                    break;
                case "--rows":
                    subdivision = int.Parse(NextArgument(args, ref i), CultureInfo.InvariantCulture);
                    if (subdivision is < 1 or > 2)
                    {
                        throw new ArgumentException("--rows takes 1 or 2 Heartbeat rows per MOD row.");
                    }

                    break;
                case "--work-dir":
                    workDirectory = NextArgument(args, ref i);
                    break;
                case "--author":
                    author = NextArgument(args, ref i);
                    break;
                default:
                    if (args[i].StartsWith('-'))
                    {
                        throw new ArgumentException($"Unknown option '{args[i]}'.");
                    }

                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count != 2)
        {
            Console.Error.WriteLine(positional.Count < 2
                ? "mod2hb: expected an input file and an output file."
                : "mod2hb: too many file arguments.");
            Console.Error.WriteLine();
            PrintUsage(Console.Error);
            return 1;
        }

        string inputPath = positional[0];
        string outputPath = positional[1];

        var options = new ConversionOptions
        {
            AmigaPanning = amigaPanning,
            Author = author,
            Subdivision = subdivision,
        };

        if (Directory.Exists(inputPath))
        {
            return ConvertFolder(inputPath, outputPath, options, keepUnpacked, jobs);
        }

        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException(
                $"Input '{inputPath}' is neither an existing file nor an existing folder.", inputPath);
        }

        ConvertFile(inputPath, outputPath, options, workDirectory, keepUnpacked: true, verbose: true);
        return 0;
    }

    private static int ConvertFolder(
        string inputRoot, string outputRoot, ConversionOptions options, bool keepUnpacked, int jobs)
    {
        string fullInput = Path.GetFullPath(inputRoot);
        var modules = Directory.EnumerateFiles(fullInput, "*", SearchOption.AllDirectories)
            .Where(p => ModuleExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (modules.Count == 0)
        {
            Console.Error.WriteLine($"mod2hb: no {string.Join('/', ModuleExtensions)} files found in '{inputRoot}'.");
            return 1;
        }

        int parallelism = Math.Clamp(jobs, 1, Math.Max(1, modules.Count));
        Console.WriteLine(
            $"Converting {modules.Count} module(s) from {inputRoot} to {outputRoot}" +
            (parallelism > 1 ? $" using {parallelism} threads" : string.Empty));

        int converted = 0;
        var failures = new List<(string Module, string Message, string[] Explanation)>();
        var console = new Lock();

        Parallel.ForEach(
            modules,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            module =>
            {
                string relative = Path.GetRelativePath(fullInput, module);
                string outputPath = Path.Combine(
                    outputRoot,
                    Path.GetDirectoryName(relative) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(module) + ".reu");

                try
                {
                    var report = ConvertFile(module, outputPath, options, null, keepUnpacked, verbose: false);
                    lock (console)
                    {
                        converted++;
                        Console.WriteLine(
                            $"  {relative} -> {Path.GetRelativePath(outputRoot, outputPath)}  " +
                            $"({report.Patterns} patterns, {report.SampleSlots} slots, " +
                            $"{report.Bpm} bpm, {report.Megabytes.ToString("0.00", CultureInfo.InvariantCulture)} MB" +
                            (report.PitchOffPercent >= 0.05
                                ? $", pitch off on {report.PitchOffPercent.ToString("0.0", CultureInfo.InvariantCulture)}% of rows"
                                : string.Empty) +
                            ")");
                    }
                }
                catch (Exception ex)
                {
                    lock (console)
                    {
                        failures.Add((relative, ex.Message, Explain(ex)));
                        Console.Error.WriteLine($"  {relative}: {ex.Message}");
                    }

                    TryDeletePartialOutput(outputPath);
                }
            });

        Console.WriteLine($"Converted {converted} of {modules.Count} module(s)");
        if (failures.Count > 0)
        {
            failures.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Module, b.Module));
            Console.Error.WriteLine($"mod2hb: {failures.Count} module(s) failed:");
            foreach (var failure in failures)
            {
                Console.Error.WriteLine($"  {failure.Module}");
                Console.Error.WriteLine($"    {failure.Message}");
            }

            // The same limit usually stops several modules, so explain each reason once.
            foreach (var reason in failures
                .Where(f => f.Explanation.Length > 0)
                .GroupBy(f => string.Join('\n', f.Explanation), StringComparer.Ordinal))
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine($"  Why {reason.Count()} module(s) failed:");
                foreach (string line in reason.First().Explanation)
                {
                    Console.Error.WriteLine($"    {line}");
                }
            }

            return 1;
        }

        return 0;
    }

    private static BatchResult ConvertFile(
        string inputPath,
        string outputPath,
        ConversionOptions options,
        string? workDirectory,
        bool keepUnpacked,
        bool verbose)
    {
        IntermediateSong song;
        if (IsIntermediate(inputPath))
        {
            if (verbose)
            {
                Console.WriteLine($"Reading unpacked song {inputPath}");
            }

            song = IntermediateTextFormat.Read(inputPath);
        }
        else
        {
            var mod = ModReader.Read(inputPath);
            if (verbose)
            {
                Console.WriteLine(
                    $"Read {mod.FormatTag} module '{mod.Title}': {mod.Channels} channels, " +
                    $"{mod.Patterns.Count} patterns, {mod.Order.Count} positions, " +
                    $"{mod.Samples.Count(s => s.HasData)} samples");
            }

            var unpacker = new ModUnpacker();
            song = unpacker.Unpack(mod, Path.GetFileName(inputPath));

            if (keepUnpacked)
            {
                string directory = workDirectory ?? DefaultWorkDirectory(outputPath);
                ModUnpacker.Save(song, directory);
                if (verbose)
                {
                    Console.WriteLine($"Unpacked to {directory}");
                    Console.WriteLine(
                        $"  {IntermediateTextFormat.SongFileName} and {song.Samples.Count} wav file(s)");
                }
            }

            if (verbose)
            {
                if (song.Description.Count > 0)
                {
                    Console.WriteLine($"  module message: {song.Description.Count} line(s)");
                }

                if (!string.IsNullOrWhiteSpace(song.Author))
                {
                    Console.WriteLine($"  author: {song.Author}");
                }

                foreach (string warning in unpacker.Warnings)
                {
                    Console.WriteLine($"  warning: {warning}");
                }
            }
        }

        var converter = new SongConverter(options);

        var heartbeat = converter.Convert(song);

        string? outputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        long imageLength = HeartbeatWriter.Write(heartbeat, outputPath);

        var report = converter.Report;
        if (verbose)
        {
            Console.WriteLine($"Wrote {outputPath}");
            Console.WriteLine(
                $"  {report.Patterns} pattern(s), {report.SequencerSteps} sequencer step(s), " +
                $"{report.SampleSlots} sample slot(s) ({report.VolumeVariants} volume/pan copies), " +
                $"{heartbeat.Bpm} bpm");
            Console.WriteLine(
                $"  {report.Subdivision} Heartbeat row(s) per MOD row, " +
                $"{report.Commands} track command(s) for volume, pitch and panning");
            if (report.PlayingRows > 0)
            {
                Console.WriteLine(
                    $"  pitch follows the module on " +
                    $"{100.0 * (report.PlayingRows - report.PitchErrorRows) / report.PlayingRows:0.0}% of the " +
                    $"playing rows, worst difference {report.MaxPitchError:0.00} semitone(s)");
            }
            Console.WriteLine(
                $"  {imageLength / HeartbeatFormat.BankSize} REU banks, " +
                $"{(imageLength / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture)} MB");

            foreach (string warning in report.Warnings)
            {
                Console.WriteLine($"  warning: {warning}");
            }

            if (report.DroppedEffects.Count > 0)
            {
                Console.WriteLine("  effects that Heartbeat Soundtracker cannot express were dropped:");
                foreach (var entry in report.DroppedEffects.OrderByDescending(e => e.Value))
                {
                    Console.WriteLine($"    {entry.Key}: {entry.Value}");
                }
            }
        }

        return new BatchResult(
            report.Patterns,
            report.SampleSlots,
            heartbeat.Bpm,
            imageLength / 1024.0 / 1024.0,
            report.PlayingRows == 0 ? 0.0 : 100.0 * report.PitchErrorRows / report.PlayingRows,
            report.MaxPitchError);
    }

    private sealed record BatchResult(
        int Patterns, int SampleSlots, int Bpm, double Megabytes, double PitchOffPercent, double MaxPitchError);

    /// <summary>A failure part way through writing leaves a truncated image; do not keep it.</summary>
    private static void TryDeletePartialOutput(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsIntermediate(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        using var reader = new StreamReader(path);
        string? first = reader.ReadLine();
        return first is not null && first.StartsWith(IntermediateTextFormat.Header, StringComparison.OrdinalIgnoreCase);
    }

    private static string DefaultWorkDirectory(string outputPath)
    {
        string full = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(full) ?? ".";
        return Path.Combine(directory, Path.GetFileNameWithoutExtension(full) + "_unpacked");
    }

    private static string NextArgument(string[] args, ref int index)
    {
        index++;
        if (index >= args.Length)
        {
            throw new ArgumentException($"Option '{args[index - 1]}' needs a value.");
        }

        return args[index];
    }

    private static void PrintUsage(TextWriter? writer = null)
    {
        writer ??= Console.Out;
        writer.WriteLine("mod2hb - Amiga MOD to Heartbeat Soundtracker (C64 Ultimate) converter");
        writer.WriteLine("Written by Arctic Retro 2026. This program is open source.");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  mod2hb <input_file_path> <output_file_path> [options]");
        writer.WriteLine("  mod2hb <input_folder> <output_folder> [options]");
        writer.WriteLine();
        writer.WriteLine("  <input_file_path>   an Amiga .mod file, or an unpacked song.txt");
        writer.WriteLine("  <output_file_path>  the Heartbeat Soundtracker song image (.reu)");
        writer.WriteLine("  <input_folder>      converts every .mod below it, mirroring the folder tree");
        writer.WriteLine();
        writer.WriteLine("Options:");
        writer.WriteLine("  --work-dir <dir>    directory for the unpacked, editable song and wav files");
        writer.WriteLine("  --keep-unpacked     also write the unpacked song when converting a folder");
        writer.WriteLine("  --jobs <n>          modules to convert in parallel (default: one per cpu core)");
        writer.WriteLine("  --rows <1|2>        Heartbeat rows per MOD row (default: 2 when the song fits)");
        writer.WriteLine("  --amiga-pan         reproduce the hard Amiga left/right channel panning");
        writer.WriteLine("  --author <name>     author name stored in the song (default: taken from");
        writer.WriteLine("                      the module message, else 'Converted with mod2hb')");
        writer.WriteLine("  -h, --help          show detailed help");
    }

    private static void PrintExtendedHelp()
    {
        PrintUsage();
        Console.WriteLine();
        Console.WriteLine("What it does");
        Console.WriteLine("  1. Reads an Amiga ProTracker module (15 or 31 samples, up to 7 channels).");
        Console.WriteLine("  2. Unpacks it into an editable intermediate form next to the output file:");
        Console.WriteLine("       song.txt   the song, samples, order and patterns as plain text");
        Console.WriteLine("       *.wav      one 16 bit mono PCM file per sample, 44100 Hz");
        Console.WriteLine("     The wav files are named after the MOD sample names where possible,");
        Console.WriteLine("     otherwise sample0.wav, sample1.wav and so on. They are left in place.");
        Console.WriteLine("  3. Converts that into a Heartbeat Soundtracker song REU image.");
        Console.WriteLine();
        Console.WriteLine("  Passing an unpacked song.txt as the input skips step 1 and 2, so you can");
        Console.WriteLine("  edit the text file or the wav files and convert again:");
        Console.WriteLine();
        Console.WriteLine("    mod2hb tune.mod tune.reu");
        Console.WriteLine("    notepad tune_unpacked\\song.txt");
        Console.WriteLine("    mod2hb tune_unpacked\\song.txt tune.reu");
        Console.WriteLine();
        Console.WriteLine("Converting a whole collection");
        Console.WriteLine("  When the first argument is a folder, mod2hb converts every .mod file below");
        Console.WriteLine("  it and writes tune.reu into the output folder using the same subfolder");
        Console.WriteLine("  structure. No intermediate song.txt or wav files are left behind unless you");
        Console.WriteLine("  pass --keep-unpacked. A module that fails to convert is reported and the");
        Console.WriteLine("  rest of the collection is still converted; the exit code is 1 if any failed.");
        Console.WriteLine("  Modules are converted in parallel, one per cpu core; --jobs <n> changes that");
        Console.WriteLine("  (--jobs 1 converts them one at a time, in name order).");
        Console.WriteLine();
        Console.WriteLine("    mod2hb C:\\music\\mods C:\\music\\heartbeat");
        Console.WriteLine();
        Console.WriteLine("Using the result");
        Console.WriteLine("  Copy the .reu file to the C64 Ultimate and load it into the REU with the");
        Console.WriteLine("  file browser, then start Heartbeat Soundtracker or the standalone player.");
        Console.WriteLine("  It needs a C64 Ultimate with 16 MB REU, Ultimate Audio and turbo enabled.");
        Console.WriteLine();
        Console.WriteLine("What survives the conversion");
        Console.WriteLine("  Samples, notes, patterns, the pattern order, sample volumes and panning,");
        Console.WriteLine("  speed and tempo (Fxx), pattern break (Dxx) and position jump (Bxx).");
        Console.WriteLine();
        Console.WriteLine("  Heartbeat has no effect column: a pattern cell holds either a note or one");
        Console.WriteLine("  track command. mod2hb therefore plays the module tick by tick and, on");
        Console.WriteLine("  every row where a channel has no note, emits the command that best");
        Console.WriteLine("  follows the original - Vo for volume, Fi for pitch, Pa for panning, and a");
        Console.WriteLine("  tied note when a slide runs further than Fi reaches. That keeps volume");
        Console.WriteLine("  slides (Axy, 5xy, 6xy), set volume (Cxx), portamento (1xx, 2xx, 3xx),");
        Console.WriteLine("  fine slides (E1x, E2x, EAx, EBx), note cut (ECx), note delay (EDx),");
        Console.WriteLine("  finetune (E5x), panning (8xx) and slow vibrato and tremolo.");
        Console.WriteLine();
        Console.WriteLine("  By default each MOD row becomes two Heartbeat rows at double the tempo,");
        Console.WriteLine("  which doubles the resolution of all of this and leaves a free cell next");
        Console.WriteLine("  to every note. It is used when the song still fits into 64 patterns, 254");
        Console.WriteLine("  positions and 319 bpm; use --rows 1 to switch it off.");
        Console.WriteLine();
        Console.WriteLine("  The module message - the text MOD authors write into the names of empty");
        Console.WriteLine("  samples - is collected into the [Description] section of song.txt and ends");
        Console.WriteLine("  up on the notepad page of the Heartbeat song (25 lines of 40 characters).");
        Console.WriteLine("  An author credit found in that text is used as the song author.");
        Console.WriteLine();
        Console.WriteLine("What does not");
        Console.WriteLine("  Arpeggio (0xy), sample offset (9xx) and pattern loop (E6x) have no");
        Console.WriteLine("  equivalent. Vibrato and tremolo faster than the row rate average out");
        Console.WriteLine("  instead of being reproduced. Volume changes on a row that also has a note");
        Console.WriteLine("  become extra sample slots (copies cost no extra memory). Everything that");
        Console.WriteLine("  was dropped is listed after the conversion.");
        Console.WriteLine();
        Console.WriteLine("Limits");
        Console.WriteLine("  7 channels, 64 patterns of 64 rows, 64 sample slots, 254 sequencer steps,");
        Console.WriteLine("  16 MB of sample data. Each sample starts on a 64 KB REU bank boundary.");
    }
}
