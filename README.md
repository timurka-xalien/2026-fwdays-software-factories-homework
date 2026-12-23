# AI software factory

We are building a C# factory that can delegate a change, check the result independently and pause for a human decision. The first milestone is a reproducible change to a small product. The long-term goal is a tool we can trust with personal and professional projects.

**Current state** — The initial design is agreed. The only runnable software here is the original teaching example and the course submission tooling.

- [Implementation handoff](docs/handoff.md) gives the next session a starting point, the proposed sequence and the reasons behind key decisions.
- [Project memory](docs/memory.md) tracks agreed decisions, open questions and the next step.
- [Backend architecture](docs/architecture.md) explains the agreed stack and how to handle a duplicate answer to a quota question.
- [Run history](docs/run-history.md) covers event metadata, private logs and recovery after a restart.
- [KBD-01](docs/KBD-01.md) defines the first product change and the defect the independent checker must catch.
- [Course walkthrough](docs/course.md) explains the example, the proposed human decision flow and what to test.
- [Homework](assignment.md) includes the [task card](task-template.md), [proof pack](proof-pack.md), [self-assessment](checklist.md) and [PR template](.github/pull_request_template.md).
- [CSV-01](.example/README.md) contains the original example from the starter repository.

## Try the first experiment

From the repository root with Node.js 22.13 or newer, run the following. The demo uses two fixed candidates and makes no model calls.

```sh
node --test .example/factory.test.mjs review/review.test.mjs
node .example/target/public.test.mjs
node .example/factory.mjs demo
```

Both versions pass the public tests. Why does only one pass acceptance? Open the printed HTML path and select each candidate hash to compare the reports. Look at the requirement and test suite identifiers, then the results and release decision.

Generated reports stay under `.example/runs/` and are ignored by Git. The example is suitable for the supplied teaching fixtures. It provides no production isolation for untrusted code.
