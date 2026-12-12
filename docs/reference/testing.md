# Testing

The test projects, the commands, the harness and the rules for tests. The rules an agent must follow are in `CLAUDE.md`; this file is the detail. Edit this file, not `CLAUDE.md`, when a change alters what it says.

## Commands

```bash
dotnet build Majik.sln
tools/test-slot.sh --guards                # every guard and inventory test; before every push
tools/test-slot.sh -- dotnet test Majik.sln -m:1
tools/test-slot.sh -- dotnet test Majik.Core.Tests/Majik.Core.Tests.csproj
tools/test-slot.sh -- dotnet test Majik.Core.Tests --filter "FullyQualifiedName~StateBasedActionsTests.LegendRule"
tools/test-slot.sh -- dotnet test Majik.Core.Tests --filter "FullyQualifiedName=Majik.Core.Tests.Rules.LegendRuleTests.LegendRule_AppliesOnlyToCreaturesAndPlaneswalkers"

# Opt-in deck soak (not in CI): 200 seeded games per validated deck; returns at once without the variable
MAJIK_DECK_SOAK=1 tools/test-slot.sh -- dotnet test Majik.Bot.Tests -c Release --filter "Category=DeckSoak"

# Opt-in benchmarks (not in CI): time limits hold only with the variable
MAJIK_BENCHMARKS=1 tools/test-slot.sh -- dotnet test Majik.Core.Tests -c Release --filter "Category=Benchmark"

dotnet run --project Majik.Console -- export-modern-cards <path-to-scryfall-bulk-file>

# Tests of the wrapper itself (Windows, about half a minute)
pwsh -NoProfile -File tools/test-slot.tests.ps1
```

## Guards before a push

An explicit stack supplied to a sandbox is restored into the stack its driver reads. Tests can inspect spell
shells and `State.StackCopyIssues` in source order, including omitted entries carried into a child copy.
`Driver` and `ResumeAsync` reject an incomplete copy before play. A clean report covers the supplied entries
only. The existing null-stack behavior still carries inherent rules firings from seated games.

**Run `tools/test-slot.sh --guards` before every push** (#5217). Filtered runs of the classes you touched miss the guard and inventory tests, which sit elsewhere and list every field, static, claimed line, banned API and card of a class. The command builds the solution, then waits for one test slot and runs every `[Trait("Category", "Guard")]` class of each test project in turn inside it (one wait, not one per project; #5245). Measured on a quiet machine (8 cores, 16 threads; 2026-12-09): build 1 minute from clean, tests 2 minutes (3 minutes 4 seconds before #5245); it takes longer when other agents work or all slots are busy (`--no-build` after a build of your own). A guard that plays or binds every card of the pool does its cards through `GuardSweep.SelectAsync` (`Majik.TestSupport`), which spreads them over a few threads and returns the results in order, so one class is not the longest chain of the run. It does not replace the tests of your change, and CI stays the full-suite evidence. A new guard class carries the trait: `GuardTraitTests` in each test project fails on a class that is named like a guard, keeps an exception list, or reads a whole assembly, the repository, the card pool or a baseline without it (the rule is in `Majik.TestSupport/GuardClasses.cs`; `[Trait("NotAGuard", "why")]` for a class that is not one).

`--guards` requires Python 3.7 or newer on PATH as `python` or `python3`. It runs `scripts/merge-rows.py --self-test` before building or taking a slot, including with `--no-build`. The self-test checks the merge rules and that the registered row-merge tables have matching `.gitattributes` entries.

### Checks outside the local guard sweep

| Check | Why CI runs it separately |
| --- | --- |
| `scripts/banned-api-baseline.py --check` | Finds stale allowance rows using reports from a build with `-p:BannedApiReport=true`. The ordinary build already rejects uses above the baseline. |
| `tools/pr-refresh.tests.sh` | Exercises PR refresh and generator wiring against throwaway repositories. Its Git fixture suite can take several minutes on Windows. |
| `tools/pr-shepherd.tests.sh` | Exercises PR and merge-queue decisions against canned GitHub responses. These fixtures cover the shepherd and its workflow assumptions. |
| `dotnet run --project scripts/codemod --configuration Release -- --self-test` | Builds the separate codemod project and checks its rewrite fixtures. Run it locally when changing the codemod harness or a rewrite. |
| `scripts/ci-shard.py --self-test` | Validates namespace assignment and workflow timeouts for the GitHub Actions matrix. The local sweep uses a single guard filter per project. |
| DCO sign-off check | Checks the exact commit range from the GitHub pull-request event. |
| Required `build-test` check | Aggregates the GitHub Actions results for the core, API, bot and server test jobs. |
| Client contract workflow | Builds and tests a separate checkout of the client at its current `main`. Its reporting script, `scripts/ci-client-contract.sh`, uses that commit's GitHub checks to help diagnose failures. |

The target-filter scanner and built-in deck coverage also run under `--guards`. CI gives them dedicated steps to make their detailed output easier to find. `scripts/ci-job-summary.py` reports job timing and slow test classes from CI artifacts.

## The slot wrapper

Every local test run goes through `tools/test-slot.sh` (Git Bash) or `tools/test-slot.ps1` (PowerShell): at most 3 run at once on the machine by default (`MAJIK_TEST_SLOTS` overrides it), because parallel testhosts have exhausted its memory; the count was measured on 2026-12-07 after #4556. The wrapper waits for a free slot, so do not poll for `testhost` processes first. Waiting can outlast a foreground tool timeout; run long or queued runs in the background. A slot limits runs, not testhosts: `dotnet test` on the solution (also with no project named) starts one testhost per test project at once, so name the project, or add `-m:1`.

A wrapped run ends everything it started, and stops when the shell that called it exits (#5244). For a long run use your tool's background mode, which keeps that shell waiting; never detach the wrapper with `&`, `nohup` or `Start-Process`.

## Test rules

xUnit + FluentAssertions + Moq. Tests mirror source folder layout under `Majik.Core.Tests/`. Arrange with `TestGame` (`Majik.TestSupport/`, a real game built by `GameBuilder`): do not construct players or services in a new test. Its `README.md` lists the API and how to rewrite an old arrange step; the folders not migrated yet still use `Majik.Core.Tests/Helpers/`. Rules-engine tests live under `Majik.Core.Tests/Rules/`.

A contained engine fault (`EngineDiagnostics.Report`, the facade's own included) is read with `using var faults = EngineDiagnostics.Collect();`, opened before the game starts: it holds the faults of the calling flow's games only (#5023). The process-wide `EngineDiagnostics.Reported`, `GameFacade.OnEngineDiagnostic` and `GameFacade.OnEventHandlerError` are the host's, and the build fails on them in a test project; for event-handler exceptions set your own game's `facade.EventBus.OnHandlerError`.

No test depends on the wall clock (#5136): wait for the task or signal itself (a bound only a hang reaches may guard it), move a `FakeTimeProvider` where the code takes a `TimeProvider`, and write a performance check as `Benchmark.Within`, which holds its limit only with `MAJIK_BENCHMARKS=1`. `WallClockInTestsGuardTests` fails on a new `Thread.Sleep`, `Task.Delay`, wait with a timeout, loop that compares the clock or `Stopwatch` in a test project (#5141); a bound only a hang reaches is a named length of at least a minute. The older sites are in `wall-clock-test-sites.tsv`, which only shrinks.

A static field that can change is shared by every game in the process, parallel tests' included: keep state on the game or its objects, and declare a lookup table with a read-only type. `ProcessWideStateInventoryTests` (`Majik.Core.Api.Tests`) lists what exists and only shrinks (#5136). A test bounds a bot search by iterations, never by milliseconds or the shared search gate (`BotDecidesByWorkNotTimeGuardTests`).

## Suites outside the deck and proof tables
- `Majik.Core.Api.Tests/IndependentReprove/`: probes that replay the decks' lines through wire commands only.
- `Majik.Bot.Tests/FullGameGate/`: bot-vs-bot full-game gate over every archetype pair (no fault, zone desync or no-change action; known failures allow-listed by signature) and the opt-in deck soak (`MAJIK_DECK_SOAK=1`, `Category=DeckSoak`).
