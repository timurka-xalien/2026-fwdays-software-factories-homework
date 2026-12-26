# Implementation handoff

**Next · Step 6.** Add Codex as a second provider. [Step 5](memory.md#plan-step-5--holdout-tests--26-december-2026) passed the offline hardcoding and repair proof and [KBD-01 replay](../README.md#replay-kbd-01). A separate agent drafts a private suite. The owner approves it and references it when creating a coding task. A live test of the drafting agent needs a new go-ahead. Filesystem isolation comes in Step 12.

The [setup agent](memory.md#plan-step-4--setup-agent--26-december-2026) and the [C#](KBD-01-CSharp.md) and [Python](KBD-01-Python.md) coding tasks passed their live proofs. The Unicode distance rule remains open. The controller [creates and migrates](memory.md#plan-step-3--database--25-december-2026) the database on the installed PostgreSQL. The [current plan](plan.md#steps) starts at 1. Steps 1 to 9o below document the earlier work.

The proof runs showed that the owner's `CLAUDE.md` is loaded and that the agent is offered tools such as `SendMessage` and `RemoteTrigger`. The owner decided to leave both as they are. The owner also [rejected checkers written for one project](memory.md#direction-set-by-the-owner--25-december-2026).

Work in the Git root of `2026-fwdays-software-factories-homework` on `homework`. The workspace may open one directory above it. The original course example was moved to [`.example/`](../.example/README.md) in `acfee7e`. Leave the teaching example, `review/` and `.github/` intact.

**Roadmap update · 26 December 2026.** [Step 7.5](plan.md#task-merges-and-delivery) will add automatic local merges before the control panel. Step 13 will deliver one external PR per top-level request. Step 3 still saves verified commits separately.

## How to work together

Read [AGENTS.md](../AGENTS.md) and [project memory](memory.md) first. Skip general development tutorials. Focus on factory patterns and how the controller behaves in concrete scenarios, including failure, recovery and evidence. Discuss one unresolved decision at a time. Include a concrete example in every question, with the consequences of each option. Keep agreed decisions settled unless new evidence changes the trade-off. Prefer explicit code and defer extra machinery until a concrete need appears.

When a change touches no OS-specific code, verify on Windows only. For OS-specific changes, implement and test both Windows and Linux in the same step, using Docker for Linux. Record any gaps in the required checks. KBD-01 alone targets Windows.

At the end of each step, update the checkpoint in memory with what actually ran, the result, any remaining risk and the next step. Keep this handoff aligned with that checkpoint. Examples, proposed tests and the sequence below are planning aids.

## Step 1 · solution setup complete

The owner chose the latest installed stable 10.0 SDK. [global.json](../global.json) uses 10.0.100 as the floor with `latestFeature` and excludes previews. Each project targets `net10.0`. Run commands from the Git root so the CLI finds the SDK policy.

Verified on Windows on `homework`. See the [README](../README.md#build-the-controller) for reproduction commands and the reference graph.

- `dotnet --list-sdks` showed both 10.0.300 and 11.0.101. With the policy in place, `dotnet --version` changed from 11.0.101 to 10.0.300.
- `dotnet sln Factory.slnx list` listed six projects. `dotnet reference list --project` on each confirmed the [agreed direction](architecture.md#agreed-contract-ownership).
- `dotnet build Factory.slnx` succeeded from clean sources with zero warnings and errors. The built API returned HTTP 200 and `Healthy` at `/health` on loopback. The process was stopped.
- In a temporary copy, adding Execution → Workflow closed a cycle and failed restore with `MSB4006`. Removing the extra reference restored the clean build. The course baseline below also passed again.

## Step 2 · module visibility complete

The owner selected ArchUnitNET with xUnit. The [visibility rule](../tests/Factory.ArchitectureTests/ModuleVisibilityTests.cs) runs against all four business modules. Execution originally contained an empty internal `StartAttemptHandler` for the control experiment. Step 7 added registration behavior. Since Step 3 the rule requires each module's internal context in the selection.

Verified with `dotnet build Factory.slnx` and `dotnet test Factory.slnx --no-build`. All four cases passed. Exposing the handler still built but failed only Execution, naming the public type and the rule. Restoring it returned four passes. See the [reproduction steps](../README.md#check-module-visibility). A separate sandboxed run timed out connecting to the test host. The completed runs used local test host communication outside that sandbox.

## Step 3 · persistence

Implemented [migration ownership](architecture.md#shared-mappings-and-migration-ownership). The initial migrations use the proposed `projects`, `execution`, `verification`, `workflow` and `infrastructure` schemas. Confirm these names with the owner before adopting them in a persistent database. Keep connection details out of Git. No automatic startup migration.

The build was clean, the host returned HTTP 200 and all nine tests passed. In a control build, removing the shared mappings from Execution left EF's pending-model check green but failed the explicit table check. Restored and retested. The [PostgreSQL rehearsal](../README.md#check-migration-ownership) verified five migration histories and exactly three shared tables on a temporary local PostgreSQL 14 instance, then stopped and removed it. The installed service was left alone. Global dotnet-ef 10.0.12 warned about EF runtime 10.0.16. All updates succeeded.

## Step 4 · explicit event writing

Implemented [explicit publication](architecture.md#agreed-explicit-publication), append-only history, a polling worker and [transactional delivery](architecture.md#step-4-delivery-behavior). The build was clean and the API returned HTTP 200 without a database. The [full rehearsal](../README.md#check-event-delivery) passed all 17 tests on a disposable PostgreSQL 14 instance. The ordinary offline run passed 11 and skipped six. The global EF tool still warns about its older patch version.

**Delivery update · 26 December 2026.** The worker now polls indexed pending deliveries. A failed acknowledgement leaves the other handlers free to run. When adding a handler, register it in code and add its route in a migration. See the [verification checkpoint](memory.md#missing-handler-receipts--26-december-2026).

The fixture forced rollback at publication, a failed handler transaction and a failed acknowledgement after handler commits. A fresh dispatcher retried without repeating the committed work. A PostgreSQL lock held two competing claims until both were waiting. A second message ID for the same attempt exercised a separate business constraint. Unknown versions remained pending while a supported event on the next page ran. The database rejected history edits, deletes and truncation.

No production publisher or subscriber is wired yet. Verify the staging call in each real publishing feature. Repeat the [recovery tests](architecture.md#proposed-recovery-tests) with Workflow, a mock agent and an actual process restart when available.

## Step 5 · project registration and configuration history

Implemented the [Projects registry](architecture.md#step-5-registry) through the in-process `IProjectRegistry` contract. The proposed initial fields are an explicit attempt limit, billing mode and quota policy. The owner has agreed the defaults of subscription billing and `AskHuman`. Confirm the field selection before building on it. No actual attempt limit has been chosen. There are no registration HTTP routes or project event subscribers.

The build was clean and the API returned HTTP 200 without a database. Offline tests passed 12 and skipped 11. The [full rehearsal](../README.md#check-project-history) with `-IncludeTests` verified ten tables on disposable PostgreSQL 14 and passed 23 tests with no skips. It verified restoration as a new version, rollback, stale edit protection, archival and append-only history. The global EF tool still warns about its older patch version.

## Step 6 · Workflow and human decisions

The owner selected **Continue** or **Cancel** for the [first checkpoint](architecture.md#step-6-human-checkpoint), with quota choices deferred to the mock runner. Workflow exposes `StartPausedAsync`, `GetAsync` and `AnswerAsync` via dependency injection. Each task has one initial question. A recorded Continue creates a local continuation keyed by question ID. Step 7 adds the consumer. An archived project leaves its question unresolved because it has no current settings. The policy for outstanding work at archival is open.

The build was clean and the API returned HTTP 200 without a database. Offline tests passed 13 and skipped 17. The [full rehearsal](../README.md#check-human-decisions) verified thirteen tables on a disposable PostgreSQL 14 server and passed all 30 tests. A child process running the API host was killed after commit. A new host in the test process recovered the same checkpoint. Two simultaneous answers scheduled once. A late Continue could not reverse Cancel. Failed scheduling left no decision, including after another save in the same scope. The global EF tool still warns about its older patch version.

## Step 7 · deterministic mock execution

The [mock worker](../README.md#check-mock-execution) runs only with a configured database and `Factory__EnableMockExecution=true`. The rehearsal enables it on a disposable database. [Workflow and Execution](architecture.md#step-7-dispatch-and-recovery) register, run and report attempts separately. The mock exhausts quota on attempt one and finishes on a subsequent attempt. The tests also inject a failing runner. The three original mock settings plus a default-off secondary mock subscription flag are provisional. Live provider authorization remains open.

The build was clean, the API returned HTTP 200, and offline tests passed 13 and skipped 27. The full PostgreSQL rehearsal verified fifteen tables and passed all 40 tests. It exercised an upgrade from populated Step 6 tables, lost registration acknowledgement, competing processors, publication rollback, an early outcome, duplicate outcomes, controller restart at quota, duplicate switch answers, revocation, wait, stop and a [denied fourth attempt](run-history.md#configuration-history). The global EF tool still warns about its older patch version. No persistent database or live provider was used.

## Step 8 · worktrees and independent verification

The owner selected a factory-owned .NET build and exact output check. [Reproduce the experiment](../README.md#check-independent-verification) with Git on PATH. The [candidate review](architecture.md#step-8-candidate-review) uses explicit capture and check calls, an external project, one automatic report per attempt and a durable verdict. It retains implementation edits across retries and checks each saved SHA independently. The harness supplies a temporary repository. Step 9b adds an opt-in verification worker for recovered candidates. Live repository binding remains open.

Build passed with zero warnings and errors. The API returned HTTP 200. Offline tests passed 15 and skipped 31. The full rehearsal verified 16 tables and passed 46 tests with no skips. Local output was correct with an untracked source file. The clean build rejected the first commit with CS2001, then passed the second despite a later commit on the task branch. An extra newline failed the check. Unavailable input and modified evidence each led to `NeedsReview`. Publication failure kept the checkout for inspection. The temporary server and repositories were removed. The global EF tool still warns about its older patch version.

## Step 9 · Claude Code CLI

### Step 9a · offline CLI recovery

The owner chose `stream-json` with checkpoints at complete line boundaries. The [first offline slice](architecture.md#step-9-offline-cli-rehearsal) uses a controlled stand-in on Windows and Linux. The [reproduction commands](../README.md#check-cli-recovery) exercise a direct launch, incremental file capture and recovery in a fresh host. Only the test project deploys the executable. Stop is the only supported response to the new recovery question. It closes the task and never signals an unidentified writer.

The build passed with zero warnings and errors. Health returned HTTP 200. Offline tests passed 15 and skipped 39. The full disposable PostgreSQL rehearsal verified 17 tables and passed 54 tests including eight new CLI cases. The same process wrote through controller downtime and produced three complete records and one event. Deadline enforcement, identity checks, interrupted launch, missing exit status, a torn line and a nonzero exit all behaved as intended. The test simulates the missing PID and lost identity by changing the disposable checkpoint. Global EF tooling still warns about its older patch version. No persistent database or live provider was used.

### Step 9b · interrupted candidates

The owner chose one direct child of the starting SHA on the task branch, with an attempt marker. [Reproduce the experiment](../README.md#check-interrupted-candidates). The test-only writing mode commits through LibGit2Sharp, then exits before emitting a result. No child tools are allowed. The controller saves the [recovery evidence](run-history.md#interrupted-candidate-evidence) before notifying Workflow. The existing opt-in startup setting also enables a separate poll for durable recovered verification requests. A busy checker holds a session advisory lock for its attempt. After a crash, verification may repeat before the report commits. The original interrupted outcome remains intact.

Verified a clean build, HTTP 200, 15 offline passes with 45 skips, and 60 passes across the full disposable rehearsal with 17 tables. Six new scenarios exercise two restarts, a pinned failure and a denied retry, edits without a commit, incorrect ownership, a second marked commit and missing input. The global EF tooling still warns about its older patch version. The tests exercise synthetic code only.

### Step 9c · provider authorization

[Reproduce the billing rehearsal](../README.md#check-provider-authorization). The owner confirmed that subscription and API-key credentials are mutually exclusive. Both present means a configuration error. A supplied key authorizes paid use in API mode. Subscription mode never switches to API-key authentication. The [two checks](architecture.md#step-9c-provider-authorization) use synthetic observations. The default mock account is subscription-only. The implementation uses Recheck or Stop provisionally. A recheck never overrides a failed check or schedules a new continuation.

Verified a clean build and health response, 15 offline passes with 52 skips, and all 67 tests with 18 tables on disposable PostgreSQL. The [new migration](../src/Factory.Module.Workflow/Persistence/Migrations/20261223154324_ProviderAuthorization.cs) preserved earlier question kinds and order. The original launch check prevented CLI file creation after a billing change. Step 9d replaces that case with a second credential appearing before launch. A corrected account and fresh check reused the original attempt. The default EF tool still warns about its older patch version. No live account was used.

### Step 9d · Claude Code profile preflight

[Run the Windows diagnostic](../README.md#inspect-claude-code-login). The installed Claude Code 2.1.327 returned a supported profile login. A synthetic API-key variable alongside the saved login produced a conflict. Extra arguments were rejected. The command prints only the profile category and finding. It never calls a model or writes an authorization row. [Profile evidence](architecture.md#step-9d-claude-code-preflight) is specific to the default profile and filtered environment.

The owner removed the Step 9c spending restrictions for subscriptions. The provider may use credits, charge overages or auto-reload at the owner's discretion. The probe checks the credential method for the selected provider slot. Unknown credentials still pause the task. The [quota policy](memory.md#agreed-subscription-quota-policy) applies to actual quota interruptions.

The build was clean and health returned HTTP 200. Offline tests passed 21 and skipped 53. All 74 tests passed with 18 tables on disposable PostgreSQL. The CLI rehearsal caught the second credential before launch and reused the same reservation after Recheck. The global EF tool still warns about its older patch version. The temporary server stopped.

### Step 9e · owner-selected accounts

[Check the launch environment](../README.md#check-launch-environment). The owner explicitly chose to manage account selection. Switching accounts by itself never pauses an attempt. Do not introduce identity capture or verification. The provisional migration was removed before any persistent use.

The [authorization gate](architecture.md#step-9e-owner-selected-accounts) keeps the subscription and API-key methods mutually exclusive and checks current project settings. The stand-in receives the authorized route and, on Windows, SystemRoot. No provider credentials or personal identifiers are needed. Recovery still checks process identity and worktree ownership.

Verified a clean build and HTTP 200 Healthy. Offline tests passed 23 with 53 skips. All 76 tests passed with 18 tables on disposable PostgreSQL. The server stopped. The global EF tool still warns about its older patch version.

### Step 9f · surviving tools

[Reproduce the Windows or Linux rehearsal](../README.md#check-a-surviving-tool). The owner chose to let a verified writer finish within the original deadline even after the CLI exits. Recovery resumes [waiting for the tool](run-history.md#surviving-tool-evidence) before Git reconciliation. A mismatched identity leaves the writer untouched and pauses the task.

Three Windows observations shaped the fixture. The job name was unavailable when the last handle closed despite a surviving writer. Passing a query-only handle through the fixture kept the name available. The first hidden-console launch reported two active processes after CLI exit. A detached writer left exactly one. Windows also retained an exited CLI PID after its image path became unavailable. Recovery checks the creation time against the saved CLI identity in this case. It verifies the still-live tool independently before waiting or stopping it. Keep the existing no-child modes intact. This demonstration covers one trusted writer and cannot establish general process isolation.

The final build was clean and health returned HTTP 200. Offline tests passed 24 and skipped 56. All 80 tests passed on disposable PostgreSQL with 18 tables. The waiting state survived a second monitor interruption. Two monitors recovered one verified commit from the original attempt. The timeout and mismatched identity cases passed. The [filtered test](../README.md#check-a-surviving-tool) isolates the late commit. The temporary server stopped. Global EF tooling still warns about its older patch version.

### Step 9f · Windows and Linux support

The [Linux runner](architecture.md#linux-execution-and-recovery) uses a new session and pidfds. A restarted Linux controller cannot collect the original child's exit status. Preserve `ExitUnknown` even with a complete result. Check a qualifying commit once the writer has exited. A change of boot or PID namespace requires review.

[Run the Linux suite in Docker](../README.md#run-the-linux-rehearsal-in-docker). The isolated container passed all 80 tests against PostgreSQL 16, verified 18 tables and returned HTTP 200 Healthy. The native Windows regression also passed all 80 tests with PostgreSQL 14 and returned HTTP 200 Healthy. Both builds had zero warnings and errors. Run Windows and Docker suites sequentially on a memory-constrained machine. The first overlapping run exhausted available memory. Use the documented limits. The Dockerfile is for testing. Production isolation, persistent storage, container replacement and a real Linux profile check remain open.

Connect to the owner's existing PostgreSQL server using `ConnectionStrings__Factory` for native and Docker deployments. Omit PostgreSQL services and database volumes from the factory stack. Keep the disposable test cluster isolated from that server.

Use external named volumes for workspaces, execution logs and verification evidence. For deployment, add the [container replacement test](memory.md#agreed-storage-responsibilities). The disposable Docker suite cannot establish persistence across deploys. Preserve the paths used by stored repository roots, linked Git worktrees and evidence references.

### Step 9g · interrupted pushes

The owner chose to verify a valid local candidate when the remote branch is unchanged and record publication as unconfirmed. [Run the push rehearsal](../README.md#check-an-interrupted-push). The test-only agent pushes to the assigned branch in a local bare repository. [Execution](architecture.md#step-9g-interrupted-pushes) saves the baseline before launch and reads the actual branch during recovery. It never pushes during recovery. The existing Workflow path verifies eligible candidates and pauses on ambiguous evidence.

Both builds passed without warnings or errors and both health checks returned HTTP 200 Healthy. All 90 tests passed on each platform, including ten push cases. The `PushEvidence` migration extended `execution.cli_runs` with three nullable fields. Both disposable PostgreSQL rehearsals verified 18 tables. Docker disconnected during the first Linux run. The complete rerun passed with the updated [Docker limits](../README.md#run-the-linux-rehearsal-in-docker). See the [checkpoint](memory.md#step-9g-interrupted-pushes) for the limits of this evidence.

### Step 9h · draft PR recovery

[Run the draft rehearsal](../README.md#check-draft-pr-recovery). The owner chose to verify B and record the draft as unconfirmed when the first query succeeds with no results. [Execution](architecture.md#step-9h-draft-pr-recovery) checks the repository, head, base, remote SHA, open draft state and any established PR number. The controller never creates a PR during recovery. A pre-launch conflict rejects the explicit call. An uncertain recovery leaves the task waiting for review.

The nullable `DraftEvidence` migration extends `execution.cli_runs`. All 98 tests passed on Windows and Linux. The eight draft cases were also run separately on both after adjusting the cold startup wait in the test harness. See the [checkpoint](memory.md#step-9h-draft-pr-recovery) for evidence and limitations.

### Step 9i · completed writers

[Run the normal completion rehearsal](../README.md#check-a-completed-writer). The [event flag](architecture.md#step-9i-completed-writers) distinguishes a completed writer from a simulation or inspection. In both attempts the CLI reports success and exits zero. B prints an extra newline and fails. C passes after a restart. The owner chose to preserve edits and evaluate a retry under current policy when a completed writer leaves no new commit. An ambiguous commit still triggers human review. See the [checkpoint](memory.md#step-9i-completed-writers).

Windows verification passed with a clean build, HTTP 200 Healthy and all 102 tests on disposable PostgreSQL. There were no OS-specific changes. The [four new cases](../tests/Factory.WorkflowTests/CompletedCandidateTests.cs) cover repair, branch movement before event delivery, the current retry limit and uncertain attribution.

### Step 9j · repair feedback

[Run the six cases](../README.md#check-repair-feedback). The [launch gate](architecture.md#step-9j-repair-feedback) reconstructs the repair from the previous attempt's verified failure. The stand-in requires the public instruction and the correct SHA to repair the defect. The owner expects a dedicated branch. Unexpected movement uses the existing recovery pause as a precaution. See the [checkpoint](memory.md#step-9j-repair-feedback).

Windows passed all 106 tests with a clean build, HTTP 200 Healthy and 18 tables on disposable PostgreSQL. No OS-specific changes or migrations were needed. The six cases cover both repair instructions, draft reuse and three pauses before launching a retry.

### Step 9k · automatic offline repair

[Run the six cases](../README.md#check-automatic-repair). The [controller](architecture.md#step-9k-automatic-offline-repair) can dispatch the pending repair for one selected task after restart. The two competing hosts share a disposable database. See the [checkpoint](memory.md#step-9k-automatic-offline-repair) for limits and results.

Windows passed all 112 tests, including six new cases. The build was clean, the API returned HTTP 200 Healthy and the temporary PostgreSQL server stopped after verifying 18 tables. The standalone API rejected automatic repair without the test executable. No OS-specific changes or migrations were needed.

### Step 9l · offline KBD-01 checker

[Run the ten cases](../README.md#check-the-kbd-01-contract). The [checker](architecture.md#step-9l-offline-kbd-01-checker) rejects the whole-line response after a passing smoke test. All 26 correct public responses pass. The [observations](run-history.md#kbd-01-checker-rehearsal) are in memory only. Keep the converter for the factory.

Windows passed a clean build, HTTP 200 Healthy, 37 offline tests and a focused 12-test run including both restart cases on disposable PostgreSQL. See the [checkpoint](memory.md#step-9l-offline-kbd-01-checker) for coverage and limits.

### Step 9m · KBD-01 evidence by commit

[Run both cases](../README.md#check-kbd-01-evidence-by-commit). The [test adapter](architecture.md#step-9m-kbd-01-evidence-by-commit) reads fixed responses from a detached checkout. The harness advances the branch before each check and starts a fresh process for each candidate. B fails on the prefix, C passes all 26 and D remains unverified. A replay with a different checker cannot reuse an existing report. See the [checkpoint](memory.md#step-9m-kbd-01-evidence-by-commit).

Windows passed a clean build, HTTP 200 Healthy and all 124 tests on disposable PostgreSQL. The rehearsal verified 18 tables and stopped the server. No OS-specific changes or migrations were needed.

### Step 9n · Pinned verification

The owner assumes a fully configured factory. [Run the five cases](../README.md#check-pinned-verification). Capture B for KBD-01, restart with .NET registered last and verify B against KBD-01. The reverse case now changes the project setting after CLI capture. [Workflow and Verification](architecture.md#step-9n-pinned-verification) compare both versions through delivery. The [checkpoint](memory.md#step-9n-pinned-verification) records the upgrade behavior.

Windows passed a clean build, HTTP 200 Healthy and all 127 tests. The Workflow migration `PinnedCheckVersions` passed on fresh and populated disposable PostgreSQL 14 databases. The rehearsal verified 18 tables and stopped the server. No OS-specific code changed.

### Step 9o · Project verification

[Run the four cases](../README.md#check-project-verification). [Project settings](architecture.md#step-9o-project-verification) select a versioned profile at capture. Two projects share a controller and receive different verdicts on B. A later edit affects C. Automatic repair requires both a prior two-file failure and a compatible project at registration and launch. See the [checkpoint](memory.md#current-checkpoint--step-9o-project-verification) for the provisional defaults and test scope.

Windows passed a clean build, HTTP 200 Healthy and all 131 tests with no skips. The Projects migration `VerificationProfile` passed on fresh and populated disposable databases. The rehearsal verified 18 tables and stopped the server. No OS-specific code changed.

**Stopped here.** The proposed Step 9p, a .NET-specific build check for KBD-01, is dropped. Step 1 of the [plan](plan.md#steps) replaces it with checks that work for any technology.

The Step 8 checker only understands the synthetic two-file fixture. It runs under the same local identity as the writer on each platform. A live run needs the [preconditions below](#before-any-live-product-run), a protected KBD-01 checker and project-specific permission to share data with the provider. No live product run has been requested.

## Proposed sequence after setup

The [plan](plan.md#steps) replaces this sequence from Step 9 on. The table stays as a record.

| Step | Goal | Evidence to collect |
| --- | --- | --- |
| 3 | Module contexts and PostgreSQL migrations implemented | Verified a single set of shared tables on an empty database |
| 4 | Explicit event writing, Outbox, Inbox and EventLog implemented | Verified rollback and redelivery with test handlers |
| 5 | Project registration and configuration versions implemented | A saved version ID recovered v2 after v3 restored v1 values |
| 6 | Workflow and human decisions implemented | A pending question survived a process restart and concurrent answers scheduled one continuation |
| 7 | Deterministic mock execution implemented | The same quota question survived restart and duplicate switch answers resumed once |
| 8 | Worktrees and independent verification implemented | The incomplete commit failed, the fixed SHA passed and a later commit stayed unverified |
| 9 | Integrate Claude Code CLI | Run the approved KBD-01 scenario and save evidence for both candidates |
| 10 | Adapt Factory Control Room | A person can inspect the task and resolve a pending decision |
| 11 | Demonstrate KBD-01 end to end | Reproduce the rejection and acceptance through the factory |
| 12 | Add Codex CLI | Repeat the same scenario under the same acceptance rules |

## Decisions easy to lose between sessions

| Decision | Why it matters |
| --- | --- |
| [Dim autonomy](memory.md#agreed-subscription-quota-policy) | A blocked task can wait for its owner without keeping a model session open. A duplicate answer cannot schedule a second continuation. |
| [Direct CLI execution](architecture.md#direct-cli-execution) | Execution launches the selected CLI itself. This supersedes the earlier `Factory.Worker` executable, custom `--request` protocol and worker IPC. Files let the controller catch up without reconnecting to a process stream. |
| [Local restart policy](run-history.md#agreed-local-restart-policy) | The owner accepts delayed timeout enforcement during controller downtime to avoid a watchdog. Confirm process identity and worktree ownership before acting. Revisit this before unattended VPS deployment. |
| [Recovery](run-history.md#agreed-recovery-of-candidate-commits) | An interrupted attempt can yield a valid commit. Check that SHA first. Authorized retries keep uncommitted edits in place. The simplicity costs us an automatic backup if later edits overwrite them. |
| [Live settings and immutable history](run-history.md#configuration-history) | Apply changes at each decision and retain enough information to explain an earlier outcome even after settings change again. |
| [Explicit publication](architecture.md#agreed-explicit-publication) | The handler visibly stages publication and saves once. Shared mappings keep state, Outbox and EventLog atomic. Delivery can repeat. The Inbox and business constraints address different sources of duplicates. |
| [Automatic internal merges and one external PR per request](memory.md#agreed-git-and-pr-workflow) | Dependent tasks inherit accepted work on `factory/work-in-progress` for a new project or `factory/<feature-name>` or `factory/<task-id>` in an existing repository. The owner approves the exact final SHA before the external merge. |
| [Factory Control Room](course.md#4-choose-a-reference-deliberately) | Adapt the MIT frontend and keep its notice. Build the C# controller independently so the work-capable factory avoids the noncommercial reference engine. |

## Before any live product run

- Keep the keyboard converter for the factory to implement. [KBD-01](KBD-01.md) fixes the behavior and UTF-8 CLI contract. The deliberately broken whole-line converter and the fix must face the same independent checker. The checker should reject `Руддщ Привет` for `Hello Ghbdtn` and accept `Hello Привет`.
- Complete the [task card](../task-template.md) with the owner. Resolve the product repository, base commit, edit scope, permitted remote, limits, approval rules, protected checker and verification command. A trusted mock exercise is the first execution milestone.
- Follow the [billing policy](memory.md#agreed-billing-policy). The default is subscription authentication with owner-managed provider charges. Keep API authentication explicit. A supplied key is spending approval for the API route. This offline rehearsal supplies no real key and does not authorize live product runs, pushes or submissions.
- Use synthetic data on local Windows and Linux. Worktrees share Git metadata and same-user processes can access each other's files. Test the actual restrictions. Production packaging and the VPS rollout come later.
- Keep operational logs and private cases outside Git. Save public-safe commands, candidate SHAs, checker and requirement versions, observed outcomes and limitations in the [proof pack](../proof-pack.md). Follow the [course requirements](course.md#5-what-counts-for-the-homework) for the assessment, video and single upstream PR.

## Verified baseline

At handoff, the two commands below passed on Node.js 24.14.0. The first ran ten tests. They exercise the teaching example and reviewer only. The [course walkthrough](course.md) records the original demo outcomes. The [README](../README.md#try-the-first-experiment) includes the reproduction command.

```sh
node --test .example/factory.test.mjs review/review.test.mjs
node .example/target/public.test.mjs
```
