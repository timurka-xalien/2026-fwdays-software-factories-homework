using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Factory.Module.Verification.Contracts;

// Only this summary goes into evidence. Neither the command nor its output is public.
public sealed record HoldoutResult(string Requirement, int? ExitCode);

public sealed record HoldoutCheck(string Requirement, string Command, string Extension, string Script);

public sealed record HoldoutSuite(IReadOnlyList<HoldoutCheck> Checks)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    // The only feedback channel from a private test is a quote already in the public request.
    public static HoldoutSuite? Parse(string reply, string request)
    {
        try
        {
            var suite = JsonSerializer.Deserialize<HoldoutSuite>(reply, Json);
            if (suite?.Checks is not { Count: > 0 })
                return null;
            foreach (var check in suite.Checks)
            {
                if (check == null || string.IsNullOrWhiteSpace(check.Requirement) ||
                    !request.Contains(check.Requirement, StringComparison.Ordinal) ||
                    !check.Command.Contains("{script}", StringComparison.Ordinal) ||
                    check.Command.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0 ||
                    check.Extension is not { Length: > 0 and <= 16 } || !check.Extension.All(char.IsAsciiLetterOrDigit) ||
                    string.IsNullOrWhiteSpace(check.Script))
                    return null;
            }
            return suite;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string FileName(string root, string version)
    {
        if (version.Length != 64 || !version.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a holdout digest.", nameof(version));
        return Path.Combine(root, "holdouts", version + ".json");
    }

    public async Task<string> SaveAsync(string root, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        var version = Convert.ToHexString(SHA256.HashData(bytes));
        var path = FileName(root, version);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, token);
        return version;
    }

    // Hash and deserialize the same bytes. An edit cannot silently replace an approved test.
    public static async Task<HoldoutSuite?> LoadAsync(string root, string version, CancellationToken token)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(FileName(root, version), token);
            return Convert.ToHexString(SHA256.HashData(bytes)) == version
                ? JsonSerializer.Deserialize<HoldoutSuite>(bytes, Json) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
