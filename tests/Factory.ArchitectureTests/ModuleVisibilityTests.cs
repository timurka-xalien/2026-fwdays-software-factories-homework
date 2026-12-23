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

        // The other modules are still empty. Keep a known type in the selection.
        if (module == "Execution")
        {
            Assert.Contains(implementations.GetObjects(architecture),
                type => type.FullName == "Factory.Module.Execution.Features.StartAttempt.StartAttemptHandler");
        }

        implementations.Should().NotBePublic()
            .Because("only contracts and the module registration entry point may be public")
            .WithoutRequiringPositiveResults()
            .Check(architecture);
    }
}
