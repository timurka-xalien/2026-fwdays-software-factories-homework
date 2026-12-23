# AI software factory

We are building a C# factory that can delegate a change, check the result independently and pause for a human decision. The first milestone is a reproducible change to a small product. The long-term goal is a tool we can trust with personal and professional projects.

**Step 8 · independent verification.** The [synthetic rehearsal](#check-independent-verification) shows how a working local build can hide an incomplete commit. Workflow pins a SHA, Verification checks it in a fresh worktree and Workflow acts on the evidence. No live agent runs.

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

The solution lists six production projects and four test projects. Inspect the direct production references with PowerShell.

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

Expect fifteen passing cases offline with Git on PATH. Four check module visibility, five check persistence, two check messaging, one checks project input and one checks that an omitted answer cannot grant permission. The other two check Git workspace reuse and commit IDs. Each visibility test checks that it selected the module's internal context. Thirty-one [database tests](#check-event-delivery) are skipped outside the PostgreSQL rehearsal.

To reproduce the control failure, change [StartAttemptHandler](src/Factory.Module.Execution/Features/StartAttempt/StartAttemptHandler.cs) from `internal` to `public` and rerun **both** commands. The build succeeds and the Execution case reports `Factory.Module.Execution.Features.StartAttempt.StartAttemptHandler is public`. Restore `internal` and rerun both commands. Using `--no-build` alone after editing would test stale binaries.

The rule checks [compiled visibility](docs/architecture.md#agreed-contract-ownership). A test host timeout or zero discovered tests gives the factory no evidence about the change.

## Check migration ownership

The [five offline cases](tests/Factory.ArchitectureTests/MigrationOwnershipTests.cs) inspect the EF models and generated SQL. Each module must map the shared tables even though its migrations exclude them. Removing `MapSharedTablesForModule()` from [Execution](src/Factory.Module.Execution/Persistence/ExecutionDbContext.cs) should fail its case after a rebuild.

To exercise actual migrations on Windows, use PowerShell 7.4+, `dotnet-ef` 10 and the PostgreSQL utilities `initdb`, `pg_ctl`, `createdb` and `psql` on PATH. Run from the repository root.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1
```

The [rehearsal](tests/Test-Migrations.ps1) starts a separate password-protected PostgreSQL instance on loopback with temporary data and a random port. It checks the table list after each update, then stops the instance and removes its files. Each context creates its own `migration_history`. Projects adds `projects` and `configuration_versions`. Execution adds `attempts`. Workflow adds `tasks`, `questions`, `human_decisions` and `continuations`. Verification adds `reports`. Infrastructure adds `inbox`, `outbox` and `event_log`.

On the first update EF can log a failed lookup of the missing history table before creating it. Check the script exit code and final sixteen tables. The API reads `ConnectionStrings__Factory` when configured and never migrates on startup. Keep connection settings outside Git.

For future migrations use the owning project with `--startup-project src/Factory.Api`, `--context <Name>DbContext` and `--output-dir Persistence/Migrations`. Change the generated migration class to `internal` before rerunning the visibility checks.

## Check event delivery

Use the [migration rehearsal prerequisites](#check-migration-ownership). The switch runs the solution tests against a temporary PostgreSQL cluster. Each database scenario gets a clone of the migrated database.

```powershell
dotnet build Factory.slnx
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
```

Expect nine architecture, eight messaging, six Projects and twenty-three Workflow tests to pass with no skips. The older `-IncludeMessaging` switch remains an alias. [DeliveryTests](tests/Factory.MessagingTests/DeliveryTests.cs) uses a [test module](tests/Factory.MessagingTests/TestModule.cs) to simulate an attempt producing a candidate for verification.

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

[CandidateReviewTests](tests/Factory.WorkflowTests/CandidateReviewTests.cs) uses a temporary repository with no remote. The test drives explicit in-process calls and supplies synthetic commits in place of an agent. The API does not automatically build repositories.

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

## Try the first experiment

From the repository root with Node.js 22.13 or newer, run the following. The demo uses two fixed candidates and makes no model calls.

```sh
node --test .example/factory.test.mjs review/review.test.mjs
node .example/target/public.test.mjs
node .example/factory.mjs demo
```

Both versions pass the public tests. Why does only one pass acceptance? Open the printed HTML path and select each candidate hash to compare the reports. Look at the requirement and test suite identifiers, then the results and release decision.

Generated reports stay under `.example/runs/` and are ignored by Git. The example is suitable for the supplied teaching fixtures. It provides no production isolation for untrusted code.
