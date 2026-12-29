namespace Settle.Tests;

// Files in the source tree, found from the test output by walking up to Settle.sln.
internal static class RepoFiles
{
    public static string Path(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Settle.sln")))
                return System.IO.Path.Combine([dir.FullName, .. parts]);
        }
        throw new InvalidOperationException("Could not find the repository root (Settle.sln) above the test output.");
    }

    public static string Read(params string[] parts) => File.ReadAllText(Path(parts));
}
