using System.Text;
using Factory.Infrastructure.Local;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Persistence;

namespace Factory.Module.Workflow.Features.Tasks;

// What the factory says to the setup agent, and to the owner who approves its draft.
internal static class SetupMessages
{
    // The end of a command's output, enough to see how many tests ran or why it failed.
    private const int PassedOutput = 600;
    private const int FailedOutput = 2_000;

    public static string Brief(FactoryTask task)
    {
        var shell = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";
        var brief = $$"""
            Find out how to set up and check this project, so that it can be done later without you.
            Read what the repository says about it, such as global.json, package.json, pyproject.toml, the README
            and the CI configuration, and try the commands here.

            Write {{SetupDraft.FileName}} in the repository root and commit it. Do not change any other file.

            {
              "setup": "npm ci",
              "checks": ["npm test"],
              "failing": [{ "command": "npm run lint", "reason": "40 errors in the current code" }],
              "notes": "Anything the owner should know before approving."
            }

            - setup is one command that installs what a fresh clone needs before the checks, or null.
            - checks are the commands that judge later work: build, tests, type check, lint. Exit code 0 means
              passed. Each must pass on the project as it is now, and must really check something.
            - failing holds checks the project declares but currently fails. Name every declared check in one of
              the two lists. Never change the project to make a check pass. A failing check stops the setup until
              the owner has reviewed it.
            - Never list a command that publishes, deploys or changes anything outside the clone.
            - Each command is one line. The factory runs it with {{shell}} in a fresh clone that holds only
              committed files.
            - Do not install tools on this computer. If one is missing, say so in notes. If no command can be a
              check, leave both lists empty and explain why in notes.
            """;
        return string.IsNullOrWhiteSpace(task.Text) ? brief : $"{brief}\n\n## Notes from the owner\n{task.Text}";
    }

    public static string NoBase(CommitCheckReport report) =>
        $"The repository or its base cannot be read ({report.Result.Reason}). No agent was started. " +
        $"Evidence: {report.EvidencePath}. Fix it and retry, or stop the task.";

    public static string Unusable(string problem) => $"The factory could not use your draft. {problem}\n";

    public static string SentBack(string? comment, string shown) =>
        "The owner did not accept the draft. Correct it and commit.\n" +
        (comment == null ? "" : $"The owner says: {comment}\n") + $"\nWhat the owner was shown:\n{shown}\n";

    public static string Proposal(CommitCheckReport report, SetupDraft agent, string draftedOn)
    {
        var text = new StringBuilder($"Proposed commands. The factory ran them on commit {report.CommitSha}, and all passed.\n\n");
        AppendResults(text, report, agent, draftedOn);
        return text.Append("\nApprove to save these commands, Reject with a comment to have them drafted again, " +
            "or Stop.").ToString();
    }

    public static string Failing(CommitCheckReport report, SetupDraft agent, string draftedOn, bool canDrop)
    {
        var text = new StringBuilder($"The project does not pass its own commands on commit {report.CommitSha}. " +
            "Nothing was saved.\n\n");
        AppendResults(text, report, agent, draftedOn);
        text.Append("\nFix the repository and Retry: the factory runs the same commands again, without an agent. " +
            "Reject with a comment if a command itself is wrong. ");
        if (canDrop)
            text.Append("DropFailing saves only what passed, and then nothing checks what failed. ");
        return text.Append("Or Stop.").ToString();
    }

    public static string NothingToCheck(SetupDraft agent, CommitCheckReport report, string draftedOn)
    {
        var text = new StringBuilder("The agent found no command that could be a check, so nothing was saved.\n\n");
        AppendResults(text, report, agent, draftedOn);
        return text.Append("\nRetry with a comment that says what to do, or Stop.").ToString();
    }

    // Failures first. Passing is not proof of checking, so the output of a passing command is shown too.
    private static void AppendResults(StringBuilder text, CommitCheckReport report, SetupDraft agent,
        string draftedOn)
    {
        // A retry checks a later commit without an agent. What the agent said about the old one may no longer hold.
        var about = report.CommitSha == draftedOn ? "" : $" about the older commit {draftedOn}";
        foreach (var step in (report.Result.Steps ?? []).OrderBy(s => s.Succeeded))
        {
            var setup = step.Command == agent.Setup ? "Setup: " : "";
            var result = step.Succeeded ? "passed" : $"FAILED, {TaskMessages.Ending(step)}";
            text.Append("- ").Append(setup).Append(step.Command).Append(" — ").Append(result).Append('\n');
            if (!step.Succeeded && agent.Failing?.FirstOrDefault(f => f.Command == step.Command) is { } known)
                text.Append("  Agent's reason").Append(about).Append(": ").Append(known.Reason).Append('\n');
            var output = End(step, step.Succeeded ? PassedOutput : FailedOutput);
            if (output.Length > 0)
                text.Append(output).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(agent.Notes))
            text.Append("\nAgent's notes").Append(about).Append(": ").Append(agent.Notes).Append('\n');
        text.Append("Evidence: ").Append(report.EvidencePath).Append('\n');
    }

    private static string End(ProjectCommandResult step, int length)
    {
        var output = step.Output.TrimEnd();
        return output.Length > length ? output[^length..] : output;
    }
}
