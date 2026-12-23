# First lesson · What earns acceptance?

A software factory makes repeatable decisions about changes. The agent can propose a patch or ask for help. The controller decides which action is permitted next. A separate check supplies evidence for the exact version being considered. A person owns the intent and the release decision in our proposed dim mode.

## 1. Start with a wrong answer

Predict what [the initial parser](../.example/target/parse.mjs) returns for `7,"Kyiv, Ukraine"`. It splits on every comma, including the one inside the address. We need two fields, with the comma preserved in the second field. The [public examples](../.example/target/public.test.mjs) never ask about that situation.

Follow the code in three steps.

1. [The task](../.example/target/task.md) defines valid input, expected behavior and the allowed change. Someone else should be able to write the check from this alone.
2. [The controller](../.example/factory.mjs) saves a copy of each candidate, computes identifiers for the requirement, examples and candidate, then runs the checks on that copy.
3. [The evaluator](../.example/control/evaluate.mjs) sends inputs to a child process. The parent compares the returned arrays with exact expected values, starting with cheap public checks. It stops early if those fail.

The [demo commands](../README.md#try-the-first-experiment) produced these results locally.

| Candidate SHA-256 prefix | Public | Additional cases | Acceptance | Release |
| --- | ---: | ---: | --- | --- |
| `a23a2af44c68` | 2/2 | 0/3 | REJECTED | WAIT_FOR_HUMAN |
| `50df2ed99ebe` | 2/2 | 3/3 | ACCEPTED | WAIT_FOR_HUMAN |

Both reports had requirement prefix `7348d7d48f7f` and suite prefix `6d1866672beb`. The candidates changed under the same rules. The tests also exercise a third result, `NOT_EARNED`, when proof is missing or execution was interrupted. A broken checker calls for repairing the verification process. Automatically asking the agent to change working code would waste an attempt.

**Limits of this experiment.** Both candidates were prepared in advance. The additional cases are already public in Git. A protected check is one the author cannot change. A hidden case is one the author cannot see. Those are separate properties. The local demo does not establish either against an untrusted worker. File hashes identify content, and a separate permission boundary must protect the trusted baseline. Keep private cases out of the public repository, retry messages and traces.

## 2. Decide when to ask a human

[Session 1, slides 13 and 22–25](https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html#s13) separate implementation, verification, merge and release. Dim mode can let policy merge eligible low-risk changes. A human still decides on release. The actual diff matters. A label edit that also touches a migration needs a new risk decision.

A useful example from the [recorded agent run](https://koldovsky.github.io/2026-crash-course-software-factories/control-room/?mode=replay) is a URL slug generator. It passed four checks. An input like `a - b` produced three consecutive hyphens. Should we keep them? The agent spotted an ambiguity. Only the owner can say which behavior the product needs. Turn the answer into an example and approve the revised requirement before testing against it.

### Proposed walkthrough for our C# controller

Imagine you close the browser after an agent asks that question. The controller restarts overnight. In the morning you see the same question, the relevant input and output, the candidate version and the remaining budget. You answer once, but the browser sends the reply twice.

| Event | Controller behavior to demonstrate |
| --- | --- |
| Agent requests clarification | Save the question, reason, current step, versions and remaining limits together. Mark that task `AwaitingInput`. Release the worker. |
| Service restarts | Read the unanswered request from durable storage. Keep other eligible tasks independent. No agent call is needed to wait. |
| Owner answers | Check identity, scope, expiry and current task version. Record the answer and queue the permitted next step atomically. If the requirement changes, version it and reapprove affected rules. |
| Duplicate or stale reply arrives | A duplicate has no additional effect. A stale answer cannot move a newer task forward. |
| Attempt limit reached | Stop. A separate decision can grant one bounded retry. A clarification grants no extra budget, merge rights or release rights. |
| Candidate changes | Check the new snapshot. A previous verdict or release approval applies only to its original version. |

**First controller test to discuss** — Submit the same decision twice after a restart and count the resumptions. There must be exactly one. A second test should change the requirement before the reply arrives and observe zero resumptions from the obsolete reply. These are proposed factory tests. We still need to deliver a product feature through the factory.

[Session 2, slides 72–74](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html#s72) model this with an extra attempt and a separate release request. If a worker vanishes after creating a PR, check the remote branch, target and operation identifier before trying again. An unknown external result may need a person to reconcile it.

## 3. Apply the nine groups of principles

Each row gives one experiment for a future build. The [35-item checklist](../checklist.md) is the full rubric.

| Group | What to try | What should happen |
| --- | --- | --- |
| Intent | Edit a requirement after approval. | The old approval expires for that revision. |
| Context | Restart without the chat. | Recover the question and the exact checkpoint. |
| Control | Have an agent claim success after a failed command. | The controller blocks progress and records why. |
| Verification | Remove the report or substitute a report from a different version. | Acceptance remains unearned. |
| Trust | Try to change the checker from the worker environment. | The environment denies the write. Check private reads and network access separately. |
| Transparency | Follow a dashboard verdict to its raw evidence. | The requirement, diff, check version, result and candidate agree. Include failed attempts in cost per accepted requirement. |
| Autonomy | Include a database migration in a text-only task. | Reclassify the change and ask for the stricter review. |
| People | Fill the review queue. | Stop admitting work at the agreed limit and identify who can unblock it. |
| Evolution | Disable one check in a disposable test environment. | A specific seeded defect now slips through. Keep that regression test. |

The [Pixel Perfect escalation](https://koldovsky.github.io/2026-crash-course-software-factories/replay/#step-07-run-1) stopped after three attempts despite a successful build. The [delivery replay](https://koldovsky.github.io/2026-crash-course-software-factories/replay/#step-34-run-1) matched 30 screenshots at two widths. Neither result establishes behavior at a third width. When a check is green, ask what it actually measured.

## 4. Choose a reference deliberately

- The fork's [CSV-01 report](../.example/factory.mjs) is static HTML. There is no interactive task inbox in this fork.
- The separate [Factory Control Room](https://github.com/koldovsky/project-factory-dashboard) has a [React and TypeScript monitor](https://github.com/koldovsky/project-factory-dashboard/tree/main/src/web) and a [task workspace](https://github.com/koldovsky/project-factory-dashboard/tree/main/src/workspace). The [course guide](https://koldovsky.github.io/2026-crash-course-software-factories/pfn.html) demonstrates clarification and approval in the workspace. The [dashboard license](https://github.com/koldovsky/project-factory-dashboard/blob/main/LICENSE) is MIT. Preserve the copyright and permission notice when adapting it.
- [Project Factory](https://github.com/koldovsky/project-factory) illustrates specialized roles. [Project Factory Next](https://github.com/koldovsky/project-factory-next) illustrates a smaller delivery loop. Its [engine license](https://github.com/koldovsky/project-factory-next/blob/main/LICENSE) is PolyForm Noncommercial. For a work-capable tool, build the controller independently in C# and avoid pulling in the engine through the dashboard launcher.

## 5. What counts for the homework

Before the first product run, write a [task card](../task-template.md). Choose one observable result, the allowed change, a known defect, independent check, limits and a person to handle exceptions. Save a failing candidate and a fixed candidate. Use the same requirement and checker for both. Record exact commands, versions, expected and observed results, limitations and rollback in a [proof pack](../proof-pack.md). A failed environment proves nothing about the defect.

The [assignment](https://koldovsky.github.io/2026-crash-course-software-factories/assignment.html) requires our own change. The starter replay alone does not qualify. Address all 35 assessment items honestly. A 1 or 2 needs evidence, a 2 needs an observed block on a control fault, and `н/з` needs a reason. No average score. Export [factory-assessment.md](https://koldovsky.github.io/2026-crash-course-software-factories/checklist.html) to the repository root when evidence exists.

Submit one PR from the fork's `homework` to `koldovsky/2026-fwdays-software-factories-homework:main` using the [template](../.github/pull_request_template.md). Include a short video, ideally 1–3 minutes, showing the task, execution, rejection and working result. The automated review reads text and excerpts. The instructor reviews the evidence and makes the final decision. Review all material for public disclosure before publishing.

## Study sources

See [What survives an agent run?](run-history.md) for slide references, the two instructor implementations and a proposed recovery experiment.

[Session 1 notes](https://koldovsky.github.io/2026-crash-course-software-factories/session1/notes.html) · [Session 2 notes](https://koldovsky.github.io/2026-crash-course-software-factories/session2/notes.html) · [35 lab recordings and logs](https://koldovsky.github.io/2026-crash-course-software-factories/factory.html#menu) · [Architecture exercise](https://koldovsky.github.io/2026-crash-course-software-factories/architecture.html)
