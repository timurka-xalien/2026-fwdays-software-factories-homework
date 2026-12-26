# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

@AGENTS.md

## What this is

A C#/.NET 10 controller that runs coding agents as a factory. It takes a task, launches an agent CLI in its own Git worktree, pins the resulting commit SHA, has that exact commit checked independently, and pauses when a decision belongs to the owner. It must work for projects in any technology and of any size. The keyboard converter in `docs/KBD-01.md` is the etalon: the factory builds it again after a change to show that it still works.

A task sent over HTTP goes through agent runs, project checks and repair ([README](README.md#take-a-task-to-a-verified-commit)). A [setup task](README.md#let-an-agent-draft-the-commands) drafts a new project's commands for the owner's approval. `run` on the command line starts one run without them. Claude ran live in Step 2, in a Step 4 setup task and in the Step 3 [C#](docs/KBD-01-CSharp.md) and [Python](docs/KBD-01-Python.md) proofs. Keep handler IDs stable. A new event handler needs a migration that adds its [route](docs/architecture.md#step-4-delivery-behavior). Automated tests use the stand-in from `tests/Factory.ClaudeStandIn`, as does the older `CliRehearsal`. The factory core is agent-agnostic. What differs between agents stays in its own folder under `Features/Agents` behind `ICodingAgent`, because Codex support comes later. The remaining steps, their order and the open decisions are in [docs/plan.md](docs/plan.md). The owner wants the whole factory finished before the homework, and unlikely failures left for later.

## Working with the owner

The owner is building this to understand AI factories in depth and wants every step explained.

1. Before coding a step, explain in plain words what the factory will be able to do afterwards, which course principle it applies, and what could go wrong without it. `docs/course.md` links the theory.
2. Ask the one decision the step needs. Give a concrete example and say what each option leads to.
3. After coding, show what ran, how to reproduce it, and what it does not prove. Then update `docs/memory.md`, `docs/handoff.md` and `docs/plan.md`.

Never write the KBD-01 converter, not even as a test fixture. The factory's agent has to produce it. Tests use fixed answers (`Kbd01Responses`).

A live model call, a push to a hosted remote and a pull request each need the owner's go-ahead at that moment. Approval of a plan or an earlier step does not cover them.

## Commands

Run from this folder so that `global.json` selects the .NET 10 SDK. After an edit, build first: `--no-build` tests whatever was compiled last.

```powershell
dotnet build Factory.slnx
dotnet test Factory.slnx --no-build        # 52 pass and 133 are skipped without a database

# One class or test
dotnet test tests/Factory.WorkflowTests --no-build --filter "FullyQualifiedName~Kbd01CheckTests"

# All 185 tests against a throwaway PostgreSQL that the script creates and removes
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -IncludeTests
pwsh -NoProfile -File ./tests/Test-Migrations.ps1 -TestFilter "FullyQualifiedName~Automatic_repair_"

# Controller. GET /health returns Healthy. With a connection string configured, the server and every command first create and migrate that database, and the workers start. appsettings.json holds the owner's local one, so a test must pass its own.
dotnet run --project src/Factory.Api --no-build --urls http://127.0.0.1:5080

# New migration. Then change the generated class to internal.
dotnet ef migrations add <Name> --project src/Factory.Module.<Module> --startup-project src/Factory.Api --context <Module>DbContext --output-dir Persistence/Migrations
```

The project check tests also need Node.js 23.6 or later with npm, and Python as `python`.

The database script needs Git, `dotnet-ef` 10, the PostgreSQL command-line tools and PowerShell 7.4+ on PATH. If `pwsh` is missing, `dotnet tool install --global PowerShell` provides it.

The database suite is slow because `CliRehearsalTests` holds 50 of its 133 tests and runs them one after another. To finish sooner, start two or three runs with different filters at the same time. Each run creates its own PostgreSQL.

Changes to `ProjectCommand`, `WindowsAgent`, `WindowsJob`, `LinuxAgent`, `LinuxSession`, `LinuxSpawn` or `Features/Agents/Processes` also need the Docker run described in `README.md`. Do not run the Windows and Docker suites at the same time. Together they exhausted memory once.

## How a task moves through the code

**Real tasks** (`workflow.agent_tasks`, `Features/Tasks` in Workflow): `TaskAdvance` runs the project's checks on the unchanged project, starts each agent run and checks its commit. `AgentRunEnded` and `CandidateChecked` come back as events and decide the next attempt. All attempts of a task share one clone under `tasks/<taskId>` in the data directory. There is no hand-written checker per project.

A setup task takes the same stages. Its result is a committed `factory-setup.json`, the factory runs those commands on the unchanged base, and only the owner's `Approve` saves them as a settings version. A failing command blocks setup until the owner fixes the project or answers `DropFailing`.

The list below describes the older rehearsal (`workflow.tasks`, continuations, mock subscriptions, `CliRehearsal`), which the real loop replaces. Do not build new behavior on it.

Workflow references the contracts of the other three modules. Projects, Execution and Verification reference only Infrastructure, so results travel back to Workflow as events.

1. **Projects** stores settings as immutable versions. Every decision records the version it used.
2. **Workflow** is the only module that changes a task's status. An answered question creates a `Continuation`. `ContinuationDispatcher` turns it into an attempt after `ProviderAuthorization` checks the current settings.
3. **Execution** asks for permission once more right before a launch, through `IAttemptLaunchGate`. Execution declares that interface and Workflow implements it. Execution then runs the CLI, follows its output files, compares the Git state with the state before the launch, and publishes `AttemptReported`.
4. **Workflow** pins the commit SHA, settings version, requirements version and checker version in `CaptureCandidate`.
5. **Verification** checks out that SHA in a separate worktree, or in a fresh clone for a project's own commands, runs the matching check, saves the evidence with its checksum and publishes `CandidateChecked`.
6. **Workflow** accepts the verdict only if every ID, SHA and version matches and the evidence is intact. A pass leads to `Verified`, a failure to another attempt, and missing evidence to `NeedsReview`.

`LocalRepository` expects one root folder per project. `owner/` holds the repository checkout. The factory adds `implementation-<task>/`, `attempts/<attempt>/` for logs, `checks/` and `evidence/` next to it.

Agent runs (`Features/Agents/AgentRuns`) are recorded in `execution.agent_runs`, with their files under the data directory. A run with a `TaskId` publishes `AgentRunEnded`.

## Rules that are easy to break

- Change the state and stage its event in the same `SaveChanges`, through `EventWriter.StageForPublication`. Events can arrive twice, so a handler must cope with a repeat.
- Recovery first looks for what already happened: the registration, process, commit, push or draft. It never repeats an external effect. If ownership is unclear, the task asks the owner.
- Take `db.LockAsync` for a short decision and `PostgresSessionLock` for long work. Never keep a database transaction open while Git, a build or a CLI runs.
- A `CheckVersions` label defines what a verdict means. Changed examples or pass/fail rules need a new label.
- An agent's report never changes a status. Neither does an exit code on its own.
- Only `Contracts/` and `<Name>Module` may be public. Every module maps the shared Inbox, Outbox and EventLog tables, but only `InfrastructureDbContext` migrates them. Architecture tests enforce both rules.

Names starting with `Mock` or `Synthetic`, and `*Rehearsal`, mark fixtures or provisional code. One exception: the built-in checkers implement `ISyntheticCheck`, including the KBD-01 one. `ProjectCheck`, which runs a project's own commands, is real code.
