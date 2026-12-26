# Backend architecture

## Agreed design

The controller is a **modular monolith**. Its modules run together in one ASP.NET Core application. This keeps local debugging simple and lets us change module boundaries without coordinating deployments. Restarting the controller affects all modules, so a pending human decision must survive a restart.

The controller launches coding agent CLIs directly. A task may outlive many attempts. PostgreSQL holds its checkpoint and decision history. See [run history](run-history.md) for the evidence we need after the CLI exits.

| Design approach | How we use it |
| --- | --- |
| Vertical Slice Architecture | Organize code around actions such as answering a pending question. Keep the code that changes together easy to find. |
| Clean Architecture | Keep workflow rules independent of the dashboard, database and provider CLIs. We should be able to test a decision rule without starting any of them. |
| Domain-driven design | Model concepts with meaningful rules, such as a task, an attempt and a pending decision. Keep simple queries straightforward. |
| Architecture tests | Check the allowed dependencies between modules as part of the test suite. |

## Agreed project structure

Give each controller module one .NET class library named `Factory.Module.<Name>`, for example `Factory.Module.Execution`. Organize features as vertical slices inside that library. The API host and shared infrastructure library sit outside the module naming convention.

Project references control which libraries a module can use. Keep implementation details `internal` and expose only the operations other modules need. Architecture tests can catch an unwanted reference even when the solution still compiles. All controller modules still run in a single process.

### Shared infrastructure

Use one `Factory.Infrastructure` class library for shared technical components. The four controller modules can reference it. Infrastructure has no references to business modules and contains no business rules. Domain entities stay independent of infrastructure.

One shared library keeps the initial reference graph small. Split it only when a consumer needs a narrower dependency. Keeping each business contract in its owner's assembly avoids a second project per module. The cost is that every public type becomes reachable, which is why we test visibility.

| Responsibility | Owner |
| --- | --- |
| Event envelope, messaging interfaces, envelope factory and explicit event writer | `Factory.Infrastructure` |
| Inbox processing, Outbox dispatch and EventLog persistence | `Factory.Infrastructure` |
| Shared EF Core mappings, `InfrastructureDbContext` and infrastructure migrations | `Factory.Infrastructure` |
| Public business event contracts and the decision to publish each event | The module that publishes the event |
| Wiring modules and handlers together | `Factory.Api` |

For example, Execution defines `AttemptCompleted`. Its feature handler passes that event to the shared writer. The writer prepares the Outbox and EventLog entries using the common envelope. It can do this without a reference to Execution. Architecture tests should fail if Infrastructure starts referencing a business module.

### Agreed contract ownership

Each module owns its public interfaces, request and response types, and published event types in a `Contracts/` folder inside its existing class library. Keep the module's public surface limited to these contracts and its registration entry points. Keep handlers, domain entities, persistence and other implementation details internal. The API host registers the modules and connects handlers to the dispatcher.

Workflow can reference Projects, Execution and Verification to use their contracts. For example, Execution defines both the interface for requesting an attempt and the `AttemptCompleted` event. Workflow calls that interface and handles that event. Execution publishes the event through the dispatcher without referencing Workflow. Both interactions need just one project reference, from Workflow to Execution.

The [ArchUnitNET and xUnit test](../tests/Factory.ArchitectureTests/ModuleVisibilityTests.cs) checks each module assembly. Public types are allowed in its own `Factory.Module.<Name>.Contracts` namespace and descendants, plus the exact registration type `Factory.Module.<Name>.<Name>Module`. This checks names and visibility. It cannot establish that a type in that namespace belongs there or that it lives in the corresponding source folder.

The [control failure](../README.md#check-module-visibility) identifies an exposed handler even when the solution compiles. This public test gives an agent local feedback. Independent acceptance will require trusted checks and evidence tied to the candidate commit. Checks for project references, cross-module dependencies and domain independence remain future work.

## Agreed module boundaries

### Factory.Module.Projects

Projects owns project registration, updates, archival and project-level settings for repositories, agents, execution and verification. A project can exist before its first task and retain its settings across many tasks.

Projects stores the configured policies. Workflow, Execution and Verification apply them within their own responsibilities. For example, Projects stores the quota policy, Execution reports quota exhaustion and Workflow applies the policy to the task. The default `AskHuman` policy pauses the task for an owner's decision.

Use current project settings at each decision, including retries and resuming a paused task. Projects creates an immutable version whenever configuration changes. Each version contains effective settings, including resolved defaults, and excludes secrets.

Record the version used at task start, on every execution attempt and on every workflow decision. The version identifier must come from the same read as the settings used. Looking up the current version again when saving the outcome could attribute a decision to a later edit. Historical versions support [reconstruction](run-history.md#configuration-history) and never grant permission to run.

For example, suppose a task starts under v1 with a limit of five attempts. After three attempts, the owner lowers the limit to two in v2. Workflow blocks a fourth attempt and records v2 on that decision. Restoring the limit to five creates v3. The actual limit remains open.

#### Step 5 registry

The [registry](../src/Factory.Module.Projects/Features/ProjectRegistry.cs) persists a project and its first version in one transaction. Each revision has a unique ID and a project-local sequence number. The highest revision is current. The database enforces uniqueness per project and [rejects updates, deletes and truncation](../src/Factory.Module.Projects/Persistence/Migrations/20261223122609_RegisterProjects.cs) of configuration history. A privileged database owner can still change this protection.

The provisional mock configuration requires a positive attempt limit. Subscription billing and `AskHuman` are the agreed defaults. Each row stores the effective values in typed columns. Project names stay in the registry. Configuration has no free-text fields, credential fields or arbitrary provider options. Recording `Api` or `SwitchProvider` alone authorizes neither spending nor sharing project data with another provider.

The [contract](../src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) separates two reads.

- `GetCurrentAsync(projectId)` reads settings and their version ID together for an active project. Workflow should keep that ID when recording the decision, even if an edit commits before it saves. A missing or archived project returns no current configuration.
- `GetVersionAsync(projectId, versionId)` explains a past decision. It still works after archival. A later retry or resume must use a fresh current read.

Edits replace the full settings and supply the version ID the editor saw. Edits and archival lock the project row, then check the current ID. A stale editor must reload. Repeating the current values creates no revision. Restoring earlier values after an intervening change creates a new revision. Archiving only removes access to current settings. Handling work already in progress belongs to Workflow and remains open.

### Factory.Module.Workflow

Workflow owns the task lifecycle, orchestration and human decisions. It decides when a task can start, pause, resume or be cancelled. An agent can request input. Workflow records the pending question and decides whether an answer permits the task to continue.

Keep the following rules together so every path through the controller enforces them.

- A task waiting for human input requires a valid answer before it can resume.
- A pending decision can be resolved only once. Receiving the same answer twice cannot schedule two continuations.
- A cancelled task cannot resume, even if an answer arrives later.

These rules hold across execution attempts and controller restarts.

#### Step 6 human checkpoint

The owner chose **Continue** or **Cancel** for the first question. [StartPausedAsync](../src/Factory.Module.Workflow/Features/TaskWorkflow.cs) saves one task, the version read from Projects, a question ID and the prompt “Continue this task?” together. This gives us a checkpoint without launching an agent. The controller can exit while the owner thinks. On restart, `GetAsync(taskId)` reconstructs the checkpoint from PostgreSQL.

| Saved answer | Task status | Pending work |
| --- | --- | --- |
| None | `WaitingForHuman` | None |
| Continue | `Ready` | One continuation keyed by question ID |
| Cancel | `Cancelled` | None |

This slice derives status from the single decision. The [migration](../src/Factory.Module.Workflow/Persistence/Migrations/20261223123835_HumanDecisions.cs) makes the question ID unique on tasks and the primary key on both decisions and continuations. A continuation references its decision. Workflow owns the rule that only Continue creates one.

`AnswerAsync` locks the task and then reads the checkpoint again. If two answers race, the second reader sees the winner's committed decision and gets `AlreadyResolved`. A stale question ID cannot resolve a different task. For a pending question, Workflow reads the current project version, records it with the answer and saves any continuation in the same transaction. An archived project has no current version, so both answers leave the question pending. Handling outstanding tasks at archival remains open.

If saving the continuation fails, the answer rolls back. Workflow detaches the failed inserts so another save in the same scope cannot accidentally apply them. If the commit succeeds but the caller loses its response, the caller can reload the checkpoint to learn which answer won. See the [failure and restart checks](../README.md#check-human-decisions).

Continue grants no provider, spending or merge permissions. Step 7 moves questions into their own table and persists status on the task. The [upgrade](../src/Factory.Module.Workflow/Persistence/Migrations/20261223125949_QuotaCheckpoints.cs) copies each existing question before removing the old columns. The original question ID becomes the first continuation's request ID.

#### Step 7 dispatch and recovery

The **question ID** binds an answer to a particular pause. The **request ID** identifies one registration across retries. The **message ID** identifies an event and pairs with the **handler ID** to identify one delivery. For a human-triggered continuation the question ID doubles as the request ID. Automatic continuations get fresh request IDs. PostgreSQL separately enforces a unique attempt number per task in both modules.

1. [Workflow](../src/Factory.Module.Workflow/Features/ContinuationDispatcher.cs) locks a ready task and asks Execution whether its request already exists. If it does, Workflow records the original attempt ID and version. Applying today's limit to yesterday's successful registration could otherwise hide an attempt that already ran.
2. For new work, Workflow reads current settings. It records the version used for dispatch, including on a denial. The mock counts each registration against the limit, including quota exhaustion. A failed check before registration consumes no attempt. It blocks a revoked secondary subscription or a request above the limit. Step 9c adds a separate API-key path for explicit API mode. Archival blocks new work with no current version available.
3. [Execution](../src/Factory.Module.Execution/Features/StartAttempt/StartAttemptHandler.cs) commits the registration independently and returns its identity. Repeating the same request returns the same identity. Different details under that ID are rejected. Workflow records the acknowledgement and waits for an outcome.
4. The [mock processor](../src/Factory.Module.Execution/Features/StartAttempt/MockAttemptProcessor.cs) locks a pending attempt, runs the pure simulation and commits its outcome, Outbox and EventLog together. A failed commit leaves that registration pending. A real external process cannot be rolled back this way.
5. The [Workflow subscriber](../src/Factory.Module.Workflow/Features/AttemptReportedHandler.cs) matches task, project, request, attempt and dispatch version. An early outcome rolls back the Inbox claim until registration recovery catches up. The saved reaction prevents a second message about that attempt from acting again. Current settings at delivery explain the reaction. A failed simulation queues a retry for a fresh dispatch check. `MockCompleted` ends the simulation without approving a candidate.

The mock worker is opt-in. The database poll and row lock are sufficient for small synthetic runs. A registration reserves an attempt number. Step 9c checks current authorization again before running it. Live execution still needs a trusted account probe, process ownership and reconciliation before launch or retry.

### Factory.Module.Execution

Execution is a class library inside the controller. It launches and monitors the selected CLI directly through a provider adapter. One task can span several attempts, each with its own logs and outcome.

| Event | Workflow | Execution |
| --- | --- | --- |
| A task is ready | Decide whether to request an attempt | Launch the CLI, monitor its output files and record the outcome |
| A subscription runs out | Apply the project's quota policy, such as `AskHuman` | Report quota exhaustion for the specific attempt |
| The CLI crashes or times out | Decide whether to retry | Detect the failure and report what happened |
| The owner cancels a task | Change task status and request cancellation | Stop the agent and its child processes and report the result |
| The controller restarts | Decide what the task can do next | Determine which attempts were interrupted and whether any agent or child process can still write to the worktree |

Only Workflow changes task status. For example, a late completion report after cancellation belongs in the attempt history. It cannot reopen the task.

#### Direct CLI execution

The initial process chain is `Factory.Api` → coding agent CLI. Execution and its adapters run inside the controller. Removing the intermediate executable avoids a second process protocol. The mock runner still supports deterministic tests without model calls.

1. Execution records an attempt with the current configuration version and prepares a private directory outside the worktree. Retain the credential-free launch settings for investigation.
2. The selected adapter builds the provider's command and directs its standard output and diagnostics to separate per-attempt files. A saved request describes the launch. The adapter translates it into inputs supported by that CLI.
3. Execution reads new records incrementally. The adapter interprets provider output. Execution validates the outcome before recording it in PostgreSQL and staging its own events. A line written by a CLI cannot authorize a workflow transition.
4. After an interruption, reconcile the process, files, checkpoint, Git state and remote effects before continuing. A new attempt uses fresh files and current settings. Preserve the previous attempt's artifacts.

#### Local restart behavior

Agents may keep running while the controller is offline. Execution stores the PID, OS process creation time, executable path and any deadline with each attempt. The controller enforces deadlines while running and again at startup. Timeout enforcement can be late during downtime. The initial local version has no independent watchdog.

On startup, reconcile unfinished attempts before scheduling replacements. Resume file monitoring for a verified live agent or request a stop if overdue. Leave unrelated processes untouched. If ownership is uncertain, Workflow pauses the task for human review. See the [local restart policy and proposed test](run-history.md#agreed-local-restart-policy).

#### Step 9 offline CLI rehearsal

The owner selected line-delimited `stream-json` for the offline rehearsal. The [adapter](../src/Factory.Module.Execution/Features/Cli/ClaudeAdapter.cs) uses the [Claude Code print and output flags](https://code.claude.com/docs/en/cli-reference) with a fixed synthetic prompt. Its executable is always the test project's local stand-in. The adapter understands just the fixture's messages. The test never invokes Claude or reads provider credentials.

1. Workflow dispatches a normal synthetic registration. The harness explicitly selects the [CLI rehearsal](../src/Factory.Module.Execution/Contracts/ICliRehearsal.cs) for that ID with the mock worker off. Both processors lock the same attempt. Committing a `Starting` row in `execution.cli_runs` prevents another claim, including a pure mock.
2. Only the original caller may create the process. A second transaction protects launch and identity capture. If it rolls back after process creation, the original claim still exists. Recovery waits while the [launch session](#step-9k-automatic-offline-repair) holds the claim. An abandoned `Starting` row requires review because a process might have started.
3. The [Windows launcher](../src/Factory.Module.Execution/Features/Cli/WindowsAgent.cs) creates a detached process with a [handle list and child-process restriction](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute). It supplies direct file handles and an explicit environment containing only SystemRoot and the synthetic billing route. The original inspection and in-process candidate modes need no descendants. This limit would prevent a real agent from starting Git. Same-user files and network access remain unprotected.
4. Execution releases the lock between observations. On restart the [opt-in worker](../src/Factory.Api/CliRecoveryWorker.cs) scans unfinished runs and monitors them in separate scopes. It reopens each PID, checks the OS start stamp and image path against the saved identity and the fixed fixture path, and uses that handle for exit and deadline checks. The [checkpoint](run-history.md#offline-cli-checkpoint) explains record boundaries.
5. The final observation, attempt outcome, Outbox and EventLog commit together. In inspection mode, a successful result, exit zero and unchanged branch and SHA lead to `MockCompleted`. An interrupted inspection on an active project opens a recovery question. Only Stop is supported in this slice. It ends the task without signalling a possible unrelated writer. No answer can launch a replacement while external effects remain unresolved.

In the original inspection mode the stand-in has no remote or commit behavior. Reconciliation of real tools, uncommitted changes, pushed commits, PRs and billing remains ahead. The production adapter must check effective authentication independently of the output format. A CLI cost estimate alone cannot establish which credential was used.

#### Step 9b interrupted candidates

When the harness calls `RunCandidateAsync`, [Execution](../src/Factory.Module.Execution/Features/Cli/CliRehearsal.cs) records that the attempt may produce a commit. The original inspection mode has a null recovery field. Candidate mode starts with a local repository without remotes and no staged changes. The stand-in writes the two Step 8 source files and commits in-process, with the original no-child policy still active. A deliberate interruption leaves no result event from the CLI.

After the writer is gone, Execution checks the task worktree and the [agreed ownership rule](run-history.md#interrupted-candidate-evidence). It saves the reconciliation outcome and any attributed SHA with the interrupted attempt, Outbox and history. Workflow reads that durable result by task and attempt ID. It never substitutes the branch tip seen at event delivery. Uncertain ownership follows the existing human checkpoint. A known absence of new commits permits ordinary retry evaluation.

For a candidate, [Workflow](../src/Factory.Module.Workflow/Features/AttemptReportedHandler.cs) commits the pinned SHA, settings version and `VerifyRecovered` reaction with the Inbox claim. This continuation is the pending verification request. An opt-in [worker](../src/Factory.Api/RecoveredCandidateWorker.cs) polls separately from the startup process scan. This covers a controller crash between recording the request and running the check, and events that arrive after startup.

[Candidate review](../src/Factory.Module.Workflow/Features/CandidateReview.cs) holds a PostgreSQL session advisory lock for the attempt across the independent check. Competing recovery polls skip a busy attempt. No database transaction stays open across the build. Once a report exists, recovery leaves verdict delivery to the Outbox. A crash before report commit can repeat the build and leave unreferenced evidence. Only one committed report per attempt can drive Workflow. The original explicit Step 8 entry point cannot redirect a recovered check to another repository.

This applies only to the trusted fixture. A real agent can leave other writers, change Git configuration or create a remote PR. Those effects require separate reconciliation before enabling the same decision for a live provider.

#### Step 9c provider authorization

The owner chose mutually exclusive subscription and API-key authentication. Supplying the selected API key authorizes paid use in API mode. No additional spending flag is required. A project asking for subscription billing cannot switch to API authentication because a key happens to be present.

[Workflow](../src/Factory.Module.Workflow/Features/ProviderAuthorization.cs) reads current project settings and asks the [synthetic probe](../src/Factory.Module.Execution/Contracts/IMockBillingProbe.cs) for the chosen provider slot. The probe distinguishes configured methods from the effective login. This distinction matters because [Claude Code authentication](https://code.claude.com/docs/en/authentication) documents how an environment API key can take precedence in print mode. Configuring both methods is a configuration error regardless of the active login.

The fixture models two exclusive routes.

- **Subscription.** Require the selected subscription, a matching login and no API key. As of Step 9d, the owner manages [usage credits](https://support.claude.com/en/articles/12429409-manage-usage-credits-for-paid-claude-plans), overages and automatic reload. The account probe has no fields for these controls. A chargeable subscription remains eligible. Unknown login or credential presence still pauses the task.
- **API.** Require explicit API mode, only the supplied key and a matching effective login. The synthetic API route does not go through the subscription quota scenario. The fixture records the route, never a credential.

[Dispatch](../src/Factory.Module.Workflow/Features/ContinuationDispatcher.cs) first reconciles lost registration replies. It checks new requests before reserving an attempt number. Execution owns the `IAttemptLaunchGate` contract. Workflow implements it so the mock processor and CLI can ask for a fresh decision without referencing Projects or changing task state. Execution holds the attempt lock during this call. Workflow checks that task, request, number, provider slot and registration still match. It commits the [check](run-history.md#provider-authorization-evidence) before the mock runs or the CLI launch claim is written. The decision does not prove a process started. A rollback of the later execution transaction requires another check.

Recheck restores the same pending operation. Before registration this means `Ready`. After registration it means `AwaitingOutcome` with the same attempt ID. The mock poller can pick it up again. The CLI harness must repeat its explicit start call. A stopped or still-paused task rejects launch. Reattaching to a surviving process and verifying an existing commit cannot start new agent work and need no new billing grant.

The default probe represents synthetic accounts with a single subscription login. Tests replace it to simulate other states. The probe has no live credential input. Its local read is short enough for the task lock. A real integration still needs to establish the effective credential method at launch, address changes between observation and process creation, and handle provider I/O outside long-running transactions.

#### Step 9d Claude Code preflight

The standalone [command](../README.md#inspect-claude-code-login) asks Execution for a read-only [report](../src/Factory.Module.Execution/Contracts/IClaudePreflight.cs). It exits before starting the web server, polling tasks or opening a database. Only the explicit command runs the installed CLI. There is no scheduled probe, HTTP route or model request.

The preflight separates three concerns.

1. **Default profile.** [Execution](../src/Factory.Module.Execution/Features/Cli/ClaudePreflight.cs) uses the native Windows or Linux executable at a fixed path and an empty temporary working directory. It allows user settings and excludes project and local settings. The child receives only profile, system and temporary directory variables and a flag to [suppress optional traffic](https://code.claude.com/docs/en/env-vars). Trust in the local binary, user settings and applicable managed policy is assumed.
2. **Credential inputs.** [The interpreter](../src/Factory.Module.Execution/Features/Cli/ClaudeStatus.cs) compares the profile with the presence of known parent credential and override variables. For example, a saved Claude login and a shell API key conflict even if [print mode](https://code.claude.com/docs/en/authentication) would silently select the key. A different configuration directory makes the baseline inconclusive. This is a partial conflict detector. The absence of a conflict cannot prove that a helper, managed setting or other credential source will leave a future launch unchanged.
3. **Billing.** The documented [status command](https://code.claude.com/docs/en/cli-reference) reports authentication. The tested version provided no authoritative state for [usage credits and automatic reload](https://support.claude.com/en/articles/12429409-manage-usage-credits-for-paid-claude-plans). The owner chose to leave these decisions at the provider. The factory ignores any such fields. If the provider continues on credits, the factory receives no quota interruption to handle. A real quota refusal still enters the configured quota policy.

The diagnostic has no selected project or account binding and cannot satisfy the Workflow launch gate. Its report cannot become a mock authorization. For a future API run, supplying the sole selected key in API mode already grants spending approval. Establishing which credentials the process would actually use remains necessary.

#### Step 9e owner-selected accounts

The owner chooses which provider account to use. The factory never captures an account ID, pins a reservation to an identity or compares users across launches. A different user under the same billing method causes no pause. The owner is responsible for which account receives project data and charges.

The synthetic `Primary` and `Secondary` slots select the configured provider for the quota exercise. The [launch gate](../src/Factory.Module.Workflow/Features/AttemptLaunchGate.cs) checks the current project mode and credential method for the requested slot. A report for a different slot cannot establish the method for this one. Subscription and API-key authentication remain mutually exclusive.

The [Windows launcher](../src/Factory.Module.Execution/Features/Cli/WindowsAgent.cs) supplies the authorized method in `FACTORY_MOCK_ROUTE` and retains `SystemRoot`. The [stand-in](../tests/Factory.ClaudeStandIn/Program.cs) reports that method in its first complete record. The test can observe the route without accessing any credentials. Recovery continues to check the operating system process identity, task workspace and Git evidence independently of provider login.

#### Step 9f surviving tools

The owner chose to let an identified tool finish within the original attempt deadline. A CLI exit alone cannot establish that the worktree is idle. Only [the delegated rehearsal](../README.md#check-a-surviving-tool) changes the original child restriction. It exercises one trusted, local writer and no remote.

1. **Claim.** [Execution](../src/Factory.Module.Execution/Features/Cli/CliRehearsal.cs) persists `ToolPending` before launch. The [launcher](../src/Factory.Module.Execution/Features/Cli/WindowsAgent.cs) creates a named Windows [job object](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects) for this attempt and assigns it at process creation using [the job-list attribute](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute). A name collision fails launch. The fixture inherits a query-only job handle alongside its three file handles. No kill-on-close flag is used.
2. **Identify.** The stand-in starts one [detached writer](../tests/Factory.ClaudeStandIn/FixtureWriter.cs) from its own image. Its first complete record binds the writer PID and creation time to the attempt. The parser checkpoints these fields together with the byte offset. The writer holds the inherited job handle through controller downtime.
3. **Wait.** After CLI exit, a live writer must be the sole active member of the expected job, with matching creation time and executable path. Execution commits `WaitingForTool`, releases its row lock and polls again. Startup scans include this state. No outcome is published while waiting. The same open process handle is used for any deadline stop. Unknown identity leaves the process alone.
4. **Reconcile.** When the recorded writer is gone and the job has no active member or no longer exists, apply the [existing Git rule](#step-9b-interrupted-candidates). A confirmed deadline stop also requires an empty job. An uncertain observation leads to a recovery question. An interrupted attempt can yield a valid commit even if the CLI exit code was lost.

The writer does not start other tools. The fixture's output alone is never permission to kill a process. Same-user file access, concurrent unrelated writers, detached services, untrusted output and remote effects require separate controls. A process group by itself cannot establish repository ownership.

#### Linux execution and recovery

The [Linux launcher](../src/Factory.Module.Execution/Features/Cli/LinuxSpawn.cs) uses glibc [posix_spawn](https://man7.org/linux/man-pages/man3/posix_spawn.3.html) to create a fresh session with the CLI as leader. It sets the working directory and connects all three files before the executable starts. The only environment entry is `FACTORY_MOCK_ROUTE`. The apphost and login diagnostic use extensionless filenames. The optional diagnostic receives HOME and the traffic suppression flag.

The [Linux monitor](../src/Factory.Module.Execution/Features/Cli/LinuxAgent.cs) opens a [pidfd](https://man7.org/linux/man-pages/man2/pidfd_open.2.html) and compares the case-sensitive image path and [start ticks since boot](https://man7.org/linux/man-pages/man5/proc_pid_stat.5.html). The existing creation columns store this native stamp on Linux and FILETIME on Windows. The private attempt directory records the boot ID and PID namespace. A different or unreadable scope prevents reuse of a saved PID. Deadline enforcement uses the [same descriptor](https://man7.org/linux/man-pages/man2/pidfd_send_signal.2.html) and confirms exit.

The [session check](../src/Factory.Module.Execution/Features/Cli/LinuxSession.cs) verifies the surviving writer's session, exact writer arguments, start stamp and executable and looks for additional live session members. A changed scope, extra member or mismatch pauses recovery. Inspection and candidate modes also require an empty session before releasing work. The Linux check assumes a trusted fixture, visible procfs and no escaping descendants. Windows enforces its original child policy at creation. Neither fixture is an isolation boundary for a live agent.

After controller death, the new Linux process can observe termination but cannot [wait for a non-child's exit status](https://man7.org/linux/man-pages/man2/waitpid.2.html). The read-only rehearsal records `ExitUnknown` even with a complete result. Candidate and tool modes can still independently verify an attributable commit after the session empties. The [Docker test](../README.md#run-the-linux-rehearsal-in-docker) kills the controller inside a running container. Whole-container replacement and persistent storage need separate deployment tests.

#### Step 9g interrupted pushes

The explicit `RunPushAsync` rehearsal permits one [fixture remote](../src/Factory.Module.Execution/Features/Cli/FixtureRemote.cs). Both fetch and push must point to the bare `remote.git` under the trusted temporary root. The assigned branch is `refs/heads/factory/<taskId>`. Candidate and tool rehearsals still reject configured remotes. The stand-in uses one non-force refspec and no child process.

Before launch, Execution requires the remote branch to be absent or equal to the local start A. It saves the remote baseline with the launch claim. A mismatch rejects the call before starting a writer. After an interruption, confirm that the writer is gone, inspect the assigned local branch and read the bare repository directly. A stale local tracking ref or CLI output cannot settle a remote effect. Require the [same direct child and attempt marker](#step-9b-interrupted-candidates) even when the remote has the local SHA.

The owner chose to verify an eligible B locally when the remote remains at its baseline. [Publication evidence](run-history.md#interrupted-push-evidence) and the interrupted outcome commit with the original event. Workflow pins B for the existing checker. A changed destination, unexpected remote movement or failed inspection leaves recovery uncertain and the task waiting for review. Recovery has no push operation.

The database transaction cannot freeze Git refs. Each observation describes a point in time. Recheck the intended remote and exact SHA before a later PR or merge action. This trusted local rehearsal covers neither remote service identity nor concurrent changes by untrusted writers.

#### Step 9h draft PR recovery

Only `RunDraftAsync` opts into the [local PR fixture](../tests/Factory.ClaudeStandIn/FixturePullRequests.cs). It extends the push rehearsal. The agent publishes a commit and opens or updates the draft before reporting a result. The service stores its response independently of PostgreSQL. The test can kill the controller after the response changes while the launch claim still says `Pending`.

Before launch, Execution finds the most recent draft number recorded for the task across attempts. It checks the repository root, remote tip and [current draft identity](../src/Factory.Module.Execution/Features/Cli/FixtureDrafts.cs). A conflict rejects the explicit launch call. The claim saves the starting number and the adapter passes that number to the writer. If a known draft disappears after the check, the writer cannot replace it.

On restart, first reconcile writer ownership, local provenance and the actual Git branch as in Step 9g. Read one complete task-scoped query response. Require one open draft for this fixture repository, the exact task head, base `refs/heads/main`, the observed remote SHA and any known number. Multiple entries, a changed identity or a missing known draft require review. The owner chose to verify an eligible commit when the first query returns a valid empty list. Record the draft as unconfirmed. Failed reads never establish absence.

The recovery path only reads the service. It commits [draft evidence](run-history.md#draft-pr-evidence), the interrupted outcome and the staged event together. A failed check can lead to another authorized attempt on the same draft. Verification evidence stays attached to each candidate SHA. No PR transition or merge follows from a pass.

The fixture uses a single trusted writer and a complete response file per task. It does not simulate concurrent hosted writes, pagination, authentication, provider visibility delays or branch protection. A live adapter needs a fresh identity and SHA check before any later remote action.

#### Step 9i completed writers

Execution records two independent facts. A clean stream and observed exit zero establish `Completed`. The [Git reconciliation](../src/Factory.Module.Execution/Features/Cli/CliRehearsal.cs) establishes which commit, if any, the writer produced. Execution saves both observations before publishing the outcome. The writer can report success without producing an eligible commit.

The optional `AttemptReported.ExpectsCandidate` flag comes from the launch mode. It defaults to false for older events, pure simulations and inspections. A completed writer always enters the same reconciliation path as an interrupted attempt. This keeps a missing or ambiguous observation from falling through to `MockCompleted`. A confirmed unchanged HEAD permits retry evaluation. Uncertain changes pause the task with the CLI outcome intact.

The existing `VerifyRecovered` reaction means the SHA came from Execution's durable observation. Both outcomes reuse the [Step 9b worker](#step-9b-interrupted-candidates), lock and evidence checks. Only the matching independent verdict can advance the task to `Verified`. The [two-attempt rehearsal](../README.md#check-a-completed-writer) explicitly launches the repair after Workflow authorizes registration.

#### Step 9j repair feedback

The [launch gate](../src/Factory.Module.Workflow/Features/AttemptLaunchGate.cs) combines two decisions under the Workflow task lock. Provider authorization checks the current settings and credentials. For a writer following a checked candidate, Workflow also checks whether the previous failure applies to this checkout. Only the immediately preceding continuation on this task can supply feedback. An inspection, a pure mock or a retry after no commit receives no repair instruction.

For example, B failed the exact output check. A new controller receives the starting SHA from Execution. Workflow matches it to B, loads the report by the previous attempt ID, checks project, task, verification configuration, verdict and versions, and asks Verification to recheck the evidence digest. A changed tip, missing evidence or unrecognized failure triggers the existing recovery question. Authorization of the provider alone cannot start the repair.

Workflow maps the two known failures of `synthetic-output/v1` and `two-file-dotnet/v1` to an enum owned by Execution. The [adapter](../src/Factory.Module.Execution/Features/Cli/ClaudeAdapter.cs) renders fixed public text and the full starting SHA. No diagnostic string, private example or evidence path enters the prompt. This limits the information conveyed in the request. Same-user filesystem access remains a separate isolation concern.

The stand-in checks B again before writing. Its marked child C still needs its own independent build and output check. The [feedback tests](../README.md#check-repair-feedback) explicitly invoke each launch.

#### Step 9k automatic offline repair

The [recovery worker](../src/Factory.Api/CliRecoveryWorker.cs) finishes its startup scan before polling for a repair. The test host must supply `Factory:CliRepairTaskId` alongside recovery, with the pure mock disabled. The API checks for the fixed stand-in before starting any worker. With no selected task the worker exits after recovery. The independent verification worker continues to poll.

For example, B prints an extra newline. Verification publishes `Failed`. Workflow consumes the verdict and schedules attempt two. The controller stops. On restart the following steps use only the saved state and the selected task ID.

1. The [dispatcher](../src/Factory.Module.Workflow/Features/ContinuationDispatcher.cs) locks that task. It requires the immediately preceding attempt to have a reconciled local candidate, matching SHA and a processed verdict. The automatic path excludes first attempts, pure mocks, edits without a commit, tool runs, pushes and drafts.
2. For `Ready`, Workflow looks up any registration by request ID before checking whether it can create one. For `AwaitingOutcome`, it reuses the acknowledged attempt. Workflow releases its task lock before calling Execution. This lets Execution call the launch gate under the same task lock.
3. Execution takes an [advisory lock](../src/Factory.Infrastructure/Persistence/PostgresSessionLock.cs) for the attempt before opening the checkout. The gate checks current authorization, the starting SHA and the failed report. The rehearsal grants each new attempt one minute. The committed `Starting` row prevents duplicate launches even if the controller dies.
4. A competing startup scan can see `Starting` between the claim and PID commits. It tries the same lock without waiting inside the transaction. A busy lock means it should observe again. A free lock with no saved identity means the claim was abandoned. Pause for review, leaving any possible writer alone. The launcher releases the session lock after recording identity, before waiting for the process.
5. The existing outcome and verification workers handle C. A pass ends the loop. A new failed verdict schedules another evaluation against current settings. The task ID never overrides the attempt limit.

The [test setup](../README.md#check-automatic-repair) uses one trusted fixture database. The configuration check prevents mixing the two workers in a single host. It cannot stop a separate host running the pure mock against that database.

### Factory.Module.Verification

Verification selects the applicable checks, evaluates build and test results against the requirements, preserves evidence and issues a verdict. Each report identifies the exact commit SHA, the requirements version and the check suite version. Workflow uses the verdict to decide what happens next.

Run checks in a fresh worktree at the recorded SHA. Preserve evidence before removing the worktree. A new commit needs fresh verification. The checker can also recheck an existing commit without launching a coding agent.

After an interruption, Workflow requests [verification of a recovered candidate](run-history.md#agreed-recovery-of-candidate-commits) before dispatching another coding agent. The execution outcome and the verdict on the commit are independent. An interrupted attempt can yield a passing commit.

In the planned [KBD-01 experiment](KBD-01.md), the agent may finish successfully while the converter changes the prefix in `Hello Ghbdtn`. Execution reports a completed attempt. Verification rejects that commit because the required output is `Hello Привет`. Workflow decides whether to request a fix.

The module boundary assigns responsibility for the verdict. Protecting private checks and evidence requires separate access controls. Whether Verification uses Execution to launch live project checks remains open.

#### Step 8 candidate review

The owner selected a factory-owned build and exact output check for the rehearsal. [Execution](../src/Factory.Module.Execution/Features/ImplementationWorkspace.cs) opens one linked worktree on `factory/<task-id>` from a supplied base SHA. Reopening checks the repository, branch and base ancestry without resetting the index or files. The harness writes synthetic source and commits through Git. The mock runner still only reports an execution outcome.

1. [Workflow](../src/Factory.Module.Workflow/Features/CandidateReview.cs) reads the assigned branch's HEAD for a completed mock attempt. It saves the full SHA and current settings version on that continuation and enters `AwaitingVerification`. Repeating capture for that attempt cannot replace the saved SHA.
2. An explicit `CheckAsync` resumes from the database, including in a fresh service provider. [Verification](../src/Factory.Module.Verification/Features/CandidateVerifier.cs) creates a detached worktree at the saved SHA, checks its identity and cleanliness before and after the run, and saves [evidence](run-history.md#step-8-verification-evidence). Git, build and run happen outside database transactions.
3. [Workflow's subscriber](../src/Factory.Module.Workflow/Features/CandidateCheckedHandler.cs) matches the pending attempt, SHA, configuration and report to the event, then reads current project settings and checks evidence integrity. A pass sets `Verified` for the recorded commit. A failure schedules work for the usual dispatch checks. Inconclusive results or lost evidence put the task in `NeedsReview`. An inactive project blocks progress. Neither a merge nor another model call follows from a pass.

These are explicit in-process rehearsal calls. The registered project has no repository binding or configurable checker yet. The caller supplies the controlled repository. There is one automatic report per attempt. Step 9b adds automatic checks for interrupted synthetic candidates. Deliberate rechecks, a review resolution command and live CLI recovery remain future work.

#### Step 9l offline KBD-01 checker

[Verification](../src/Factory.Module.Verification/Features/Kbd01Check.cs) owns the expected bytes for 26 distinct [public examples](KBD-01.md). The [test executable](../tests/Factory.WorkflowTests/Kbd01Responses.cs) holds separate fixed responses. It receives a fixture selector and the input stream. No expected output, case name or verdict is sent to it.

Each example starts a fresh process. The checker writes UTF-8 bytes without a BOM, closes stdin and drains stdout and stderr separately. It compares raw stdout after exit. A reader that trims text or consumes a BOM could hide a defect. The checker stops on the first failure or inconclusive observation, preserving the preceding passes.

This internal rehearsal assumes a trusted childless executable. Each invocation gets 15 seconds by default. All expected answers fit in 256 bytes. Excess output is drained and discarded. A zero exit with excess output fails. A missing process, I/O failure, timeout or nonzero exit is inconclusive, following the synthetic run policy. Caller cancellation propagates. These limits apply only to the fixture.

The [standalone probe](run-history.md#kbd-01-checker-rehearsal) has no candidate SHA and cannot publish a verdict on its own.

#### Step 9m KBD-01 evidence by commit

The [integration test](../tests/Factory.WorkflowTests/Kbd01CandidateTests.cs) uses the Step 8 capture and delivery path. It registers a [test-only checker adapter](../tests/Factory.WorkflowTests/Kbd01Responses.cs) that passes the path of `responses.json` in the detached checkout to a trusted test executable. Git supplies only response data. Verification owns the expected bytes. The API still registers the two-file .NET build. No product code runs and no automatic writer receives KBD-01 feedback.

[CandidateVerifier](../src/Factory.Module.Verification/Features/CandidateVerifier.cs) takes both versions from the selected check, even if Git cannot create a checkout. Replaying a completed check requires the same project, task, attempt, configuration, SHA and both versions. Looking up an old report by attempt ID remains possible after a checker change.

In the rehearsal the branch moves to C before B is checked, then to D before C is checked. These moves deliberately test what Verification reads. The harness supplies the commits and explicitly dispatches a second mock attempt. It makes no claim about which writer produced the fix. Each verifier exits after committing the report and event. A fresh Workflow scope consumes the durable event and checks the [evidence](run-history.md#kbd-01-evidence-by-commit) before applying the verdict.

#### Step 9n Pinned verification

Assume a fully configured factory with all required checks installed. Both [explicit capture](../src/Factory.Module.Workflow/Features/CandidateReview.cs) and [CLI reconciliation](../src/Factory.Module.Workflow/Features/AttemptReportedHandler.cs) call `CaptureCandidate`. Workflow saves the commit SHA, configuration version, requirements version and checker version with `AwaitingVerification`. The CLI path commits the Inbox receipt with that change. Repeating capture keeps the original inputs.

For example, B needs the public KBD-01 rules and UTF-8 checker. After a restart the project might select the two-file .NET fixture. [Verification](../src/Factory.Module.Verification/Features/CandidateVerifier.cs) looks up B's saved pair among the installed checks before creating a worktree. A later selection cannot change B's acceptance criteria. Duplicate keys fail registration resolution and an unknown pair cannot fall back to another checker. There is no separate installation or waiting workflow.

The [verdict handler](../src/Factory.Module.Workflow/Features/CandidateCheckedHandler.cs) compares the saved pair with the message and report. Workflow still reads current project settings when acting on a verdict. Version labels identify trusted registered checks and do not attest to their binaries. See the [restart rehearsal](../README.md#check-pinned-verification).

#### Step 9o Project verification

[Projects](../src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) stores a named verification profile in each configuration revision. [Workflow](../src/Factory.Module.Workflow/Persistence/WorkflowTask.cs) maps the profile to a [version pair owned by Verification](../src/Factory.Module.Verification/Contracts/ICandidateVerifier.cs) at capture. This keeps Projects independent of installed implementations and prevents project settings from supplying executable commands. Registration order has no role in the decision.

| Profile | Requirements | Checker | Where installed |
| --- | --- | --- | --- |
| `TwoFileDotnetV1` | `synthetic-output/v1` | `two-file-dotnet/v1` | API and test controller |
| `Kbd01PublicV1` | `kbd-01-public/v1` | `kbd-01-utf8/v1` | Test controller with the fixed response adapter |

For a CLI writer, Execution can discover a commit before Workflow consumes `AttemptReported`. Workflow uses the settings it reads when handling that event. A later edit applies to the next capture. In the [two-project example](../README.md#check-project-verification), C earns a .NET pass while the prefix defect remains. Interpret `Verified` with its SHA and both versions. Comparing repair quality requires the same checks on both candidates.

Both fixtures can report `OutputMismatch`. Only a failed two-file check can supply a .NET repair instruction. The [automatic dispatcher](../src/Factory.Module.Workflow/Features/ContinuationDispatcher.cs) filters by the previous pair, then requires the .NET profile on new registration. The [launch gate](../src/Factory.Module.Workflow/Features/AttemptLaunchGate.cs) requires it again for any synthetic writer. A mismatch uses the existing Configuration question with Recheck or Stop. An already registered attempt survives a recheck. The pure mock and read-only inspection do not write files and have no profile restriction.

### Step 1 of the plan: project commands

[Project settings](../src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) can name a repository, base branch, setup command and checks (`ProjectCommandsV1`). They are part of the immutable settings version, outside the repository, so a commit cannot change the commands that judge it. The tests those commands run do come from the commit. The owner confirmed that this is by design and that holdout tests cover it.

[`ProjectCheck`](../src/Factory.Module.Verification/Features/ProjectCheck.cs) clones the repository, checks out the exact commit and runs the commands through the system shell, stopping at the first failure. It uses a clone rather than a linked worktree, because commands leave packages and build output behind and must not share the owner's `.git`. Committed files that the commands rewrote are recorded and do not change the verdict, as in a CI run.

Two callers use it. `ICommitCheck` judges any commit outside a task, such as the unchanged base. It writes evidence but no report. The task path pins the settings version at capture, and Workflow sends that version's commands in the `VerificationRequest`, so a later edit does not change how a captured commit is judged.

## Agreed database boundaries

Use one PostgreSQL database. Each business module owns its schema, internal EF Core `DbContext` and migrations. Other modules request data and changes through its public contracts. Keep shared messaging and history tables in a separate infrastructure schema.

This keeps ownership visible in code and migrations while retaining a local transaction across schemas. It costs a migration set per module. PostgreSQL permissions still need separate configuration if an OS or database access boundary is required.

Step 3 uses the following proposed physical names in the initial migrations. The ownership is agreed. Confirm naming with the owner before adopting the layout in a persistent database.

| Schema | Context | Responsibility |
| --- | --- | --- |
| `projects` | `ProjectsDbContext` | Project settings and configuration versions |
| `workflow` | `WorkflowDbContext` | Tasks, checkpoints and human decisions |
| `execution` | `ExecutionDbContext` | Attempts and agent process state |
| `verification` | `VerificationDbContext` | Checks, evidence references and verdicts |
| `infrastructure` | `InfrastructureDbContext` | Owns migrations for Inbox, Outbox and EventLog |

### Shared mappings and migration ownership

Each module context reuses the EF Core mappings for the same three infrastructure tables. Bind these mappings explicitly to the infrastructure schema and apply `ExcludeFromMigrations()` in the business contexts. Only `InfrastructureDbContext` creates or changes these tables through migrations. Each module continues to own the migrations for its business tables.

For an attempt completion, `ExecutionDbContext` tracks the attempt update, the Outbox message and the EventLog entry. Save all three together with one `SaveChangesAsync()` call. This operation needs only the Execution context. The background dispatcher delivers the event after commit.

**Step 3 migration checks.** The [shared mapping](../src/Factory.Infrastructure/Persistence/SharedTables.cs) binds `inbox`, `outbox` and `event_log` to `infrastructure` in all five contexts. Each schema has its own `migration_history`. EF records the excluded tables in each module snapshot but omits their creation from the migration. The initial business migrations are intentionally empty. The [offline and PostgreSQL checks](../README.md#check-migration-ownership) cover both the mappings and the resulting tables.

**Crash boundary.** If Execution committed the outcome first and stopped before queuing the message, Workflow could wait indefinitely for a completed attempt. Publishing first could instead trigger verification for an outcome that never committed. The shared mappings allow a single transaction. The [Step 4 migration](../src/Factory.Infrastructure/Persistence/Migrations/20261223120249_ProtectEventLog.cs) rejects updates, deletes and truncation of history. A privileged database owner can still change this rule.

**Rollback test.** A deferred EventLog constraint forces failure at commit. A fresh context reads the prior attempt state and finds no pending completion message or history entry. Retrying successfully saves all three. This uses a [test module](../tests/Factory.MessagingTests/TestModule.cs).

## Agreed module communication

Use direct calls through public module contracts when the caller needs an immediate answer. Use durable events to report asynchronous outcomes. A direct call that registers work returns once the request is accepted or rejected. The caller does not wait for an agent or checker to finish.

| Interaction | Mechanism | What the recipient learns |
| --- | --- | --- |
| Workflow asks Projects for settings | Direct call | Workflow receives the effective settings and their version together |
| Workflow requests an attempt or verification | Direct call | Workflow learns whether the request was accepted |
| Execution reports completion or quota exhaustion | Durable event | Workflow learns the outcome of a specific attempt |
| Verification reports a verdict | Durable event | Workflow learns which candidate was checked and what the evidence showed |

An accepted request and a completed attempt are different facts. A controller restart between them must leave enough information to recover pending work. SignalR can inform the dashboard about changes. Workflow must still progress when the dashboard is disconnected.

### Agreed explicit publication

Feature handlers explicitly select integration events, call the event writer and save changes. Domain entities enforce business rules and update their own state. Keep publication out of EF Core interceptors and `SaveChanges` overrides. There is no automatic collection of domain events.

The following sketch shows a successful attempt completion in a feature handler. The method names and contract fields are illustrative.

```csharp
attempt.Complete(result);

var completed = new AttemptCompleted(candidateSha);
var eventContext = new EventContext(projectId, correlationId, attempt.TaskId, attempt.Id,
    commandId, configurationVersionId);
EventWriter.StageForPublication(db, completed, eventContext);

await db.SaveChangesAsync(cancellationToken);
```

The handler chooses the public event and its payload. The writer uses the envelope factory to prepare the standard metadata once and adds a pending Outbox message and an EventLog entry with the same message ID to the supplied context. The handler saves the attempt and both entries together. The controller's background service delivers committed messages later.

**Step 7 integration test.** The [competing processor scenario](../tests/Factory.WorkflowTests/MockExecutionTests.cs) joins the committed attempt to EventLog by attempt and request IDs and to Outbox by message ID and payload. The publication failure case checks that a failed save leaves the outcome pending.

### Agreed delivery mechanism

Use a transactional outbox in PostgreSQL. Each publishing module saves its state change, the pending Outbox message and an append-only `EventLog` entry in the same transaction. For example, Execution commits an attempt outcome with its completion message and history entry. If the transaction rolls back, none of the three is visible.

The [standard event envelope](run-history.md#standard-event-envelope) connects the historical event and its deliveries by `MessageId`. The Outbox tracks pending delivery, the Inbox tracks processing by each handler and the event log preserves the timeline. Current state stays in relational tables.

An ASP.NET Core `BackgroundService` in the controller polls the outbox and dispatches committed events to handlers in the same process. Pending events survive controller restarts. The initial deployment needs no external message broker.

Delivery is at least once. If a handler commits its work and the controller crashes before recording successful delivery, the handler can receive the event again.

### Agreed duplicate handling and event context

Use a transactional Inbox with a unique key on `(MessageId, HandlerId)`. Each handler claims the message by inserting its receipt under that constraint. A committed receipt for this handler means it can skip the repeat delivery. Another handler can still process the same message. Commit the receipt, the handler's database changes and any new outbox events together. On failure, roll them back together so a retry can succeed.

Enforce business rules independently. Two different message IDs can describe the same attempt completion. Allow only one automatic verification request for that completion. A deliberate recheck of the same commit is a separate request. Actions outside PostgreSQL, such as launching an agent or creating a PR, still require recovery checks.

Include `TaskId` and `AttemptId` as queryable event metadata and carry them through to Inbox processing. Task events carry the task ID even before the first attempt. Attempt events carry both IDs. A project-wide event can have neither. These identifiers group related events for investigation. Many different events can belong to one attempt, so the Inbox key stays independent of both IDs.

### Step 4 delivery behavior

The [writer](../src/Factory.Infrastructure/Messaging/EventWriter.cs) uses a module-owned `IIntegrationEvent` contract with a stable source, type and version. It creates one envelope, serializes the payload once and stages both rows in the caller's context. A fresh staging call creates a new identity. Redelivery reads the existing Outbox row.

The [dispatcher](../src/Factory.Infrastructure/Messaging/OutboxDispatcher.cs) scans pending deliveries, one per message and handler, by occurrence time in pages of 50. It matches all three contract fields. Each [subscription](../src/Factory.Infrastructure/Messaging/EventHandling.cs) has a stable handler ID and a fresh scope. It inserts the receipt with `ON CONFLICT DO NOTHING` before invoking the handler. Competing inserts for the same key wait for the first transaction. A rollback releases the claim. A commit suppresses the other invocation. The handler uses the supplied context for its writes and any follow-up events. The subscription saves and commits them with the receipt.

The [migration](../src/Factory.Infrastructure/Persistence/Migrations/20261226110744_TrackOutboxDeliveries.cs) lists each contract's handlers in `infrastructure.outbox_routes`. A trigger inserts one row per route into `infrastructure.outbox_deliveries` in the publishing transaction. This gives the CLI and older controllers the same recipients. On upgrade, the migration compares existing messages with Inbox receipts once. It copies receipt times into completed deliveries and queues missing handlers even if the message already has a dispatch timestamp.

The [worker](../src/Factory.Api/OutboxWorker.cs) waits two seconds between polls. A partial index covers only deliveries with `delivered_at IS NULL`. The page cursor includes occurrence time, message ID and handler ID so a page can end between two recipients. An idle poll reads no message payloads or receipts.

After a handler commits, the dispatcher acknowledges its delivery in a short transaction. It locks the message row so concurrent acknowledgements agree on which one finishes last and sets `outbox.dispatched_at`. That timestamp is a compatibility summary. Only the delivery rows determine what to retry. If either the handler or its acknowledgement fails, other deliveries continue in the same poll. A committed Inbox receipt makes the next attempt safe.

For example, the [Python run](KBD-01-Python.md#why-the-task-needed-recovery) had a receipt for `workflow.candidate-checked` but lacked `workflow.task-checked`. Now each has its own delivery row, so an older controller that knows only the first handler leaves the second one pending.

**Deployment implications.** Keep handler IDs stable. A new or renamed handler needs a migration that adds its route, and it receives only later messages unless that migration also adds rows for earlier ones. A [test](../tests/Factory.WorkflowTests/DeliveryMigrationTests.cs) compares the migrated routes with the registered handlers. If a route exists but the worker lacks the handler, its delivery stays pending. If no route exists at publication, PostgreSQL warns and retains the message without a delivery row. Delivering it later requires an explicit backfill. There is no quarantine, backoff or strict ordering guarantee.

The [rehearsal](../README.md#check-event-delivery) forces the database failures below and rebuilds the service provider between polls. It simulates a lost acknowledgement with a database constraint. The [Step 7 rehearsal](../README.md#check-mock-execution) also kills a controller at a quota checkpoint and recovers it in a different process. A committed database receipt cannot guarantee a single external CLI launch or remote PR creation.

### Proposed recovery tests

Use a mock attempt that produces a candidate eligible for verification.

1. Stop the controller after the transaction commits but before delivery. Restart it and check that Workflow requests verification for the recorded commit without rerunning the coding agent.
2. Stop the controller after the verification request is accepted but before delivery is acknowledged. Restart it and check that redelivery leaves exactly one verification request for that completion.
3. Deliver the same message concurrently to one handler and once to a second handler. Check that each handler commits once and both receipts trace back to the same task and attempt.
4. Publish a second message ID for the same completion. Check that the business rule still prevents a second automatic verification request.
5. Fail a handler after inserting its receipt but before committing. Check that a retry can complete the work.

## Agreed stack

| Responsibility | Technology |
| --- | --- |
| Controller | C# and .NET 10 LTS with ASP.NET Core |
| Durable state | PostgreSQL, EF Core 10 and the Npgsql provider |
| Live dashboard updates | SignalR |
| Structured application logs | Serilog |
| Traces and metrics | OpenTelemetry |
| Automated tests | xUnit with ArchUnitNET for architecture checks |

## Worked example — answering a quota question

Under the agreed `AskHuman` policy, exhausting a subscription pauses the task. Suppose the owner selects another authorized subscription and the dashboard sends the answer twice. Only one continuation should be scheduled.

One possible implementation uses a single database transaction in Workflow. Check that the task is still waiting for this decision, close the pending decision and record work to resume only if the close succeeded. A duplicate answer finds the decision already closed. After commit, notify the dashboard through SignalR. If the notification is lost, the dashboard can reload the saved state.

Three different checks would teach us different things.

- A unit test checks that an unauthorized provider cannot be selected.
- A PostgreSQL integration test submits the same answer concurrently and checks that exactly one continuation was recorded. Starting an agent reliably after a crash is a separate recovery problem.
- An architecture test checks that the decision rules have no direct dependency on a provider CLI adapter.

Step 7 implements the quota checkpoint. `GetAsync` returns the latest question, its answer if any, task status, the last registered attempt ID and switch availability. Read status first. For automatic policies the latest question may still be the original answered prompt.

| Quota action | What releases or ends the pause |
| --- | --- |
| AskHuman | Only a valid quota answer. Generic Continue and Cancel are rejected. |
| WaitForReset | `ConfirmMockResetAsync` must identify the exhausted attempt. A stale signal leaves the pause intact. |
| SwitchProvider | A permitted alternate mock subscription is queued. A policy without an alternative falls back to asking. |
| Stop | The task ends and retains both attempts and decisions for inspection. |

The provisional `AllowSecondaryMockSubscription` flag defaults to false. With subscription billing, Primary is available and Secondary requires opt-in. A switch is checked at the answer and again at dispatch. Revocation in between leaves a blocked request with the version and reason. A later edit cannot automatically release a blocked task. No setting grants live provider access. SignalR, real quota detection and real reset signals remain open.

## Step 2 of the plan: a real agent

One run is one agent given one written task. [Step 3](#step-3-of-the-plan-the-full-loop) makes runs the attempts of a task. The [command line](../README.md#give-an-agent-a-task) can still start a run on its own.

| Stage | What happens | Where it can end |
| --- | --- | --- |
| Preparing | Clone the source, make the task's branch, remove the remote, run setup | Failed, Stopped, Lost |
| Running | Follow the agent's output file, enforce the time limit and stop requests | |
| Collecting | Inspect the clone with Git and store the commit | Finished, Unfinished, Failed, TimedOut, Stopped |

**The agent is one replaceable part.** [`ICodingAgent`](../src/Factory.Module.Execution/Features/Agents/ICodingAgent.cs) has two duties: say how to launch the agent for an assignment, and translate one line of its output into the factory's terms. [Claude Code](../src/Factory.Module.Execution/Features/Agents/ClaudeCode/ClaudeCodeAgent.cs) is the only implementation. Codex needs a second folder and one registration line. An architecture test fails if anything else depends on a particular agent. The clone, the process, the limits, the leftover check and the record are the same for every agent.

**The agent does not depend on the controller.** The task is its standard input and its output goes to files. On Windows it runs in its own job object, which its children join. On Linux it leads its own session. A new controller identifies the process by number and start time, and on Linux also by boot and PID namespace, reads what it missed and carries on. Stopping ends the job on Windows. On Linux it ends the session and the descendants that left it.

**Git decides whether work is finished.** The agent's report can only count against it: an error or a crash fails the run even with a clean commit. The factory compares the clone with its state after setup, so files that setup changed are not blamed on the agent. Its own Git calls in the clone turn off hooks and file system monitors, which the agent could have configured there.

**Results are kept apart from the source.** A commit that builds on the starting one is fetched into `projects/<projectId>/candidates.git`. Clones are made from the source repository, which never receives unmerged work.

What remains open:

- A program that leaves the agent's job on Windows, or both its session and its parent on Linux, survives a stop.
- A run stopped or timed out has no cost figure. Claude Code reports cost only in its final message.
- Whether Claude Code still loads the user's own `CLAUDE.md` with only project settings is not documented and not yet tried.
- Step 12 runs the agent as another user. The factory's Git calls in the agent's clone then need more care than switching hooks off, because repository configuration can name programs to run.

## Step 3 of the plan: the full loop

A task takes written text to a verified commit through the [HTTP API](../README.md#take-a-task-to-a-verified-commit). Workflow owns the task in [its own tables](../src/Factory.Module.Workflow/Persistence/FactoryTask.cs), apart from the rehearsal's, so the rehearsal can later be removed without touching it.

```mermaid
flowchart LR
    ToDo -->|checks pass on the unchanged project| InProgress
    InProgress -->|finished run| Checks
    InProgress -->|unfinished, failed or timed out| InProgress
    Checks -->|passed| Done
    Checks -->|failed| InProgress
```

[`TaskAdvance`](../src/Factory.Module.Workflow/Features/Tasks/TaskAdvance.cs) does the slow work: the first check, the agent's launch and the check of a commit. [Two event handlers](../src/Factory.Module.Workflow/Features/Tasks/TaskEventHandlers.cs) record how a run and a check ended and decide what follows. Both ends go through the Outbox, so a result survives a restart.

| Rule | Why |
| --- | --- |
| The project's checks run on the unchanged project first | A broken project or a wrong command would fail every attempt and cost money each time |
| Every attempt builds on the commit that passed that check | The base branch may move while the task runs |
| One clone for all attempts, with setup run once | An agent continues from the commits and edits left there |
| After a failed check the work must go beyond the judged commit | The same commit is never judged again as new work |
| After a run that did not finish, the commit need not move | Removing a leftover file can be all that was missing |
| The next agent gets the task and what was wrong, in a new conversation | The command, its exit code and the end of its output are what it can act on |
| The commit, settings version and check versions are fixed when the run ends | A later edit does not change how that commit is judged |
| The attempt limit is read at each launch. A `Retry` answer grants one more | Current settings apply, and a person can extend once |
| One task at a time | Tasks of one project do not yet share a branch, and subscriptions have limits. Step 14 runs several |

A task asks when the checks fail on the unchanged project, the attempts are used up, a commit cannot be judged, or a run cannot start or was stopped from the command line. The questions offer `Retry` or `Stop`.

What remains open:

- Without an attached [holdout](#step-5-of-the-plan-holdout-tests), a passing verdict covers only the project's commands, run on the tests in the agent's commit.
- A finished commit is stored separately, so the next task starts from the source's base without it. [Step 7.5](plan.md#task-merges-and-delivery) will let dependent tasks start from the integrated result.
- An exhausted subscription looks like a failed run. It uses up the attempts and then asks.
- Project settings cannot be edited over HTTP. A [setup task](#step-4-of-the-plan-the-setup-agent) can replace the commands.


## Step 4 of the plan: the setup agent

A [setup task](../README.md#let-an-agent-draft-the-commands) drafts a project's setup and check commands. Register the project with its repository only, and no coding task is accepted until the commands are approved.

```mermaid
flowchart LR
    ToDo -->|repository and base can be read| InProgress
    InProgress -->|finished run| Checks
    Checks -->|every command passes or the project fails one| HumanReview
    Checks -->|unusable draft| InProgress
    HumanReview -->|Retry after the project is fixed| Checks
    HumanReview -->|Reject with a comment| InProgress
    HumanReview -->|Approve or DropFailing| Done
```

It uses the stages, attempts, limits and questions of a coding task. What differs:

| Rule | Why |
| --- | --- |
| The agent's result is one committed file, [`factory-setup.json`](../src/Factory.Module.Workflow/Features/Tasks/SetupDraft.cs) | A draft belongs to one exact commit, and the factory reads it the same way for every agent |
| The factory runs the draft on the project's latest base commit in a fresh clone | The agent saying the checks pass proves nothing, and editing the project in its clone cannot make them pass |
| A project that fails a declared check blocks setup. Nothing is saved until the owner decides | The owner's rule of 26 December 2026. Work does not start on a project with problems |
| `Retry` runs the same commands again without an agent | A fix to the project needs no new draft and costs nothing |
| `DropFailing` is a separate answer from `Approve` | A check is never dropped by a routine approval |
| Each passing check is shown with the end of its output | A command can pass without checking anything. Only the person approving can see that |
| `Approve` or `DropFailing` saves a new settings version. The project itself is not changed | Later tasks use the commands with no setup agent |
| A rejection, or a retry when nothing could be a check, grants its own attempt | A person asked for it, so it does not use up the limit for failures |
| A project with no checks gets no coding task, and no commit of it can pass | Nothing checked must never read as passed |

The agent names each declared check as passing or failing, and the factory runs both lists to the end. A failure goes to the owner whatever the agent called the command, so an agent cannot remove a check after seeing it fail. `Reject` gives the agent what the owner saw.

No new event was needed. The factory runs the draft inside the task's own step, as it runs the first check of a coding task.

What remains open:

- One real agent has followed the [instructions](../src/Factory.Module.Workflow/Features/Tasks/SetupMessages.cs), on a small synthetic project. Larger projects are untried.
- The factory cannot know about a check the agent did not name.
- Draft commands, failing ones included, run with your user rights before you approve them.
- Approval cannot edit a command. Reject with a comment instead.
- A rejected draft is redrafted in the same clone, which does not receive later commits of the project. To have an agent read a fixed project again, stop the task and create a new setup task.
- A tool missing on the computer is only reported in the agent's notes.
- One command for setup. Chain steps with `&&`, or commit a script to the project.

## Step 5 of the plan: holdout tests

The [HTTP sequence](../README.md#judge-a-task-with-private-tests) uses two tasks. A `Holdout` task inspects the base and returns a draft in its final response. Execution persists the reply-only flag across restarts and never imports this run into the candidate repository. The CLI transcript and stored reply are sensitive. Protect the run directory, database and `holdouts/` together.

Workflow validates the [draft](../src/Factory.Module.Verification/Contracts/HoldoutSuite.cs) before asking for approval. Each check contains a verbatim requirement from the public request, one shell command with a `{script}` placeholder, a file extension and a UTF-8 test program. An unusable response consumes an attempt. A rejection with a comment grants another. Approval fixes the digest of the reviewed JSON. The question includes the path and digest only.

A coding task can reference an approved draft from the same project and inherit its request. Omitting the reference preserves the original public-only workflow. The draft ID and SHA-256 are fixed at creation. The checker version includes the digest, so another suite cannot reuse a report. A later settings change can affect project commands on the next candidate, independently of this digest.

The baseline runs only project commands because the requested behavior may still be missing. After those commands pass on the candidate, [Verification](../src/Factory.Module.Verification/Features/CandidateVerifier.cs) reads and hashes the approved file and runs each script in the disposable verification copy. A changed or missing suite gives an inconclusive verdict. A timeout or nonzero exit fails the requirement and stops the suite. Evidence records the public quote and exit status for each executed holdout. The event carries the version and verdict. Before a repair, Workflow checks the quote against the public request again.

Separation is logical. Commands and candidate code run under the same local identity and can inspect the verification copy. This does not defend against malicious code or an agent searching the host. Step 12 must test the actual permissions and restrict access to the controller.
