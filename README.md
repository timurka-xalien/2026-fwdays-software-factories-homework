# AI software factory

We are building a C# factory that can delegate a change, check the result independently and pause for a human decision. The first milestone is a reproducible change to a small product. The long-term goal is a tool we can trust with personal and professional projects.

**Plan Step 4 · The setup agent.** A [setup task](#let-an-agent-draft-the-commands) drafts a new project's commands for your approval. One real agent run has stopped at a failing check, as intended.

**Plan Step 3 · The full loop.** [Send a task over HTTP](#take-a-task-to-a-verified-commit) and the factory checks the unchanged project, has an agent do the work, judges the exact commit and sends a failure back to an agent. Claude completed [C#](docs/KBD-01-CSharp.md) and [Python](docs/KBD-01-Python.md) in one attempt each. The dispatcher now recovers the [missing receipt observed in Python](docs/KBD-01-Python.md#why-the-task-needed-recovery) automatically. The stand-in exercised automatic repair. The sections from [event delivery](#check-event-delivery) to [project verification](#check-project-verification) reproduce the earlier rehearsals.

- [Implementation handoff](docs/handoff.md) gives the next session a starting point, the proposed sequence and the reasons behind key decisions.
- [Plan to finish](docs/plan.md) proposes the remaining steps for the whole factory, with the homework last, and lists the decisions they need.
- [Project memory](docs/memory.md) tracks agreed decisions, open questions and the next step.
- [Backend architecture](docs/architecture.md) explains the agreed stack and how to handle a duplicate answer to a quota question.
- [Run history](docs/run-history.md) covers event metadata, private logs and recovery after a restart.
- [KBD-01](docs/KBD-01.md) defines the first product change and the defect the independent checker must catch.
- [Course walkthrough](docs/course.md) explains the example, the proposed human decision flow and what to test.
- [Homework](assignment.md) includes the [task card](task-template.md), [proof pack](proof-pack.md), [self-assessment](checklist.md) and [PR template](.github/pull_request_template.md).
- [CSV-01](.example/README.md) contains the original example from the starter repository.

## Build the controller

From the repository root, use a stable .NET 10 SDK. [global.json](global.json) selects the latest installed stable 10.0 SDK. No database, Docker or provider login is needed.

```powershell
dotnet --version
dotnet sln Factory.slnx list
dotnet build Factory.slnx
dotnet run --project src/Factory.Api --no-build --urls http://127.0.0.1:5080
```

In another PowerShell window, run `Invoke-RestMethod http://127.0.0.1:5080/health`. Expect `Healthy`. This checks only that the host responds. Stop it with Ctrl+C in the first window.

### Why the reference points one way

The solution lists six production projects, four test projects and one offline CLI fixture. Inspect the direct production references with PowerShell.

```powershell
Get-ChildItem src -Directory | ForEach-Object {
    $_.Name
    dotnet reference list --project $_.FullName
}
```

| Project | Direct references |
| --- | --- |
| Api | All four modules and Infrastructure |
| Workflow | Projects, Execution, Verification and Infrastructure |
| Projects, Execution and Verification | Each references only Infrastructure |
| Infrastructure | None |

Workflow requests an attempt and later receives an `AttemptReported` event. Execution defines both contracts. The event travels back to Workflow at runtime, but only [Workflow](src/Factory.Module.Workflow/Factory.Module.Workflow.csproj) needs to reference Execution at build time.

**Try breaking the build.** In a disposable copy, add this line inside the `ItemGroup` in [Execution](src/Factory.Module.Execution/Factory.Module.Execution.csproj).

```xml
<ProjectReference Include="../Factory.Module.Workflow/Factory.Module.Workflow.csproj" />
```

Run `dotnet build Factory.slnx`. MSBuild cannot build either module first because each needs the other. On SDK 10.0.300, restore failed with `MSB4006`. Remove the line and build again.

## Check module visibility

Run the [ArchUnitNET rule](tests/Factory.ArchitectureTests/ModuleVisibilityTests.cs) from the Git root.

```powershell
dotnet build Factory.slnx
dotnet test Factory.slnx --no-build
```

Expect 52 passing cases offline with Git on PATH, including the [KBD-01 checker tests](#check-the-kbd-01-contract). Each visibility test checks that it selected the module's internal context. The 133 [database tests](#check-event-delivery) are skipped outside the PostgreSQL rehearsal.

To reproduce the control failure, change [StartAttemptHandler](src/Factory.Module.Execution/Features/StartAttempt/StartAttemptHandler.cs) from `internal` to `public` and rerun **both** commands. The build succeeds and the Execution case reports `Factory.Module.Execution.Features.StartAttempt.StartAttemptHandler is public`. Restore `internal` and rerun both commands. Using `--no-build` alone after editing would test stale binaries.

The rule checks [compiled visibility](docs/architecture.md#agreed-contract-ownership). A test host timeout or zero discovered tests gives the factory no evidence about the change.

## Check migration ownership

The [five offline cases](tests/Factory.ArchitectureTests/MigrationOwnershipTests.cs) inspect the EF models and generated SQL. Each module must map the shared tables even though its migrations exclude them. Removing `MapSharedTablesForModule()` from [Execution](src/Factory.Module.Execution/Persistence/ExecutionDbContext.cs) should fail its case after a rebuild.

For the [Linux Docker check](#run-the-linux-rehearsal-in-docker), the image includes all prerequisites. To exercise migrations directly on Windows or Linux, use PowerShell 7.4+, `dotnet-ef` 10 and the PostgreSQL utilities `initdb`, `pg_ctl`, `createdb` and `psql` on PATH. Run from the repository root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1
```

The [rehearsal](tests/Test-Migrations.ps1) starts a separate password-protected PostgreSQL instance on loopback with temporary data and a random port. It checks the table list after each update, then stops the instance and removes its files. Each context creates its own `migration_history`. Infrastructure owns `inbox`, `outbox`, `event_log`, `outbox_routes` and `outbox_deliveries`. The script lists the expected tables for each module.

On the first update EF can log a failed lookup of the missing history table before creating it. Check the script exit code and final 24 tables. The API takes its connection from [appsettings.json](#set-up-a-permanent-database) or `ConnectionStrings__Factory` and [migrates on startup](#set-up-a-permanent-database).

For future migrations use the owning project with `--startup-project src/Factory.Api`, `--context <Name>DbContext` and `--output-dir Persistence/Migrations`. Change the generated migration class to `internal` before rerunning the visibility checks.

## Check event delivery

Use the [migration rehearsal prerequisites](#check-migration-ownership). The switch runs the solution tests against a temporary PostgreSQL cluster. Each database scenario gets a clone of the migrated database.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

The older `-IncludeMessaging` switch remains an alias. [DeliveryTests](tests/Factory.MessagingTests/DeliveryTests.cs) uses a [test module](tests/Factory.MessagingTests/TestModule.cs) to simulate an attempt producing a candidate for verification.

To reproduce the [Python run's missed receipt](docs/KBD-01-Python.md#why-the-task-needed-recovery) without a model, run the messaging tests, [upgrade tests](tests/Factory.WorkflowTests/DeliveryMigrationTests.cs) and HTTP regression after building. The HTTP test recreates the older controller's acknowledgement and verifies that the task reaches `Done` with one run and one report.

```powershell
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter "FullyQualifiedName~DeliveryTests|FullyQualifiedName~DeliveryMigrationTests|FullyQualifiedName~A_check_acknowledged_by_the_old_controller"
```

| Interruption or duplicate | Check after recovery |
| --- | --- |
| EventLog constraint fails at commit | The attempt remains incomplete. The event, message and both deliveries roll back together. |
| Handler fails to save a follow-up | That handler loses its receipt, effect and event together. The other handler's receipt survives. |
| The first handler commits but its acknowledgement fails | The second handler runs in the same poll. The next poll retries the first acknowledgement without repeating the effect. |
| Both handlers commit but the final Outbox update fails | A fresh dispatcher completes the last acknowledgement and leaves one verification request and one history entry. |
| An older controller acknowledges a message after only one handler commits | The remaining handler's delivery is still pending, so the current controller runs it. The original handler's effect and the event history stay unchanged. |
| Two simultaneous deliveries, then a different message about the same attempt | Each handler runs once per message. The fixture's business constraint allows only one automatic request per attempt. |
| 49 unsupported deliveries push the second handler of a supported event onto the next page | Both supported handlers run. The unsupported deliveries remain pending. |
| A handler is replaced between two publications | Each message goes to the handlers assigned when it was published. |
| 10,000 deliveries have completed | PostgreSQL uses the pending index. An idle poll finishes even with the Outbox and Inbox tables locked. |
| An update, deletion or truncation targets the EventLog | PostgreSQL rejects the statement. |

With a connection string configured, the API [worker](src/Factory.Api/OutboxWorker.cs) polls immediately and waits two seconds between polls. To inspect the first page of pending deliveries in PostgreSQL, use the same filter and order as the worker.

```sql
SELECT occurred_at, message_id, handler_id
FROM infrastructure.outbox_deliveries
WHERE delivered_at IS NULL
ORDER BY occurred_at, message_id, handler_id
LIMIT 50;
```

An older controller can set `outbox.dispatched_at` while a handler is still missing. If a pending delivery already has an Inbox receipt for the same message and handler, only the acknowledgement remains. See [delivery behavior](docs/architecture.md#step-4-delivery-behavior) for upgrade and routing rules.

## Check project history

Use the [full rehearsal](#check-event-delivery) above. [ConfigurationTests](tests/Factory.ProjectsTests/ConfigurationTests.cs) calls the same [registry contract](src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) available to Workflow. Step 5 exposes this through dependency injection only. There are no project HTTP routes yet.

| Action in the test | Evidence after reopening the registry |
| --- | --- |
| Register a mock project with a limit of five | v1 contains five, `Subscription` and `AskHuman`. Saving identical settings keeps v1. |
| Lower the limit to two and change quota handling to `Stop` | Looking up v2 by project and version ID still returns two and `Stop`. |
| Restore the original values | The current read returns v3 with the same settings as v1 and a distinct ID. |

Other cases force a failed first version, race two editors, archive a project and attempt to rewrite stored history. The numbers are test inputs. The [retry scenario](docs/run-history.md#configuration-history) uses the same limits with three recorded mock attempts.

## Check human decisions

Run the [full rehearsal](#check-event-delivery) with `-IncludeTests`. The [restart test](tests/Factory.WorkflowTests/ControllerRestartTests.cs) starts the API host on a random loopback port in a child process. It saves a task, reads the committed checkpoint, kills that child and starts the host in the test process. Compare the task and question IDs, start time, version and prompt across the restart. There should be zero continuations until the answer arrives.

The [decision tests](tests/Factory.WorkflowTests/HumanDecisionTests.cs) exercise the [Workflow contract](src/Factory.Module.Workflow/Contracts/ITaskWorkflow.cs) directly.

| Action | Expected durable outcome |
| --- | --- |
| Submit Continue twice with both requests waiting at the database | One `Applied`, one `AlreadyResolved`, one decision and one continuation |
| Choose Cancel under v2, restore the original settings as v3 and send a late Continue | The task stays cancelled, cites v2 and has no continuation |
| Send another task's question ID or try to resume an archived project | The checkpoint remains pending |
| Force the continuation insert to fail | The answer rolls back too. A retry reads current settings and schedules one continuation. |
| Reuse the same service after a failed Continue | Saving another task leaves the original question pending. The owner can still cancel it. |

The initial checkpoint asks one question. `Ready` means Workflow has recorded work to resume. The contract is available through dependency injection. There are no human decision HTTP routes or dashboard controls yet.

## Check mock execution

Run from the Git root with the [migration prerequisites](#check-migration-ownership). No provider account, code checkout for a target project or permanent database is needed.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

The [restart test](tests/Factory.WorkflowTests/ControllerRestartTests.cs) enables the mock worker in a child controller. The first attempt exhausts a synthetic subscription. After the controller dies, the replacement reads the same quota question. A generic Continue is invalid. Two switch requests compete, one wins and the second attempt finishes on the secondary mock subscription. The original Continue remains in history.

The [mock scenarios](tests/Factory.WorkflowTests/MockExecutionTests.cs) also drive each poll separately to control exactly when a failure or a settings edit occurs.

| Interruption or decision | Expected evidence |
| --- | --- |
| Upgrade a populated Step 6 database | Pending, cancelled and ready tasks retain their question IDs, prompts and earlier decisions |
| Registration commits and Workflow loses the reply | The original attempt survives. Early delivery rolls back its Inbox claim until Workflow acknowledges the registration. |
| Two processors pick up pending work | One outcome, one EventLog entry and a matching Outbox message |
| Outcome publication fails | The registered attempt stays pending. A later poll can finish it. |
| Wait for reset | Only a signal for the exhausted attempt schedules a retry on that subscription |
| Switch permission disappears | A stale answer is rejected. Revocation after an answer blocks the queued switch at dispatch. |
| Lower a five-attempt limit to two after three failures, then restore five | Request four cites v2 and has no attempt ID. Restoring five leaves it blocked. |

The [mock worker](src/Factory.Api/MockExecutionWorker.cs) requires a configured database and explicit `Factory__EnableMockExecution=true`. Leave it off outside a synthetic database. When enabled it polls all ready tasks and pending mock attempts there every two seconds. The tests supply their own settings. The mock never starts a CLI. `MockCompleted` supplies no verification verdict.

## Check independent verification

Use Git on PATH, the stable .NET 10 SDK and the [PostgreSQL rehearsal prerequisites](#check-migration-ownership). Run from the Git root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

[CandidateReviewTests](tests/Factory.WorkflowTests/CandidateReviewTests.cs) uses a temporary repository with no remote. The test drives explicit in-process calls and supplies synthetic commits in place of an agent. The opt-in worker checks pinned commits from [interrupted](#check-interrupted-candidates) and [completed](#check-a-completed-writer) writers.

| What changes | What the factory can conclude |
| --- | --- |
| The implementation worktree has an untracked `Message.cs` | The local build prints exactly `ready`. No report exists. |
| Only `Program.cs` is committed | The first clean checkout fails with `CS2001`. Its report survives checkout removal. Workflow queues a retry subject to the current settings. |
| The retry commits `Message.cs` | A new checkout at the second SHA builds and emits the five expected bytes. Only this SHA is verified. |
| The task branch advances again before the second check runs | The recorded second SHA still gets the verdict. The later commit has no verdict. |
| A program prints an extra newline | The process exits successfully. Verification rejects its output. |
| The commit is unavailable or the evidence changes before delivery | Workflow enters `NeedsReview` and schedules no retry. |
| Publishing the result fails | No report or outgoing verdict commits. The checkout remains available and another check uses a fresh directory. |

The tests remove their disposable repository, evidence and database at teardown. For the handling of real evidence and the limits of this rehearsal, see [verification history](docs/run-history.md#step-8-verification-evidence).

## Run the Linux rehearsal in Docker

The Linux runner targets modern glibc with pidfd support and readable procfs. The tested image uses Ubuntu 24.04. From the repository root with Docker running Linux containers, build the [test image](tests/Linux.Dockerfile) and run it without external network access.

```sh
docker build -f tests/Linux.Dockerfile -t factory-rehearsal:linux .
docker run --rm --init --network none --cpus 2 --memory 1024m -e DOTNET_PROCESSOR_COUNT=1 -e DOTNET_ThreadPool_ForceMinWorkerThreads=4 -e DOTNET_GCConserveMemory=5 factory-rehearsal:linux
```

The build downloads the SDK, PostgreSQL, Node.js, Python and .NET dependencies. The [build context](tests/Linux.Dockerfile.dockerignore) includes the solution, SDK policy, factory sources and tests. The test process runs as the image's unprivileged user. No database, credentials, bind mount or exposed port is required on the host. The container runs migrations and the full suite with a disposable PostgreSQL cluster. Use `--init` so orphaned fixture processes can be reaped after the controller dies.

This exercises a controller process restart inside a running Linux container. Replacing the whole container also replaces its PID namespace. Recovery pauses on a changed or unreadable scope. The [deployment plan](docs/memory.md#agreed-controller-deployment-plan) uses the existing PostgreSQL server through `ConnectionStrings__Factory` and external named volumes for workspaces, execution logs and verification evidence. The disposable cluster belongs only to the test suite.

## Check CLI recovery

Use the [Linux container](#run-the-linux-rehearsal-in-docker) or run directly with Git and the [migration prerequisites](#check-migration-ownership). Start in the Git root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

Look for [CliRehearsalTests](tests/Factory.WorkflowTests/CliRehearsalTests.cs). The test project deploys [Factory.ClaudeStandIn](tests/Factory.ClaudeStandIn/Program.cs) beside the test host. The adapter can launch only this fixed file. It has no provider account, network task, agent tools or real repository. The test starts the API with automatic mock execution disabled and enables `Factory__EnableCliRehearsalRecovery` on restart. The switch is off by default. It enables a startup scan of unfinished runs and a polling worker for recovered verification requests. Recovery alone never starts a writer.

| Observation | Factory response |
| --- | --- |
| The controller dies after one line and part of the next. The CLI completes line two during downtime. | Restart reads from the saved byte offset. The same PID finishes with three complete records and one event. The restarted Linux controller lacks the exit code and records `ExitUnknown`. |
| A matching writer is still running beyond its deadline. | Request a stop and pause the task. |
| Creation time differs by one tick, the image differs or the launch has no durable PID. | Leave the process alone and request human review. |
| A complete result remains but the PID is gone and the exit code is unavailable. | Record the missing exit status. The elapsed deadline cannot explain the exit. |
| A final result lacks its newline or the agent exits with an error after reporting success. | Keep an interrupted attempt. No replacement is scheduled. |

The [checkpoint](docs/run-history.md#offline-cli-checkpoint) describes what survives. The test deletes its own temporary logs and repository. `MockCompleted` still needs [independent verification](#check-independent-verification). A Stop answer closes an interrupted task without signalling a process of uncertain identity.

## Check interrupted candidates

Use the [CLI recovery prerequisites](#check-cli-recovery) on Windows or Linux. Run from the Git root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

The [interrupted candidate tests](tests/Factory.WorkflowTests/InterruptedCandidateTests.cs) use a fresh project, disposable database and local repository with no remote. The test-only stand-in commits through [LibGit2Sharp](https://www.nuget.org/packages/LibGit2Sharp/0.32.0) in its own process. It exits with code 4 without a final result. Only an explicit `RunCandidateAsync` launch enables this experiment. The earlier inspection mode retains its original recovery rules.

| What the fixture does | What to look for |
| --- | --- |
| Commit the correct two-file program during controller downtime | Two restarts, one interrupted attempt, one verification report and a verified task |
| Commit a program with an extra newline, then advance the branch after Execution records the SHA | The first SHA fails. Competing workers leave one evidence file. Lowering the limit before dispatch blocks attempt two. |
| Leave uncommitted edits with the original HEAD | Retry evaluation preserves the edits. The base commit gets no report. |
| Use another attempt's marker or add a second marked commit | The task waits for human review. No automatic check or replacement starts. |
| Lose the recorded repository before verification | The task enters `NeedsReview` without a replacement. |

See the [recovery evidence](docs/run-history.md#interrupted-candidate-evidence) for the ownership assumptions and the records that explain the result. The synthetic fixture has no external tools or remote effects. Do not enable these workers against untrusted repositories.

## Check a surviving tool

Imagine a ten-minute attempt. At minute seven the CLI crashes while a generator still needs thirty seconds to finish. The generator can use the remaining three minutes. The controller checks the final Git state once the writer has exited. A restart does not grant another ten minutes.

On Windows or Linux, run from the Git root with the [migration prerequisites](#check-migration-ownership). The first test exercises platform process tracking without a database. The last command also runs the restart scenarios.

```powershell
dotnet build Factory.slnx
dotnet test tests/Factory.WorkflowTests --no-build --filter FullyQualifiedName~ToolJobTests
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

To isolate the late commit and competing monitors, use `pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter FullyQualifiedName~Surviving_tool`. The other test assemblies can report no matching tests. Check that the Workflow case actually ran.

| [Rehearsal](tests/Factory.WorkflowTests/SurvivingToolTests.cs) | Expected result |
| --- | --- |
| Kill the controller, let the CLI exit and keep its writer alive | `WaitingForTool` survives another interruption. No retry, verification request or outcome appears while the writer is active. |
| Let the writer commit while two monitors compete | One interrupted outcome, one pinned SHA, a passing independent check and no second coding attempt. |
| Move the original deadline into the past | Recovery stops the verified writer. With no commit, Workflow schedules a retry subject to the usual checks. |
| Change the recorded tool creation time by one tick | The tool stays alive. The task waits for review. No automatic retry or checkout reuse follows. |

Only the explicit `RunToolAsync` fixture starts a child. It runs one fixed copy of the test executable in writer mode. See [process evidence](docs/run-history.md#surviving-tool-evidence) for the limits of this check. Live agents and untrusted workspaces remain out of scope.

## Check an interrupted push

Build the solution and run these tests on Windows or Linux with the [migration prerequisites](#check-migration-ownership). The [Docker rehearsal](#run-the-linux-rehearsal-in-docker) includes the same tests.

```powershell
dotnet build Factory.slnx
dotnet test tests/Factory.WorkflowTests --no-build --filter FullyQualifiedName~FixtureRemoteTests
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter FullyQualifiedName~Push_
```

Look for ten Workflow cases in the filtered PostgreSQL run. Other assemblies can report no matches. The [stand-in](tests/Factory.ClaudeStandIn/Program.cs) commits and pushes in-process to a temporary bare repository. No external remote, provider, credentials or PR service is involved.

In the [restart tests](tests/Factory.WorkflowTests/InterruptedPushTests.cs), the controller dies with no recorded outcome. Suppose the task starts at A and the agent creates a marked child B.

| Remote task branch at recovery | Factory response |
| --- | --- |
| Points to B | Record `AtCandidate` and verify B once, even if the local tracking ref still says A. |
| Still at A, or absent both times | Record `Unconfirmed` and verify B locally. Leave the remote alone. |
| Another commit, or an existing branch disappeared | Record `Unexpected` and pause for review. |
| Remote unreadable or candidate identity uncertain | Record `Unknown` and pause for review. |

If there is no new commit and the remote is unchanged, retain edits for retry evaluation. See [push evidence](docs/run-history.md#interrupted-push-evidence) for the distinction between publication and verification.

## Check draft PR recovery

Use the [migration prerequisites](#check-migration-ownership) on Windows or Linux, or run the [full Docker rehearsal](#run-the-linux-rehearsal-in-docker). No hosting account, network access to a PR service or provider credentials are needed.

```powershell
dotnet build Factory.slnx
dotnet test tests/Factory.WorkflowTests --no-build --filter FullyQualifiedName~DraftLookupTests
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter FullyQualifiedName~Draft_
```

Look for two offline cases and eight Workflow cases in the filtered PostgreSQL run, which includes those two. Other assemblies can report no matches. The [tests](tests/Factory.WorkflowTests/InterruptedDraftTests.cs) use a bare Git repository and a task-specific PR response file outside the worktree.

| Observation after interruption | Expected response |
| --- | --- |
| One open draft for this repository, task branch, base and candidate SHA | Save its number and verify that SHA once. Two recovery monitors leave the service file untouched. |
| Git has B and the first draft query returns an empty list | Verify B with draft state `Unconfirmed`. Recovery creates nothing. |
| More than one match, wrong identity, stale SHA or a known draft disappears | Pause for review. A conflict detected before launch prevents the writer from starting. |
| The query response is unreadable | Record `Unknown` and pause for review. |

In the repair scenario, the first candidate fails the exact output check. The next attempt pushes a fix to the same draft #73. Both verdicts remain available under their own SHAs. See [draft evidence](docs/run-history.md#draft-pr-evidence).

## Check a completed writer

Run the [four cases](tests/Factory.WorkflowTests/CompletedCandidateTests.cs) with the [disposable PostgreSQL setup](#check-event-delivery), Git and the .NET SDK. The local stand-in uses the same candidate prompt as Step 9b. A fixture file named `report-success` tells it to emit a complete success record and exit zero. No provider login or network repository is involved.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter 'FullyQualifiedName~Completed_writer_'
```

| What the writer leaves behind | What the factory does |
| --- | --- |
| B prints `ready` followed by a newline | Wait for the independent check. `OutputMismatch` triggers retry evaluation. The second writer receives the public output requirement. C prints exactly `ready` and passes after a controller restart. |
| B is correct, then the branch moves to a broken C before event delivery | Verify B. Leave C untouched and unverified. |
| Only uncommitted changes | Preserve the edits and evaluate a retry. Lowering the limit to one prevents a second attempt. |
| A commit marked for a different attempt | Keep the completed outcome and pause for review. |

See [how the factory records the two verdicts](docs/run-history.md#completed-writer-evidence).

## Check repair feedback

Run these six cases with the [disposable PostgreSQL setup](#check-event-delivery), Git and the .NET SDK.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter 'FullyQualifiedName~Repair_feedback_|FullyQualifiedName~Completed_writer_requires_|FullyQualifiedName~Draft_failed_candidate_'
```

The [tests](tests/Factory.WorkflowTests/CompletedCandidateTests.cs) keep the original defect marker in place for both attempts. A fresh controller can reconstruct the second prompt from the failed report. The stand-in compares the supplied SHA with its checkout before editing. The tests check the complete arguments saved in `request.json`.

| First commit | Public instruction after the failed SHA | Expected repair |
| --- | --- | --- |
| Extra newline | Output mismatch. Print exactly ready without a trailing newline. | Replace `WriteLine` with `Write`. |
| `Message.cs` left untracked | Compilation failed. Check that Program.cs and Message.cs build together. | Include both files in the new commit. |

The [draft case](tests/Factory.WorkflowTests/InterruptedDraftTests.cs) keeps PR #73 through the repair. Three other cases change the branch tip, alter the evidence file or supply an unexpected diagnostic after retry registration. Each leaves a single recovery question and no second CLI run. See [the launch checks](docs/architecture.md#step-9j-repair-feedback) and [the evidence trail](docs/run-history.md#repair-feedback).

## Check automatic repair

Run the [six offline cases](tests/Factory.WorkflowTests/AutomaticRepairTests.cs) with the [disposable PostgreSQL setup](#check-event-delivery), Git and the .NET SDK.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter 'FullyQualifiedName~Automatic_repair_'
```

The test prepares a failed commit B, then starts two controller hosts against the same pending retry. PostgreSQL holds both polls until they compete for the same task. The controllers register one attempt, start one writer and independently verify C, the direct child of B. A second ready task stays untouched.

The harness supplies `Factory__CliRepairTaskId` for the selected task, enables `Factory__EnableCliRehearsalRecovery` and disables `Factory__EnableMockExecution`. Only the test host ships the stand-in. Keep the pure mock on a separate disposable database because its worker consumes pending work across all tasks.

The other cases cover a lost registration reply, a launch without a saved PID, a reduced limit before or after registration and requests outside the repair scope. See the [control flow](docs/architecture.md#step-9k-automatic-offline-repair) and [evidence](docs/run-history.md#automatic-repair).

## Check provider authorization

Run the [full PostgreSQL rehearsal](#check-event-delivery) on Windows or Linux with Git on PATH. Do not set an API key for this exercise. The mock account probe uses synthetic observations only.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

The [billing tests](tests/Factory.WorkflowTests/ProviderAuthorizationTests.cs) exercise these cases.

| Project and configured credentials | Result |
| --- | --- |
| Subscription only, matching login | Subscription route regardless of credit, overage or auto-reload settings |
| API mode with only the matching API key | API route. Supplying the key authorizes paid use. |
| Subscription and API key both configured | Configuration error in either mode, regardless of which login wins at the provider |
| Missing or mismatched credentials, or a probe response for the wrong provider slot | Configuration question |
| Unknown login, incomplete credential information or unavailable probe | Authorization question |
| Project archived, secondary subscription revoked or attempt limit exceeded | Blocked by current project policy |

**Recheck** retries the safety check on the same pending work. It cannot bypass a conflict or switch a subscription to API-key authentication. **Stop** closes the task. A task paused for conflicting credentials still requires Recheck after the conflict is resolved.

The [CLI launch test](tests/Factory.WorkflowTests/CliAuthorizationTests.cs) introduces a second credential after registration. The first launch creates no process, log directory or CLI row. After the credential conflict is resolved, a valid Recheck lets the same attempt proceed once. See [the audit trail](docs/run-history.md#provider-authorization-evidence). The mock runner never reads real credentials.

## Check the KBD-01 contract

Run from the Git root. The [tests](tests/Factory.WorkflowTests/Kbd01CheckTests.cs) need no database, provider or product checkout.

```powershell
dotnet build Factory.slnx
dotnet test tests/Factory.WorkflowTests --no-build --filter FullyQualifiedName~Kbd01CheckTests --logger "console;verbosity=detailed"
```

Find `Whole_line_response_passes_smoke_but_fails_prefix_then_correct_responses_pass` in the output. The test passes when the [checker](src/Factory.Module.Verification/Features/Kbd01Check.cs) rejects the defective response and accepts the corrected set under the same versions.

| Input | First fixture | Corrected fixture |
| --- | --- | --- |
| `Ghbdtn` | `Привет` passes | `Привет` passes |
| `Hello Ghbdtn` | `Руддщ Привет` fails | `Hello Привет` passes |
| Remaining 24 public examples | Stopped on the prefix failure | All pass |

The [test executable](tests/Factory.WorkflowTests/Kbd01Responses.cs) reads stdin to EOF and returns fixed answers from the [public examples](docs/KBD-01.md). It implements no keyboard mapping. Other tests change just the output bytes or interrupt the process. See the [result interpretation](docs/run-history.md#kbd-01-checker-rehearsal). This exercise publishes no candidate report.

## Check KBD-01 evidence by commit

Run the [two integration tests](tests/Factory.WorkflowTests/Kbd01CandidateTests.cs) with Git and the [disposable PostgreSQL setup](#check-event-delivery).

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter 'FullyQualifiedName~CandidateReviewTests.Kbd01_'
```

The harness commits fixed answers in `responses.json` and moves the task branch before each check. Reading the latest branch tip would reverse both results.

| Recorded commit | Branch tip at check time | Expected evidence |
| --- | --- | --- |
| B, whole-line response | C, corrected | Smoke passes, then `PreservePrefix` fails |
| C, corrected | D, whole-line response again | All 26 pass. D stays unverified |

Each verification process exits before Workflow receives the verdict. The test reopens both [evidence files](docs/run-history.md#kbd-01-evidence-by-commit), checks their digests and verifies that the task points to C. A second test requests an unavailable commit and checks that a different checker cannot reuse that report. The temporary repository, evidence and database are removed after the rehearsal.

## Check pinned verification

Use the [migration prerequisites](#check-migration-ownership) and Git. These cases change registration order or the project's choice after capture.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter 'FullyQualifiedName~Pinned_check_|FullyQualifiedName~CandidateReviewTests.Kbd01_'
```

| At capture | Change before verification | Expected outcome |
| --- | --- | --- |
| KBD-01, explicit capture of B | Register the .NET build last on restart | B fails `PreservePrefix` even though C is on the branch |
| Two-file .NET build, recovered writer | Select KBD-01 for the project | The original commit builds and prints exactly `ready`. One attempt and one verdict |

The [additional cases](tests/Factory.WorkflowTests/PinnedCheckTests.cs) change one recorded version at a time before event delivery, then restore it. Workflow schedules a retry only after both match. An upgrade test verifies that older pending requests without a recorded pair go to `NeedsReview`. See the [evidence fields](docs/run-history.md#pinned-verification).

## Check project verification

Use the [migration prerequisites](#check-migration-ownership) and Git. The [registry](src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) accepts `new ProjectSettings(2, Verification: VerificationProfile.Kbd01PublicV1)` in a test controller with both checks installed. Omitting `Verification` selects `TwoFileDotnetV1`. The API ships only the .NET check.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter 'FullyQualifiedName~Project_verification_|FullyQualifiedName~Verification_profile_upgrade_'
```

The [mixed project test](tests/Factory.WorkflowTests/ProjectVerificationTests.cs) deliberately gives B a working .NET program and an incorrect fixed keyboard response. Both projects capture B. The keyboard project switches to the .NET check before either report exists.

| Candidate | Check recorded at capture | Expected result |
| --- | --- | --- |
| B, first project | Two-file .NET | Passes with exactly `ready` |
| B, keyboard project | KBD-01 | Fails `PreservePrefix` on `Hello Ghbdtn` |
| C, keyboard project after the edit | Two-file .NET | Passes the build and output check. The keyboard defect is still present. |

Two CLI cases cover an edit before reconciliation and a change before registration or launch of a repair. A fourth case upgrades a populated Projects database. See [how to trace the decisions](docs/run-history.md#project-verification).

## Check a project's own commands

A project can be any Git repository. Its settings name the repository, the base branch, an optional setup command and one or more checks. Exit code 0 from every command means passed. Anything else, including a timeout, means failed.

Run the three samples without a database. They need Git, the .NET 10 SDK, Node.js 23.6 or later with npm, and Python as `python` on PATH.

```powershell
dotnet build Factory.slnx
dotnet test tests/Factory.WorkflowTests --no-build --filter "FullyQualifiedName~ProjectCheckTests" --logger "console;verbosity=detailed"
```

The [samples](tests/Factory.WorkflowTests/LanguageSample.cs) implement one rule, price times count, in C#, TypeScript and Python. In each, the working commit passes and a commit that adds instead of multiplying fails. The same [factory code](src/Factory.Module.Verification/Features/ProjectCheck.cs) judges all three.

To use it on your own repository, [set up the database connection](#set-up-a-permanent-database).

Describe the project in a JSON file. The repository is an absolute path or a URL. `setup`, `commandTimeoutMinutes` (30) and `attemptLimit` (3) are optional.

```json
{
  "name": "shop",
  "repository": "D:/work/shop",
  "base": "main",
  "setup": "npm ci",
  "checks": ["npm run lint", "npm test"]
}
```

```powershell
dotnet run --project src/Factory.Api --no-build -- project add shop.json
dotnet run --project src/Factory.Api --no-build -- check <projectId>          # the unchanged base
dotnet run --project src/Factory.Api --no-build -- check <projectId> <commit>
```

`check` prints the commit, the verdict, each command's exit code and the evidence file with its checksum. The output of a failed command goes to stderr.

| Exit code of `check` | Meaning |
| --- | --- |
| 0 | Passed |
| 1 | Failed: a command returned a non-zero code or ran past its limit |
| 2 | The request was wrong, for example an unknown project |
| 3 | No verdict: the repository or commit could not be fetched |

Each check clones the repository into `Factory__DataDirectory` (by default `factory` under your local application data), checks out the exact commit, runs the commands there and removes the copy. Evidence stays in `evidence/`. Commands run through `cmd.exe` on Windows and `/bin/sh` on Linux, so a command that must work in both places should use only syntax both accept. They receive a short list of environment variables, not the controller's connection string.

Limits of this step:

- The commands run **with your user rights**. Register only repositories whose code you trust.
- The standalone command runs the tests in the commit. Use a [task with holdouts](#judge-a-task-with-private-tests) to add checks the author cannot edit in that commit.
- A check run by hand is recorded in its evidence file only, not in the database.
- Changing a project's commands has no command-line route yet. The [registry](src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) supports it.

## Set up a permanent database

The factory keeps projects, tasks and runs in PostgreSQL. [appsettings.json](src/Factory.Api/appsettings.json) holds the connection, for a local server. The `ConnectionStrings__Factory` environment variable overrides it. Anyone who can log in to this database can change the commands the factory runs.

The controller prepares the database itself. Both the server and the commands create it if it is missing and apply any new migration before doing anything else. The login needs the right to create databases, or an empty database that it owns. [How](src/Factory.Api/FactoryDatabase.cs). `dotnet ef` commands do not migrate the configured database.

## Take a task to a verified commit

A task is written text for one project. The factory works through these stages. [How the loop works](docs/architecture.md#step-3-of-the-plan-the-full-loop).

| Stage | What happens |
| --- | --- |
| ToDo | Waits its turn. The factory then runs the project's setup and checks on the unchanged project. If they fail, it asks you and starts no agent |
| InProgress | An agent works in the task's own clone |
| Checks | The project's commands run on the exact commit in a fresh clone, followed by any approved holdouts attached to this task |
| Done | The commit passed. It is kept, not merged |

[Step 7.5](docs/plan.md#task-merges-and-delivery) will add automatic local merges so dependent tasks inherit accepted work. Step 13 will deliver one external PR per top-level request, with your approval of the exact final commit before merge.

An unfinished run or a failed check goes to the next attempt, in the same clone, with a description of what was wrong. After 3 attempts, the default, the task asks you. One task is worked on at a time.

**Done covers only the checks selected for this task.** By default these are the project's own commands. Attach [private tests](#judge-a-task-with-private-tests) to cover cases outside the commit. Review by another model comes in Step 7.

**This calls a paid model and lets it run any command with your user rights**, as [below](#give-an-agent-a-task). The API has no login and answers only this computer.

Start the controller. It creates its database on first start. See [the database](#set-up-a-permanent-database). A current controller [delivers each event to every handler](#check-event-delivery), even if an older controller acknowledged it first.

```powershell
dotnet build Factory.slnx
dotnet src/Factory.Api/bin/Debug/net10.0/Factory.Api.dll --urls http://127.0.0.1:5080
```

In another window, register a project and give it a task. The project needs a repository whose checks already pass, so a new project starts from a few build files that you commit yourself.

```powershell
$api = 'http://127.0.0.1:5080'
# Send UTF-8 bytes. Windows PowerShell would otherwise damage any text that is not Latin.
function Send-Factory($path, $body) {
    Invoke-RestMethod -Method Post -Uri "$api/$path" -ContentType 'application/json' `
        -Body ([Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json)))
}
$project = Send-Factory projects @{
    name = 'shop'; repository = 'D:/work/shop'; base = 'main'
    setup = 'npm ci'; checks = @('npm test')
}
$task = Send-Factory tasks @{
    projectId = $project.projectId
    text = [IO.File]::ReadAllText((Resolve-Path task.txt))
}
Invoke-RestMethod "$api/tasks/$($task.taskId)"
```

The settings are the [same keys](#check-a-projects-own-commands) as for `project add`. A misspelled key is refused.

| Request | Use |
| --- | --- |
| `GET /tasks` | All tasks with their stage and state |
| `GET /tasks/{taskId}` | Stage, open question, and each attempt's state, problems, commit, verdict, cost and evidence |
| `POST /tasks/{taskId}/answers` with `{ "questionId": "…", "answer": "Retry" }` or `"Stop"` | Answer the open question |
| `POST /tasks/{taskId}/cancel` with `{}` | Stop the task and its agent |

Every POST must be `application/json`. When a task is Done, `commitSha` is on `branch` in `candidateRepository`. Read it with `git -C <candidateRepository> log -p <baseSha>..<commitSha>`.

Restarting the controller loses nothing: tasks carry on, and a running agent keeps running. A restart during a clone or setup costs that attempt.

Test the loop without a model or cost. The [stand-in](tests/Factory.ClaudeStandIn/ScriptedAgent.cs) plays the agent.

```powershell
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter "FullyQualifiedName~FactoryTaskTests"
```

## Let an agent draft the commands

Register a new project with its repository only, then give it a `Setup` task. An agent finds the commands, the factory runs them on the unchanged project, and you approve them. [How setup works](docs/architecture.md#step-4-of-the-plan-the-setup-agent). This calls a paid model, as above.

```powershell
$project = Send-Factory projects @{ name = 'shop'; repository = 'D:/work/shop'; base = 'main' }
$task = Send-Factory tasks @{ projectId = $project.projectId; kind = 'Setup' }   # text = notes for the agent, optional
$details = Invoke-RestMethod "$api/tasks/$($task.taskId)"
$details.question.prompt    # once stage is HumanReview: each command, whether it passed and what it printed
Send-Factory "tasks/$($task.taskId)/answers" @{ questionId = $details.question.questionId; answer = 'Approve' }
```

If every command passes, the question is `Approval`. If the project fails one, it is `Failing`, nothing is saved and no coding task is accepted until you decide.

| Question | Answer | What happens |
| --- | --- | --- |
| `Approval` | `Approve` | The commands become a new settings version. Coding tasks are accepted from now on |
| `Failing` | `Retry` | After you have fixed the repository. The factory runs the same commands on the latest base, without an agent |
| `Failing` | `DropFailing` | Saves only the commands that passed. Offered when at least one did |
| Both | `Reject` with `comment` | The agent drafts again with your comment |
| Both | `Stop` | Nothing is saved |

Read the output under each passing check before approving. A command that runs no tests also passes. If no command can be a check, the question offers `Retry` with a comment, or `Stop`.

The same stand-in tests cover this: the filter above includes them.

## Judge a task with private tests

Use the [local API and Send-Factory helper](#take-a-task-to-a-verified-commit) with a registered project. A separate agent drafts tests from the same public request that the coding agent will receive. Both agents can incur charges. Use only trusted projects on this machine.

```powershell
$draft = Send-Factory tasks @{
    projectId = $project.projectId
    kind = 'Holdout'
    text = [IO.File]::ReadAllText((Resolve-Path task.txt))
}
$details = Invoke-RestMethod "$api/tasks/$($draft.taskId)"  # repeat until HumanReview
$details.question.prompt
```

Open the local JSON file named in the question. Review every command and script, including what it can access and whether it really checks the quoted requirement. **Approved scripts run with your user rights.** Nothing in this draft runs before approval. Answer `Reject` with a `comment` to ask the drafter for a replacement, or `Stop` to discard it.

```powershell
Send-Factory "tasks/$($draft.taskId)/answers" @{ questionId = $details.question.questionId; answer = 'Approve' }
$task = Send-Factory tasks @{ projectId = $project.projectId; holdoutTaskId = $draft.taskId }
Invoke-RestMethod "$api/tasks/$($task.taskId)"
```

The coding task inherits the exact public request. A holdout failure sends the author the failed requirement and commit SHA. The private command, script, inputs and output stay out of repair messages and verification evidence. A missing or changed file blocks verification. Restore the original bytes and answer `Retry` to recheck the same commit without another coding run.

The [implementation](docs/architecture.md#step-5-of-the-plan-holdout-tests) separates the two agents' work. A local agent with your account can still read other files or reach the local API. OS isolation is planned for Step 12.

Run the stand-in proof after building the solution. A hardcoded implementation passes the visible examples, fails a private case and gets repaired.

```powershell
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter "FullyQualifiedName~Holdout"
```

### Replay KBD-01

On Windows with a Debug build, Python 3.11+, Git, PowerShell 7.4+ and the [disposable PostgreSQL prerequisites](#check-migration-ownership), run from the repository root.

```powershell
pwsh -NoProfile -File ./scripts/Invoke-Kbd01.ps1
```

The default replays the [saved Python answer](docs/KBD-01-Python.md) from `../KBD-01-Python/candidate`. Use `-Candidate` for another checkout containing that commit. The stand-in returns a synthetic test with a freshly generated input, the harness approves that fixture and the stand-in commits the saved files on an empty package. The disposable database and clones are removed. The printed JSON report path retains the verdict, commit, attempts, elapsed seconds and cost. Replay costs zero.

For a **paid live run** with the owner's go-ahead, start the controller as above and add `-Live` to the command. That mode needs no recording. It asks for approval of the fresh draft before starting the coding agent. It keeps the source and candidates and excludes approval time from the report. Use `-Port` if the controller is not on 5080.

## Give an agent a task

One run without checks or repair, from the command line.

The factory clones the project for the task, runs its setup command and starts the agent. The agent works and commits in that clone. The factory follows it, stops it at the time limit, checks that nothing was left uncommitted and keeps the commit. [How a run works](docs/architecture.md#step-2-of-the-plan-a-real-agent).

The only agent so far is Claude Code, expected at `~/.local/bin/claude` (`claude.exe` on Windows) and signed in. Set `Factory__ClaudeCodeExecutable` if it is elsewhere.

**This calls a paid model and lets it run any command with your user rights.** It can read your files and use your saved Git access. The agent does not load your user settings, hooks or MCP servers. **It does load your personal `~/.claude/CLAUDE.md`** when the run folder is under your home folder, and Claude Code still offers it tools such as `SendMessage` and `RemoteTrigger`. Give it only repositories and tasks you trust.

Register the project as [above](#check-a-projects-own-commands), with three more optional keys:

```json
{
  "name": "shop",
  "repository": "D:/work/shop",
  "base": "main",
  "checks": ["npm test"],
  "agent": "claude-code",
  "model": "haiku",
  "agentTimeLimitMinutes": 5
}
```

The agent's time limit defaults to 30 minutes and the model to the agent's own default. Write the task in a text file.

```powershell
$factory = 'src/Factory.Api/bin/Debug/net10.0/Factory.Api.dll'
dotnet $factory project add shop.json
dotnet $factory run <projectId> task.txt
```

`run` prints the run ID, then what the agent does, then a JSON report.

| Command | Use |
| --- | --- |
| `stop <runId>` | Stop the agent and everything it started, from any terminal |
| `follow <runId>` | Watch a run again, for example after closing the first terminal |

Closing or restarting the controller does not stop the agent. **On Windows, start it as above or as `dotnet Factory.Api.dll`, not with `dotnet run`**: that puts the controller in a job that ends every process it started. The factory warns when it finds itself in such a job. A running server follows every unfinished run, and so does `follow`. A time limit that passed while neither was running is enforced when one of them returns.

| State | Meaning |
| --- | --- |
| Finished | A new commit on the task's branch, and nothing left uncommitted, untracked or stashed |
| Unfinished | The agent ended well, but the work is not all committed. `problems` names what is left |
| Failed | The clone or setup failed, or the agent reported an error or crashed |
| TimedOut, Stopped | The factory ended the agent |
| Lost | The controller stopped before the agent was recorded as started |

The exit code of `run` and `follow` is 0 for Finished, 1 for the other endings, 2 for a wrong request and 3 for Lost.

**Finished does not mean correct.** Nothing has run the project's checks yet. The commit is in `candidateRepository`, so read it with `git -C <candidateRepository> show <commitSha>`. The factory never writes to the source repository. An agent allowed any command still could.

Each run keeps its clone, the task, the agent's raw output and `setup.log` under `runs/<runId>` in `Factory__DataDirectory`. Nothing removes them yet.

Test all of this without a model or cost. A [stand-in](tests/Factory.ClaudeStandIn/ScriptedAgent.cs) behaves as Claude Code does:

```powershell
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter "FullyQualifiedName~AgentRunTests"
```

## Check launch environment

The owner chooses which account to use. Switching from one subscription login to another requires no factory approval or Recheck. The factory stores no account ID. The project still selects subscription or API-key authentication. Configuring both remains an error.

```powershell
dotnet test tests/Factory.WorkflowTests --no-build --filter FullyQualifiedName~LaunchEnvironmentTests
```

[These tests](tests/Factory.WorkflowTests/LaunchEnvironmentTests.cs) check both synthetic billing methods. Linux passes only `FACTORY_MOCK_ROUTE`. Windows adds `SystemRoot`. The [full PostgreSQL rehearsal](#check-event-delivery) also checks the route reported by the child process. No real login or key is needed.

## Inspect Claude Code login

This optional diagnostic uses `%USERPROFILE%\.local\bin\claude.exe` on Windows and `$HOME/.local/bin/claude` on Linux. Run it only with a trusted local installation and user profile. It checks the default profile even if the parent shell selects a different one. No database or project is needed.

```powershell
dotnet build Factory.slnx
dotnet run --project src/Factory.Api --no-build --no-launch-profile -- preflight claude
$LASTEXITCODE
```

Example for a Claude account login

```json
{"ProfileLogin":"ClaudeAi","Finding":"ProfileObserved"}
```

**Exit 0** means the diagnostic observed a supported profile login. Exit 1 means a conflict, override or inconclusive login. Exit 2 means invalid preflight arguments. This command never launches a task or grants a future attempt permission.

**Subscription runs may cost money.** The owner controls [usage credits and auto-reload](https://support.claude.com/en/articles/12429409-manage-usage-credits-for-paid-claude-plans) at the provider. The factory neither changes those settings nor asks for evidence that they are disabled. The quota policy applies when the provider actually reports exhaustion.

| Finding | What the factory learned |
| --- | --- |
| `ProfileObserved` | The default profile reports a Claude account or API key. The project's billing mode determines the required credential method. |
| `ConflictingCredentials` or `EnvironmentOverride` | The factory detected competing login methods or a parent environment that could change the effective login. |
| `SignedOut`, `Expired` or `UnsupportedLogin` | No supported current login was established. |
| `Unavailable` or `InvalidStatus` | Check the installation and CLI version. A timeout, missing executable or inconsistent response gives no permission. |

The [preflight](src/Factory.Module.Execution/Features/Cli/ClaudePreflight.cs) runs only `--setting-sources user auth status --json` in a temporary directory. It suppresses optional traffic, but does not enforce network isolation. The factory discards raw output. Keep provider diagnostics private. The [six offline tests](tests/Factory.WorkflowTests/ClaudePreflightTests.cs) need no Claude installation. See [how the evidence is interpreted](docs/architecture.md#step-9d-claude-code-preflight).

## Try the first experiment

From the repository root with Node.js 22.13 or newer, run the following. The demo uses two fixed candidates and makes no model calls.

```sh
node --test .example/factory.test.mjs review/review.test.mjs
node .example/target/public.test.mjs
node .example/factory.mjs demo
```

Both versions pass the public tests. Why does only one pass acceptance? Open the printed HTML path and select each candidate hash to compare the reports. Look at the requirement and test suite identifiers, then the results and release decision.

Generated reports stay under `.example/runs/` and are ignored by Git. The example is suitable for the supplied teaching fixtures. It provides no production isolation for untrusted code.
