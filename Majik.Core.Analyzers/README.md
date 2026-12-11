# Banned members (#4467, #4512, #4599, #4614, #4624, #4665)

Stops new code from bypassing the replacement pipeline or the CR 613 layer system (structural review,
umbrella `docs/superpowers/specs/2026-12-07-engine-structural-review.md`, sections 2.2 and 2.3), and from
building a game anywhere but `GameBuilder` (structural step 4, umbrella
`docs/superpowers/plans/2026-12-07-structural-step-4-game-builder.md`, section 4), and from capturing a game
in card behaviour (structural step 9, umbrella
`docs/superpowers/plans/2026-12-07-structural-step-9-card-definitions.md`, item 9.3), and from paying a cost anywhere but `Payment` (structural step 7, umbrella
`docs/superpowers/plans/2026-12-07-structural-step-7-cast-pipeline.md`, item 7.2).

## What is banned where

| Guard | Applies to | Props file the project imports |
| --- | --- | --- |
| Raw mutators and printed reads (`BannedSymbols.txt`; `MJKB01` to `MJKB03`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| Blocking on a task, `async void` (`MJKB06`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| The move event's `Card` where the destination is asked about (`MJKB07`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| One player taken from several (`MJKB08`) | `Majik.Core`, `Majik.Core.Api`, `Majik.Bot` (not `Frozen/`, listed as funnels) | `BannedApi.props`, `BannedApi.PlayerPick.props` |
| Non-static lambdas in card behaviour (`MJKB09`) | the `Majik.Core.CardData` namespaces | `BannedApi.props` |
| A card factory named by engine code (`MJKB10`) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| Paying a cost outside `Payment` (`CountedBans.Payment.txt`; `MJKB05`) | `Majik.Core`, `Majik.Core.Api`, `Majik.Bot` | `BannedApi.props`, `BannedApi.Payment.props` |
| Pushing onto the stack outside the commit stage (`CountedBans.Stack.txt`; `MJKB05`) | `Majik.Core`, `Majik.Core.Api`, `Majik.Bot` | `BannedApi.props`, `BannedApi.Payment.props` |
| Calling a prompt method past the decisions channel, or taking an agent in hand (`CountedBans.Decisions.txt`; `MJKB05`, #4613) | `Majik.Core`, `Majik.Core.Api` | `BannedApi.props` |
| Building a game by hand (`CountedBans.GameConstruction.txt`; `MJKB05`, `MJKB04`) | the two above, `Majik.Bot`, the test projects, `Majik.TestSupport` | all three |
| Hand-set card zones (`CountedBans.Tests.txt`; `MJKB05` on `SetZone`, `MJKB02` on `Card.Zone`) | the four test projects, `Majik.TestSupport` | `BannedApi.Tests.props` |
| Process-wide fault sinks (`CountedBans.Diagnostics.txt`; `MJKB05`, #5023) | the four test projects, `Majik.TestSupport`, `Majik.Server.Tests` | `BannedApi.Tests.props`; `BannedApi.Diagnostics.props` for the server tests |

| Diagnostic | Reports | Listed in |
| --- | --- | --- |
| `RS0030` (`Microsoft.CodeAnalysis.BannedApiAnalyzers`) | raw mutators and printed reads; making a CR 613.7 timestamp outside the game's `TimestampAuthority` (#4585) | `BannedSymbols.txt` |
| `MJKB01` (`ClassTypeTestAnalyzer`) | `is Creature`, `as Land`, `OfType<Planeswalker>()` and type patterns | the analyzer |
| `MJKB02` (`RawSetterAnalyzer`) | engine: writes to `Player.LifeTotal` / `PoisonCounters`; tests: writes to `Card.Zone` | the analyzer |
| `MJKB03` (`CardKeyedTableAnalyzer`) | a `ConditionalWeakTable` keyed by `Card`, `ICard` or a card class: per-object state that survives zone changes (CR 400.7, #4574) | the analyzer |
| `MJKB04` (`ServiceSubclassAnalyzer`) | constructing a subclass of a banned type (a recording bus) | the analyzer |
| `MJKB05` (`CountedBanAnalyzer`) | the members in `CountedBans.*.txt`, constructors included | `CountedBans.*.txt` (same format as `BannedSymbols.txt`) |
| `MJKB06` (`BlockingCallAnalyzer`) | `GetAwaiter().GetResult()`, `Task.Result`, `Wait`/`WaitAll`/`WaitAny`, and `async void` methods, local functions and lambdas | the analyzer |
| `MJKB07` (`DestinationCardAnalyzer`) | `CardMovedEvent.Card` read by code that tests `ToZone` against anything but the battlefield: use `ArrivedCard` or `DepartedCard` (CR 708.9, 712.8a, #4458). No baseline | the analyzer |
| `MJKB08` (`OnePlayerPickAnalyzer`) | one player taken from several without saying which: `First`/`Single`/`Find` and the like over players without an identity test, a fixed index (`opponents[0]`), a loop that leaves with the first player. At three or more seats it is nobody's choice (CR 102.2, 102.3, #4782): use `ContextOpponents.Of` (each), the chosen target, or `ContextOpponents.ChooseAsync` (an opponent) | the analyzer |
| `MJKB09` (`CardLambdaAnalyzer`) | in card code, a non-`static` lambda or bound method group that an ability, effect or definition keeps (#4624) | the analyzer |
| `MJKB11` (`DefinitionSwitchAnalyzer`) | a `switch` statement or expression over `EffectDef`, `CostDef`, `Affected`, `QuantityDef`, `LinkDef` or `FrameDef` (L5, #4623, R14): the behaviour is a member of the record, so a new kind is one leaf file. `Layers.AbilityDef` is not listed. Runs in `Majik.Core`, `Majik.Core.Api`, `Majik.Bot`. No baseline | the analyzer |
| `MJKB10` (`CardFactoryReferenceAnalyzer`) | a type of `Majik.Core.CardData.Factories`, or a `using` of that namespace, in a file outside it (#4619). No baseline: the count is zero | the analyzer |
| `MJKB12` (`CardTextReferenceAnalyzer`) | a type of `Majik.Core.CardText` or of a namespace under it (the one reader of printed text), a member of one (reached through a value, or an extension method), or a `using` of that namespace, in code inside `Game`, `Rules`, `Stack`, `Zones`, `Effects`, `Combat`, `Layers`, `Targeting`, `Payments` or `StateMachine` of `Majik.Core` (L7, #5377, line-shape proof design 6.1). A game runs from committed definitions, never from Oracle text. No baseline: the count is zero | the analyzer |
| `MJKB13` (`AwaitedEntryAnalyzer`) | a synchronous move onto the battlefield (CR 614.12, #5516): an entry that can ask a player something is awaited. The sites that are left are in `awaited-entry-sites.tsv`, which only shrinks (#5517, #5518, #5519); rewrite it with `scripts/awaited-entry-sites.py --report <log of a build with -p:EntryBaselineReport=true>` | the analyzer |
| `MJKB14` (`AwaitedDepartureAnalyzer`) | a synchronous move of a permanent off the battlefield (CR 610.3, #5516): the returns it causes would come after the next instruction. Taking a card out of a battlefield list by hand (`Zones.Battlefield.RemoveCard`) is one too. Use the awaited form (`MoveCardAsync`, `MoveCardsToAsync`, `Fx.SacrificeAsync`, ...); `scripts/codemod` has the rewrite `awaited-departure`. The analyzer names the few places whose caller settles the returns. No baseline: the count is zero | the analyzer |

A seat is asked only through the game's decisions channel, which judges every answer (#4610):
`IDecider.Decide`, `new AgentDecider`, `AgentRegistry.Registered` and the registry's agent table are banned
outside the funnels (RS0030). Take an agent from `AgentRegistry.Get`, `ResolutionContext.AgentFor` or the
driver's map, all of which ask through the channel.

**Asking (CR 101.4).** Card code builds a decision record and asks it through `ResolutionContext.Decisions`
(`PlayerDecisions.Of(player)` where there is no context); `IsSeated` says whether anybody answers, and
`EffectQuestions` has the questions many cards ask in the same words. Calling an `IPlayerAgent` prompt method,
`ResolutionContext.AgentFor`, `AgentRegistry.Get` and `PlayerDecisions.AgentOf` are counted per file: the
counts fall as #4613 moves the call sites, and the list goes with `IPlayerAgent` (step 8.6).

`Card.ZoneChangeCount` is banned outside `Card` (RS0030): hold an `ObjectRef` (`Card.Ref`) and resolve it with
`Game.TryGet`, which gives null once the card has changed zones (CR 400.7). Structural step 5 lowers both
baselines to the classified floor.

**Payment (CR 601.2f-h, 118).** A cost is a component of a `TotalCost`; the player's choice of mana abilities
and units is a `PaymentPlan`; `Payment.Execute` validates the plan and pays. Banned elsewhere: `Player`'s pool
spends, `ManaPool.Remove`, `Pay` on a cost object (through an interface or its own class), `PayAtCast` and
`new ManaPaymentResolver`. Nothing is baselined (#4600): the ways through are the funnels. A cast also says how
it is paid (`CastPaymentGuardTests`): one with no `CastPayment` charges no mana.

**The stack (CR 601.2i, 602.2b).** A spell or ability gets onto the stack as the last stage of its proposal.
`Stack.Push` is open only to `OntoTheStack.Put`, which `BecomeCast`, `BecomeActivated`, the trigger drain
(CR 603.3) and `SpellCopier` (CR 707.10) call, and which announces the object's targets as it goes on
(CR 601.2c, #5300): no use is baselined (#4608).

**Card factories.** The engine does not name a card. It builds one by name (`NamedCardFactory`, and for a spell's
definition `NamedSpellDefinitions`: a factory opts in with `Create(CardBuildContext)` or `Definition(SpellBindContext)`),
reads what a card prints from the card (`Card.PrintedDiscardedThisTurnCost` and the other printed cast options), and
owns any helper two cards share (`TokenFactory`, `Devotion`, `UntapStepRestrictions`). Code under
`Majik.Core/CardData/Factories` may name the engine and other cards. The namespace is the folder
(`CardFactoryBoundaryTests`); structural step 8.11 makes it an assembly and this rule the compiler's.

**Blocking.** The engine waits for players, so it is async all the way down: `await`, and make the callers
async. A lambda given to an `Action` (`Effect(string, Action)`, `Effect.WithContext`) cannot wait: use the
`Func<ResolutionContext, ValueTask>` form. Tests may block, with `Majik.TestSupport.Blocking`.

**Card lambdas.** A closure holds the card, players and services of the game it was built in, so a copied
game must rebuild it and a granted ability takes the captures with it. Write `static` and read from the
argument: `ResolutionContext` (`Controller`, `SourceCard`, `ChosenTargets`) in an effect, the ability in a
trigger condition. Counted: a lambda given to an engine constructor, or to an engine method that returns
nothing, a delegate or an engine object; one stored in a field, property, event or collection, or returned;
and a local that goes on to any of these, also inside a collection, a pair or a copy of one. The same holds for a
method group on an instance or on a local function that is not `static`. Not counted: a lambda that is run and
forgotten (LINQ, a query that returns a value or a list of cards, an awaited choice), so a static body may
filter by what it read.

An engine method that returns a value or a task **and keeps** the lambda looks like a query: add it to
`CardLambdaAnalyzer.ValueReturningKeepers`. A LINQ query counts as run even before it is enumerated, so do not
write an engine type that stores a lazy sequence it was given.

**Game construction.** Only `GameBuilder` constructs players and game services; `TestGame`
(`Majik.TestSupport/README.md`) is the way in for a test. A hand-set zone is banned in tests because it does
nothing for a seated player, so a test can pass without testing anything; the engine's own set-then-add path
is not affected.

**Fault sinks.** `EngineDiagnostics.Reported`, `GameFacade.OnEngineDiagnostic` and
`GameFacade.OnEventHandlerError` are shared by every game in a testhost, so a test that reads one also sees the
faults of the games other tests run at the same time. Use `EngineDiagnostics.Collect()`, or your own game's
`facade.EventBus.OnHandlerError`. `FaultSinkGuardTests` (`Majik.Core.Api.Tests`) fails on a new public static
delegate that takes an exception and is not in the list.

Each guarded project has two tab-separated files, applied by `BannedApiBaselineSuppressor`:

- `BannedApiBaseline.tsv` — `symbol, file, count`: existing debt. One use over the count and every use
  of that symbol in that file is reported, so the build fails. Counts only go down.
- `BannedApiFunnels.tsv` — `symbol, file, reason`: the funnels and layered reads themselves, and the tests
  whose subject is the banned member. Add a row only for code that is the one way through, with the reason.

A constructor is listed as `new Type` (all overloads counted together).

**Why two mechanisms.** RS0030, `MJKB01` to `MJKB04` and `MJKB06` report every use and the suppressor
silences the counted ones. That costs the compiler time that grows faster than the number of uses: with the tests' 28,800
uses it made a clean compile of `Majik.Core.Tests` four times slower (#4671). `MJKB05` counts a file's uses
against the same two files itself and reports only a file and symbol over its count, so the large test lists
cost nothing while they shrink. `MJKB09`, with thousands of card lambdas, counts the same way. In a report build (`-p:BannedApiReport=true`, used by the script and CI) it
reports every use and the suppressor marks the allowed ones, so the report and `--check` see them all.

No `#pragma`, `[SuppressMessage]`, `NoWarn`, editorconfig severity or generated-code marker may silence a
ban; `BannedApiBaselineTests.NoBanIsSilencedOutsideTheBaseline` fails on any of them.

## When the build fails

Use the funnel, layered read or entry point the error names. For `MJKB09`, every non-static card lambda in
the file is listed once the file is over its count: make the new one `static`. For a card that may not be on the battlefield,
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

That is all: no total is checked in (#4869). `BannedApiBaselineTests.Baseline_NeverGrows` sums each symbol over
the baselines (one sum for the engine and the bot, one per test project) and compares it with the same sum on
`main`, read through git (`Majik.TestSupport/Ratchet.cs`), so two changes that each lower a count do not meet
on a line. The script refuses to raise a project's total for a symbol (a moved or renamed file keeps it).
Banning a new member needs `--allow-growth` once and the row the failing test prints, in
`Majik.TestSupport/ratchet-growth.tsv`.

The baselines merge row by row with the merge driver (`python scripts/merge-rows.py --install`, once per
clone; `--resolve` after a merge stopped on conflicts): the lower count wins. Where that leaves a count
wrong for the merged code, run `--update`.
