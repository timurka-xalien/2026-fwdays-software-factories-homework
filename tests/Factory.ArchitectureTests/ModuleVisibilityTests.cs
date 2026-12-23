using System.Reflection;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace Factory.ArchitectureTests;

public class ModuleVisibilityTests
{
    [Theory]
    [InlineData("Execution")]
    [InlineData("Projects")]
    [InlineData("Verification")]
    [InlineData("Workflow")]
    public void Module_implementations_must_not_be_public(string module)
    {
        var root = $"Factory.Module.{module}";
        var assembly = Assembly.Load(root);
        var architecture = new ArchLoader().LoadAssemblies(assembly).Build();

        var implementations = Types().That().ResideInAssembly(assembly)
            .And().DoNotResideInNamespaceOrBelow($"{root}.Contracts")
            .And().DoNotHaveFullName($"{root}.{module}Module");

        Assert.Contains(implementations.GetObjects(architecture),
            type => type.FullName == $"{root}.Persistence.{module}DbContext");

        implementations.Should().NotBePublic()
            .Because("only contracts and the module registration entry point may be public")
            .Check(architecture);
    }
}
