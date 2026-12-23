# AI software factory

We are building a C# factory that can delegate a change, check the result independently and pause for a human decision. The first milestone is a reproducible change to a small product. The long-term goal is a tool we can trust with personal and professional projects.

**Step 2 complete.** The ASP.NET Core controller answers a health check and [architecture tests](#check-module-visibility) enforce module visibility. Workflow, persistence, agent execution and independent verification are still to come.

- [Implementation handoff](docs/handoff.md) gives the next session a starting point, the proposed sequence and the reasons behind key decisions.
- [Project memory](docs/memory.md) tracks agreed decisions, open questions and the next step.
- [Backend architecture](docs/architecture.md) explains the agreed stack and how to handle a duplicate answer to a quota question.
- [Run history](docs/run-history.md) covers event metadata, private logs and recovery after a restart.
- [KBD-01](docs/KBD-01.md) defines the first product change and the defect the independent checker must catch.
- [Course walkthrough](docs/course.md) explains the example, the proposed human decision flow and what to test.
- [Homework](assignment.md) includes the [task card](task-template.md), [proof pack](proof-pack.md), [self-assessment](checklist.md) and [PR template](.github/pull_request_template.md).
- [CSV-01](.example/README.md) contains the original example from the starter repository.

## Build the controller

From the repository root, use a stable .NET 10 SDK. [global.json](global.json) selects the latest installed stable 10.0 SDK. No database, Docker or provider login is needed.

```powershell
dotnet --version
dotnet sln Factory.slnx list
dotnet build Factory.slnx
dotnet run --project src/Factory.Api --no-build --urls http://127.0.0.1:5080
```

In another PowerShell window, run `Invoke-RestMethod http://127.0.0.1:5080/health`. Expect `Healthy`. This checks only that the host responds. Stop it with Ctrl+C in the first window.

### Why the reference points one way

The solution lists six production projects and one test project. Inspect the direct production references with PowerShell.

```powershell
Get-ChildItem src -Directory | ForEach-Object {
    $_.Name
    dotnet reference list --project $_.FullName
}
```

| Project | Direct references |
| --- | --- |
| Api | All four modules and Infrastructure |
| Workflow | Projects, Execution, Verification and Infrastructure |
| Projects, Execution and Verification | Each references only Infrastructure |
| Infrastructure | None |

Workflow will request an attempt and later receive an `AttemptCompleted` event. Execution will define both contracts. The event travels back to Workflow at runtime, but only [Workflow](src/Factory.Module.Workflow/Factory.Module.Workflow.csproj) needs to reference Execution at build time.

**Try breaking the build.** In a disposable copy, add this line inside the `ItemGroup` in [Execution](src/Factory.Module.Execution/Factory.Module.Execution.csproj).

```xml
<ProjectReference Include="../Factory.Module.Workflow/Factory.Module.Workflow.csproj" />
```

Run `dotnet build Factory.slnx`. MSBuild cannot build either module first because each needs the other. On SDK 10.0.300, restore failed with `MSB4006`. Remove the line and build again.

## Check module visibility

Run the [ArchUnitNET rule](tests/Factory.ArchitectureTests/ModuleVisibilityTests.cs) from the Git root.

```powershell
dotnet build Factory.slnx
dotnet test Factory.slnx --no-build
```

Expect four passing cases, one per module. Only Execution contains an implementation type so far. The test explicitly checks that it selected [StartAttemptHandler](src/Factory.Module.Execution/Features/StartAttempt/StartAttemptHandler.cs).

To reproduce the control failure, change that handler from `internal` to `public` and rerun **both** commands. The build succeeds and the Execution case reports `Factory.Module.Execution.Features.StartAttempt.StartAttemptHandler is public`. Restore `internal` and rerun both commands. Using `--no-build` alone after editing would test stale binaries.

The rule checks [compiled visibility](docs/architecture.md#agreed-contract-ownership). A test host timeout or zero discovered tests gives the factory no evidence about the change.

## Try the first experiment

From the repository root with Node.js 22.13 or newer, run the following. The demo uses two fixed candidates and makes no model calls.

```sh
node --test .example/factory.test.mjs review/review.test.mjs
node .example/target/public.test.mjs
node .example/factory.mjs demo
```

Both versions pass the public tests. Why does only one pass acceptance? Open the printed HTML path and select each candidate hash to compare the reports. Look at the requirement and test suite identifiers, then the results and release decision.

Generated reports stay under `.example/runs/` and are ignored by Git. The example is suitable for the supplied teaching fixtures. It provides no production isolation for untrusted code.
