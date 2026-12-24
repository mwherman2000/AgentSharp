using AgentSharpLib.Agent.MultiAgent;

namespace AgentSharp.Tests.Agent.MultiAgent;

public class ArtifactLanguageTests
{
    [Fact]
    public void Of_TakesTheTopmostSourceFile_IgnoringOutputAndBuildFiles()
    {
        var root = Directory.CreateTempSubdirectory("language-").FullName;
        try
        {
            string Write(string name, int size)
            {
                var path = Path.Combine(root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, new string('x', size));
                return path;
            }
            string[] files = [Write("fart.wav", 900), Write("README.txt", 800), Write("farting-sound.dc", 100), Write("sim/check.py", 500), Write("obj/Generated.cs", 999)];

            Assert.Equal("dc", ArtifactLanguage.Of(root, files));
            Assert.Null(ArtifactLanguage.Of(root, files[..2]));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
