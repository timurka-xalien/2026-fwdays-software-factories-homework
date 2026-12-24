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

## Provider authorization evidence

[Run the billing rehearsal](../README.md#check-provider-authorization). In `workflow.authorization_checks`, each row records a request, selected mock provider slot, registration or launch stage, current configuration version if available, decision and time. A launch row also identifies the reserved attempt. No key, account identifier, provider error text or full response is stored. An allowed check is evidence of permission at that instant. It cannot be replayed as a future grant.

For a configuration or credential pause, the question ID is the check ID. The human decision records the version in force at the answer. The next check reads current settings again. A pre-registration failure consumes no attempt. A launch failure after registration keeps the existing number. Stop closes the task. A reserved attempt may remain without an outcome because no runner started.

```sql
SELECT c.task_id, c.number, a.stage, a.subscription, a.result, a.checked_at,
       a.configuration_version_id, a.attempt_id, q.kind, q.sequence, d.answer
FROM workflow.authorization_checks a
JOIN workflow.continuations c ON c.request_id = a.request_id
LEFT JOIN workflow.questions q ON q.id = a.id
LEFT JOIN workflow.human_decisions d ON d.question_id = q.id
ORDER BY c.task_id, c.number, a.checked_at, a.id;
```

In the CLI test, expect `Subscription` at registration, `ConflictingCredentials` before launch, then a fresh `Subscription` check after the second credential is removed. The first denied launch leaves no process files. A successful retry uses the original reservation. A later quota question has its own sequence number even if several earlier checks concerned that same attempt.

Step 9d retains the earlier `IncludedOnly`, `PaidCredits`, `PaidOverage` and `AutomaticPurchases` result names for reading historical records. New subscription checks record the authentication route only. They make no claim about charges. A previously paused task still needs a fresh Recheck or Stop.

The [launch environment](../README.md#check-launch-environment) carries the mock billing method and, on Windows, SystemRoot. The fixture records the method in the request file and reports it in stdout. The owner selects the account. A change of user does not generate an audit event, invalidate a reservation or prevent recovery.

## Claude profile evidence

The [Step 9d diagnostic](../README.md#inspect-claude-code-login) makes no task, reservation or authorization row. It has no prompt, worktree, output file or resumable session. A short-lived pipe is sufficient because an interrupted check can be repeated without rerunning agent work.

Execution caps status output at 64 KiB, drains stderr without saving it and sets a ten-second process deadline. It rejects malformed or duplicate JSON fields, inconsistent login and exit status, and expired logins. The controller returns fixed categories only. Keep the raw status JSON, identity, configuration paths and any provider errors out of the proof pack.

With Claude Code 2.1.327 on Windows, the factory returned a supported profile category and exited with code 0. An extra argument exited with code 2. These observations establish no authority to run a task. A future launch needs current evidence of the configured credential method.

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

### Offline CLI checkpoint

Run the [Windows and Linux experiment](../README.md#check-cli-recovery). Follow the attempt ID from `execution.attempts` to `execution.cli_runs` and the matching `AttemptReported` event. The private fixture root holds `attempts/<id>/request.json`, empty stdin, stdout and stderr alongside the Git worktrees. PostgreSQL keeps the root, starting SHA, deadline, PID, native creation time as a 64-bit integer, executable path, state, exit code if observed and parser progress. Raw lines stay out of the database.

| Point in the experiment | Durable observation |
| --- | --- |
| The controller reads the first line and a fragment | One record. The byte offset is immediately after the first LF. |
| The controller is killed and the CLI finishes the second line | The file grows independently. The database still records one line. |
| A new controller identifies the original writer | The reader resumes at that offset, including the fragment, and advances to two lines. |
| The fixture writes the result and exits | Three complete records and one outcome. Windows observes exit zero in the restart test. Linux records `ExitUnknown` because the restarted controller cannot collect the exit code. Verification has issued no verdict. |

The reader limits the entire synthetic stdout to 1 MiB. A shortened file, invalid record, overflow or incomplete final line sets a gap flag. This assumes append-only output and cannot detect same-length edits. It does not impose a disk quota. A missing process can leave a complete result without proof of a successful exit. The controller records `ExitUnknown` and pauses. A matching live process past its deadline can produce `TimedOut`. The two histories lead to the same review checkpoint for different reasons.

### Agreed local restart policy

For the local Windows and Linux rehearsals, allow agents to continue during controller downtime. The controller enforces deadlines while online and checks them again at startup. We accept delayed enforcement and will run without a separate watchdog. If the controller stays offline, an agent can keep changing files and consuming quota or incurring charges under the owner's provider settings past the deadline. Revisit this trade-off before unattended VPS deployment.

1. Record the attempt as starting before launch. Immediately after launch, record the actual agent PID, OS-reported process creation time at native precision, executable path and any configured deadline. Keep the process creation time distinct from the database timestamp for the attempt.
2. Before dispatching replacements on startup, reconcile unfinished attempts. Open the recorded PID and compare the [creation time](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes) and [executable path](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-queryfullprocessimagenamew). Use the same [process handle](https://learn.microsoft.com/en-us/windows/win32/procthread/process-handles-and-identifiers) for checks and any stop request.
3. If the process matches, resume monitoring its files. If its deadline has passed, request a stop and reconcile any effects. A deadline reached during downtime does not prove that a process which already exited timed out.
4. If the PID is missing or belongs to a different process, leave unrelated processes alone. Inspect the final records, worktree and remote effects. Check for [surviving child processes](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill#remarks) before reusing the worktree.
5. If identity or workspace ownership is unclear, use `AskHuman` for that task and block replacement attempts. This includes a crash after launch but before the PID was saved. Other tasks can proceed.

**Proposed test.** Launch a mock CLI that writes to a file, restart the controller and verify monitoring resumes without another launch. Repeat with an expired deadline and then with an unrelated process's PID and a mismatched creation time. Confirm the unrelated process is untouched and uncertain ownership blocks a replacement.

### Surviving tool evidence

In the [delegated rehearsal](../README.md#check-a-surviving-tool), the CLI starts a writer and exits before it finishes. The owner chose to preserve the original deadline. For example, a generator still writing seven minutes into a ten-minute attempt has three minutes left, including controller downtime.

The [migration](../src/Factory.Module.Execution/Persistence/Migrations/20261224083905_ToolIdentity.cs) adds nullable tool PID and native creation time. The CLI and this fixture's writer use the same fixed executable. Older modes have no delegated writer. Windows blocks children and Linux checks for remaining members of the original session.

```sql
SELECT a.task_id, r.attempt_id, r.pid, r.exit_code, r.tool_pid, r.tool_creation_file_time,
       r.deadline, r.state, r.recovery, r.recovered_sha, a.outcome
FROM execution.cli_runs r
JOIN execution.attempts a ON a.id = r.attempt_id
WHERE r.tool_pid IS NOT NULL OR r.recovery = 'ToolPending' OR r.state = 'ToolUncertain';
```

| Observed state | Consequence |
| --- | --- |
| `WaitingForTool` | The CLI has exited. The live writer owns the checkout until it exits or the deadline is enforced. Outcome remains null. |
| `ToolExited` | No writer remains. Reconcile the branch and independently verify an attributable candidate. |
| `ToolTimedOut` | The controller confirmed the overdue writer stopped and the job or session is empty. Preserve any edits and check for a commit before considering a retry. |
| `ToolUncertain` | The controller cannot confirm ownership or exit. No automated replacement or verification follows. |

On Linux, `linux-scope` records the boot ID and PID namespace in the private logs. Creation stamps use native start ticks. A session with a live writer remains reserved even after the original controller and CLI exit. See [Linux recovery](architecture.md#linux-execution-and-recovery).

The Windows job can retain an exited CLI process object. In the first restart test the PID still opened, but querying its image path failed. For an already signalled CLI handle in this mode, check its creation time against the saved PID and timestamp and check the recorded image against the fixed fixture. This observation allows only a separate writer check. A live process still requires an OS-reported image match before a stop.

If the job disappears or the writer's executable path becomes unreadable during an exit, the monitor can wait up to 200 ms on the same handle for exit confirmation. It checks the job again if open. This short observation grants no extension to the writer's deadline. A confirmed mismatch still pauses the task.

The CLI exit code and the writer's final state have different meanings. A missing CLI exit code stays unknown. The attempt remains interrupted even when its late commit passes. A recovery monitor does not hold a database lock between polls.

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

### Interrupted candidate evidence

[Run the Step 9b rehearsal](../README.md#check-interrupted-candidates). The owner selected one direct child of the recorded starting SHA, on the assigned task branch, with one `Factory-Attempt` trailer matching the attempt ID in compact GUID format. Git checks the complete parent list. A merge, a grandchild or a different attempt ID fails the rule. This is attribution within a controlled fixture. A writer with repository access can forge a trailer.

The decisive sequence is process exit → reconciliation → verification request → report → decision. Trace a single `attempt_id` across these records.

| Record | Evidence |
| --- | --- |
| `execution.cli_runs` | Compare `starting_sha`, process state, `recovery` and `recovered_sha`. A lost exit code remains unknown. |
| `execution.attempts` and `AttemptReported` | The original outcome stays `Interrupted`, even if the code passes. |
| `workflow.continuations` | `VerifyRecovered` records one request with the pinned candidate and current verification settings version. The verdict version is recorded separately. |
| `verification.reports` and `CandidateChecked` | The same candidate SHA, independent verdict, requirement and checker versions, evidence reference and digest |
| `workflow.tasks` and any subsequent continuation | A pass reaches `Verified`. A failed check lets Workflow evaluate a retry. A denied retry has its own settings version and no new attempt ID. |

If the start SHA is unchanged, the fixture can continue in place after retry authorization. If the writer cannot be identified, the remote configuration changes or the commit is ambiguous, there is no automatic retry. Missing verification inputs or inconclusive evidence require review. [Step 9a](#offline-cli-checkpoint) inspection runs have no commit permission and cannot opt themselves into recovery by writing a trailer.

### Interrupted push evidence

[Reproduce Step 9g](../README.md#check-an-interrupted-push) and trace one `attempt_id` through the same records as Step 9b. The `PushEvidence` migration adds three nullable fields to `execution.cli_runs`. Older attempts retain null publication.

- `remote_starting_sha` captures the task branch before launch. A null SHA with `Pending` means the branch was absent.
- `remote_observed_sha` records the branch read during reconciliation. Interpret a null value together with `publication`. A failed lookup cannot establish absence.
- `publication` becomes `AtCandidate` if the remote points to eligible B or `Unconfirmed` if it is unchanged and B exists only in the local observation. When neither side advances, `Unchanged` leaves retry evaluation to Workflow. `Unexpected` and `Unknown` require review.

For example, B can pass the build and exact output check while publication stays `Unconfirmed`. A push could have failed or the remote could have moved back to A. The controller can establish the current branch tip, but cannot infer the full sequence of past writes. Even `AtCandidate` proves neither authorship nor the existence of a draft PR.

### Draft PR evidence

[Reproduce Step 9h](../README.md#check-draft-pr-recovery). The `DraftEvidence` migration adds nullable `starting_draft_number`, `draft_number` and `draft` columns to `execution.cli_runs`. Join the run to `execution.attempts` by attempt ID for the task. The fixture derives repository identity from the saved root, the head from the task ID and the base from its fixed main branch.

| Draft observation | Interpretation |
| --- | --- |
| Null | Earlier run or a mode with no PR service |
| `Pending` | Launch claim saved. Recovery has yet to establish the draft outcome. |
| `AtCandidate` | The saved number identifies one open draft at `remote_observed_sha`, equal to `recovered_sha`. |
| `Unconfirmed` | No draft was established for the new candidate. An existing number can still refer to the unchanged remote tip. |
| `Unchanged` | No new local commit or remote movement. Normal retry rules apply. |
| `Conflict` or `Unknown` | Conflicting identity or insufficient evidence. No automatic verification or retry. |

A draft number identifies a review across several attempts. A verdict applies only to its own SHA. In the repair test, #73 first carries B with a failed report, then C with a passing report. Both attempts remain interrupted. Recovery can replay its observations without creating a second PR.

### Completed writer evidence

[Reproduce Step 9i](../README.md#check-a-completed-writer). In the repair case each `execution.cli_runs` row has three complete records, `saw_success`, no capture gap and exit code zero. Join the attempt to the workflow continuation and verification report by attempt ID. Both rows have `recovery = Candidate` and the same SHA across the run, continuation and report for that attempt.

| Attempt | Execution outcome | Checked SHA | Independent evidence | Workflow decision |
| --- | --- | --- | --- | --- |
| First | Completed | B, child of A | Build succeeds, extra newline, Failed / OutputMismatch | Evaluate a retry after verdict delivery |
| Second | Completed | C, child of B | Build succeeds, exact `ready`, Passed / ExactOutput | Verified for C |

If HEAD stayed at A, the owner chose to preserve edits and evaluate a retry under current policy. `NoCommit` has no candidate SHA or verification report. The test reduces the limit to one before dispatch. The second continuation records `AttemptLimit` without registering another attempt. A wrong attempt marker instead yields `Uncertain` and a review question.

### Repair feedback

[Reproduce Step 9j](../README.md#check-repair-feedback). Join consecutive rows of `workflow.continuations` by task and attempt number. The first attempt's `verification.reports.candidate_sha` must match the next `execution.cli_runs.starting_sha` for a repair. In the private attempt directory, `request.json` records the rendered arguments. The first request contains no repair instruction. The second names B and restates the public requirement. The diagnostic files stay outside the prompt.

The `wrong-output` marker stays present through both launches. The stand-in changes its output only when it receives the exact instruction for B. A separate compilation case leaves `Message.cs` on disk but outside B. The second request names both public source files. Verification checks the contents of C from a fresh checkout in each case.

A second registration can exist without a corresponding CLI run. If the task tip changes or the failure cannot be confirmed after registration, inspect the recovery question. Repeating the launch request leaves the question unchanged and creates no second request file. The rehearsal offers Stop for this checkpoint.

### Automatic repair

In the [controller restart rehearsal](../README.md#check-automatic-repair), follow the second `workflow.continuations.request_id` into `execution.attempts`. Losing the registration reply leaves the attempt in Execution while Workflow is still `Ready`. The next poll matches the ID and acknowledges the same reservation. Acknowledgement alone gives no proof of a launch.

| What changed after B failed | Evidence for attempt two |
| --- | --- |
| Two controllers polled together | One reservation, one launch check and one `cli_runs` row starting at B. The recovered SHA equals C and its report passes. |
| The limit fell to one before registration | A `Registration` check records `AttemptLimit` with the new settings version. There is no second attempt. |
| The limit fell after registration | The reservation remains. A `Launch` check records `AttemptLimit` with the new version. No second CLI run or request file exists. |

A separate test simulates the launch window. While the launch session holds its lock, repeated observations leave `Starting` intact and publish no outcome. After session loss without a PID, `IdentityUncertain` leads to a recovery question. No replacement starts.

### Agreed recovery of uncommitted edits

Once the previous processes have stopped, external effects are reconciled and Workflow authorizes a retry, continue in the existing implementation worktree. The controller leaves the index, modified files and untracked files intact. The next agent inspects the existing changes and previous attempt history before editing. The factory creates no automatic snapshot or checkpoint commit.

This keeps retries simple. If the next attempt overwrites an uncommitted edit, the logs may be insufficient to reconstruct it. PostgreSQL checkpoints and per-attempt execution logs remain in place. Independent verification still checks only the exact committed candidate in a fresh worktree.

## Step 8 verification evidence

[Reproduce the synthetic run](../README.md#check-independent-verification). The fixed requirement `synthetic-output/v1` expects exactly `ready` on stdout. [Checker](../src/Factory.Module.Verification/Features/SyntheticCheck.cs) `two-file-dotnet/v1` builds `Program.cs` and `Message.cs` using an externally generated .NET 10 project with no package sources. The same check can run locally for feedback. Only Verification publishes the result from a clean detached checkout.

Follow `workflow.continuations.attempt_id` to `verification.reports` and the `CandidateChecked` event. Compare `candidate_sha`, the versions of the requirements and checker, the configuration at capture and the configuration at verdict delivery. A task branch may already have moved. A consumer must match the intended commit to the verified SHA before acting on that verdict.

Each check writes a new JSON file outside both worktrees. PostgreSQL stores the path, SHA-256 digest, identities, verdict and reason. A single save commits the report, EventLog and Outbox. The file write precedes this transaction. A rollback can leave a file and checkout for inspection. Cleanup uses Git without force after a successful save. The tests verify evidence after checkout removal and discard their entire fixture at teardown.

**Limits.** Windows processes share the same identity and Git metadata. The child environment omits controller credentials, but the code still runs with the owner's filesystem and network access. The hash detects changes relative to the stored digest. It does not protect a database or evidence directory that the writer can also modify. Use only the controlled synthetic fixture. Private checks, storage permissions, resource limits and evidence retention need separate validation before live use.

## KBD-01 checker rehearsal

[Reproduce the checker test](../README.md#check-the-kbd-01-contract). Both fixtures use `kbd-01-public/v1` and `kbd-01-utf8/v1`. The first records `Smoke` as `ExactOutput`, then `PreservePrefix` as `OutputMismatch`. The expected bytes decode to `Hello Привет`. The observed bytes decode to `Руддщ Привет`. The second fixture passes all 26 public cases, including empty input with zero output bytes.

The other cases reject a BOM, extra newline, invalid UTF-8, normalized line endings, lost spaces and oversized output. Even correct output with exit code 7 is inconclusive. An unavailable executable or a timeout also gives insufficient evidence. Cancelling the controller aborts the check.

The standalone observations exist only in the test process. The following rehearsal records them for specific commits.

## KBD-01 evidence by commit

[Reproduce the two attempts](../README.md#check-kbd-01-evidence-by-commit). Both use `kbd-01-public/v1` and `kbd-01-utf8/v1`. Follow each attempt to its [Step 8 report](#step-8-verification-evidence). The JSON file contains `request.CandidateSha`, both versions and `result.Observations`. Each observation records the case, verdict, reason, expected bytes and, when available, actual bytes and exit code. JSON encodes byte arrays as Base64, so an empty response is distinguishable from unavailable output.

After both verification processes exit, B still has two observations ending in `OutputMismatch` for `PreservePrefix`. C has 26 passes ending in `ExactOutput`. The two files survive removal of the detached checkouts. Replaying B before delivery leaves one report and one event for that attempt. The test checks both digests, the two event receipts and the final task SHA. D has no report.

The unavailable-commit case records `Inconclusive` with the requested KBD-01 versions and no observations. Replaying that attempt under the default synthetic .NET check is rejected. These are fixture results. Homework evidence still requires a product build.

## Pinned verification

Before any report exists, `ITaskWorkflow.GetAsync` exposes `CandidateSha`, `RequirementsVersion` and `CheckerVersion` for the latest request. For historical attempts inspect `workflow.continuations` by `attempt_id`. Its `verification_version_id` identifies project configuration. The two text columns `requirements_version` and `checker_version` identify what to test and how to test it.

After verification, compare those values with `request.Versions` in the evidence file, the [report](#step-8-verification-evidence) and `CandidateChecked`. A version mismatch during delivery rolls back the Inbox claim. The Outbox event remains available for redelivery. The [test](../tests/Factory.WorkflowTests/PinnedCheckTests.cs) restores the original values and observes one retry from the original failure.

The Workflow migration `PinnedCheckVersions` leaves earlier candidate data intact. A pre-upgrade `AwaitingVerification` task lacks a recorded pair even if a report is in transit. It goes to `NeedsReview` without assigning today's default. Completed tasks retain their status. A schema downgrade drops the columns and cannot reconstruct those inputs.

## Project verification

The Projects migration [VerificationProfile](../src/Factory.Module.Projects/Persistence/Migrations/20261224232056_VerificationProfile.cs) adds `verification_profile` to `projects.configuration_versions`. Older rows receive `TwoFileDotnetV1` for compatibility with the API. This default cannot establish which checks a test controller historically ran. For a captured candidate use its own pinned pair and report.

In the [two-project rehearsal](../README.md#check-project-verification), start from each attempt ID. Both reports cite the same B. Follow `workflow.continuations.verification_version_id` to the project revision used at capture. Compare it with `verdict_version_id`, the revision used to act on the verdict. The keyboard project's B cites KBD-01 at capture and .NET at delivery. Its `PreservePrefix` failure remains available even after C passes under .NET.

For the [repair test](../tests/Factory.WorkflowTests/ProjectVerificationTests.cs), look for `VerificationMismatch` in `workflow.authorization_checks`. The first refusal has stage `Registration` and no attempt ID. After restoring the profile and choosing Recheck, registration succeeds. A second edit causes a refusal at `Launch` with the reserved attempt ID. There is still just one `execution.cli_runs` row for the original writer.

## First recovery experiment

Run the deliberately broken KBD-01 implementation. Capture its prefix mismatch, candidate snapshot, check version and report. Let the CLI exit. Restart the controller and retrieve the original rejection by task ID. Run the fixed candidate under the same checks. Both attempts and their respective evidence should remain accessible after cleanup.

Repeat with an abrupt stop mid-run. Look for an interrupted attempt, the last acknowledged event and an explicit gap if output was lost. Verify that a new attempt cannot replace the old report. Check that the dashboard can still lead an investigator from the second attempt back to the original failure.
