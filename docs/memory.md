# Project memory

**Resume here.** Step 8 is implemented and tested on `homework`. Next is [Step 9](handoff.md#step-9--claude-code-cli), the first CLI adapter. Start offline. The mock settings scope and physical schema names remain provisional.

## Agreed with the owner

- Build a production-quality AI software factory for both professional and personal projects, starting with the Fwdays homework.
- Use C# for the backend. Base the UI on [Factory Control Room](https://github.com/koldovsky/project-factory-dashboard), including its task workspace as a reference for human decisions. Preserve the MIT notice when reusing code.
- Use dim autonomy so an agent can ask a question and a task can wait for its owner.
- Discuss one decision at a time. Explain the options and trade-offs before asking the owner to choose. Record a choice only after confirmation.
- Build together in small steps. Discuss factory principles, patterns and operational decisions in detail. Skip general software development explanations. Keep durable project knowledge here.
- Prefer explicit control flow. Make side effects visible at the call site and encapsulate repeated work in named methods.
- Prefer the simplest design that meets a demonstrated need. Revisit additional mechanisms when a concrete problem justifies them.
- Work in the fork's `homework` branch. Keep the course factory under `.example/`.
- Start with a very small, controlled reference project, then use the factory to implement a small pet project.

## Agreed backend architecture

Use the latest installed stable .NET 10.0 SDK. The repository [global.json](../global.json) allows newer 10.0 feature bands and patches while excluding previews. Each project targets `net10.0`.

Build a C# modular monolith on .NET 10 LTS and ASP.NET Core. Use vertical slices, Clean Architecture dependency rules and domain-driven design selectively. Check module dependencies with architecture tests.

Use one class library per controller module with vertical slices inside it. Name module projects `Factory.Module.<Name>`. Keep public contracts in each module's own `Contracts/` folder. Only contracts and module registration entry points are public. Enforce [contract ownership](architecture.md#agreed-contract-ownership) with architecture tests.

Use one [`Factory.Infrastructure` library](architecture.md#shared-infrastructure) for shared messaging and persistence. It contains no business rules or references to business modules. Domain entities stay independent of it. Modules own their business event contracts.

`Factory.Module.Projects` owns project registration, updates, archival and project-level settings for repositories, agents, execution and verification. The other modules apply these settings within their responsibilities.

Use current project settings at each decision, including retries and resumes. Projects creates an immutable version of the effective configuration on every change, excluding secrets. Task starts, execution attempts and workflow decisions (including denied retries) each reference the version they used. See [configuration history](run-history.md#configuration-history).

`Factory.Module.Workflow` owns the task lifecycle, orchestration, retry decisions and human decisions. A task waiting for input requires a valid decision to resume. Duplicate answers cannot schedule duplicate continuations. Cancelled tasks cannot resume.

The owner chose “Continue this task?” with Continue and Cancel for the first checkpoint. Add quota-specific choices with the mock runner.

`Factory.Module.Execution` runs inside the controller. It launches the coding agent CLI directly through a provider adapter, monitors attempt files and reports outcomes to Workflow. Only Workflow changes task status.

`Factory.Module.Verification` owns independent checks, evidence and verdicts tied to the exact commit SHA and versions of the requirements and checks. Workflow decides how to act on a verdict.

Use direct calls through public module contracts for immediate answers and registering work. Report asynchronous outcomes such as attempt completion, quota exhaustion and verification verdicts through durable events. See [module communication](architecture.md#agreed-module-communication).

Use an [explicit event writer](architecture.md#agreed-explicit-publication). The feature handler selects the event, calls `StageForPublication` to prepare paired Outbox and EventLog entries in its context, then saves. The writer never commits or dispatches. Avoid automatic domain event collection.

Use a PostgreSQL transactional outbox. Commit each event with its state change. A controller `BackgroundService` polls and dispatches events in process without a separate broker. Handlers must tolerate redelivery after a crash. See [delivery and recovery tests](architecture.md#agreed-delivery-mechanism).

Use a transactional Inbox keyed by `(MessageId, HandlerId)` plus business-level duplicate protection. Include `TaskId` and `AttemptId` where applicable so events and handler receipts can be traced to the work they describe.

Keep a separate append-only PostgreSQL `EventLog` with the [standard event envelope](run-history.md#standard-event-envelope). Commit one history entry per published event alongside the state change and Outbox message. Redelivery leaves the original entry unchanged. Current state remains in relational tables.

Use PostgreSQL with EF Core 10 and Npgsql, SignalR for live updates, Serilog and OpenTelemetry for diagnostics, and xUnit for tests. Use ArchUnitNET with xUnit for architecture checks. See [backend architecture](architecture.md) for the reasoning and an example.

Use one PostgreSQL database with a separate schema, internal EF Core `DbContext` and migrations per business module. Each module maps the shared Inbox, Outbox and EventLog tables for atomic writes and excludes them from its migrations. Only `InfrastructureDbContext` owns [shared table migrations](architecture.md#shared-mappings-and-migration-ownership).

## Agreed controller deployment plan

1. Run the controller and dashboard directly on the owner's Windows machine for easy startup and debugging. Connect to the existing PostgreSQL server. The first version must run without Docker.
2. Once the local version works, package and test it using the existing local Docker installation.
3. Once stable, deploy the containerized factory to the owner's existing Docker VPS alongside other applications.

Keep deployment-specific paths and connection details out of the application logic and credentials out of Git. Database hosting for later stages remains open.

## Agreed local execution

Use [direct CLI execution](architecture.md#direct-cli-execution) with per-attempt files outside the implementation worktree. This replaces the earlier plan for a dedicated .NET worker and a custom startup protocol. Defer remote execution and a separate supervisor until a concrete need arises.

Local Windows agents may continue during controller downtime. Accept delayed timeouts without a separate watchdog. Enforce deadlines while online and at startup. Verify PID, OS creation time and executable path before resuming monitoring or stopping an overdue agent. Check for surviving writers and reconcile external effects before retrying. Use `AskHuman` if ownership is uncertain. Revisit the [local restart policy](run-history.md#agreed-local-restart-policy) before unattended VPS deployment.

After reconciliation, [verify a new eligible commit](run-history.md#agreed-recovery-of-candidate-commits) before launching another coding agent. Keep the attempt recorded as interrupted. A pass returns to the normal workflow, a failure or absent candidate triggers retry evaluation, and an inconclusive verdict requires human input.

## Agreed isolation roadmap

Start with logical isolation on native Windows for controlled, synthetic projects. Use separate workspaces, restricted tools and minimal agent environments. Processes running as the same user may still access the same files. Do not claim OS-enforced separation on this basis.

Use separate, restricted Linux users as the primary VPS agent isolation approach for now. Revisit it if testing reveals gaps. The Docker rollout for the controller and dashboard still stands. How a containerized controller requests short-lived processes under host identities is an open deployment detail.

Before VPS deployment, test file and network restrictions under the actual identities, including access to the other hosted applications, Docker socket, private checks, evidence and database. Review shared Git metadata and resource limits separately.

## Agreed storage responsibilities

- PostgreSQL holds structured workflow state, checkpoints, execution history, decisions, metrics and artifact references.
- A protected filesystem outside worktrees holds detailed execution logs and artifacts. Preserve them independently of agent process lifetime for later investigation.
- Git holds versioned project knowledge, source code, public tests and reviewed lessons. Keep private cases and raw traces out of Git.

See [run history](run-history.md) for course evidence and the proposed recovery test. Trace detail, retention, disk quotas and backups remain open.

## Agreed workspace strategy

Use linked Git worktrees from the first version. Keep agent edits separate from the owner's checkout. Worktrees share branch references and, by default, repository configuration. Enforce access to Git metadata, other workspaces and independent checks separately. See [Git worktree sharing rules](https://git-scm.com/docs/git-worktree#_refs).

- Keep one implementation worktree and task branch across attempts, agent changes, pauses and review. Retain failed and cancelled work for inspection. Merged tasks are eligible for cleanup.
- An authorized retry [continues in place](run-history.md#agreed-recovery-of-uncommitted-edits). Preserve staged, unstaged and untracked files for the next agent to inspect. Skip automatic snapshots and checkpoint commits.
- For each candidate commit, create a fresh verification worktree at the exact recorded SHA. Build and test there. Persist the evidence before removing the verification worktree. A verdict applies only to the tested SHA.

The owner chose a factory-owned .NET build and exact output check for the Step 8 synthetic rehearsal. The [missing source experiment](../README.md#check-independent-verification) is separate from the KBD-01 whole-line conversion defect.

## Agreed Git and PR workflow

- Agents use Git directly in their assigned worktree and commit to the assigned task branch. Skip custom Git wrappers for the initial version.
- Use one early draft PR per task. After the first commit, the agent pushes its task branch to the authorized project remote and opens the draft. Later pushes update the same PR. This timing is fixed. Do not add a PR timing setting.
- The draft can contain unverified work. Verify the exact candidate SHA independently. A new commit needs fresh evidence. Opening a draft grants no merge or release authority.
- Keep routine project PRs separate from the [single upstream homework submission](../assignment.md). The instructor's repository is not a target for automatic task PRs.

Proposed recovery test — interrupt the agent after the remote creates the draft but before the controller saves its number. On retry, find the existing PR by repository, head and base, then record its identity without creating a duplicate.

## Agreed agent integration strategy

Use a provider-independent C# runner interface with CLI adapters. Keep provider commands and output parsing in the adapters. This lets us exercise the same workflow and independent checks with different coding agents.

1. Use a deterministic mock runner to test controller behavior without model calls.
2. Integrate Claude Code CLI first and run KBD-01 end to end.
3. Integrate Codex CLI second and repeat KBD-01 under the same acceptance rules to verify that the controller works with either provider.

This order is for implementation. It does not set a permanent provider preference for projects.

Custom agents built on model APIs and local model integrations are out of scope.

## Agreed billing policy

- Both Codex CLI and Claude Code must support subscription and API-key authentication. The default is subscription mode, using only the allowance included with the selected plan.
- Never fall back to API billing, paid overages, purchased credits or automatic purchases in subscription mode. This applies to retries and resumed runs too.
- API mode is an explicit choice through the same CLI adapters. No API budget or paid run has been approved.

Proposed enforcement for the first integration — verify the effective login and provider billing safeguards before starting. If paid usage cannot be ruled out, save the task and pause. Test these cases with the mock runner. No billing controls have been implemented yet.

Provider references for implementation — [Claude usage credits](https://support.claude.com/en/articles/12429409-manage-usage-credits-for-paid-claude-plans) and [Codex credits](https://help.openai.com/en/articles/12642688-chatgpt-rate-card-for-plus-pro-and-business). Recheck current controls before a live run.

## Agreed subscription quota policy

Configure quota handling per project. Save a checkpoint when the selected subscription runs out. The default is `AskHuman`. Quota exhaustion alone gives no verdict on the candidate.

| Policy | Behavior |
| --- | --- |
| `AskHuman` | Pause and request a decision in Factory Control Room. Offer waiting for reset, switching to an authorized provider when available, or stopping. Keep the task paused until the owner decides. |
| `WaitForReset` | Wait for the selected provider's included allowance to become available before resuming. |
| `SwitchProvider` | Resume from the checkpoint using another subscription allowed by the project. |
| `Stop` | End execution and retain progress for inspection. |

Every policy preserves subscription-only billing. A switch cannot grant new data-sharing permissions or authorize spending.

Proposed first mock test — exhaust the quota, restart the controller and verify that the same decision is still pending. No new attempt starts before the answer. Deliver the same valid switch decision twice and verify a single continuation on the selected subscription.

## Reference project and later ideas

- The owner chose a Windows-only Russian ↔ English keyboard layout converter as the reference project. See the [draft task card](KBD-01.md). The Windows-only requirement applies to the target application.
- Use a reusable C# conversion library with a thin Windows CLI. The [CLI contract](KBD-01.md#agreed-cli-contract) reads UTF-8 stdin to EOF, converts the final word of the whole input once and writes exact UTF-8 stdout without an added newline. Defer desktop integration.
- Conversion is bidirectional. Swap each original letter independently within the last word, including mixed scripts. Examples include `Ghbdtn мир` ↔ `Ghbdtn vbh` and `Gривет` ↔ `Пhbdtn`.
- Resolve each ambiguous punctuation mark using the nearest English or Russian letter in the original last word. Prefer the preceding letter on ties. Preserve the mark if there is no such letter. A round trip can lose information.
- Map standard Windows US English QWERTY ↔ Russian ЙЦУКЕН by physical key position and Shift state, including punctuation and shifted symbols.
- Convert only the final uninterrupted sequence of non-whitespace characters, including punctuation. Preserve the prefix, trailing whitespace and unmapped characters exactly. Never search earlier words for a match. Empty and whitespace-only inputs stay unchanged. For the later desktop app, apply this rule to text before the cursor.
- The agreed KBD-01 control defect is whole-line conversion. The independent checker must reject `Руддщ Привет` for input `Hello Ghbdtn` because the prefix changed. The required result is `Hello Привет`. This is a planned experiment.
- Later pet project ideas include a desktop tool for correcting text already typed and an Instagram profile tool that takes a profile URL and retrieves profile information and the ten most recent posts with text and images.

## Preparation

Created `homework` from `main` at `6dbfbfc`. Moved CSV-01, its tests, package and guide under `.example/`. Kept the assignment, templates, rubric, PR workflow and reviewer where the course expects them. See the [walkthrough](course.md) for theory, sources and the [README](../README.md) for reproduction commands.

Reviewed the assignment, both lecture notes, starter and assessment tooling, the lab's 35 result logs and sampled video frames, the public replays and the course dashboard references. Full lecture recordings were not present in the fork or supplied links. The starter tests passed and the demo reproduced both expected verdicts. No product implementation or homework evidence yet.

## Step 1 · solution setup

[Factory.slnx](../Factory.slnx) contains the API, Infrastructure and four module projects under `src/`. Only the host has application code. Verified all six direct reference lists and a clean build with SDK 10.0.300, zero warnings and zero errors. The host answered `200 Healthy` on loopback. The course tests passed again. See the [build and failure exercise](../README.md#build-the-controller).

Adding Execution → Workflow in a disposable copy failed restore with `MSB4006`. Removing the cycle restored the build.

## Step 2 · module visibility

[Module visibility](../README.md#check-module-visibility) is checked with ArchUnitNET and xUnit. The build passed with zero warnings and errors. The test run went from four passes to one expected Execution failure when `StartAttemptHandler` was public, then back to four passes after restoring `internal`. This handler has no behavior. The other three modules have no implementation types yet. Project dependency checks and independent verification remain open.

## Step 3 · persistence

The API registers five internal EF Core contexts. The [migration rehearsal](../README.md#check-migration-ownership) applied the four initial business migrations first to a disposable PostgreSQL 14 instance. Each created only its own migration history. Infrastructure then added its history and the only Inbox, Outbox and EventLog tables. The rehearsal stopped and removed the temporary instance. No persistent database was changed.

The build passed with zero warnings and errors. All nine tests passed. Removing Execution's shared mappings in a control build failed only its ownership case, even though EF detected no pending migration. Restoring the mapping returned the suite to green. The API still returned HTTP 200 and `Healthy`. No event writer, delivery or recovery behavior has been tested.

The [schema names](architecture.md#agreed-database-boundaries) in the working tree are proposed. Confirm them before adopting this layout in a persistent database.

## Step 4 · durable events

The [writer](../src/Factory.Infrastructure/Messaging/EventWriter.cs) stages one envelope in the Outbox and EventLog in the caller's context. A PostgreSQL migration guards append-only history. With a configured connection, the API polls pending messages. Each handler claims and commits its own Inbox receipt with its effects. See [delivery behavior](architecture.md#step-4-delivery-behavior).

The build passed with zero warnings and errors. The API returned HTTP 200 and `Healthy` without a database. The [full rehearsal](../README.md#check-event-delivery) passed all 17 tests, including six PostgreSQL scenarios. A failed publishing transaction left the original attempt unchanged. A lost acknowledgement left two committed receipts and one verification request after redelivery. Two concurrent Inbox writers and a new message ID for the same attempt still produced a single automatic request under the fixture's business rule. The temporary server stopped and no persistent database was changed.

The tests use synthetic handlers and fresh service providers. Real business handlers, CLI launch recovery and a controller process restart remain untested. Polling every two seconds and retaining unroutable events are initial implementation choices. No limits on delivery retries have been agreed.

## Step 5 · project history

The [Projects registry](architecture.md#step-5-registry) registers a project with v1, reads current or historical settings, rejects stale edits and supports archival. Step 5 uses an in-process contract. The proposed mock settings are an explicit attempt limit, billing mode and quota policy. The owner has agreed the defaults of subscription billing and `AskHuman`. Confirmation of the field selection is pending. The limits in the tests are synthetic. Repository, provider and verification settings are deferred.

The solution built with zero warnings and errors. The API returned HTTP 200 and `Healthy`. Offline tests passed 12 and skipped 11. The [full PostgreSQL rehearsal](../README.md#check-project-history) passed all 23 tests. A fresh registry resolved v2 after the original settings were restored as v3. A failed v1 left no project, two competing edits produced one new version, and archival preserved history. PostgreSQL rejected direct updates, deletes and truncation of versions. The temporary server stopped and its files were removed. No persistent database was changed.

The Step 5 tests cover decision inputs. No live execution or paid use was attempted.

## Step 6 · human decisions

The [Workflow contract](../src/Factory.Module.Workflow/Contracts/ITaskWorkflow.cs) saves a task paused at one question. It reads current project settings at start and again when resolving the question. Continue creates a pending continuation in the same transaction. Cancel closes the question with no work scheduled. The first valid answer wins. See the [checkpoint rules](architecture.md#step-6-human-checkpoint).

The solution built with zero warnings and errors. The API returned HTTP 200 and `Healthy` without a database. Offline tests passed 13 and skipped 17. The [full PostgreSQL rehearsal](../README.md#check-human-decisions) passed 30 tests with no skips. After killing the child controller process, a new host in another process read the identical pending question. Two concurrent answers produced one continuation. A v2 cancellation survived a v3 edit and a late Continue. A failed continuation left the question open, even when the same service saved unrelated work. The temporary server stopped and its files were removed. No persistent database was changed.

Step 6 left continuation consumption and quota choices to Step 7. Archival policy for outstanding work remains open.

## Step 7 · deterministic mock execution

[Workflow dispatch](architecture.md#step-7-dispatch-and-recovery) reconciles existing registrations before applying current settings to new attempts. Execution registers work independently. Its mock processor stages an outcome, Outbox message and EventLog entry together. Workflow handles the durable event and owns the quota decision. The opt-in worker uses only synthetic subscriptions. The provisional settings are attempt limit, billing, quota policy and a default-off secondary mock subscription. No real provider permission or paid use follows from them.

The build had zero warnings and errors. The API returned HTTP 200 and `Healthy`. Offline tests passed 13 and skipped 27. The [full PostgreSQL rehearsal](../README.md#check-mock-execution) verified fifteen tables and passed all 40 tests. A populated Step 6 upgrade retained pending, ready and cancelled tasks. Restart recovered the same quota question and two switch answers created one secondary attempt. Losing the registration acknowledgement, retrying publication and competing processors preserved one outcome. After three failures under v1, a fourth request was denied under v2 and stayed blocked under v3. Revoking a switch before dispatch prevented the secondary attempt. The temporary server stopped and was removed. No persistent database, model or external agent was used.

## Current checkpoint · Step 8 independent verification

[Candidate review](architecture.md#step-8-candidate-review) captures the full task commit in Workflow, verifies it in a new detached worktree and publishes a durable `CandidateChecked` event. Verification preserves the report, configuration, requirement and checker versions and [evidence digest](run-history.md#step-8-verification-evidence). Workflow checks that evidence before acting. The synthetic expected output is exactly `ready`.

Verified a clean build with no warnings, HTTP 200 `Healthy`, 15 offline tests passed with 31 skipped, and all 46 tests passed with 16 tables in the [full rehearsal](../README.md#check-independent-verification). The untracked file hid a missing source locally. The first commit failed with CS2001 after reopening services. The repaired SHA passed even after the branch advanced. The next commit remained unverified. An extra newline failed, an unavailable commit and damaged evidence each paused for review, and a publication rollback retained the checkout. The disposable cluster and Git fixtures were removed.

The harness supplies the trusted repository and drives capture and verification explicitly. No live agent, remote push or persistent database was used. Same-user worktrees do not enforce security boundaries. Review resolution, process recovery and live project authorization remain open.

## Open decisions

1. What concrete restrictions should the local agent processes use, and which isolation tests must pass before VPS deployment?
2. Which actions require human approval, and what limits apply to attempts, time and cost?
3. Where should tasks and notifications live?

## Next session

Start [Step 9](handoff.md#step-9--claude-code-cli) with a controlled CLI stand-in. Keep KBD-01 for the factory to implement. Confirm the provisional settings and schema names before persistent use.
