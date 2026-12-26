# KBD-01 · C# live task

The owner authorized this local Windows run for Step 3. The [KBD-01 contract](KBD-01.md) at factory commit `01c2261` defines the conversion. The task below includes a subset of its examples.

| Item | Run settings |
| --- | --- |
| Starting point | Local `main` at `1bfbc387848a9c423daf167f1f50f686503dd47a`. Only solution, SDK, library and test project files and Git ignores |
| Scope | The agent may change the task clone only. Use synthetic input. No remote, push, merge or release |
| Agent | Claude Code, Haiku, subscription. Up to 3 attempts of 30 minutes each. No separate monetary cap |
| Evidence | The controller checks the unchanged base and each finished candidate in a fresh clone. Keep the task ID, commit SHA, command results, attempts and reported cost |
| Decision | A failed check returns to the agent. A failed baseline or exhausted attempts goes to the owner. The owner decides acceptance and any release. Discarding the candidate leaves the base intact |
| Scope of proof | One verified commit must pass the project commands. Inspect actual CLI behavior separately. The [whole-line defect](KBD-01.md#agreed-control-defect--whole-line-conversion) and protected holdouts are separate evidence |

## Project checks

```powershell
dotnet build Kbd.slnx -c Release
dotnet test Kbd.slnx -c Release --no-build
```

## Result on Windows · 26 December 2026

The local HTTP controller at factory commit `01c2261` took this task from text to **Done** in one attempt. The empty baseline built successfully and discovered zero tests. Claude Code 2.1.327 (`claude-haiku-5-5`) produced the library, CLI and tests in one commit. No automatic repair, push or merge took place.

| Record | Value |
| --- | --- |
| Project | `01a2b1c7-58b5-7485-b616-2d47830838b2` |
| Task | `01a2b1c7-5a57-7e2e-bfc5-b58585c2b23f` |
| Agent run | `01a2b1c7-9198-7f17-9776-507371d99186` |
| Candidate | `4ced0cdb35898f19be0a61bfbcf8a9854c052275` |
| Factory verdict | `ChecksPassed` with `project-settings/v1` and `exit-code/v1`. Build clean, 190 passed, 0 skipped |
| Evidence SHA-256 | `E23B93E26EF1E58D34B61D41C228AB8BCCF3D1507A8ED3AB89B9B44E5F175CF7` |
| Agent usage | 311.715 seconds, 34 turns, 1,359,887 input tokens including cache writes and reads, 59,406 output tokens. Claude estimated USD 0.05944121. Actual subscription charges were not measured |

**Separate inspection.** A fresh checkout of the exact candidate passed all 190 tests again. The Windows executable matched the 24 distinct input/output pairs in the [public contract](KBD-01.md) byte for byte, with exit code 0 and empty stderr. These comparisons ran after the factory verdict. The agent received seven of the pairs in its task.

**Open question.** A separate probe found that `InferSourceLayout` measures distances in UTF-16 code units. An emoji can then count twice and change a punctuation tie. The [Python comparison](KBD-01-Python.md#independent-comparison) confirmed the difference. The distance unit remains open.

**Replay without a model.** From the factory repository on the original machine, use the saved inspection checkout. The original source remains at its starting commit.

```powershell
Push-Location ../KBD-01-CSharp/candidate
try {
    git rev-parse HEAD  # compare with the candidate above
    dotnet build Kbd.slnx -c Release
    dotnet test Kbd.slnx -c Release --no-build
    python -X utf8 -c "import subprocess; print(subprocess.check_output([r'src/Kbd.Cli/bin/Release/net10.0/Kbd.Cli.exe'], input=b'Hello Ghbdtn').decode('utf-8'))"
} finally {
    Pop-Location
}
```

Expect `Hello Привет`. For the original controller report, request `GET /tasks/01a2b1c7-5a57-7e2e-bfc5-b58585c2b23f` from a Step 3 controller connected to the same database. The first attempt's `evidencePath` points to the local JSON file.

## Task sent to the factory

KBD-01 · Convert the last word between US English and Russian keyboard layouts

Implement a reusable C# library in src/Kbd and a thin .NET 10 Windows console application in src/Kbd.Cli. Add the CLI project to Kbd.slnx. Use the supplied xUnit test project for thorough automated library and end-to-end CLI tests, including exact UTF-8 bytes. Keep all conversion logic in the library. Use only the .NET standard libraries and existing test packages. No desktop UI, hotkeys or changes to system keyboard settings.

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

Work only in this clone, using synthetic data. Do not fetch code, change global settings, publish, push, or access other repositories. Keep the existing build and test commands working. Run dotnet build Kbd.slnx -c Release and dotnet test Kbd.slnx -c Release --no-build. Commit the implementation and tests on the current branch and leave a clean working tree.
