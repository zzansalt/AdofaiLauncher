using System.IO.Compression;
using AdofaiLauncher.Core.Services;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Tests;

internal sealed class TestWorkspace : IDisposable
{
    public string Root { get; }
    public LauncherPaths Paths { get; }
    public FileLogger Logger { get; }
    public string FakeGameDir { get; }
    public string FakeDataDir { get; }
    public string FakeGameExe { get; }
    public string FakeAssemblyCSharp { get; }

    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), $"adofai-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
        Paths = new LauncherPaths(Path.Combine(Root, "data"));
        Paths.EnsureBaseDirectories();
        Logger = new FileLogger(Paths);

        FakeGameDir = Path.Combine(Root, "game", "A Dance of Fire and Ice");
        FakeDataDir = Path.Combine(FakeGameDir, "A Dance of Fire and Ice_Data");
        Directory.CreateDirectory(Path.Combine(FakeDataDir, "Managed"));

        FakeGameExe = Path.Combine(FakeGameDir, "A Dance of Fire and Ice.exe");
        FakeAssemblyCSharp = Path.Combine(FakeDataDir, "Managed", "Assembly-CSharp.dll");
        File.WriteAllText(FakeGameExe, "ORIGINAL_GAME_EXE");
        File.WriteAllText(FakeAssemblyCSharp, "ORIGINAL_ASSEMBLY_CSHARP");
    }

    public string CreateZip(string name, Dictionary<string, string> entries)
    {
        var zipPath = Path.Combine(Root, name);
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return zipPath;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch { }
    }
}
