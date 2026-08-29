using Mod2Heartbeat.Core.Mod;

namespace Mod2Heartbeat.Tests;

public static class TestData
{
    /// <summary>Repository root, found by walking up from the test assembly location.</summary>
    public static string RepositoryRoot { get; } = FindRoot();

    public static string ExampleModPath => Path.Combine(RepositoryRoot, "mod", "chip_075.mod");

    public static string ReferenceSongPath => Path.Combine(RepositoryRoot, "Knight Rider Theme");

    public static ModFile ExampleMod() => ModReader.Read(ExampleModPath);

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "mod", "chip_075.mod")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}
