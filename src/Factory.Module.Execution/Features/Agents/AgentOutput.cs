namespace Factory.Module.Execution.Features.Agents;

internal static class AgentOutput
{
    // Far above any line a tool result produces. A longer one is skipped rather than held in memory.
    private const int Longest = 32 * 1024 * 1024;

    // The complete lines after the offset. A line still being written is left for the next read.
    public static (IReadOnlyList<ReadOnlyMemory<byte>> Lines, long Offset) Read(string path, long offset)
    {
        if (!File.Exists(path))
            return ([], offset);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var available = file.Length - offset;
        if (available <= 0)
            return ([], offset);

        var bytes = new byte[Math.Min(available, Longest)];
        file.Position = offset;
        file.ReadExactly(bytes);
        var lines = new List<ReadOnlyMemory<byte>>();
        var start = 0;
        while (bytes.AsSpan(start).IndexOf((byte)'\n') is var length && length >= 0)
        {
            lines.Add(bytes.AsMemory(start, length));
            start += length + 1;
        }
        return start == 0 && bytes.Length == Longest ? (lines, offset + Longest) : (lines, offset + start);
    }
}
