# What survives an agent run?

## What the course establishes

| Question | Evidence | Consequence for our design |
| --- | --- | --- |
| What belongs in Git? | [Session 1, slide 27](https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s27) and [principle 2.1](https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p2-1) describe a decision, example and reproduction command in a clean checkout. | Commit the product contract, safe examples, instructions and regression tests. |
| What survives a retry? | [Session 2, slide 5](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s5) puts the snapshot and report in the Store. [Session 2, slide 41](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s41) checks that the evidence identifies the candidate. | Keep every attempt separately and link each report to the exact candidate and check version. |
| How much should we log? | [Session 1, slide 32](https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s32) limits event fields and checks for secrets. [Slide 66](https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s66) describes a private test leaking through a log. | Record every stage. Keep potentially sensitive tool transcripts separate from the operational history. |
| Why retain failures? | [Session 2, slides 47–48](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s47) trace dashboard figures back to original reports. [Slide 55](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s55) uses failures to propose improvements. | Count unsuccessful attempts and preserve evidence for later analysis. Review any resulting rule change independently. |
| Can we discard a worker? | [Session 1, slide 23](https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s23) saves a checkpoint and releases the worker. [Session 2, slides 72–74](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s74) simulate resuming after the original container is gone. | Recovery depends on durable state outside the worker. |
| Does one host suffice? | [Session 2, slide 29](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s29) separates candidate execution from comparison. [Slide 36](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s36) distinguishes restrictions on tools, processes and OS/network access. | Demonstrate actual denials under each identity. A particular deployment topology alone proves little. |

## Local evidence

The [starter](../.example/factory.mjs) writes candidate copies and JSON reports into a local `runs/` directory. The [ignore rule](../.gitignore) excludes that directory from Git. The [checker](../.example/control/evaluate.mjs) invokes Node with limited permissions for the candidate and compares its output in the parent. The [guide](../.example/README.md) describes the limits of this teaching setup.

## Why the instructor's examples look different

- The earlier [Project Factory design](https://github.com/koldovsky/project-factory/blob/master/docs/field-reports/2026-07-02-reflection-mechanism-design.md) appends structured check results to `trace/ledger.jsonl` in the project and generates a process health report. This ledger summarizes checks, scope, warnings, Git revision and timing. A path inside a project does not establish that full transcripts are committed.
- [Project Factory Next operations](https://github.com/koldovsky/project-factory-next/blob/main/docs/operations.md#budgets) describes bounded raw output and artifacts retained until the operator applies a retention policy. Its [trace instructions](https://github.com/koldovsky/project-factory-next#inspecting-agent-work) make detailed Claude tracing optional and direct operators to keep the run store out of version control. The [learning section](https://github.com/koldovsky/project-factory-next/blob/main/docs/operations.md#learning-and-observation) groups earlier failures by task and check.
- The [Control Room guide](https://koldovsky.github.io/2026-crash-course-software-factories/pfn.html) uses local batch storage and recommends archiving the decision log externally for shared operation.
- [Lab 5.2](https://koldovsky.github.io/2026-crash-course-software-factories/factory.html#p5-2) applies Node filesystem permissions to the child process and simulates the network policy. [Node's documentation](https://nodejs.org/api/permissions.html) limits the guarantees of this model. The lab cannot establish host containment for arbitrary build scripts or agent tools.

## Agreed storage split

Use Git for reviewed project knowledge, PostgreSQL for structured operational history and a private filesystem for detailed logs and artifacts. The following field lists, collection rules and retention controls are implementation proposals.

1. **Git** holds reviewed requirements, source commits, public tests, reproduction commands and sanitized lessons. The public homework PR gets selected evidence. Private cases and raw traces stay outside Git.
2. **PostgreSQL** stores task, run and attempt IDs, event sequence, times, role, provider, model, base and candidate SHA, checker version, measured usage, decisions, stop reason and references to artifacts. Record failed, cancelled and interrupted attempts too. A checkpoint stores the next safe action. A human should be able to resume without reading a transcript.
3. **Private artifact storage** keeps evidence for committed candidates, check reports and bounded CLI events and output on a protected host path or persistent volume outside all worktrees. The controller reads the CLI's output files incrementally. Exclude secrets, keep private test details in a separate access scope and limit access to sensitive traces. Mark partial or truncated captures explicitly. Protect controller-owned evidence separately from agent output and back up separately from the VPS. Set retention and disk quotas before production.
4. **Cleanup** follows confirmation that required evidence is durable. A missing required report or a mismatched SHA blocks acceptance. A missing optional transcript is a recorded observability gap. Retry feedback contains only the approved subset.

## Agreed event history

Keep a separate append-only PostgreSQL `EventLog` for the task timeline and historical analysis. Store one row per published event, identified by `MessageId`. The publisher commits that row, its business changes and the outgoing Outbox message in the same transaction. Redelivery reuses the message ID. Each handler records its own Inbox receipt without adding another copy of the original event.

Current state lives in ordinary relational tables. Loading a task does not require replaying its history. Delivery records and event history can have separate retention policies. Preserve the timeline independently of operational cleanup.

### Standard event envelope

| Field | Meaning |
| --- | --- |
| `MessageId` | Unique event identity, stable across delivery retries |
| `EventType` | What happened, such as `AttemptCompleted` |
| `EventVersion` | Version of the event schema used to interpret the payload |
| `ProjectId` | Project the event concerns |
| `TaskId` | Task whose timeline includes the event |
| `AttemptId` | Execution attempt the event concerns |
| `CorrelationId` | Groups related messages in one operation |
| `CausationId` | Identifies the immediate command or event that triggered this event |
| `ConfigurationVersionId` | Version of the effective project settings used |
| `OccurredAt` | When the event occurred, independent of delivery time |
| `SourceModule` | Module that published the event |
| `Payload` | Event-specific data stored as JSONB |

Leave context fields empty when they do not apply. For example, a project settings change can have a project ID without a task or attempt ID. A root event can have no cause. Keep secrets, private checks and raw agent transcripts out of the envelope. Reference protected artifacts when needed.

**Proposed test.** Deliver an attempt completion to two handlers and redeliver it after a restart. Expect one original completion in the task timeline, two distinct Inbox receipts and one automatic verification request. A failed publishing transaction should leave no completion event in either the Outbox or the history.

## Configuration history

Projects stores an immutable version of the effective settings in PostgreSQL for each configuration change, including changes made between attempts. Include resolved defaults and exclude credentials, tokens and other secrets. Restoring previous values creates a new version.

Record a reference to the version used at task start, for every execution attempt and for every workflow decision. Use current settings for each new decision. Keep the reference even when a decision prevents another attempt, since there will be no new attempt log to explain why execution stopped.

**Verified in Step 5.** The [registry test](../README.md#check-project-history) changed the limit from five to two and back to five. A fresh registry returned v3 as current and recovered the different values of v2 using its saved ID. This tests the inputs available to a decision.

**Verified in Step 6.** A [pending question](../README.md#check-human-decisions) started under v1. The owner response in the test was Cancel under v2. After restoring the original settings as v3, a late Continue left the cancellation and its v2 reference intact. The saved version explains the settings in force when the human answered. The change to the limit did not cause the cancellation.

**Verified in Step 7.** The [retry test](../tests/Factory.WorkflowTests/MockExecutionTests.cs) started a task with a five-attempt limit under v1. After three failed mock attempts it lowered the limit to two under v2. Workflow kept request four in `workflow.continuations` with `denied_because = 'AttemptLimit'`, the v2 dispatch version and no attempt ID. Restoring five under v3 left exactly three `execution.attempts` rows, all under v1. Inspecting attempt history alone would miss the refusal.

For a lost registration acknowledgement, follow the request ID from the continuation to the attempt and the event's causation ID. The test recovered the original v1 registration after an edit and applied the v2 Stop policy to its quota outcome. The dispatch and reaction version IDs explain those two decisions independently.

## VPS agent isolation

The current choice is to run agent processes under restricted Linux users. The controller and dashboard can still use Docker. Candidate execution and trusted checks should have separate identities. A trusted collector outside agent control should persist the evidence.

Evaluate [systemd filesystem controls](https://man7.org/linux/man-pages/man5/systemd.exec.5.html) and [network and resource controls](https://man7.org/linux/man-pages/man5/systemd.resource-control.5.html). Test access to other hosted services, shared Git metadata, private checks and prior evidence. Revisit the isolation strategy if these tests reveal gaps.

## Recovering from agent output files

Execution launches the CLI directly and monitors separate output files for each attempt outside the worktree. Direct CLI output to these files independently of the controller so a surviving process can keep logging during downtime. Copying a pipe into a file inside the controller would leave a gap if the controller crashed.

**Proposed recovery test.** Interrupt monitoring after one complete record and half of the next. Resume from the saved position, finish the second record and confirm that each record is processed once. If the file ends mid-record after the CLI exits, mark the gap explicitly. A truncated final line cannot establish success.

| Interruption | What recovery needs to establish |
| --- | --- |
| Agent CLI exits unexpectedly | Inspect the last complete records and worktree. Mark gaps explicitly and verify the outcome before deciding whether to retry. |
| Controller restarts while the agent may be alive | Check whether the original attempt still owns the worktree. A quiet file cannot prove that the agent stopped. Avoid a concurrent retry. |
| Machine reboots | Recover the checkpoint, inspect durable output and reconcile local and remote changes before starting a new attempt. |

Keep raw CLI output separate from controller-confirmed workflow events. A log can help reconstruct intent even when it lacks a final record. For example, after a crash between creating a draft PR and logging its number, check the remote before retrying.

### Agreed local restart policy

For the first Windows version, allow agents to continue during controller downtime. The controller enforces deadlines while online and checks them again at startup. We accept delayed enforcement and will run without a separate watchdog. If the controller stays offline, an agent can keep changing files and consuming its permitted subscription allowance past the deadline. Revisit this trade-off before unattended VPS deployment.

1. Record the attempt as starting before launch. Immediately after launch, record the actual agent PID, OS-reported process creation time at native precision, executable path and any configured deadline. Keep the process creation time distinct from the database timestamp for the attempt.
2. Before dispatching replacements on startup, reconcile unfinished attempts. Open the recorded PID and compare the [creation time](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes) and [executable path](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-queryfullprocessimagenamew). Use the same [process handle](https://learn.microsoft.com/en-us/windows/win32/procthread/process-handles-and-identifiers) for checks and any stop request.
3. If the process matches, resume monitoring its files. If its deadline has passed, request a stop and reconcile any effects. A deadline reached during downtime does not prove that a process which already exited timed out.
4. If the PID is missing or belongs to a different process, leave unrelated processes alone. Inspect the final records, worktree and remote effects. Check for [surviving child processes](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill#remarks) before reusing the worktree.
5. If identity or workspace ownership is unclear, use `AskHuman` for that task and block replacement attempts. This includes a crash after launch but before the PID was saved. Other tasks can proceed.

**Proposed test.** Launch a mock CLI that writes to a file, restart the controller and verify monitoring resumes without another launch. Repeat with an expired deadline and then with an unrelated process's PID and a mismatched creation time. Confirm the unrelated process is untouched and uncertain ownership blocks a replacement.

### Agreed recovery of candidate commits

When an agent exits without a final report, keep the interruption in the attempt history. Reconcile process ownership, worktree state, the task branch and any remote effects. Respect cancellation and pending human decisions. If ownership, candidate identity or external effects remain uncertain, use `AskHuman`.

For a task eligible to continue, identify any new candidate commit attributable to the interrupted attempt. Verify that exact SHA in a fresh worktree before launching another coding agent. An unchanged starting commit or uncommitted edits alone do not supply a new candidate.

| Recovery result | Workflow action |
| --- | --- |
| Candidate passes | Continue the normal workflow, including any required approvals. Preserve the interrupted attempt's original status. |
| Candidate fails | Evaluate the retry policy using the verification evidence. |
| Verification is inconclusive | Pause for a human decision. |
| No new candidate | Preserve the worktree and evaluate the retry policy. |

**Proposed test.** Have a mock agent commit a correct KBD-01 implementation and exit without reporting completion. Restart the controller twice. Check that the attempt remains interrupted, the recorded SHA receives one automatic verification request, and the passing verdict requires no further coding attempt. Repeat with the whole-line defect and check that Workflow evaluates retry eligibility only after the checker rejects the commit.

### Agreed recovery of uncommitted edits

Once the previous processes have stopped, external effects are reconciled and Workflow authorizes a retry, continue in the existing implementation worktree. The controller leaves the index, modified files and untracked files intact. The next agent inspects the existing changes and previous attempt history before editing. The factory creates no automatic snapshot or checkpoint commit.

This keeps retries simple. If the next attempt overwrites an uncommitted edit, the logs may be insufficient to reconstruct it. PostgreSQL checkpoints and per-attempt execution logs remain in place. Independent verification still checks only the exact committed candidate in a fresh worktree.

## Step 8 verification evidence

[Reproduce the synthetic run](../README.md#check-independent-verification). The fixed requirement `synthetic-output/v1` expects exactly `ready` on stdout. [Checker](../src/Factory.Module.Verification/Features/SyntheticCheck.cs) `two-file-dotnet/v1` builds `Program.cs` and `Message.cs` using an externally generated .NET 10 project with no package sources. The same check can run locally for feedback. Only Verification publishes the result from a clean detached checkout.

Follow `workflow.continuations.attempt_id` to `verification.reports` and the `CandidateChecked` event. Compare `candidate_sha`, the versions of the requirements and checker, the configuration at capture and the configuration at verdict delivery. A task branch may already have moved. A consumer must match the intended commit to the verified SHA before acting on that verdict.

Each check writes a new JSON file outside both worktrees. PostgreSQL stores the path, SHA-256 digest, identities, verdict and reason. A single save commits the report, EventLog and Outbox. The file write precedes this transaction. A rollback can leave a file and checkout for inspection. Cleanup uses Git without force after a successful save. The tests verify evidence after checkout removal and discard their entire fixture at teardown.

**Limits.** Windows processes share the same identity and Git metadata. The child environment omits controller credentials, but the code still runs with the owner's filesystem and network access. The hash detects changes relative to the stored digest. It does not protect a database or evidence directory that the writer can also modify. Use only the controlled synthetic fixture. Private checks, storage permissions, resource limits and evidence retention need separate validation before live use.

## First recovery experiment

Run the deliberately broken KBD-01 implementation. Capture its prefix mismatch, candidate snapshot, check version and report. Let the CLI exit. Restart the controller and retrieve the original rejection by task ID. Run the fixed candidate under the same checks. Both attempts and their respective evidence should remain accessible after cleanup.

Repeat with an abrupt stop mid-run. Look for an interrupted attempt, the last acknowledged event and an explicit gap if output was lost. Verify that a new attempt cannot replace the old report. Check that the dashboard can still lead an investigator from the second attempt back to the original failure.
