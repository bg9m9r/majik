# Banned members (#4467, #4512, #4614, #4665)

Stops new code from bypassing the replacement pipeline or the CR 613 layer system (structural review,
umbrella `docs/superpowers/specs/2026-12-07-engine-structural-review.md`, sections 2.2 and 2.3), and from
building a game anywhere but `GameBuilder` (structural step 4, umbrella
`docs/superpowers/plans/2026-12-07-structural-step-4-game-builder.md`, section 4).

## What is banned where

| Guard | Applies to | Props file the project imports |
| --- | --- | --- |
| Raw mutators and printed reads (`BannedSymbols.txt`; `MJKB01` to `MJKB03`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| Blocking on a task, `async void` (`MJKB06`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| The move event's `Card` where the destination is asked about (`MJKB07`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| One player taken from several (`MJKB08`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| A card factory named by engine code (`MJKB10`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| Building a game by hand (`CountedBans.GameConstruction.txt`; `MJKB05`, `MJKB04`) | the two above, `Majik.Bot`, the test projects, `Majik.TestSupport` | all three |
| Hand-set card zones (`CountedBans.Tests.txt`; `MJKB05` on `SetZone`, `MJKB02` on `Card.Zone`) | the four test projects, `Majik.TestSupport` | `BannedApi.Tests.props` |

| Diagnostic | Reports | Listed in |
| --- | --- | --- |
| `RS0030` (`Microsoft.CodeAnalysis.BannedApiAnalyzers`) | raw mutators and printed reads | `BannedSymbols.txt` |
| `MJKB01` (`ClassTypeTestAnalyzer`) | `is Creature`, `as Land`, `OfType<Planeswalker>()` and type patterns | the analyzer |
| `MJKB02` (`RawSetterAnalyzer`) | engine: writes to `Player.LifeTotal` / `PoisonCounters`; tests: writes to `Card.Zone` | the analyzer |
| `MJKB03` (`CardKeyedTableAnalyzer`) | a `ConditionalWeakTable` keyed by `Card`, `ICard` or a card class: per-object state that survives zone changes (CR 400.7, #4574) | the analyzer |
| `MJKB04` (`ServiceSubclassAnalyzer`) | constructing a subclass of a banned type (a recording bus) | the analyzer |
| `MJKB05` (`CountedBanAnalyzer`) | the members in `CountedBans.*.txt`, constructors included | `CountedBans.*.txt` (same format as `BannedSymbols.txt`) |
| `MJKB06` (`BlockingCallAnalyzer`) | `GetAwaiter().GetResult()`, `Task.Result`, `Wait`/`WaitAll`/`WaitAny`, and `async void` methods, local functions and lambdas | the analyzer |
| `MJKB07` (`DestinationCardAnalyzer`) | `CardMovedEvent.Card` read by code that tests `ToZone` against anything but the battlefield: use `ArrivedCard` or `DepartedCard` (CR 708.9, 712.8a, #4458). No baseline | the analyzer |
| `MJKB08` (`OnePlayerPickAnalyzer`) | one player taken from several without saying which: `First`/`Single`/`Find` and the like over players without an identity test, a fixed index (`opponents[0]`), a loop that leaves with the first player. At three or more seats it is nobody's choice (CR 102.2, 102.3, #4782): use `ContextOpponents.Of` (each), the chosen target, or `ContextOpponents.ChooseAsync` (an opponent) | the analyzer |
| `MJKB10` (`CardFactoryReferenceAnalyzer`) | a type of `Majik.Core.CardData.Factories`, or a `using` of that namespace, in a file outside it (#4619). No baseline: the count is zero | the analyzer |

`Card.ZoneChangeCount` is banned outside `Card` (RS0030): hold an `ObjectRef` (`Card.Ref`) and resolve it with
`Game.TryGet`, which gives null once the card has changed zones (CR 400.7). Structural step 5 lowers both
baselines to the classified floor.

**Card factories.** The engine does not name a card. It builds one by name (`NamedCardFactory`, and for a spell's
definition `NamedSpellDefinitions`: a factory opts in with `Create(CardBuildContext)` or `Definition(SpellBindContext)`),
reads what a card prints from the card (`Card.PrintedDiscardedThisTurnCost` and the other printed cast options), and
owns any helper two cards share (`TokenFactory`, `Devotion`, `UntapStepRestrictions`). Code under
`Majik.Core/CardData/Factories` may name the engine and other cards. The namespace is the folder
(`CardFactoryBoundaryTests`); structural step 8.11 makes it an assembly and this rule the compiler's.

**Blocking.** The engine waits for players, so it is async all the way down: `await`, and make the callers
async. A lambda given to an `Action` (`Effect(string, Action)`, `Effect.WithContext`) cannot wait: use the
`Func<ResolutionContext, ValueTask>` form. Tests may block, with `Majik.TestSupport.Blocking`.

**Game construction.** Only `GameBuilder` constructs players and game services; `TestGame`
(`Majik.TestSupport/README.md`) is the way in for a test. A hand-set zone is banned in tests because it does
nothing for a seated player, so a test can pass without testing anything; the engine's own set-then-add path
is not affected.

Each guarded project has two tab-separated files, applied by `BannedApiBaselineSuppressor`:

- `BannedApiBaseline.tsv` — `symbol, file, count`: existing debt. One use over the count and every use
  of that symbol in that file is reported, so the build fails. Counts only go down.
- `BannedApiFunnels.tsv` — `symbol, file, reason`: the funnels and layered reads themselves, and the tests
  whose subject is the banned member. Add a row only for code that is the one way through, with the reason.

A constructor is listed as `new Type` (all overloads counted together).

**Why two mechanisms.** RS0030 and `MJKB01` to `MJKB04` report every use and the suppressor silences the
counted ones. That costs the compiler time that grows faster than the number of uses: with the tests' 28,800
uses it made a clean compile of `Majik.Core.Tests` four times slower (#4671). `MJKB05` counts a file's uses
against the same two files itself and reports only a file and symbol over its count, so the large test lists
cost nothing while they shrink. In a report build (`-p:BannedApiReport=true`, used by the script and CI) it
reports every use and the suppressor marks the allowed ones, so the report and `--check` see them all.

No `#pragma`, `[SuppressMessage]`, `NoWarn`, editorconfig severity or generated-code marker may silence a
ban; `BannedApiBaselineTests.NoBanIsSilencedOutsideTheBaseline` fails on any of them.

## When the build fails

Use the funnel, layered read or entry point the error names. For a card that may not be on the battlefield,
`CurrentTypes.HasType` / `HasSubtype` read the layers on the battlefield and the card's own types elsewhere
(cast face and CR 604.3 off-battlefield characteristics included); `CurrentTypes.Types` / `Subtypes` give the
whole lists. A binder that wires behaviour for the class a card was built as (a land's mana abilities, a
planeswalker's loyalty abilities) asks `BuiltCard` (`Majik.Core/CardData/BuiltCard.cs`), which is for
definition building only and never for an object in a game.

## Lowering the baseline

After removing uses:

```bash
python scripts/banned-api-baseline.py --update
```

Then lower the same numbers in `Majik.Core.Tests/Analyzers/BannedApiBaselineTests.cs` (one set for the
engine and the bot, one per test project). The script refuses to raise a project's total for a symbol (a
moved or renamed file keeps it). Banning a new member needs `--allow-growth` once and a new ceiling line.

On a merge conflict in a baseline, take either side and run `--update`.
