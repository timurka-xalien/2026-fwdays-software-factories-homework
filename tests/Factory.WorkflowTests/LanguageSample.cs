namespace Factory.WorkflowTests;

// The same tiny rule, price times count, in three technologies. Each brings its own test and commands.
// None needs a package from the network.
internal sealed record LanguageSample(string Language, string? Setup, string[] Checks,
    Dictionary<string, string> Files, string SourceFile, string BrokenSource)
{
    public static LanguageSample Get(string language) => language switch
    {
        "csharp" => new(language, "dotnet restore", ["dotnet run --no-restore"], new()
        {
            ["Sample.csproj"] = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <NuGetAudit>false</NuGetAudit>
                  </PropertyGroup>
                </Project>
                """,
            ["Price.cs"] = "static class Price { public static int Total(int price, int count) => price * count; }",
            ["Program.cs"] = """
                var total = Price.Total(2, 3);
                System.Console.WriteLine(total == 6 ? "ok total" : $"FAILED total: expected 6, got {total}");
                return total == 6 ? 0 : 1;
                """
        }, "Price.cs", "static class Price { public static int Total(int price, int count) => price + count; }"),

        "typescript" => new(language, "npm ci --no-audit --no-fund", ["npm test"], new()
        {
            ["package.json"] = """
                { "name": "sample", "version": "1.0.0", "type": "module", "scripts": { "test": "node --test" } }
                """,
            ["package-lock.json"] = """
                { "name": "sample", "version": "1.0.0", "lockfileVersion": 3, "requires": true,
                  "packages": { "": { "name": "sample", "version": "1.0.0" } } }
                """,
            ["price.ts"] = "export const total = (price: number, count: number): number => price * count;\n",
            ["price.test.ts"] = """
                import test from 'node:test';
                import assert from 'node:assert';
                import { total } from './price.ts';

                test('total', () => assert.strictEqual(total(2, 3), 6));
                """
        }, "price.ts", "export const total = (price: number, count: number): number => price + count;\n"),

        "python" => new(language, null, ["python -m unittest -v"], new()
        {
            ["price.py"] = "def total(price, count):\n    return price * count\n",
            ["test_price.py"] = """
                import unittest
                from price import total

                class TotalTest(unittest.TestCase):
                    def test_total(self):
                        self.assertEqual(6, total(2, 3))
                """
        }, "price.py", "def total(price, count):\n    return price + count\n"),

        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    // Returns the commit with the working code. The repository's main branch ends there.
    public async Task<string> CommitAsync(SyntheticRepository fixture)
    {
        foreach (var (file, text) in Files)
            SyntheticRepository.Write(fixture.Repository.Owner, file, text);
        return await SyntheticRepository.CommitAsync(fixture.Repository.Owner, [.. Files.Keys]);
    }
}
