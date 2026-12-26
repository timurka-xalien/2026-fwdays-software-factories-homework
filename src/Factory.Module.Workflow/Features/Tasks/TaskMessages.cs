using System.Text;
using Factory.Infrastructure.Local;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Persistence;

namespace Factory.Module.Workflow.Features.Tasks;

// What the factory says to the agent and to the person.
internal static class TaskMessages
{
    // Enough to show what a test runner reported last without filling the agent's context.
    private const int KeptOutput = 16_000;

    public const string NoProject =
        "The project is archived or has no repository and commands. Retry once it is usable again, or stop the task?";

    public static string LimitReached(int attempts) =>
        $"{attempts} attempts did not produce a verified commit. Retry grants one more attempt. Or stop the task?";

    public static string HoldoutBrief(string request) => $$"""
        Draft private acceptance tests for the following public request. Do not implement the request.
        Reply only with JSON, no markdown, under 20000 characters, in this format:
        {"checks":[{"requirement":"exact quote from the request","command":"node {script}","extension":"js","script":"..."}]}
        Write one or more independent checks. Exercise unseen cases that a solution hardcoding the examples
        would fail. Each requirement must be a nonempty verbatim quote from the public request.
        Choose the project's tools. Each command is one shell line containing {script}, replaced by the
        generated file name in the root of a clean candidate checkout after project checks. Extension is
        alphanumeric without a dot. Script is the complete UTF-8 test program. Exit 0 only for a pass.
        No installations, network, publishing or changes outside the checkout. Do not write or commit tests.

        ## Public request
        {{request}}
        """;

    public static string BaselineFailed(CommitCheckReport report)
    {
        var step = report.Result.Steps?.LastOrDefault(s => !s.Succeeded);
        var cause = step == null ? report.Result.Reason
            : $"{report.Result.Reason}: `{step.Command}` {Ending(step)}";
        return $"The project's checks do not pass on the unchanged project ({cause}). No agent was started. " +
            $"Evidence: {report.EvidencePath}. Fix the project's repository and retry. If the commands are wrong, " +
            "stop this task and register the project again.";
    }

    // The task, and for a later attempt what was wrong with the earlier work.
    public static string Assignment(string task, TaskAttempt attempt, TaskAttempt? previous, bool replyOnly = false)
    {
        if (previous == null)
            return task;
        var text = new StringBuilder(task.TrimEnd());
        text.Append("\n\n## Earlier attempts\nThis task was attempted before and the work was not accepted. ")
            .Append(replyOnly ? "Return a complete replacement reply.\n"
                : "You are in the same clone, with its commits and uncommitted files. Continue from them.\n");
        // A judged commit means the run itself ended well.
        if (previous.Verdict == null && previous.Problems.Length > 0)
        {
            text.Append("\nThe last run did not finish:\n");
            foreach (var problem in previous.Problems)
                text.Append("- ").Append(problem).Append('\n');
        }
        if (attempt.CheckFailure != null)
            text.Append('\n').Append(attempt.CheckFailure);
        return text.ToString();
    }

    public static string CheckFailed(string sha, ProjectCommandResult? step, string reason)
    {
        var text = $"The factory ran the project's checks on commit {sha} in a clean copy, which holds only " +
            "committed files, and they failed. Commit a fix on top of it.\n";
        if (step == null)
            return text + $"Reason: {reason}\n";
        var output = step.Output.Length > KeptOutput ? step.Output[^KeptOutput..] : step.Output;
        return text + $"Command: {step.Command}\nResult: {Ending(step)}\nEnd of its output:\n{output}\n";
    }

    internal static string Ending(ProjectCommandResult step) =>
        step.ExitCode is { } code ? $"exited with code {code}" : "ran out of time";
}
