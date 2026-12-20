# Project memory

## Agreed with the owner

- Build a production-quality AI software factory for both professional and personal projects, starting with the Fwdays homework.
- Use C# for the backend. Base the UI on the course example. Use dim autonomy so an agent can ask a question and a task can wait for its owner.
- Build together in small, explained steps. Discuss the theory and the decisions before implementing. Keep durable project knowledge here.
- Work in the fork's `homework` branch. Keep the course factory under `.example/`.

## Current checkpoint · preparation

Created `homework` from `main` at `6dbfbfc`. Moved CSV-01, its tests, package and guide under `.example/`. Kept the assignment, templates, rubric, PR workflow and reviewer where the course expects them. See the [walkthrough](course.md) for theory, sources and the [README](../README.md) for reproduction commands.

Reviewed the assignment, both lecture notes, starter and assessment tooling, the lab's 35 result logs and sampled video frames, the public replays and the course dashboard references. Full lecture recordings were not present in the fork or supplied links. The starter tests passed and the demo reproduced both expected verdicts. No product implementation or homework evidence yet.

## Open decisions

1. Which small, publishable product feature should the factory deliver first? A synthetic webhook receiver that records each event once even after redelivery would give us a precise defect to test.
2. Confirm the UI reference. The separate MIT-licensed Factory Control Room includes a monitor and a decision workspace. The fork includes a static report.
3. Choose the initial runtime and agent. A possible starting point is a local ASP.NET Core service on .NET 10, persistent storage and one isolated worker. Start with a deterministic test worker, then add the chosen coding agent. No provider or budget is agreed.
4. Define which decisions the owner keeps. Proposed initial scope is human approval of requirements, additional attempts, merge and release. Clarifications can happen at any stage. Agree on actual time, attempt and cost limits before paid runs.

## Next session

Resolve the open questions. Write one [task card](../task-template.md) together and predict how to distinguish a real rejection from missing evidence. Agree on the first negative test before writing production code. Keep proposed choices here until the owner confirms them.
