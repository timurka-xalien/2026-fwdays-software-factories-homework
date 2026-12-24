using System.Text.Json;
using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Persistence;

namespace Factory.Module.Execution.Features.Cli;

internal static class ClaudeAdapter
{
    // Fixed offline target. Never resolve a provider from PATH or accept a command from a project.
    internal static string Image => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "Factory.ClaudeStandIn.exe" : "Factory.ClaudeStandIn");

    internal static CliProcess Launch(string directory, CliRun run, MockBillingRoute route, SyntheticRepair? repair = null)
    {
        var logs = run.DirectoryPath;
        var withTool = run.Recovery == Reconciliation.ToolPending;
        var prompt = run.Draft == DraftState.Pending ? $"Prepare the synthetic draft for attempt {run.AttemptId:N}" :
            run.Publication == PublicationState.Pending ? $"Push the synthetic fixture for attempt {run.AttemptId:N}" :
            withTool ? $"Delegate the synthetic fixture for attempt {run.AttemptId:N}" :
            run.Recovery != null ? $"Prepare the synthetic fixture for attempt {run.AttemptId:N}" : "Inspect the synthetic fixture.";
        if (run.StartingDraftNumber is int number)
            prompt += $" using PR {number}";
        if (repair != null)
        {
            LocalRepository.RequireCommitId(run.StartingSha);
            var instruction = repair switch
            {
                SyntheticRepair.ExactOutput => "Output mismatch. Print exactly ready without a trailing newline.",
                SyntheticRepair.Compilation => "Compilation failed. Check that Program.cs and Message.cs build together.",
                _ => throw new ArgumentOutOfRangeException(nameof(repair))
            };
            prompt += $". Repair commit {run.StartingSha}. {instruction}";
        }
        var arguments = $"-p --output-format stream-json --verbose \"{prompt}\"";
        Directory.CreateDirectory(logs);
        using (var request = new FileStream(Path.Combine(logs, "request.json"), FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(request, new { Image, Arguments = arguments, WorkingDirectory = directory, Billing = route.ToString() });
            request.Flush(flushToDisk: true);
        }
        if (OperatingSystem.IsLinux())
            return LinuxAgent.Launch(Image, prompt, directory, logs, route);
        return WindowsAgent.Launch(Image, arguments, directory, logs, route, withTool ? run.AttemptId : null);
    }

    internal static void ReadOutput(CliRun run, bool final)
    {
        if (run.CaptureGap)
            return;
        try
        {
            using var file = new FileStream(Path.Combine(run.DirectoryPath, "stdout"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite);
            const int limit = 1024 * 1024; // Entire synthetic stream, independent of poll frequency.
            if (file.Length < run.ByteOffset || file.Length > limit)
            {
                run.CaptureGap = true;
                return;
            }

            file.Position = run.ByteOffset;
            var bytes = new byte[file.Length - run.ByteOffset];
            file.ReadExactly(bytes);
            ReadOnlySpan<byte> pending = bytes;
            while (pending.IndexOf((byte)'\n') is var end && end >= 0)
            {
                if (run.SawSuccess || !AcceptRecord(run, pending[..end]))
                {
                    run.CaptureGap = true;
                    return;
                }
                run.Records++;
                run.ByteOffset += end + 1;
                pending = pending[(end + 1)..];
            }
            // Never advance into a partial record, even if it happens to be parseable JSON.
            run.CaptureGap = final && !pending.IsEmpty;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            run.CaptureGap = true;
        }
    }

    private static bool AcceptRecord(CliRun run, ReadOnlySpan<byte> line)
    {
        var record = JsonElement.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (record.ValueKind != JsonValueKind.Object || !record.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
            return false;

        if (run.Recovery == Reconciliation.ToolPending && run.Records == 0)
        {
            if (!type.ValueEquals("system"u8) ||
                !record.TryGetProperty("attempt", out var attempt) || attempt.ValueKind != JsonValueKind.String ||
                !attempt.TryGetGuid(out var id) || id != run.AttemptId ||
                !record.TryGetProperty("toolPid", out var pid) || pid.ValueKind != JsonValueKind.Number ||
                !pid.TryGetInt32(out var toolPid) || toolPid <= 0 || toolPid == run.Pid ||
                !record.TryGetProperty("toolCreated", out var created) || created.ValueKind != JsonValueKind.Number ||
                !created.TryGetInt64(out var time) || time <= 0 || time < run.CreationFileTime)
                return false;

            run.ToolPid = toolPid;
            run.ToolCreationFileTime = time;
            return true;
        }

        if (type.ValueEquals("system"u8) || type.ValueEquals("assistant"u8))
            return true;
        run.SawSuccess = type.ValueEquals("result"u8) &&
            record.TryGetProperty("subtype", out var subtype) && subtype.ValueKind == JsonValueKind.String &&
            subtype.ValueEquals("success"u8) && record.TryGetProperty("is_error", out var error) &&
            error.ValueKind == JsonValueKind.False;
        return run.SawSuccess;
    }
}
