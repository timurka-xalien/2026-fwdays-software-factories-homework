using Factory.Infrastructure.Local;
using Factory.Module.Verification.Contracts;

namespace Factory.Module.Verification.Features;

// This fixed, package-free fixture is the only supported target. Never load a candidate's project file.
internal sealed class SyntheticCheck : ISyntheticCheck
{
    internal const string RequirementsVersion = "synthetic-output/v1";
    internal const string CheckerVersion = "two-file-dotnet/v1";

    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <OutputType>Exe</OutputType>
            <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
            <NuGetAudit>false</NuGetAudit>
          </PropertyGroup>
          <ItemGroup>
            <Compile Include="$(SourceRoot)/Program.cs" />
            <Compile Include="$(SourceRoot)/Message.cs" />
          </ItemGroup>
        </Project>
        """;

    public async Task<CheckResult> RunAsync(string sourceDirectory, CancellationToken token)
    {
        var build = Directory.CreateTempSubdirectory("factory-build-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(build.FullName, "Probe.csproj"), Project, token);
            await File.WriteAllTextAsync(Path.Combine(build.FullName, "global.json"),
                """{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}""", token);
            await File.WriteAllTextAsync(Path.Combine(build.FullName, "NuGet.Config"),
                "<configuration><packageSources><clear /></packageSources></configuration>", token);
            var result = await LocalCommand.RunAsync(build.FullName, "dotnet", token, "build", "Probe.csproj",
                "--disable-build-servers", "-p:SourceRoot=" + Path.GetFullPath(sourceDirectory));
            if (result.ExitCode != 0)
            {
                // A failed SDK launch or restore gives no evidence that the source is defective.
                return result.Output.Contains("error CS", StringComparison.Ordinal)
                    ? new(Verdict.Failed, "CompilationFailed", result)
                    : new(Verdict.Inconclusive, "BuildUnavailable", result);
            }

            var run = await LocalCommand.RunAsync(build.FullName, "dotnet", token, "bin/Debug/net10.0/Probe.dll");
            if (run.ExitCode != 0)
                return new(Verdict.Inconclusive, "RunUnavailable", result, run);
            return run.Output == "ready"
                ? new(Verdict.Passed, "ExactOutput", result, run)
                : new(Verdict.Failed, "OutputMismatch", result, run);
        }
        finally
        {
            build.Delete(recursive: true);
        }
    }
}
