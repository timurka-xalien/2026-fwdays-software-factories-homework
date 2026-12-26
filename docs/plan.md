# Plan to finish the factory

**Rewritten on 25 December 2026 after the owner changed the priorities.** The owner has confirmed the [direction](#the-owners-direction), [where agents and checks run](#where-agents-and-checks-run) and [how tasks merge](#task-merges-and-delivery). Other recommendations remain proposals until confirmed. The earlier plan, which put the homework first, is in Git at `11c0db7`.

## The owner's direction

1. Finish the whole factory first, including the control panel, holdout tests and work on large tasks. The homework comes after that.
2. The factory must build anything, in any technology and at any project size. New small and medium projects come first. Large existing projects follow once new ones work in production.
3. The keyboard converter ([KBD-01](KBD-01.md)) is the etalon. We build it again after changing the factory, to see that the factory still works.
4. New projects and large tasks go to an architect agent first. It writes a specification and splits it into tasks.
5. A model from another provider reviews specifications, task lists and code when one is available. The factory picks the model and reasoning level per task and decides which tasks need a person.
6. Unlikely failures wait until the factory works in production on arbitrary projects. Then we list and rank them.

## What the review found

The course's core ideas are built and tested: one commit is judged, not a branch, the check is separate from the agent, and a question survives a restart. However, no real task can go through the factory yet, and recent steps went deeper into recovery instead of closing that gap.

| To run a real task, the factory needs | Today |
| --- | --- |
| A way to say what to build | A task has no text. [Starting one](../src/Factory.Module.Workflow/Contracts/ITaskWorkflow.cs) takes only a project ID |
| A way for a person to use it | The only HTTP route is `/health` |
| The project's repository | [Project settings](../src/Factory.Module.Projects/Contracts/IProjectRegistry.cs) do not contain one |
| A real agent | The [launcher](../src/Factory.Module.Execution/Features/Cli/ClaudeAdapter.cs) can start only the test stand-in, with fixed prompts |
| Checks for any technology | Two built-in profiles, a two-file .NET program and KBD-01. The second is not connected to the controller |

Some of the rehearsal's rules would also block ordinary projects:

- A writing attempt is [refused](../src/Factory.Module.Execution/Features/Cli/CliRehearsal.cs) if the repository has a remote, unless it is one of the push rehearsals with a local test remote.
- The result must be exactly one commit that carries the attempt's marker.
- On Windows the agent cannot start other programs, so it cannot run Git, `npm` or tests.
- Agent output is limited to 1 MB per attempt, and each Git or build command to 60 seconds.
- A check that leaves files behind, such as `node_modules`, gives [no verdict](../src/Factory.Module.Verification/Features/CandidateVerifier.cs).

A third of the factory's code (1,395 of 4,181 lines, without migrations) launches and recovers the command-line agent, and 50 of the 94 database tests exercise it. All of that has only ever run the stand-in.

### What stays and what goes

| Keep | Replace once the new path works | Stop working on |
| --- | --- | --- |
| Versioned project settings | The built-in check profiles | Tracking a program that outlives the agent |
| Events saved together with state changes | The launchers' ban on starting other programs | Recovering a half-finished push or draft PR |
| Questions, answers and attempt limits | The stand-in's fixed prompts and markers | Proving who made a commit |
| Judging one exact commit in a clean checkout | The simulated billing accounts | A .NET installation that breaks during a check |
| Evidence with a checksum | | |

## How the finished factory works

**A new project.** You register it with a description, a statement of work and the technology stack. The factory plans it, shows you the plan, and builds it after your approval. See [planning a new project](#planning-a-new-project).

**One task.** Every task goes through the same stages, whether its result is code or a document.

| Stage | What happens |
| --- | --- |
| To do | The task waits for the tasks it depends on. The factory picks a [model and reasoning level](#choosing-the-model) |
| In progress | An agent works in its own copy of the project. The result is one exact commit |
| Checks | The factory runs the project's commands and the holdout tests. A failure goes back to the agent |
| AI review | A model from another provider reviews the commit. Blocking comments go back to the author |
| Human review | Only for tasks that [need you](#when-a-person-must-review) |
| Done | The controller has [merged the task](#task-merges-and-delivery) into the integration branch. Dependent tasks can now use it |

A task can stop at any stage to ask you a question.

### When the agent's work counts as finished

**Decided by the owner on 25 December 2026.** The agent commits its own work and removes its temporary files. The factory tells it to, and then checks:

- There is a new commit that builds on the starting one. The agent may make several.
- No tracked file is modified or staged, no untracked file remains and nothing is stashed. Files that `.gitignore` excludes are allowed.

If any of this fails, the work is unfinished and the factory runs the next attempt, in the same clone, naming what was left. That attempt counts towards the limit. Step 2 detects and reports unfinished work, and the automatic next attempt comes with Step 3.

**Any technology.** The factory knows nothing about .NET, Node or Python. A project tells it which commands to run:

```yaml
# Example settings for a TypeScript project
repository: https://github.com/me/shop
base: main
setup: npm ci
checks:
  - npm run lint
  - npm test
```

Exit code 0 means passed. Anything else, including a crash or a timeout, means failed. Before the first attempt, the factory runs the same checks on the unchanged project. If they fail there, the settings or the project are wrong, so it asks you and spends nothing on an agent.

## Steps

Each step ends with something you can use. **Go-ahead** means the step calls a paid model or changes something outside this computer, and needs your approval on that day.

### Stage 1 · One real task, in any technology

| Step | Afterwards the factory can | Proof |
| --- | --- | --- |
| 1 · Any project · **done** 25 December 2026 | Register a repository with its setup and check commands, and run them on a chosen commit | The same code judges a C#, a TypeScript and a Python sample. A broken test fails in each. [How to reproduce](../README.md#check-a-projects-own-commands) |
| 2 · Real agent · go-ahead · **done**, real model proven on Windows | Run Claude Code on a written task, follow its output, stop it on request or at a time limit, and record its cost | A one-file change arrives as a commit. Stop ends a running agent |
| 3 · Full loop · **done** 26 December 2026 | Take a task from text to a verified commit through the HTTP API. The stand-in also exercised automatic repair | Claude built KBD-01 in [C#](KBD-01-CSharp.md) and [Python](KBD-01-Python.md) in one attempt each. [Per-handler delivery](architecture.md#step-4-delivery-behavior) fixes the missed Python event. [Regression tests](../README.md#check-event-delivery) cover upgrades, retries and recovery without another agent run |

Step 3 is the first milestone. From there on, every change to the factory can be tried on real work.

Until Step 4, we write each project's setup and check commands by hand.

### Stage 2 · Setup, holdout tests and review

| Step | Afterwards the factory can | Proof |
| --- | --- | --- |
| 4 · Setup agent · go-ahead · **done** 26 December 2026 | Prepare a new project once. An agent drafts the setup script and check commands, you approve them, and every task reuses them. See [project setup](#project-setup) | A repository it has not seen passes its own checks after setup. The next task starts without a setup agent |
| 5 · Holdout tests · **implemented and proven offline** 26 December 2026 | [Attach approved private tests](../README.md#judge-a-task-with-private-tests) to a task. A failure tells the author which public requirement broke | The stand-in hardcoded the visible examples, failed the holdout and repaired the commit. The [Python replay](../README.md#replay-kbd-01) passed. Local filesystem access remains shared until Step 12 |
| 6 · Second provider · go-ahead | Run Codex as well as Claude Code, with the same task, limits and checks | The etalon passes with either one as the author |
| 7 · Review by the other provider · go-ahead | Send each result to a model from the other provider, return its comments to the author, and repeat until it accepts or the round limit is reached. See [review](#review-by-another-provider) | It catches a planted change that passes every test but does something nobody asked for. A disagreement that never ends reaches you |
| 7.5 · Automatic internal merges · **agreed** | Merge eligible tasks locally into the [integration branch](#task-merges-and-delivery) before dependent tasks start | A second task builds on the first task's change. A rejected change leaves the branch untouched. No push or PR occurs |

### Stage 3 · Control panel

| Step | Afterwards the factory can | Proof |
| --- | --- | --- |
| 8 · Control panel | Show task stages and merge status, and let you add projects, write tasks, answer questions, watch and stop agents, and read the diff, checks, review comments and cost | You take the converter from request to approval without a terminal |

### Stage 4 · Whole projects from a description

| Step | Afterwards the factory can | Proof |
| --- | --- | --- |
| 9 · Classification | Pick a model and reasoning level for each task, and decide which tasks need your review | A simple and a hard task get different models. A harmless-looking task that changes a login is sent to you |
| 10 · Planning · go-ahead | Turn a description into a reviewed specification and task list. See [planning a new project](#planning-a-new-project) | You reject one plan with a comment and approve the next. No coding starts before that |
| 11 · Building the plan · go-ahead | Create tasks from the approved list, start each after its dependencies have merged, give each agent only its part of the specification, and check the whole at the end | A small web application is built from one description |

### Stage 5 · Daily use

| Step | Afterwards the factory can | Proof |
| --- | --- | --- |
| 12 · Production container | Run in Docker with one Linux user per task and keep its data on the persistent volume | An agent is refused when it opens a holdout test and another task's folder. Work continues after the container is replaced |
| 13 · Delivery · go-ahead | Push the [integration branch](#task-merges-and-delivery), keep one external PR per top-level request, and merge into the target branch only after you approve the exact final commit | Several internal tasks produce one PR in your repository. A new commit requires fresh approval |
| 14 · Several at once | Run independent tasks in parallel up to a limit, queue their merges, handle conflicts, wait or switch provider when a subscription runs out, and notify you when needed | Three tasks run while a fourth waits. A task whose base changed passes checks again before merging |

**New projects are ready when** the etalon passes in three languages, Step 11's application is built, and the production factory has built one real internal tool for your team without anyone touching its code or database by hand.

### Then

- **Homework (proposed here).** By then most of the evidence exists: a rejected defect, an accepted fix, costs and a screen to record. What remains is the assessment, the video and one PR. The [assignment](../assignment.md) in this repository names no deadline, so please check the course page.
- **Existing projects.** See Stage 6.
- **Rare failures.** We collect them in the [parked list](#parked-until-the-factory-is-in-daily-use) and rank them by what really happened in use.

### Stage 6 · Large existing projects

**The owner decided on 25 December 2026** that this starts after new projects are fully supported and in production. The typical case is a large work project with many developers.

| Step | Afterwards the factory can | Proof |
| --- | --- | --- |
| 15 · Existing projects · go-ahead | Work in a large repository it did not create, follow its conventions, and keep up with changes other developers merge | One small and one large task finished as PRs in a repository you choose |
| 16 · Tasks from Jira · go-ahead | Pick up Jira tasks with a chosen label, and report the status and the PR back to the task | A labelled task becomes one factory task, even if Jira reports it twice. A task without the label is ignored |

The source of tasks is a replaceable part, so another tracker can be added later. Until then the control panel is the only source.

## The etalon

KBD-01 fits this role because its contract is plain text in, plain text out. The same examples can judge a converter written in any language. This also turns "the factory works with any technology" into something we can measure.

- The request contains some of the examples. Others stay out of the request and out of Git, as holdout tests.
- From Step 5 on, one command builds the converter from an empty repository and records the verdict, attempts, time and cost.
- We run it after each step that changes how agents run or how work is judged. It costs a real agent run, so a recorded agent answer covers everyday test runs.
- The converter is small, so it cannot show that large tasks work. Step 11's web application becomes the second etalon.

## Parked until the factory is in daily use

Until then one simple rule covers all of these: the attempt counts as failed, and the task is retried up to its limit or asks you.

- A tool or SDK that breaks in the middle of a task
- Someone else committing to the task's branch
- An agent forging evidence about its own commit
- A crash in the exact moment between a push and its confirmation
- Programs that keep running after the agent has ended
- Damaged evidence files, beyond the existing checksum

Three protections are not rare cases, so they stay: limits on time and attempts, holdout tests the agent cannot read in production, and no push or merge without the rights you gave.

## Decisions

| Decision | Before step | Recommendation |
| --- | --- | --- |
| Which database holds real work | 3 | **Decided:** a new database on your existing PostgreSQL, with its connection in `appsettings.json` |
| Default limits per attempt | 3 | **Accepted as proposed:** 3 attempts, 30 minutes each, adjustable per project. The Step 2 proof uses 5 minutes and Haiku, as the owner decided |
| What judges a task | 3 | **Decided on 26 December 2026:** the project's own commands. No checker written by hand for one project, because a generic factory cannot have one. Holdout tests (Step 5) and review (Step 7) add independence |
| Who writes holdout tests | 5 | Implemented as proposed. A separate agent drafts them from the public request and you approve |
| How the panel is built | 8 | Our own React screens for tasks, with the charts and layout of [Factory Control Room](https://github.com/koldovsky/project-factory-dashboard). Its task workspace is tied to its own engine |
| Rounds between author and reviewer | 7 | 3, then you decide |
| Whether "create the tasks" uses a model | 11 | [No](#planning-a-new-project), ordinary code |
| Whether Jira calls the factory or the factory asks Jira | 16 | The factory asks every minute or so. A webhook needs an address that Jira can reach from outside |
| How tasks merge | 7.5 | **Decided:** automatic local integration and [one external PR per top-level request](#task-merges-and-delivery) in Step 13 |
| Who pushes and opens the external PR | 13 | We propose that the controller handle publication as well as merging |

The earlier question of what a crash means is answered by the new priorities: a crash is a failed check.

## Task merges and delivery

**Agreed on 26 December 2026.** A top-level request is the work you submit, such as building a new expense tracker or implementing an issue in an existing repository. The architect can split it into many internal tasks. They share one integration branch and produce one external PR.

| Project | Integration branch | Example |
| --- | --- | --- |
| New project with its own repository | `factory/work-in-progress` | The skeleton, database and API tasks all contribute to `factory/work-in-progress` |
| Existing repository shared with other developers | `factory/<feature-name>` or `factory/<task-id>` per top-level request | `factory/export-reports` or `factory/TEAM-123` |

**Step 7.5 · Local integration.** Each agent commits in its own task clone. Only the controller advances the integration branch. It does so automatically once the combined result passes project checks, holdouts, AI review and any required human review. Step 9 adds risk-based selection for human review.

If the branch advances during the task, prepare a candidate against the new tip. Send conflicts back to an agent for resolution. Check and review the resulting SHA again before advancing the branch. A failed check or missing approval leaves the branch unchanged. Dependent tasks start from the integrated result. Step 14 adds a merge queue for parallel work.

**Step 13 · External delivery.** With permission to publish, push the integration branch and update the same PR for the entire request. Run final checks on the combined work. The controller may merge into the target branch only after you approve the exact final SHA. A changed SHA needs fresh checks and approval. Internal merges grant no permission to push, merge the external PR or release.

## Planning a new project

**The owner described this process on 25 December 2026.** Its use case is a new small or medium project. Planning uses ordinary tasks with the same stages as coding.

| Task | Result | Who works on it | Reviewed by |
| --- | --- | --- | --- |
| 1 · Write the specification | Requirements with acceptance criteria | The architect, for example Opus | The other provider, for example Astra |
| 2 · Write the task list | Tasks with their order, the criteria they cover, and their complexity and risk | The architect | The other provider |
| Your review | You approve both, or return either with comments | You | |
| 3 · Create the tasks | The tasks appear on the board | The factory's own code | A check that every listed task exists once |

- The specification and the list are files in the project's repository. Your approval therefore belongs to one exact commit, as with code.
- Checks run on documents too. Every requirement needs an acceptance criterion, every criterion needs a task, and the order must not contain a circle.
- **Task 3 needs no model (proposed).** The architect writes the list in a fixed format, so ordinary code can create the tasks. It costs nothing and cannot forget or reword one. The step still shows on the board.
- For a new project, the first created task builds an empty skeleton in the chosen stack, together with the [project setup](#project-setup). Holdout tests are drafted from the approved specification before coding starts.

## Review by another provider

The author and the reviewer come from different providers, in either direction: Opus writes and Astra reviews, or the reverse. This applies to specifications, task lists and code.

- The reviewer sees the request, the specification and the result, but not the author's conversation.
- It marks each comment as blocking or optional. Only blocking comments send the work back, otherwise two models can polish forever.
- After three rounds without agreement, you get both positions and decide.
- A reviewer can reject work that passed the checks. It can never pass work that failed them.
- If the other provider is unavailable, a different model from the same provider reviews in a fresh context, and the panel shows that.
- A project's settings name the providers that may see its code.

## Choosing the model

The architect rates every task it lists. The specification and the task list have a fixed high rating, and for a task you write yourself a small model suggests the rating. A table in the project's settings turns it into a model and a reasoning level. You can change the table or a single task.

| Rating | Example | Starting point |
| --- | --- | --- |
| None | Create tasks from an approved list | No model |
| Low | Change a text, add a field | Small model, low reasoning |
| Medium | A form with validation and tests | Middle model, medium reasoning |
| High | Write the specification, design a data model | Largest model, high reasoning |

If a task fails its checks twice, the next attempt moves up one level. The factory records cost and attempts per rating, so we can correct the table from real results.

## When a person must review

The project plan always needs you, and so does the final result. For the tasks in between, the factory decides from the plan and again from the actual changes, because a task can touch more than it announced.

| Sent to you | Why |
| --- | --- |
| Login, permissions, payments or personal data | A mistake is expensive |
| Database migrations and deleted data | Hard to undo |
| New dependencies, build, CI or check configuration | They can weaken later checks |
| Criteria that no automatic check covers | Nothing else proves them |
| The reviewers did not agree, or the limits were used up | The factory could not settle it |

Fixed rules make this decision. A model may add a reason to ask you, but it can never remove one. All other tasks finish without you.

## Project setup

**Agreed with the owner on 25 December 2026.** Agents never set up their own tools. The factory does it once per project.

| What | When | Who |
| --- | --- | --- |
| Git, Claude Code and common tools such as .NET, Node and Python | When the factory image is built | We do, in the Dockerfile |
| Tools one project needs, such as a specific .NET version | Once per project, and again if its setup changes | The factory runs the project's saved setup script |
| A clone and its packages, such as `npm ci` | At the start of each task | The factory, before the agent starts |
| Writing code and running tests | During the task | The agent |

When you register a project and give it a setup task, the setup agent reads files such as `global.json`, `package.json`, the README and the CI configuration. It drafts the setup command and the check commands and tries them until the unchanged project passes. If the project fails a declared check, nothing is saved and the task waits for you (decided by the owner on 26 December 2026). Fix the project and retry, or say explicitly to drop that check. You approve the result, and the factory saves it as a version of the project's settings. After that the factory runs the script itself. If a project needs a system package, the agent reports it and we extend the image. For an empty project you choose the technology.

```text
/data/projects/shop/tools/     shared tools, agents can only read them
/data/projects/shop/holdout/   agents have no access
/data/tasks/42/work/           the clone, only task 42's user can access it
/data/tasks/42/home/           the agent's conversation and settings
```

**Redeployment.** Replacing the container stops the running agents, but their files stay on the volume. The factory recreates the task's Linux user with the same numeric ID, finds the unfinished task in PostgreSQL, starts Claude Code in the same folder and resumes the saved conversation. Uncommitted edits survive.

## Where agents and checks run

**Decided by the owner on 25 December 2026.** Develop, debug and test directly on Windows. Production runs the whole factory in Docker, with a separate Linux user for each task.

| | Windows, development | Docker, production |
| --- | --- | --- |
| Agent runs as | You | A Linux user created for the task |
| Agent can reach | Everything you can. Accepted, because this is only a development environment | Its own work folder on the persistent volume. Not the holdout tests, not other tasks |
| Tools such as Node or Python | Installed on the computer | In the factory's image, or installed once by the [project's setup](#project-setup) and shared by its tasks |
| Holdout tests | They judge the result, but nothing hides them | Hidden by file permissions, and Step 12 proves it |

What this means for the steps:

- **The agent keeps running when the controller restarts (decided by the owner on 25 December 2026).** The new controller verifies the process, reads the output it missed and goes on following it. A time limit that ran out meanwhile is enforced then. Step 2 needs this on Windows and Linux.
- **The agent may run any command (decided by the owner on 25 December 2026).** On Windows it can therefore read your files and use your saved Git access. Your personal MCP servers and hooks are not loaded into it. In production the task's Linux user is the limit.

- **A clone for each task (decided by the owner on 25 December 2026).** This replaces the linked worktrees agreed earlier. To commit in one, the agent needs write access to the main repository's `.git` folder. A clone keeps everything inside the work folder and works the same on Windows. On the same drive it can hard-link the history instead of copying it. From Step 7.5 each clone starts from the request's [integration branch](#task-merges-and-delivery). The factory keeps other tasks' unmerged results private.
- **Checks use a different user from the agent.** Otherwise holdout tests would become readable while they run.
- **The factory's API needs a login in production.** The agent shares the container's network, so without a login it could approve its own work.
- **The image limits the technologies.** A project that needs a system package means extending the image. Projects whose tests need their own database or Docker need a separate solution, which we design when the first such project appears.
- **The agent can read its own Claude login.** It needs that login to work, so we use the factory only on code you trust.
