# Working on this factory

Read [project memory](docs/memory.md) at the start of a session. Use the [implementation handoff](docs/handoff.md) for the next step, rationale and proposed sequence. Keep the checkpoint current when decisions, verified results or open questions change. Distinguish proposals from decisions.

Support native Windows and Linux (including Docker) for the factory. Windows verification alone is sufficient when a change touches no OS-specific code. For OS-specific changes, implement both paths in the same step, run the relevant tests on both platforms and record any verification gap. The Windows-only scope of KBD-01 applies to the target application.

Build with the owner in small steps. Focus teaching on AI factory principles, patterns and operational details. Skip general software development tutorials. Explain how each factory decision affects agent behavior, verification or recovery, and show how to reproduce results without chat history. Agree on the first scenario and scope before implementing the factory.

Use `homework` for the assignment. Keep the teaching factory in `.example/` and the submission tooling in `review/` and `.github/`. Treat the repo as public. Keep credentials, company code, private checks, raw agent conversations and personal data out of shared notes and commits.
