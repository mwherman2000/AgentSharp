using AgentSharpLib.Memory;

namespace AgentSharp.Tests.Memory;

public sealed class PersonaUsageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "persona-usage-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Record_IsKeptForTheNextRun_AndSortsTheMostUsedFirst()
    {
        var usage = new PersonaUsage(_dir);
        usage.Record("ray");
        usage.Record("andy");
        usage.Record("Ray");
        Assert.Equal(2, usage.Counts()["ray"]);
        Assert.False(File.Exists(Path.Combine(_dir, "persona-usage.json")));   // nothing is written until a save
        usage.Flush();
        usage.Flush();   // counts are added once

        var reloaded = new PersonaUsage(_dir);

        Assert.Equal(2, reloaded.Counts()["ray"]);
        Assert.Equal(["ray", "andy", "code", "fed"], reloaded.MostUsedFirst(["code", "andy", "fed", "ray"], k => k));
    }

    [Fact]
    public void ADamagedFile_IsNotOverwritten()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "persona-usage.json");
        File.WriteAllText(path, "not json");
        var usage = new PersonaUsage(_dir);

        usage.Record("ray");
        usage.Flush();
        Assert.Equal("not json", File.ReadAllText(path));
    }
}
