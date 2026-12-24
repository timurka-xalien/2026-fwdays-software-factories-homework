using System.Text;
using System.Text.Json;
using Factory.Module.Verification.Contracts;
using Factory.Module.Verification.Features;

namespace Factory.WorkflowTests;

// Fixed public responses, separate from the checker's expectations. No layout or word logic.
internal sealed class Kbd01Responses : ISyntheticCheck
{
    internal const string FileName = "responses.json";
    public CheckVersions Versions => CheckVersions.Kbd01PublicV1;

    public async Task<CheckResult> RunAsync(string sourceDirectory, CancellationToken token)
    {
        var path = Path.Combine(sourceDirectory, FileName);
        var probe = new Kbd01Check("dotnet", [typeof(Kbd01Responses).Assembly.Location, "--kbd-file", path]);
        var result = await probe.RunAsync(token);
        return new(result.Verdict, result.Observations[^1].Reason) { Observations = result.Observations };
    }

    internal static Dictionary<string, string> Answers(bool wholeLine) => new()
    {
        ["Ghbdtn"] = "Привет",
        ["Hello Ghbdtn"] = wholeLine ? "Руддщ Привет" : "Hello Привет",
        ["ghbdtn"] = "привет",
        ["Руддщ"] = "Hello",
        ["Привет Руддщ"] = "Привет Hello",
        [",fyfy"] = "банан",
        ["Ghbdtn/"] = "Привет.",
        ["#"] = "№",
        ["№"] = "#",
        ["Ghbdtn\r\nHello Ghbdtn\t\n"] = "Ghbdtn\r\nHello Привет\t\n",
        ["Hello\tGhbdtn/  \r\n"] = "Hello\tПривет.  \r\n",
        ["Ghbdtn мир"] = "Ghbdtn vbh",
        ["Ghbdtn vbh"] = "Ghbdtn мир",
        ["Gривет"] = "Пhbdtn",
        ["Пhbdtn"] = "Gривет",
        ["Ghbdtn 😊"] = "Ghbdtn 😊",
        ["Gh😊bdtn"] = "Пр😊ивет",
        [" \t\r\n"] = " \t\r\n",
        [""] = "",
        ["Привет."] = "Ghbdtn/",
        ["a.ф"] = "фюa",
        ["ф.a"] = "a/ф",
        ["a..ф"] = "фю/a",
        ["Hello ..."] = "Hello ...",
        ["ю"] = ".",
        ["."] = ".",
    };

    internal static async Task<int> WriteAsync(string fixture, string? path = null)
    {
        using var input = new MemoryStream();
        await Console.OpenStandardInput().CopyToAsync(input);
        var text = new UTF8Encoding(false, true).GetString(input.ToArray());
        var answers = path == null ? Answers(fixture == "whole-line") :
            JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllBytesAsync(path));
        if (answers == null || !answers.TryGetValue(text, out var answer) || answer == null)
            return 2;

        if (fixture == "stall")
            await Task.Delay(TimeSpan.FromSeconds(30));
        if (fixture == "correct" && text == "Ghbdtn")
            await Console.OpenStandardError().WriteAsync(new byte[131072]);
        byte[] bytes = fixture switch
        {
            "bom" => Encoding.UTF8.GetBytes("\uFEFF" + answer),
            "newline" => Encoding.UTF8.GetBytes(answer + "\n"),
            "trim" => Encoding.UTF8.GetBytes(answer.Replace("  \r\n", "\r\n")),
            "normalize" => Encoding.UTF8.GetBytes(answer.Replace("\r\n", "\n")),
            "invalid" => [0xFF],
            "excess" => new byte[131072],
            _ => Encoding.UTF8.GetBytes(answer)
        };
        await Console.OpenStandardOutput().WriteAsync(bytes);
        return fixture == "nonzero" ? 7 : 0;
    }
}
