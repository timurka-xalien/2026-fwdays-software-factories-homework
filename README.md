# AI software factory

We are building a C# factory that can delegate a change, check the result independently and pause for a human decision. The first milestone is a reproducible change to a small product. The long-term goal is a tool we can trust with personal and professional projects.

**Step 9i · verifying a completed writer.** The offline CLI reports success twice. The [independent checker](#check-a-completed-writer) rejects the first commit for one extra newline and passes the repair. Both attempts remain recorded as completed.

- [Implementation handoff](docs/handoff.md) gives the next session a starting point, the proposed sequence and the reasons behind key decisions.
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

Expect twenty-seven passing cases offline with Git on PATH. Four check module visibility, five check persistence, two check messaging, one checks project input and one checks that an omitted answer cannot grant permission. Two check Git workspace reuse and commit IDs. Six exercise the Claude Code preflight using synthetic inputs. Two check the stand-in's environment for each billing method. One checks the surviving writer in a Windows job or Linux session after the CLI exits. One pushes to a disposable bare Git repository and checks the destination. Two check draft identity and a draft disappearing after the launch check. Each visibility test checks that it selected the module's internal context. Seventy-one [database tests](#check-event-delivery) are skipped outside the PostgreSQL rehearsal.

To reproduce the control failure, change [StartAttemptHandler](src/Factory.Module.Execution/Features/StartAttempt/StartAttemptHandler.cs) from `internal` to `public` and rerun **both** commands. The build succeeds and the Execution case reports `Factory.Module.Execution.Features.StartAttempt.StartAttemptHandler is public`. Restore `internal` and rerun both commands. Using `--no-build` alone after editing would test stale binaries.

The rule checks [compiled visibility](docs/architecture.md#agreed-contract-ownership). A test host timeout or zero discovered tests gives the factory no evidence about the change.

## Check migration ownership

The [five offline cases](tests/Factory.ArchitectureTests/MigrationOwnershipTests.cs) inspect the EF models and generated SQL. Each module must map the shared tables even though its migrations exclude them. Removing `MapSharedTablesForModule()` from [Execution](src/Factory.Module.Execution/Persistence/ExecutionDbContext.cs) should fail its case after a rebuild.

For the [Linux Docker check](#run-the-linux-rehearsal-in-docker), the image includes all prerequisites. To exercise migrations directly on Windows or Linux, use PowerShell 7.4+, `dotnet-ef` 10 and the PostgreSQL utilities `initdb`, `pg_ctl`, `createdb` and `psql` on PATH. Run from the repository root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1
```

The [rehearsal](tests/Test-Migrations.ps1) starts a separate password-protected PostgreSQL instance on loopback with temporary data and a random port. It checks the table list after each update, then stops the instance and removes its files. Each context creates its own `migration_history`. Projects adds `projects` and `configuration_versions`. Execution adds `attempts` and `cli_runs`. Workflow adds `tasks`, `questions`, `human_decisions`, `continuations` and `authorization_checks`. Verification adds `reports`. Infrastructure adds `inbox`, `outbox` and `event_log`.

On the first update EF can log a failed lookup of the missing history table before creating it. Check the script exit code and final eighteen tables. The API reads `ConnectionStrings__Factory` when configured and never migrates on startup. Keep connection settings outside Git.

For future migrations use the owning project with `--startup-project src/Factory.Api`, `--context <Name>DbContext` and `--output-dir Persistence/Migrations`. Change the generated migration class to `internal` before rerunning the visibility checks.

## Check event delivery

Use the [migration rehearsal prerequisites](#check-migration-ownership). The switch runs the solution tests against a temporary PostgreSQL cluster. Each database scenario gets a clone of the migrated database.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

Expect nine architecture, eight messaging, six Projects and seventy-five Workflow tests to pass with no skips. The older `-IncludeMessaging` switch remains an alias. [DeliveryTests](tests/Factory.MessagingTests/DeliveryTests.cs) uses a [test module](tests/Factory.MessagingTests/TestModule.cs) to simulate an attempt producing a candidate for verification.

| Interruption or duplicate | Check after recovery |
| --- | --- |
| EventLog constraint fails at commit | The attempt remains incomplete and both event tables stay empty. A retry writes matching records. |
| Handler fails to save a follow-up | That handler loses its receipt, effect and event together. The other handler's receipt survives. |
| Both handlers commit but Outbox acknowledgement fails | A fresh dispatcher sees two receipts and leaves one verification request and one history entry. |
| Two simultaneous deliveries, then a different message about the same attempt | Each handler runs once per message. The fixture's business constraint allows only one automatic request per attempt. |
| Fifty events with an unknown version precede a supported event | The unsupported messages remain pending. The next page still runs. |
| An update, deletion or truncation targets the EventLog | PostgreSQL rejects the statement. |

With `ConnectionStrings__Factory` set, the API [worker](src/Factory.Api/OutboxWorker.cs) polls immediately and waits two seconds between scans. With no connection configured the health endpoint runs alone. Workflow subscribes to Execution's `AttemptReported` event. See [delivery behavior](docs/architecture.md#step-4-delivery-behavior) for the limits of these checks.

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

The build downloads the SDK, PostgreSQL and .NET dependencies. The [build context](tests/Linux.Dockerfile.dockerignore) includes the solution, SDK policy, factory sources and tests. The test process runs as the image's unprivileged user. No database, credentials, bind mount or exposed port is required on the host. The container runs migrations and the full suite with a disposable PostgreSQL cluster. Use `--init` so orphaned fixture processes can be reaped after the controller dies.

This exercises a controller process restart inside a running Linux container. Replacing the whole container also replaces its PID namespace. Recovery pauses on a changed or unreadable scope. The [deployment plan](docs/memory.md#agreed-controller-deployment-plan) uses the existing PostgreSQL server through `ConnectionStrings__Factory` and external named volumes for workspaces, execution logs and verification evidence. The disposable cluster belongs only to the test suite.

## Check CLI recovery

Use the [Linux container](#run-the-linux-rehearsal-in-docker) or run directly with Git and the [migration prerequisites](#check-migration-ownership). Start in the Git root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

Look for [CliRehearsalTests](tests/Factory.WorkflowTests/CliRehearsalTests.cs). The test project deploys [Factory.ClaudeStandIn](tests/Factory.ClaudeStandIn/Program.cs) beside the test host. The adapter can launch only this fixed file. It has no provider account, network task, agent tools or real repository. The test starts the API with automatic mock execution disabled and enables `Factory__EnableCliRehearsalRecovery` on restart. The switch is off by default. It enables a startup scan of unfinished runs and a polling worker for recovered verification requests. Neither worker can launch a coding agent.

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
| B prints `ready` followed by a newline | Wait for the independent check. Only `OutputMismatch` triggers retry evaluation. The harness selects the repair for C, which prints exactly `ready` and passes after a controller restart. |
| B is correct, then the branch moves to a broken C before event delivery | Verify B. Leave C untouched and unverified. |
| Only uncommitted changes | Preserve the edits and evaluate a retry. Lowering the limit to one prevents a second attempt. |
| A commit marked for a different attempt | Keep the completed outcome and pause for review. |

See [how the factory records the two verdicts](docs/run-history.md#completed-writer-evidence). The fixture scripts the correction. It does not yet teach the next agent what failed.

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
