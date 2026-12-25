using System.Reflection;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace Factory.ArchitectureTests;

public class AgentIndependenceTests
{
    // Another agent is added by another folder and one registration, with no change to how runs work.
    [Fact]
    public void Only_registration_depends_on_a_particular_agent()
    {
        const string root = "Factory.Module.Execution", claude = $"{root}.Features.Agents.ClaudeCode";
        var assembly = Assembly.Load(root);
        var architecture = new ArchLoader().LoadAssemblies(assembly).Build();
        var specific = Types().That().ResideInNamespaceOrBelow(claude);
        Assert.NotEmpty(specific.GetObjects(architecture));

        Types().That().ResideInAssembly(assembly)
            .And().DoNotResideInNamespaceOrBelow(claude)
            .And().DoNotHaveFullName($"{root}.ExecutionModule")
            .Should().NotDependOnAny(specific)
            .Because("what differs between agents stays behind ICodingAgent")
            .Check(architecture);
    }
}
