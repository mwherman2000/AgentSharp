using AgentSharpLib.Tools;

namespace AgentSharp.Tests.Tools;

public class ToolWorkingDirectoryTests
{
    private static string NewDir() => Directory.CreateTempSubdirectory("agentsharp_twd_").FullName;

    [Fact]
    public async Task ParallelFlows_WriteTheSameRelativeName_EachIntoItsOwnFolder()
    {
        var root = NewDir();
        try
        {
            async Task<string> Resolve(string who)
            {
                using var own = ToolWorkingDirectory.Use(Path.Combine(root, who));
                using var temp = ToolWorkingDirectory.UseTemp(Path.Combine(root, who, "temp"));
                await Task.Yield();
                Assert.Equal(Path.Combine(root, who, "temp", "x.wav"), ToolWorkingDirectory.ResolveForWrite("temp/x.wav"));
                return ToolWorkingDirectory.ResolveForWrite("fart.py");
            }

            var paths = await Task.WhenAll(Resolve("lucy"), Resolve("ray"));

            Assert.Equal<IEnumerable<string>>([Path.Combine(root, "lucy", "fart.py"), Path.Combine(root, "ray", "fart.py")], paths);
            Assert.Null(ToolWorkingDirectory.Temp);
            Assert.Equal(Directory.GetCurrentDirectory(), ToolWorkingDirectory.Current);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ResolveExisting_TakesItsOwnFileFirst_ElseTheProjects()
    {
        var root = NewDir();
        var name = $"twd_{Guid.NewGuid():N}.txt";
        try
        {
            File.WriteAllText(name, "project");
            using var own = ToolWorkingDirectory.Use(root);

            Assert.Equal(Path.GetFullPath(name), ToolWorkingDirectory.ResolveExisting(name));
            File.WriteAllText(Path.Combine(root, name), "own");
            Assert.Equal(Path.Combine(root, name), ToolWorkingDirectory.ResolveExisting(name));
            Assert.Equal(Directory.GetCurrentDirectory(), ToolWorkingDirectory.ResolveExisting("."));
        }
        finally
        {
            File.Delete(name);
            Directory.Delete(root, true);
        }
    }
}
