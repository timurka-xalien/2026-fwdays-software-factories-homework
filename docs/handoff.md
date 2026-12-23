# Implementation handoff

**Resume at [Step 9](#step-9--claude-code-cli)**. The controller now checks a pinned synthetic commit independently and handles its verdict. The mock settings scope is provisional. No persistent database was provisioned. Confirm schema naming before adopting it there. Dashboard adaptation, product implementation, live agent runs and homework proof remain ahead.

Work in the Git root of `2026-fwdays-software-factories-homework` on `homework`. The workspace may open one directory above it. The original course example was moved to [`.example/`](../.example/README.md) in `acfee7e`. Leave the teaching example, `review/` and `.github/` intact.

## How to work together

Read [AGENTS.md](../AGENTS.md) and [project memory](memory.md) first. Skip general development tutorials. Focus on factory patterns and how the controller behaves in concrete scenarios, including failure, recovery and evidence. Discuss one unresolved decision at a time. Keep agreed decisions settled unless new evidence changes the trade-off. Prefer explicit code and defer extra machinery until a concrete need appears.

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

The owner selected a factory-owned .NET build and exact output check. [Reproduce the experiment](../README.md#check-independent-verification) with Git on PATH. The [candidate review](architecture.md#step-8-candidate-review) uses explicit capture and check calls, an external project, one automatic report per attempt and a durable verdict. It retains implementation edits across retries and checks each saved SHA independently. The harness supplies a temporary repository. The controller has no unattended verification worker or live repository binding yet.

Build passed with zero warnings and errors. The API returned HTTP 200. Offline tests passed 15 and skipped 31. The full rehearsal verified 16 tables and passed 46 tests with no skips. Local output was correct with an untracked source file. The clean build rejected the first commit with CS2001, then passed the second despite a later commit on the task branch. An extra newline failed the check. Unavailable input and modified evidence each led to `NeedsReview`. Publication failure kept the checkout for inspection. The temporary server and repositories were removed. The global EF tool still warns about its older patch version.

## Step 9 · Claude Code CLI

Proposed first slice — exercise launch, file capture, exit and restart against a local CLI stand-in before any live call. Keep Step 7's pure mock inside its existing transaction. A real process needs a separate launch boundary and the [agreed recovery checks](run-history.md#agreed-local-restart-policy). Discuss the first unresolved adapter decision with the owner. Recheck current official CLI and billing documentation before live integration.

The Step 8 checker only understands the synthetic two-file fixture. It runs under the same Windows identity. A live run needs the [preconditions below](#before-any-live-product-run), a protected KBD-01 checker and a decision about provider authorization. No live run is approved.

## Proposed sequence after setup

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
| [One early draft PR per task](memory.md#agreed-git-and-pr-workflow) | The owner can inspect progress from the first commit. A draft grants no merge authority. Keep those PRs separate from the single course submission. |
| [Factory Control Room](course.md#4-choose-a-reference-deliberately) | Adapt the MIT frontend and keep its notice. Build the C# controller independently so the work-capable factory avoids the noncommercial reference engine. |

## Before any live product run

- Keep the keyboard converter for the factory to implement. [KBD-01](KBD-01.md) fixes the behavior and UTF-8 CLI contract. The deliberately broken whole-line converter and the fix must face the same independent checker. The checker should reject `Руддщ Привет` for `Hello Ghbdtn` and accept `Hello Привет`.
- Complete the [task card](../task-template.md) with the owner. Resolve the product repository, base commit, edit scope, permitted remote, limits, approval rules, protected checker and verification command. A trusted mock exercise is the first execution milestone.
- Follow the [billing policy](memory.md#agreed-billing-policy). Only the included subscription allowance is available by default. Keep API authentication explicit. No paid runs, live product runs, pushes or submissions have been authorized by this handoff.
- Use synthetic data on local Windows. Worktrees share Git metadata and same-user processes can access each other's files. Test the actual restrictions. Local Docker testing and the VPS rollout come later.
- Keep operational logs and private cases outside Git. Save public-safe commands, candidate SHAs, checker and requirement versions, observed outcomes and limitations in the [proof pack](../proof-pack.md). Follow the [course requirements](course.md#5-what-counts-for-the-homework) for the assessment, video and single upstream PR.

## Verified baseline

At handoff, the two commands below passed on Node.js 24.14.0. The first ran ten tests. They exercise the teaching example and reviewer only. The [course walkthrough](course.md) records the original demo outcomes. The [README](../README.md#try-the-first-experiment) includes the reproduction command.

```sh
node --test .example/factory.test.mjs review/review.test.mjs
node .example/target/public.test.mjs
```
