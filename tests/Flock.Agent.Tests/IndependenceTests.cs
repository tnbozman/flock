using System.Reflection;
using System.Xml.Linq;

namespace Flock.Agent.Tests;

/// <summary>
/// The agent is a client of flock like any other: it knows flock only through MCP and webhooks. If it referenced a
/// flock project it could reach past the agent token's permissions, so these fail the build if it ever does.
/// </summary>
public sealed class IndependenceTests
{
    private static readonly Assembly AgentAssembly = typeof(AgentApp).Assembly;

    [Fact]
    public void The_agent_references_no_flock_assembly() =>
        Assert.DoesNotContain(AgentAssembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("Flock.", StringComparison.Ordinal));

    [Fact]
    public void The_agent_project_has_no_project_references()
    {
        var project = XDocument.Load(Path.Combine(RepositoryRoot(), "agents", "Flock.Agent", "Flock.Agent.csproj"));
        Assert.Empty(project.Descendants("ProjectReference"));
    }

    [Fact]
    public void The_agent_registers_no_script_runner()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "agents", "Flock.Agent"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("UseFileScriptRunner", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AgentSkillsProvider(", text, StringComparison.Ordinal);
            Assert.DoesNotContain("scriptRunner: (", text, StringComparison.Ordinal);
        }
    }

    internal static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Flock.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("Can't find the repository root.");
    }
}
