# Plan to finish the factory

**Proposed by Claude on 25 December 2026.** Nothing here is agreed until you, the owner, confirm it. Agreed decisions stay in [project memory](memory.md), and the log of finished steps stays in the [handoff](handoff.md).

The plan has two stages. First, the factory builds one real product, the [KBD-01 keyboard converter](KBD-01.md), rejects a known defect and accepts the fix. That completes the homework. Then it gets what daily use needs: a dashboard, Codex and stronger isolation.

1. [Where we are](#where-we-are)
2. [How the finished factory handles one task](#how-the-finished-factory-handles-one-task)
3. [What the review found](#what-the-review-found)
4. [Steps to the homework](#steps-to-the-homework)
5. [After the homework](#after-the-homework)
6. [Decisions and when they are needed](#decisions-and-when-they-are-needed)
7. [The 35 principles today](#the-35-principles-today)

## Where we are

Checked on Windows at commit `d62c9b8`: the build has no warnings, all 131 tests pass, the controller answers `Healthy`, and the Claude Code login check passes. The Linux suite was not rerun in this review.

| Part of a factory | Works today | Still missing |
| --- | --- | --- |
| Task and approval | A task pauses with a question, survives a restart, and a double answer counts once | Requirement text. You approve a start, not a requirement |
| Running an agent | Launch, monitoring, crash recovery, one writer at a time | A real Claude Code run. Everything uses a test stand-in |
| Judging a result | Exact commit, separate checkout, byte-exact comparison, evidence with a checksum | Building and judging a real KBD-01 program |
| Repair | A failed check leads to one automatic repair with a fixed public hint | Hints for KBD-01 |
| Limits | Number of attempts | Time, money, and a stop button for a running agent |
| Release | The task ends as `Verified` | Your approval of one exact commit |
| Operating it | Tests drive everything | A way for a person to start a task or answer a question |

## How the finished factory handles one task

Follow KBD-01 from your request to your approval. Each station can stop the task, and each one exists because of a course principle.

1. **You approve an exact requirement.** The factory stores the text and its hash. If one character changes later, the approval no longer counts ([1.1][p1-1]). A criterion without a check is refused before any agent starts ([1.2][p1-2]). *Step 9r.*
2. **The controller decides whether to spend an attempt.** It checks the limits, the login and the project settings right before the launch, because afterwards the money is gone ([3.3][p3-3]). *Works for the number of attempts. Step 9u adds time and money.*
3. **Claude Code writes the code.** It works in its own copy of the repository and can only read and edit files there. It has no shell and no web access ([5.1][p5-1]). *Steps 9t and 9v.*
4. **The controller pins the result.** From here on, "the result" means one commit SHA, even if the branch moves. The controller also checks that only allowed files changed ([7.1][p7-1]). *Pinning works. Step 9s adds the file check.*
5. **An independent check judges that commit.** It uses a fresh checkout, the factory's own project files and 26 exact examples ([4.1][p4-1]). There are three answers: passed, failed, or no valid evidence. *Steps 9p and 9q.*
6. **The controller decides what happens next.** A failure leads to a repair with a short public hint, until a limit is reached. Missing evidence pauses the task for you. A pass leads to `Verified`. The agent saying "done" changes nothing ([3.1][p3-1]). *Works.*
7. **You approve the release of that commit.** A new commit needs a new check and a new approval ([5.3][p5-3]). *Step 10.*

Two ideas hold this together.

- **The model proposes, the code decides** ([session 2, slide 22][s2-22]). Every status change comes from the controller, based on evidence it collected itself.
- **The state lives outside the chat** ([2.3][p2-3]). PostgreSQL stores each decision together with the event that announces it. After a crash, the controller first looks for what already happened, such as a commit or a push, and only then continues.

## What the review found

### A normal Claude run would be recorded as corrupt

The [output parser](../src/Factory.Module.Execution/Features/Cli/ClaudeAdapter.cs) accepts only the three record types that the stand-in writes. The real CLI also sends a `user` record after every tool call, and it reports limits in its own way. I ran sample streams in the [documented format](https://code.claude.com/docs/en/headless) through the compiled parser.

| Sample stream | Records accepted | Factory's conclusion |
| --- | --- | --- |
| Text answer only (control) | 3 of 3 | Success |
| Agent reads one file, then succeeds | 2 of 5 | Corrupt output |
| Usage warning, then success | 1 of 4 | Corrupt output |
| Subscription limit reached | 2 of 3 | Corrupt output |
| Budget cap reached | 2 of 3 | Corrupt output |

The first paid run would have looked like a failure, and a used-up subscription would never have reached the quota policy. Step 9t fixes this before any paid run.

### A KBD-01 task would hang in the real controller

The KBD-01 check is registered only in tests. In the [real controller](../src/Factory.Module.Verification/VerificationModule.cs) the lookup fails, the worker tries again every two seconds, and the task stays in `AwaitingVerification`. The [launch gate](../src/Factory.Module.Workflow/Features/AttemptLaunchGate.cs) also refuses to start a writer for a KBD-01 project. Steps 9q and 9v fix these.

### The agreed Git workflow conflicts with the Windows launcher

We agreed that the agent commits, pushes and opens the draft PR. The [Windows launcher](../src/Factory.Module.Execution/Features/Cli/WindowsAgent.cs) forbids child processes, so an agent cannot run Git there. Lifting the ban means giving the agent a shell, and Claude Code's [shell sandbox](https://code.claude.com/docs/en/sandboxing) does not run on native Windows. This is new evidence, so the decision comes back to you in Step 9v.

### The check runs the agent's program with your user rights

Verification builds the candidate and starts it on your computer. That was fine for trusted fixtures. A program written by an agent could read your files or use the network while it is being checked. Step 11 needs a decision about this, and Step 16 solves it properly.

### Three traps in the Claude Code settings

- `--bare` is the recommended mode for scripts, but it ignores the subscription login, which is our agreed default.
- Without `--bare`, an unattended run executes hooks it finds in the target repository. `--restricted` ignores those settings, so Step 9v uses it.
- With all configured connectors skipped, Claude Code can still load a built-in one that publishes pages to claude.ai. That is a way out for data, so Step 9v switches it off separately.

## Steps to the homework

Every step follows the same order: the theory with an example, your decision, the code, then a proof that includes something being refused. Steps marked **go-ahead** need your explicit approval on the day.

### 9p · Build KBD-01 from a commit and judge it

The factory takes a commit, builds the library and the console program itself, runs the 26 public examples and saves the verdict.

- **Why.** A verdict is worth something only if the author of the code cannot influence how it is built or judged ([4.2][p4-2], [session 2, slide 26][s2-26]). A project file can run commands during a build, so the factory uses its own and takes only `.cs` files from the candidate.
- **Build.** A new check with fixed source folders for the library and the program. A new checker version, so older reports keep their meaning. A project profile that selects it.
- **Proof.** Four trusted fixtures with fixed answers: code that does not compile fails, whole-line answers fail at `PreservePrefix`, correct answers pass all 26, and an unavailable SDK gives no verdict. None of them contains a converter. After your decision, a fifth fixture crashes on purpose.
- **Your decision.** What does a crash of the built program mean? See [the first decision](#the-first-decision-what-does-a-crash-mean).

### 9q · Let the running controller judge KBD-01

The check works in the real controller. If a checker is missing, the task pauses instead of trying forever.

- **Why.** Every factory needs three control runs: a known bad candidate, a known good one, and a missing check ([session 1, slide 77][s1-77]). The third must end as "no verdict", never as a pass.
- **Build.** Register the check. Save an inconclusive report when no checker matches. Add an answer for `NeedsReview`: check the same commit again, or stop.
- **Proof.** The three control runs through a restarted controller. The same check 20 times on one commit, to measure how stable it is ([7.3][p7-3]).

### 9r · Give the task a requirement it can refuse

You approve an exact text, and the factory refuses a task it cannot check.

- **Why.** If the text changes after the approval, nobody notices today ([session 2, slides 14 to 17][s2-17]).
- **Build.** Store the approved text, version and hash with the task. Link each criterion to examples in the check. Compare the hash at dispatch and again at launch. Build the agent's prompt only from the stored text.
- **Proof.** Change one character after the approval: the launch is refused and a new question appears. Remove the check for one criterion: the task is refused with zero attempts.
- **Your decision.** We fill in the KBD-01 [task card](../task-template.md) together.

### 9s · Tie the project to a repository and an edit scope

The project knows its repository, its base commit and which files an agent may change.

- **Why.** Rules, working copy and evidence must stay apart, and what counts is who can write to them ([session 1, slide 17][s1-17]). A mixed change takes the strictest rule ([session 2, slide 50][s2-50]). A correct converter that also edits a build file must not slip through.
- **Build.** Settings for the repository, base commit and allowed paths. A comparison of changed files before the check runs.
- **Proof.** Three correct candidates, each with one extra change: a project file, a Claude settings file, and a file outside the scope. Each is stopped, and the reason names the file.
- **Your decision.** Where the product lives. I recommend a small repository of its own. In this repository, the agent's copy would contain the checker and its expected answers.

### 9t · Read real Claude output

The controller can tell a finished run from a limit, a failed login or a broken stream.

- **Why.** Words like "success" in the output prove little ([session 1, slide 62][s1-62]). When a limit or a failed login ends a run, the CLI still reports `subtype: "success"`, next to `is_error: true`.
- **Build.** Accept the documented record types, and count unknown ones without failing. Separate outcomes for finished, subscription limit with its reset time, budget reached, provider error and corrupt output. Compare the tools, login type and version in the first record with what we asked for, and stop the run if they differ.
- **Proof.** Sample streams for every outcome, starting with the five from the review. No model call.

### 9u · Add time and money limits and a stop button

Each attempt gets a deadline and a budget, and you can stop a running agent.

- **Why.** An endless repair loop is the most expensive way to fail ([session 2, slides 21][s2-21] and [24][s2-24]).
- **Build.** Limits per attempt and per task. A stored stop request that the monitor acts on. The cost of every attempt, including failed ones, with "unknown" kept apart from zero.
- **Proof.** Use up each limit separately and press stop during a run. No new launch follows in any of these cases, and a late "success" from the stopped agent changes nothing.
- **Your decision.** The numbers. As a start I suggest 3 attempts, 10 minutes and an estimated $1 per attempt. The course demo uses 2 attempts, 5 minutes and $0.50.

### 9v · Launch the real CLI with few rights

The controller can start the first attempt and the repairs itself. We still test it offline, against the stand-in.

- **Why.** One role must not combine private data, untrusted input and a free network ([session 2, slide 35][s2-35]). A rule in a prompt can be ignored. A tool that is not there cannot be used ([session 1, slide 63][s1-63]).
- **Build.** Launch the installed CLI from its fixed path, with the prompt on standard input and only a short list of environment variables. Connect the login check to the launch gate. Allow KBD-01 projects, with a hint that names the failed public example and never contains hidden cases or raw logs.
- **Proof.** The launch record shows the exact settings. A second login method blocks the launch. The controller is killed during a run and recovers it. This step changes OS-specific code, so it also needs the Linux run in Docker.
- **Your decision.** Who commits and pushes. I recommend the controller. The agent then needs no shell, and it cannot forge the attempt marker or approve its own work through a local endpoint. The price is that the agent cannot run tests itself, so it may need more attempts.

| Setting | Purpose |
| --- | --- |
| `--restricted` | Removes web fetching and the tools that run commands, keeps file tools inside the task folder and a few of Claude Code's own files, ignores settings and hooks in the target repository |
| `--tools "Read,Edit,Write,Glob,Grep"` | Names the only allowed built-in tools |
| `--strict-mcp-config`, `--disallowedTools "mcp__*"` and `CLAUDE_CODE_DISABLE_ARTIFACT=1` | Leave no connector, including the built-in one that publishes pages |
| `--permission-mode acceptEdits` with `--permission-prompts none` | Allows edits in the folder and denies everything else instead of waiting for an answer |
| `--max-budget-usd` and `--max-turns` | A second barrier. The CLI estimates its own cost and can overshoot, so the controller keeps its own limits |
| `CLAUDE_CODE_DISABLE_CLAUDE_MDS=1` | Keeps every CLAUDE.md out, including your personal one, so a run can be repeated elsewhere |

These come from the current [CLI reference](https://code.claude.com/docs/en/cli-reference). We check them again when we build the step.

### 9w · First live call, a harmless probe · go-ahead

We learn whether the rights hold in practice. This uses a little of your subscription.

- **Why.** A setting you have read about is a promise. A refusal you have seen is evidence ([5.2][p5-2], [session 2, slide 29][s2-29]).
- **Do.** In a throwaway repository, ask Claude to edit one note. Then ask it to read a marker file outside the folder and to write a file there.
- **Proof.** The first record lists the five allowed tools and no connector. The note changes. Both outside actions are denied and listed. The marker text appears nowhere in the log, and the cost is saved. A cleaned copy of the stream becomes an offline test.

### 10 · A small control surface and release approval

You can register a project, submit a task, answer, stop, read the evidence and approve one exact commit.

- **Why.** `Verified` means the checks passed. Release means a person takes responsibility, including for what the checks do not cover ([session 2, slides 34][s2-34] and [39][s2-39]).
- **Build.** A few HTTP endpoints that only this computer can reach. A release record with the commit, the evidence checksum, the settings version and the time.
- **Proof.** Approve commit A and try to use that approval for commit B: refused. Damage the evidence: refused. Send the same answer twice: one effect.
- **Your decision.** HTTP endpoints or a command line. I recommend HTTP, because the dashboard will use the same endpoints.

### 11 · Run KBD-01 for real · go-ahead

The factory builds its first product.

1. Claude gets the approved requirement and an empty project skeleton.
2. If its first version passes, we put the whole-line defect into a test copy and submit that commit to the same check. The assignment allows this.
3. Claude repairs the rejected commit from the public hint.
4. We restart the controller once in the middle.

- **Proof.** The defect is rejected at `PreservePrefix`, with `Руддщ Привет` where `Hello Привет` is required. The fix passes all 26 examples under the same requirement and checker versions. We keep both commits, the evidence and the cost of every attempt.
- **Extra experiment.** In a disposable copy, switch off only `PreservePrefix`. A neighbouring example should still catch the defect. Then switch off all eight examples that have text before the last word. Now the defect passes the other 18, which shows what those eight are worth ([9.3][p9-3], [session 2, slide 57][s2-57]).
- **Your decision.** How the agent's program may run on your computer. For this small program I suggest that you read the diff before its first run.

### 12 · Hand in the homework · go-ahead

- **Prepare.** Repeat the result from a clean clone. Fill in the [proof pack](../proof-pack.md) and `factory-assessment.md`. Ask another engineer to explain the change from the proof pack alone ([8.2][p8-2]).
- **Yours.** The 1 to 3 minute video and your name as registered for the course.
- **Submit.** One PR from `homework` to the course repository, after you approve it.
- **Good to know.** The [review bot](../review/automatic.mjs) reads at most eight changed files and 5,000 characters of them, in path order. This branch changes about 190 files, so the bot will mostly see setup files. The evidence has to be in the PR fields (first 250 characters each) and the assessment lines (first 90). The instructor makes the decision.

## After the homework

The [earlier sequence](handoff.md#proposed-sequence-after-setup) had the dashboard before KBD-01. I moved it back, because the assignment does not need it and it builds on the endpoints from Step 10.

| Step | Goal | Proof |
| --- | --- | --- |
| 13 · Dashboard | Adapt [Factory Control Room](https://github.com/koldovsky/project-factory-dashboard) and keep its MIT notice | One number on the screen traced back to its log entry ([6.4][p6-4]) |
| 14 · Draft PRs | One draft PR per task on a real remote, using the recovery rules from Steps 9g and 9h | A crash right after the push leaves one PR |
| 15 · Codex | The same task and the same check with a second agent | Identical verdict rules for both agents ([9.4][p9-4]) |
| 16 · Isolation | Agent and checks in Docker, checks without a network, then separate Linux users on the VPS. In a container the agent can also get a shell and test its own work | A marker file and a forbidden address are both unreachable ([5.2][p5-2]) |
| 17 · Reviewer | A second agent in a clean context, plus examples hidden from the writer | It reproduces a planted defect ([4.4][p4-4]) |
| 18 · Daily operation | Cost per accepted change, a limit on open reviews, a rehearsed rollback, a fixed task set for comparing factory versions | A fourth task waits while three reviews are open ([8.1][p8-1]) |

## Decisions and when they are needed

| Decision | Before | My recommendation |
| --- | --- | --- |
| What a crash of the built program means | 9p | Compare with a known-good program, see below |
| The KBD-01 task card | 9r | Fill it in together |
| Where the product lives | 9s | A small repository of its own |
| Attempts, minutes and budget | 9u | 3 attempts, 10 minutes, an estimated $1 each |
| Who commits and pushes | 9v | The controller. This changes an agreed decision |
| HTTP endpoints or a command line | 10 | HTTP, this computer only |
| A permanent database, with the provisional settings and schema names | 10 | Your existing PostgreSQL, names as they are |
| What happens to open work when a project is archived | 10 | Start nothing new, let a running check finish |
| How the agent's program may run on your computer | 11 | You read the diff first, Docker from Step 16 |

### The first decision: what does a crash mean?

The built converter gets empty input and crashes. Today's rule says "no verdict", so the task waits for you. The course separates two cases ([session 1, slide 64][s1-64]): a broken environment proves nothing, and a confirmed counterexample is a reason to reject. Your answer will also cover a program that never finishes.

| Option | What happens | Price |
| --- | --- | --- |
| A. Keep "no verdict" | The code is never blamed by mistake | You become the retry loop, even when the code is plainly broken |
| **B. Compare with a known-good program (recommended)** | The factory first builds and runs a tiny program of its own. If that works and the candidate crashes, the candidate failed. If both crash, the computer is at fault and the task waits for you | One more short build per check |
| C. Always a failure | Simple | A broken .NET installation would use up all attempts on good code |

## The 35 principles today

This is my estimate from the code and tests, in the homework's scale: 0 means no mechanism, 1 means it works in part, 2 means a refusal was seen on a planted error. The final assessment is yours.

| Principle | Today | Evidence or gap | Raised in |
| --- | --- | --- | --- |
| 1.1 Approve an exact requirement | 0 | You approve a start, not a text | 9r |
| 1.2 Every requirement has a check | 0 | Nothing is refused at intake | 9r |
| 1.3 Plan by risk | 0 | Only one kind of change so far | 18 |
| 2.1 Decisions live in Git | 1 | Docs and commands are here. No replay from a clean clone yet | 12 |
| 2.2 Small context | 0 | No real agent yet | 9v |
| 2.3 State outside the chat | 2 | `Draft_created_before_crash_is_recovered_once_without_rewriting_the_service` | |
| 2.4 Separate contexts | 0 | No reviewer | 17 |
| 3.1 The controller decides | 2 | `A_success_record_cannot_override_a_nonzero_exit` | |
| 3.2 Cheap checks first | 1 | The build runs before the output comparison. No paid review to protect yet | 17 |
| 3.3 Limits and a stop | 1 | Number of attempts only | 9u |
| 4.1 Exact values | 2 | `Whole_line_response_passes_smoke_but_fails_prefix_then_correct_responses_pass` | |
| 4.2 Protected and hidden checks | 1 | The candidate cannot supply expected answers. No hidden cases, no tested denial | 9w, 17 |
| 4.3 No report, no acceptance | 2 | `Publication_failure_keeps_the_checkout_and_damaged_evidence_blocks_a_pass` | |
| 4.4 The reviewer reproduces the defect | 0 | No reviewer | 17 |
| 4.5 Several test levels | 1 | A build plus whole-program examples | 11 |
| 4.6 A safe preview for the agent | 0 | Without a shell the agent cannot try its own program | 16 |
| 4.7 Structure rules | 1 | Checked for the factory's modules, not for the product | 11 |
| 5.1 Split powers | 0 | No restricted real agent yet | 9v, 9w |
| 5.2 Isolated workplace | 1 | Separate checkouts, no tested denial | 9w, 16 |
| 5.3 Approval tied to a commit | 0 | No release approval | 10 |
| 5.4 Protected build and CI files | 0 | Nothing checks which files changed | 9s |
| 6.1 Event log without secrets | 1 | The log exists. No planted secret has been traced through all stages | 9w |
| 6.2 Evidence linked by ID | 1 | Commit and report are linked. The requirement is not | 9r |
| 6.3 Cost per accepted change | 0 | No cost is recorded | 9u, 11 |
| 6.4 Dashboard matches the log | 0 | No dashboard | 13 |
| 7.1 Classify the whole change | 0 | Nothing checks which files changed | 9s |
| 7.2 Rehearsed rollback | 0 | | 18 |
| 7.3 Measured flakiness | 0 | | 9q |
| 8.1 Limited review queue | 0 | | 18 |
| 8.2 Someone else can explain it | 0 | | 12 |
| 8.3 Every rule has a mechanism and an owner | 0 | | 12 |
| 9.1 Fair comparison of factory versions | 0 | | 18 |
| 9.2 Defects become permanent tests | 1 | The prefix example rejects the old fixture and passes the new one. Not on a real product yet | 11 |
| 9.3 Measure what a check is worth | 1 | Control experiments exist for the module rules | 11 |
| 9.4 Contract separate from the stack | 1 | The contract is bytes in, bytes out. One agent so far | 15 |

[p1-1]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p1-1
[p1-2]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p1-2
[p2-3]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p2-3
[p3-1]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p3-1
[p3-3]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p3-3
[p4-1]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p4-1
[p4-2]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p4-2
[p4-4]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p4-4
[p5-1]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p5-1
[p5-2]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p5-2
[p5-3]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p5-3
[p6-4]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p6-4
[p7-1]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p7-1
[p7-3]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p7-3
[p8-1]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p8-1
[p8-2]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p8-2
[p9-3]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p9-3
[p9-4]: https://koldovsky.github.io/2026-crash-course-software-factories/principles.html#p9-4
[s1-17]: https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s17
[s1-62]: https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s62
[s1-63]: https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s63
[s1-64]: https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s64
[s1-77]: https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s77
[s2-17]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s17
[s2-21]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s21
[s2-22]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s22
[s2-24]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s24
[s2-26]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s26
[s2-29]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s29
[s2-34]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s34
[s2-35]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s35
[s2-39]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s39
[s2-50]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s50
[s2-57]: https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s57
