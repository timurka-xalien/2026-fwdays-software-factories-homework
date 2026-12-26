# KBD-01 · Python live task

The owner approved this second Step 3 run on Windows. The [C# task](KBD-01-CSharp.md) and this task use the same [conversion rules](KBD-01.md) and seven examples. Only the implementation instructions and project commands differ.

| Item | Run settings |
| --- | --- |
| Starting point | Local `main` at `9a9a7a67cd6ed6944c2802446c20e657009eeb22` with package metadata and a single metadata test. No conversion code or behavior tests |
| Scope | Synthetic inputs in one local task clone. No remote, push, merge or release |
| Agent | Claude Code, Haiku, subscription. Up to 3 attempts of 30 minutes each. No separate monetary cap |
| Evidence | Run both project commands on the starting commit and each finished candidate in a fresh clone. Compare CLI output with public examples separately |
| Decision | Failed checks return to the agent. A failed baseline or exhausted attempts goes to the owner. The owner decides acceptance and any release. Discarding the candidate leaves the base intact |

## Project checks

```powershell
python -m compileall -q kbd tests
python -m unittest discover -s tests
```

In the initial setup on Python 3.14.3, `unittest` returned exit code 5 when discovery found zero tests. The baseline test reads the project name and version from `pyproject.toml` so the same command can run before and after the agent works.

## Result on Windows · 26 December 2026

The HTTP task reached **Done** with one Claude Code 2.1.327 attempt and one manual event redelivery. The controller ran at factory commit `01c2261`. The source repository stayed at its starting commit. No push or merge took place.

| Record | Value |
| --- | --- |
| Project | `01a2b1d4-921d-7225-a516-9395d22aa1c7` |
| Task | `01a2b1d4-9393-7365-9bca-df9833840f1f` |
| Agent run | `01a2b1d4-9c41-751c-aa80-c7f0f107cf64` |
| Candidate | `65ec71dabcdca309588144a4748dff9ac29a9996` |
| Factory verdict | `ChecksPassed` with `project-settings/v1` and `exit-code/v1`. Compilation succeeded. All 48 tests passed, including the baseline metadata test |
| Evidence SHA-256 | `463705BFE748FA641D2E3B1CA7296BA9432ED158ECB7498AC3CDDC76D7C93581` |
| Agent usage | `claude-haiku-5-5`, 188.463 seconds, 19 turns, 709,387 input tokens including cache writes and reads, 41,111 output tokens. Claude estimated USD 0.03695067. Actual subscription charges were not measured |

### Why the task needed recovery

The candidate passed its checks, but the task stayed at `Checks`. The outbox showed `CandidateChecked` as dispatched. The inbox had a receipt for `workflow.candidate-checked` and none for `workflow.task-checked`. Two controllers were connected to the database. The older one lacked the task API.

The likely cause is a version mismatch. At the time, the dispatcher marked an event dispatched once the handlers registered in that process succeeded. An older process could finish delivery without knowing about the newer handler. The receipts do not identify which process dispatched the event.

After confirming the task, commit, evidence checksum and missing receipt, we reset only the dispatch timestamp of message `01a2b1d7-9ae4-7cf8-9dae-606691459ef1`. The current controller delivered the original event, validated the report and advanced the task to `Done`. Each handler had exactly one receipt. No one edited the verdict or reran Claude.

**Follow-up fix.** The [upgrade](architecture.md#step-4-delivery-behavior) checks historical receipts once. Each new `CandidateChecked` event gets two delivery rows at publication. A receipt for `workflow.candidate-checked` leaves `workflow.task-checked` pending. The [HTTP regression](../README.md#check-event-delivery) recreates the two writes of the older controller and reaches `Done` automatically with one agent run and one verification report. The live run above predates the fix.

### Independent comparison

The separate Python checkout passed all 48 tests again. Both the Python and [C#](KBD-01-CSharp.md) CLIs matched all 24 distinct public input/output pairs byte for byte with zero exit codes and empty stderr. These comparisons ran after the controller's verdict.

An additional probe confirmed that a supplementary Unicode character can change how the two programs resolve punctuation ties. Python counts Unicode code points and C# counts UTF-16 code units. The [contract](KBD-01.md) leaves that distance unit open. Counting code points is a proposal pending the owner's decision.

### Replay without a model

From the factory repository on the original machine, use the saved inspection checkout.

```powershell
Push-Location ../KBD-01-Python/candidate
try {
    git rev-parse HEAD  # compare with the candidate above
    python -m compileall -q kbd tests
    python -m unittest discover -s tests
    python -X utf8 -c "import subprocess,sys; print(subprocess.check_output([sys.executable,'-m','kbd'], input=b'Hello Ghbdtn').decode('utf-8'))"
} finally {
    Pop-Location
}
```

Expect `Hello Привет`. The invalid UTF-8 and unexpected-argument tests print their expected diagnostics during the test run. The suite ends with `OK`. The first attempt's `evidencePath` in `GET /tasks/01a2b1d4-9393-7365-9bca-df9833840f1f` identifies the original local report.

## Task sent to the factory

KBD-01 · Convert the last word between US English and Russian keyboard layouts

Implement a reusable Python library in kbd and a thin Windows console entry point invoked from the project root as python -m kbd. Use Python 3.11+ and only the standard library. Add thorough automated library and end-to-end CLI tests under tests using unittest, including exact UTF-8 bytes. Keep all conversion logic in the library. No desktop UI, hotkeys or changes to system keyboard settings.

Read UTF-8 stdin to EOF as one string. Convert only the last uninterrupted sequence of non-whitespace characters, including punctuation. Preserve the prefix, trailing whitespace, tabs and line endings exactly. Write only the resulting UTF-8 bytes to stdout with no BOM, prompts or extra newline. Empty or whitespace-only input stays unchanged. Never search backwards for another word when the last word contains no mapped characters.

Map each character independently from its original value to the same physical key with the same Shift state on the other standard Windows layout (US QWERTY and Russian ЙЦУКЕН). Include uppercase, lowercase, ё, punctuation and shifted symbols. Swap both directions even within one word. Leave unmapped characters unchanged. For punctuation with two possible mappings infer its source layout from the nearest English or Russian letter in the original last word. On a tie use the preceding letter. With no such letter preserve the ambiguous mark. A symbol with only one mapping still converts alone.

Examples (JSON string notation):
"Ghbdtn" -> "Привет"
"Hello Ghbdtn" -> "Hello Привет"
"Привет Руддщ" -> "Привет Hello"
"Hello\tGhbdtn/  \r\n" -> "Hello\tПривет.  \r\n"
"Gривет" -> "Пhbdtn"
"a.ф" -> "фюa"
"#" -> "№"

Work only in this clone, using synthetic data. Do not fetch code, change global settings, publish, push, or access other repositories. Keep the existing build and test commands working. Run python -m compileall -q kbd tests and python -m unittest discover -s tests. Commit the implementation and tests on the current branch and leave a clean working tree.
