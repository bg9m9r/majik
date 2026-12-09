# CLAUDE.md

Guidance for Claude Code (claude.ai/code) working in this repository.

## Project

**Majik** — open-source Magic: The Gathering rules engine in C# / .NET 10. UI-agnostic, event-driven, state-machine based. The only client is the Godot desktop client (`Majik-Gaming/majik.client`), which runs the engine in-process through `GameFacade` and the `Majik.Core.Api` DTOs, prompts, events and commands. The Angular web portal is deprecated and being removed; `Majik.Server` is the legacy server contract, kept building until its future is decided (`Majik-Gaming/majik#3565`). Status lives on the project board (<https://github.com/users/bg9m9r/projects/4>), not in this file.

Solution: `Majik.sln`. Top-level projects:

- `Majik.Core/` — engine library. Ships the card pool (Modern, Legacy and Vintage) embedded at `CardData/Embedded/modern-cards.json.gz`.
- `Majik.Core.Api/` — the engine's public surface: `GameFacade`, DTOs, prompts, events and commands shared with clients.
- `Majik.Core.SourceGen/` — Roslyn source generator that emits the `[CardName]` -> factory dispatch table consumed by `Majik.Core`.
- `Majik.Server/` — **legacy** ASP.NET Core host. REST + SignalR `/hubs/match` and `/hubs/notifications` + OpenAPI. Profiles, decks and matches use MongoDB.
- `Majik.Bot/` — game-playing bot (heuristic and search strategies, decision policies). `BotSeat` is the one construction of a bot seat (default strategy `heuristic`); the desktop client, the full-game gate and the server all build it there.
- `Majik.Bot.Probes/` — strength-probe heads and ladder panel, run by `Majik.Console probe`.
- `Majik.TestSupport/` — the harness the engine and bot test projects share (`TestGame`, `ExpectedFailure`). No tests of its own.
- `Majik.Console/` — diagnostic CLI. Subcommands: `export-modern-cards` (regenerates the embedded card seed), `tune-bot-weights` (offline self-play optimizer for `ArchetypeWeights`) and `probe` (strength probes). Not a gameplay UI.
- `Majik.*.Tests/` — xUnit + FluentAssertions + Moq: `Majik.Core.Tests` (engine), `Majik.Core.Api.Tests` (real games through the facade, the deck validation suites under `DeckValidation/`, `IndependentReprove/` probes), `Majik.Bot.Tests` (bot, the `FullGameGate/` and the opt-in deck soak), `Majik.Server.Tests` (legacy server). `Majik.Bot.Tests.Integration` is bot-vs-bot and fuzz, mostly skipped — treat it as supplementary.

## Common commands

Every local test run goes through `tools/test-slot.sh` (Git Bash) or `tools/test-slot.ps1` (PowerShell): at most 3 run at once on the machine by default (`MAJIK_TEST_SLOTS` overrides it), because parallel testhosts have exhausted its memory; the count was measured on 2026-12-07 after #4556. The wrapper waits for a free slot, so do not poll for `testhost` processes first. Waiting can outlast a foreground tool timeout; run long or queued runs in the background. A slot limits runs, not testhosts: `dotnet test` on the solution (also with no project named) starts one testhost per test project at once, so name the project, or add `-m:1`.

```bash
dotnet build Majik.sln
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

## Merging: `main` has a merge queue

The repository is `Majik-Gaming/majik` (moved from the `bg9m9r` user account on 2026-12-07, organization renamed from `Majik-Gaming-LLC` the same day; old URLs redirect). `main` has a merge queue (ruleset `main merge queue`, id 28968594: squash, `ALLGREEN` grouping, at most 5 entries built and merged together, 30-minute check timeout). The queue builds each pull request merged with everything ahead of it and runs the required checks (`build-test`, `dco`) on that result before it lands, so two pull requests that are green alone can no longer break `main` together (`Majik-Gaming/majik#4834`).

- Merge with `gh pr merge <number> --squash --auto`. It adds the pull request to the queue once its own checks pass; the queue merges it.
- Nobody merges around the queue: no direct push to `main`, no admin merge, no bypass. If the queue removes a pull request, read the failed `merge_group` run, fix the branch and enqueue it again.
- A workflow that produces a required check must also run on `merge_group`, and its steps must not assume pull-request context (`github.event.pull_request` is empty there).

**Keeping a pull request current is a script's job, not an agent's** (#4925): `tools/pr-refresh.sh [--rerun-flaky] <PR>...` (Git Bash) merges `main` in, runs the guards of the generated tables and regenerates them from the merged tree when one fails (they drift with no conflict; committed only when no row got worse and the guards pass; #5085), re-runs failures that are all on its known-flaky list, and re-enqueues a pull request that had auto-merge on or was dropped from the queue. It prints one line per pull request; start an agent only for `NEEDS-AGENT` (a source conflict, a real failure or a regeneration that is worse; the branch is left as it was). `--regenerate` rewrites the tables of a branch that already holds `main`. `WORKFLOW-BROKEN <PR> <file>` (exit 3) means a required check cannot report because its workflow file fails at startup: fix the file. A watcher loop calls `tools/pr-refresh.sh --check-only <PR>...` (reads only) at least every 15 minutes and reads `QUEUED` from the merge queue entry, never from the auto-merge flag, which GitHub clears on queueing. A new generated table or `MAJIK_UPDATE_*` switch goes into `scripts/generated-tables.tsv`. Tests: `tools/pr-refresh.tests.sh`.

## OpenAPI contract (legacy server)

The portal is deprecated; this contract is kept only while `Majik.Server` builds. `Majik.Server` emits its OpenAPI document at `/openapi/v1.json` (`AddOpenApi()` + `MapOpenApi()` in `Program.cs`). The deprecated portal committed that document as `majik.portal/openapi.json` and regenerated its Angular client from it; do not regenerate the portal's client.

`Majik.Server.Tests/OpenApiContractDriftTests.cs` is the **contract-drift gate**: it GETs `/openapi/v1.json` on an in-process test host, normalizes it (sorted keys; the volatile `servers` host and `info.version` stripped), and diffs against the committed snapshot `Majik.Server.Tests/Snapshots/openapi.v1.json`. Any DTO / event / endpoint change that alters the contract fails this test in core CI at PR time. A change to `Majik.Core.Api` also affects the desktop client: call that out in the item and pull request.

When this gate fails (or you intentionally change the contract), regenerate `Majik.Server.Tests/Snapshots/openapi.v1.json` from the emitted document.

## Card data

The engine reads its pool (every card Modern, Legacy, Vintage or Commander has, banned and restricted ones included, which covers Pauper; #4700, #4882) from a gzipped JSON resource embedded in `Majik.Core`:

- **Resource:** `Majik.Core/CardData/Embedded/modern-cards.json.gz` (~33k rows, ~4.7 MB compressed; the file keeps its old name). The format is `Majik.Core/CardData/CardSeed.cs`, shared by the loader and the exporter: the printed fields, plus `oracleId`, `firstSet`, `firstReleased`, `latestSet`, `layout`, `keywords`, `legalities`, `joinedPool` (the date of the refresh that added the row) and, for multi-faced cards, `faces`. The added fields describe the card for tools, clients and the deck check; no rule of play reads them (`CardEntity.ScryfallKeywords` is not `CardEntity.Keywords`), except the rule for new cards below.
- **Loader:** `Majik.Core/CardData/EmbeddedCardRepository.cs` — the only `ICardRepository` implementation. Reads the gzipped JSON into an in-memory `Dictionary<string, CardEntity>` once at startup. No database, no HTTP hop.
- **`IsImplemented` flag:** **computed at load time** from the `[CardName]` factory registry (`Majik.Core/CardData/ImplementedCardNames.cs`). The seed does not store it. No runtime mutation surface.
- **New cards are not playable without a definition** (`Majik.Core/CardData/NewCards.cs`, #4633): a card first released after 2026-06-23, or added by a later refresh, is refused by `CardImplementation.IsPlayable` until it has one, however much of its text the binders pick up. Nothing is listed by hand.

Because `IsImplemented` is computed from code, **a card PR that only adds a `[CardName]` factory does NOT need to regenerate `modern-cards.json.gz`** — the flag flips on automatically. This deliberately ends the binary-seed merge-conflict treadmill (every regen used to conflict with every other open card PR). Only regenerate the seed on a **Scryfall data refresh** (new cards / errata).

To refresh from a Scryfall bulk export (`default_cards`; download it outside the repository):

```bash
dotnet run --project Majik.Console -- export-modern-cards <path-to-bulk-file> \
  --diff Majik.Core/CardData/Embedded/modern-cards.json.gz --report <path-outside-the-repo>/seed-diff
```

`Majik.Console/Commands/ExportModernCardsCommand.cs` reads JSON Lines or a JSON array (gzipped or not), keeps the cards Modern, Legacy, Vintage or Commander has, dedupes by name (highest `released_at` wins), writes the gzipped JSON, round-trips it through `EmbeddedCardRepository` as a sanity check, and with `--diff` writes the Markdown and TSV report (matched by Oracle id) for the refresh PR. No card is dropped for being banned or restricted; a sticker sheet is dropped, because it is not a card (CR 123.2). Commit the regenerated `.json.gz` (only needed on a data refresh, not per card PR).

### Legality is per format

Each row carries Scryfall's `legalities` per format (`CardEntity.Legalities`; read it through `LegalityIn(GameFormat)`). A game has a format (`GameOptions.Format`, `GameFacade.Format`; Modern by default). Legality is deck construction: `Majik.Core.Rules.DeckValidator` checks it and `Majik.Core.Api.DeckCheck`, which a client runs before building a game, adds the cards the engine cannot play. `GameFacade.Create` checks no deck and no rule of play refuses a card for its legality.

How a deck of a format is built is data too: `GameFormat.DeckRules()` (`DeckRules`: size, copy limit, whether the deck has a commander), which `DeckValidator` reads. Commander (`GameFormat.Commander`, CR 903.3 to 903.5, 702.124) is one such set: a deck list marks its commander or partner pair (`DeckListEntry.IsCommander`), and the check holds every card to their colour identity. Colour identity is card data, `CardEntity.Identity`, read once from the seed's `colorIdentity`; `ColorIdentityByRuleTests` recomputes it by rule over the pool. Banned cards are the seed's `commander` legality (Mana Crypt is refused, Sol Ring is not), and the pool holds the cards only Commander has (#4882); an Attraction card is no card of a deck (CR 717.2), and a sticker sheet is not a card, so the exporter leaves it out (CR 123.2). Do not add a second deck check for a format: add its `DeckRules`.

## Adding card behaviour

- **Named factory:** create a class under `Majik.Core/CardData/Factories/` with `[CardName("Card Name")]`. `Majik.Core.SourceGen.NamedCardFactoryGenerator` wires it into the dispatch table at build time — no manual registration.
- **Spell template:** for plain-vanilla spells the binders under `Majik.Core/CardData/SpellTemplates/` may already cover the oracle text via regex; check there first before writing a named factory.

Adding a factory flips `IsImplemented` automatically — it is derived from the `[CardName]` registry at load time (`ImplementedCardNames`). **No need to regenerate `modern-cards.json.gz`** for a card PR; that file is only regenerated on a Scryfall data refresh.

## Banned members (raw mutators, printed reads, hand-built games, capturing card lambdas)

The build fails on a new raw state mutation (counters, damage, life, tap) or printed-characteristic read (`HasType`, `BasePower`, `is Creature`) in `Majik.Core` / `Majik.Core.Api`; on one player taken from several there (`players.First(p => p != me)`: use `ContextOpponents`, three to five players are legal); on a player, game service, driver or priority loop constructed outside `GameBuilder` there, in `Majik.Bot` or in a test project; on a card zone set by hand in a test; and on a new non-`static` lambda that card behaviour keeps (`Majik.Core/CardData/`). The error names what to use. Do not add rows to `BannedApiBaseline.tsv`; after removing uses, lower it with `python scripts/banned-api-baseline.py --update`. That is the whole change: no total is checked in (below). See `Majik.Core.Analyzers/README.md`.

## Generated tables and counts that only fall

Built so that two pull requests do not meet on a line (#4869); `scripts/generated-tables.tsv` lists every table with its switch and tests, and each guard's failure names the command.

- A count that only falls has **no checked-in number**: the guard compares it with the same count on `main`, read through git (`Majik.TestSupport/Ratchet.cs`; `Ratchet.Rises(name, tree => counts)`). The banned-API totals, the layer matrix's expected failures, the unproved three-seat rows and `UnimplementedCards.CastWays` work this way. Do not add a `const int Ceiling` or a totals file: every pull request that lowers it would conflict with every other.
- The base is the merge base of `HEAD` and `origin/main` locally, and `MAJIK_RATCHET_BASE=HEAD^1` in CI (what the change is merged onto, in the merge queue too; the checkouts fetch two commits for it).
- An intended rise is a row in `Majik.TestSupport/ratchet-growth.tsv` (`ratchet, key, from, to, why`; the failure message prints it). It is valid for that one rise and the guard asks for it back when spent.
- The tables (one row per file, card or line) merge row by row with the driver `majik-rows`: run `python scripts/merge-rows.py --install` once per clone, or `python scripts/merge-rows.py --resolve` after a merge stopped on conflicts. In a count table the lower count wins. When both sides changed the same row, regenerate the table from the merged tree. GitHub runs no merge driver, so after each push to `main` the workflow `merge-rows.yml` (`tools/pr-refresh.sh --rows-only`, #4897) merges `main` into open pull requests that conflict only in these files and pushes; `git pull` before pushing again. What it leaves (any other conflict, or the same row changed twice) is `tools/pr-refresh.sh <PR>`'s.
- A new table goes into `scripts/generated-tables.tsv` and `.gitattributes`.

## Rules authority

The official Magic: The Gathering Comprehensive Rules (2025-11-14) are the source of truth for game-logic decisions. The text is **not redistributed in this repository** — it is copyrighted by Wizards of the Coast LLC. Download the latest TXT from <https://magic.wizards.com/en/rules> and (optionally) place it at `MagicCompRules 20251114.txt` (gitignored). `RULES_REFERENCE.md` indexes the most-touched rules. Cite rule numbers (e.g. `Rule 704.5j`) when implementing or reviewing rules code.

## Architecture

### Game state machine + turn/phase/step flow

- `GameStateMachine` — `Initializing | Mulligan | Playing | GameOver` (`Majik.Core/StateMachine/`). The only live state machine.
- Turn-level (phase) and step-level flow is **not** a state machine — in the live engine (`GameFacade` → `GameDriver` → `TurnDriver`) it's driven directly by `TurnDriver`, which emits the typed `PhaseStateChangedEvent` per CR-505 phase + `StepStartedEvent` per step. The vocabulary lives in two enums that now match the Comprehensive Rules: `PhaseStateType` (= MTG phases: TurnBeginning/PreCombatMain/Combat/PostCombatMain/TurnEnding) and `StepStateType` (= MTG steps: Untap/Upkeep/Draw/…/Cleanup).

Phases are pluggable (`Majik.Core/Game/Phases/`). The sequence supports MTG's extra-turn / extra-phase / extra-step insertion (Rule 500.7–9). `TurnDriver` + `PriorityManager` coordinate the live flow.

### Engine entry point

The live engine is **`Majik.Core.Api.GameFacade`** → **`GameDriver`** → **`TurnDriver`**. `GameFacade.Create` builds the facade + driver; the desktop client calls it directly in-process, and the legacy server reaches it via `ServerGameFactory`/`GameRegistry`. Shared subsystems (`ZoneService`, `StateBasedActions`, `StackResolver`, `CombatFlow`, `ContinuousEffectsService`, `GameStateMachine`) are composed into this path. New gameplay surfaces are coordinated through `GameFacade`/`TurnDriver`.

A facade seats 2 to 5 players: `GameFacade.Seats` is the list in seat order and every per-player member takes a player id (`ReplaceAgent`, `PopulateSideboard`, `GetStateFor`, `ConcedeAsync`, `SubmitAsync`). Do not add a field or member for "the opponent" or for one of two players. `Alice`, `Bob`, `ReplaceAliceAgent`, `ReplaceBobAgent` and the two-name `Create` are two-seat conveniences for the client and the tests, in `GameFacade.TwoSeats.cs` until `Majik-Gaming/majik.client#188`; engine, server and bot code does not use them.

One game is one `Majik.Core.Game.Game` (players, `GameServices`, `GameOptions`), built by `GameBuilder` (`Build(GameSetup)` for a live game, `BuildCopy` for the bot search's `SandboxGame` and every `GameStateCloner.Clone`, `BuildDetached` where services are needed outside any game): it alone constructs the players and the services, `GameFacade` and `GameDriver` read them from the game, and every seated player reaches it through `Player.Game`. The game owns the stores behind the static registries (`GameServices.Registries`), and `Game.EnterScope()` installs them: anything that builds, reads or runs a game does so inside it. The game also owns its logical clock from build (`GameSetup.Clock` supplies one). A starting position (a test's or a scenario's) is `Game.Place` / `GameFacade.Place`: the card as if it had got there on an earlier turn, with no move event, replacement or trigger. Watchers (`IGameObserver`) are given in `GameOptions.Observers`. The build order (players, services, decks, sideboards) fixes the id sequence of a replay. A copy keeps its source game's options without the observers.

The rules that depend on how many players began the game (CR 800.1) are the game's `StartRules` (`Game.Start`): whether the starting player skips their first draw (CR 103.8a, 103.8c) and how many mulligans are free (CR 103.5c). They come from the number of seats, or from `GameOptions.StartRules` for a variant with its own. Read them there; do not count players for a rule of the start. `Game.Players` is the seating and turn order follows it; `GameSetup.SeatingSeed` draws the seating at random (CR 806.3), and `Game.PlayersAsSetUp` / `GameFacade.SeatsAsSetUp` say which player each listed seat became. When no one chose who starts, `GameFacade.FirstPlayerSlot(seed, seats)` draws it (CR 103.1) and `StartFullGameAsync` takes the result; do not draw it anywhere else, and do not change its values (seeded games and replays begin with them).

A Commander game (CR 903) is `GameOptions.Format = GameFormat.Commander`. `GameFormats.Rules(format)` is the one place that says what a format changes about a game (starting life, and its `DeckRules`, whose `HasCommander` is the one flag for "this format has commanders", for the deck check and for game setup alike); do not test for a format elsewhere. Each `SeatSetup` names its `Commanders` (one or two shells of its own deck); `GameBuilder` puts them face up in the command zone and the rest in the library (CR 903.6), at 40 life unless the seat gives its own (CR 903.7). The game owns `Game.Commanders` (`CommanderState`): which cards are commanders, and per commander card and player the casts from the command zone and the combat damage dealt. `BuildCopy` copies it. Being a commander is the card's (CR 903.3): ask `Game.Commanders.IsCommander(card)`, which goes by card id, so it holds in every zone and for a face-down or back-face object, and never for a copy. Do not store it on a card, an object's state or a player.

A commander's owner may put it into the command zone (CR 903.9, #4768), and is always asked: no path answers for them. From a graveyard or exile it is the state-based action `CommanderReturnCheck` (CR 903.9a, 704.6d): the card goes there first, so "dies" triggers, then each owner is asked once per arrival, in APNAP order, and the ones that go move together; `CommanderState.OwnerLeftItThere` remembers a "no" for that object. Instead of a hand or library it is `CommanderReturnReplacement` (CR 903.9b), one per commander card on the game's `ReplacementBus`, ordered with the other replacements by CR 616.1 and looked at again after another replacement changes the destination (`MayApplyMoreThanOnce`). It asks on the synchronous paths too (`AsksOnEveryPath`, through `ReplacementBus.AskNow`, which `TurnDriver` sets beside the order chooser; the one blocking wait is `TurnDriver.WaitFor`). `CommandZoneReturn.AskOwnerAsync` is the one place the question is asked and worded. `ZoneService` has no case for commanders; a commander's direct add to a hand is funnelled to it per card (`Zone.IsFunnelled`) until every hand is (#3932). A reversed cast is put back with `ZoneService.PutBackReversed` (CR 732.1): not an event, so nothing replaces it.

The game owns its combat: `Game.Combat` (`CombatState`), null when no creature is attacking. It records each attacking creature with what it attacks (a player, a planeswalker or a battle; CR 508.1b), the blocks in order, which attackers are blocked and what has attacked this combat, all by `ObjectRef`. So a permanent that leaves the battlefield is out of combat with no removal call, also when it comes back (CR 506.4, 400.7), and a blocked creature stays blocked when its blocker goes (CR 509.1h). The defending players are derived (`DefendingPlayers`, `AttackedPlayers`; CR 802.2, 802.4): do not store "the defender". Card behaviour asks through `CombatStatus` (`permanent.IsAttacking()`, `CombatStatus.AttackingCreatures(player)`) or `GameContext.Combat`; the game is found through the player or permanent asked about, so an effect resolving in a simulated copy reads the copy's combat, which `BuildCopy` copies. Only the declaration commits (below) and `EntersAttacking` put a creature into it, and "remove from combat" is `permanent.RemoveFromCombat()`. A test that starts in combat declares it with `LiveAttack` (`Majik.TestSupport`).

### Event bus

`IEventBus` / `EventBus` in `Majik.Core/Events/`. Public `GameEvent` subclasses (`CardDrawnEvent`, `GameStateChangedEvent`, `LifeChangedEvent`, `TurnStartedEvent`, `StepStartedEvent`). The game-lifecycle channel (`GameStateChangedEvent`: Initializing/Mulligan/Playing/GameOver) is kept separate from the phase/step channel (`PhaseStateChangedEvent` / `StepStartedEvent`). Domain-internal events under `Majik.Core/Domain/DomainEvents/` (`SpellCastEvent`, `PriorityPassedEvent`, `StackObjectResolvedEvent`). Engine is UI-agnostic — clients subscribe.

**DEBUG fail-fast:** `GameFacade` wires `EventBus.OnHandlerError` to a rethrowing sink in DEBUG builds (`GameFacadeErrorSinkInitializer`). Event-handler bodies must not throw on normal execution paths — a throw in DEBUG crashes the process immediately so the bug surfaces during development / tests. Release builds leave the sink null (silent swallow) to preserve live-game isolation. If you add a handler that can throw under ordinary conditions you will see an unhandled-exception crash in tests before it reaches production.

### Stack + priority + SBAs

- `Majik.Core/Stack/Stack.cs` — spell/ability stack holding `IStackObject`s.
- `PriorityManager` + `StackResolver` (`Majik.Core/Services/`) — priority-passing + resolution loop.
- `Majik.Core/Rules/StateBasedActions.cs` — SBAs (Rule 704), run before any player gets priority.
- `Majik.Core/Rules/ActionValidator.cs` + `RulesEngine.cs` — action validation.

A spell or ability on the stack holds each target as the object it was when chosen (`Majik.Core/Targeting/HeldTarget.cs`; CR 400.7, 608.2b): a card through `TrackedObject`, a spell or ability as the stack object itself (a copy shares its original's card, CR 707.10), a player as the player. `HeldTarget.Current` is the one answer to "is this still the target" (`Game.TryGet`), asked for every spell and ability on resolution; a trigger's source is `SourceObject`, an `ObjectRef`. Do not keep a card, or a count of its zone changes, in a field of a stack object: `StackObjectsHoldNoBareObjectGuardTests` fails on a new one.

### Answers are judged at one point (#4610)

Every answer a seat gives is judged by the game's `DecisionChannel` against its decision record (`Majik.Core/Decisions/`), and one `DecisionPolicy` says what follows: a bot's illegal answer is reported as a contained fault and replaced by the record's `Fallback`; a remote seat is told why and asked again. Ask a player with `IDecisions.Ask` and a decision record (`ResolutionContext.Decisions`, or `PlayerDecisions.Of(player)`), which also puts the question to the controller of a controlled player (CR 720.1); the code that asks does not check the answer. A target question carries its whole legality (`ChooseTargets` with its `TargetTerms`; #4611): an illegal pick reverses a cast or activation (CR 732.1), a triggered ability asks again and then fills (CR 603.3d), a copy's new targets are all or none, and `TargetAnswerGuardTests` fails on a second judge. Call sites not yet converted (#4613) take an agent from `ResolutionContext.AgentFor` or the driver's map, which ask through the channel too, and the build bans going round it. Engine code does not read `AgentRegistry` (`AgentRegistryReadGuardTests`). `IPlayerAgent` has no default implementations; an agent forwards what it does not decide to `BaselineAnswers`, and a test agent derives from `StubAgent`. Attack and block declarations are judged there too, by their request (below), and a refused bot declaration is replaced by the nearest legal one, not by none. A test whose seat answers illegally on purpose is marked `[ExpectsRefusedAnswer(typeof(<decision record>))]`, which excuses refused answers to that kind of decision only.

### Declaring attackers and blockers is a proposal (CR 508.1, 509.1; #4607)

`CombatFlow` runs each declaration as stages (`Majik.Core/Combat/Declarations/`): choose, check, tap (attacks), lock the total cost, pay; then one commit. A cost that is not paid reverses the whole declaration (CR 732.1, `DeclarationReversedEvent`) and the player declares again. `AttackRequest` / `BlockRequest` are the one judge of a declaration (restrictions, requirements, and whether the total can be paid): the channel, a remote seat's prompt and the bots all ask them, through `GameContext.AttackDeclaration` / `BlockDeclaration`. A cost to attack or block is registered on the game's `AttackRestrictionRegistry` (`AttackRestriction`, `BlockCost`); it is never paid or remembered anywhere else. Blocks are one request per attacked defending player, in APNAP order (CR 802.4); nothing may assume one defender. `DeclarationStagesGuardTests` fails on another caller of the commit. A "can't attack <someone>" effect is a `CantAttackRestriction` and an "attacks <someone> if able" effect an `AttackRequirement` on the same registry (CR 508.1c-d, 802.3a), so each attacker has its own legal defenders (`AttackRequest.DefendersFor`).

"Defending player" is about one attacking creature (CR 508.5, 802.2a; #4781). Card behaviour reads `ResolutionContext.DefendingPlayer` as it resolves, or `TriggeredAbility.DefendingPlayer` for per-firing targets and intervening ifs (`DefendingPlayerTargets`): the firing keeps the attack it triggered on (`TriggeringAttack`). Never keep an attack's defender in a variable or field; `DefendingPlayerGuardTests` fails on it, and on a member that names a defending player without an attacker.

### APNAP order (CR 101.4, 603.3b)

`Majik.Core/Services/ApnapOrdering.cs` is the one place players, and what belongs to them, are put in APNAP order (the active player, then each other player in turn order), at any number of seats: `Players`, `Opponents`, `By` (anything that has a player) and `Triggers` (CR 603.3b: each player's pending triggers in APNAP order, then, in a second pass, the abilities whose condition is another ability triggering, `IAbilityTriggeredCondition`). Do not sort or group by the active player, and do not find a seat by arithmetic on the number of players, anywhere else.

An effect that does something to every player, whether or not anyone chooses, walks them in APNAP order too (damage, moves and draws can each offer a player a replacement effect, CR 616.1, and draws are ordered by CR 121.2c): `ContextOpponents.Of` and `GameContext.Opponents` are in it already; take every player from `EachPlayer.Of` in a resolution, or `ApnapOrdering.PlayersThisTurn(list)` where there is only a list. State-based actions give their checks the players and permanents in it.

Several players choosing the same thing ("each player sacrifices", "each opponent discards", "any opponent may") is `EachPlayer` (`Majik.Core/Primitives/EachPlayer.cs`) in card code, built on `IDecisions.AskInApnapOrder` (`Majik.Core/Decisions/ApnapDecisions.cs`): one decision each, in APNAP order, each seeing the earlier answers, the order restarted when a choice makes an earlier player choose (CR 101.4d); then the card carries the answers out together. Do not loop over players and ask each one. "An opponent" that is not a target is `ContextOpponents.ChooseAsync`: a `ChooseOne<Player>` decision that carries its candidates and is asked only when there is more than one. `ApnapOrderGuardTests` fails on a loop over players that waits or changes the game in an order not from the helper, on seat arithmetic and on a hand-made order; what it allows (the turn and priority passing to the next player among them) is listed there with its rule.


### Casting a spell (CR 601.2)

`Majik.Core/Game/Casting/CastPipeline.cs` is the one way a spell is cast: one `ICastStage` per step 601.2a to 601.2i, each passing a `CastProposal` on. A dispatcher hands `SpellCastFlow.CastAsync` the card, the announced costs and a `CastPayment`; it computes no total and asks for no payment itself. The total is locked in at 601.2f, after targets. Everything the player decides about paying is asked in 601.2g before any mana ability is activated, and costs are paid only in 601.2h (`CastPipelineGuardTests`). A stage that changes the game records how to undo it in the `ProposalJournal`; any refusal reverses the journal and publishes `CastReversedEvent`, naming what CR 732.1 does not let it take back (`ProducedMana.Reverse` is the one mana-ability reversal, for casts and activations). A new cost of casting is an `IAdditionalCost` added in 601.2b (`IAddsManaToTotalCost` when it is mana, `IPaysPartOfTotal` when it pays part of the total), never a second payment.

Where a spell may be cast from is judged at 601.2a by `Game/Casting/CastFrom.cs` and nowhere else (CR 601.3, #5142): the caster's own hand, or else a permission (`PlayPermissions.Casts`) or the card's own flashback or escape, at the price it names. An alternative cost is a price, not a permission, so do not rely on its `CanCastFor` for the zone. A new way to cast from outside the hand is added to `PlayPermissions`, which the offer and the judge both read. A cast an effect makes while it resolves is left to that effect; its dispatcher says so with `CastAsync(whileResolving: true)`, never through how it is paid, and `CastPermissionGuardTests` fails on a new one.

Which costs a cast may be announced with is judged at 601.2b by `Game/Casting/CastCosts.cs` and nowhere else (CR 118.8, 118.9, #5147): the alternative cost is one the card has or a permission names, at that price; a proposed additional cost is an optional one the card has; and a cost the way of casting requires (a flashback's sacrifice) is added there, never by the offer. A cost kind it does not name is refused, so a new way to pay is added there, read from the card or the game and never from the proposed cost object.

### Activating an ability (CR 602.2, 606; #4605)

`Majik.Core/Game/Activating/ActivationPipeline.cs` is the one way an activated or loyalty ability is activated: stage 602.2a, then 601.2b to 601.2i (CR 602.2b), on the same pipeline, journal and payment stages as casting (`Majik.Core/Game/Proposals/`). The total is locked in at 601.2f, the cost choices and the payment are asked in 601.2g, and costs are paid only in 601.2h; a loyalty cost is one of them. A refusal reverses the journal and publishes `ActivationReversedEvent`, and `PriorityLoop` treats it as it treats a refused cast. An accepted action is dispatched in one place, `PriorityLoop` with the dispatchers `TurnDriver` gives it; the facade has none of its own. A mana ability is not proposed and does not use the stack (CR 605.3). `ActivationPipelineGuardTests` fails on a second path, and the build fails on a `Stack.Push` outside the two commit stages, the trigger drain and `SpellCopier` (#4608).

### The offer is the dry run of the stages (CR 117.1; #4604)

Every cast and activation stage has a `DryRun`: whether the step has a legal answer now, asking nobody and leaving the game as it was. `OfferDryRun` runs them in order, and what it refuses is not offered (`PriorityLegalActions`, which a person's client and the bots both read). A rule that can refuse a live step goes in that stage and is asked by both, never in the offer code (`OfferJudgesNothingGuardTests`). A cast an effect offers while it resolves (cascade, suspend) asks `GameContext.WhyNotCastWithoutPayingManaCost` before asking the player. An offered action that is then refused is a bug (`OfferedIsExecutableInvariant`).

### Playing a land (CR 116.2a, 305; #4867)

`Majik.Core/Game/LandPlay.cs` is the one judge and the one commit of a land play: the card is a land, it is the player's own main phase with an empty stack and a land play left, and the card is in their hand or a permission in `PlayPermissions.Lands` covers it where it is. The offer asks it as its dry run, and `PriorityLoop` and the back land face of a modal double-faced card ask it again before anything moves, so a seat that proposes an action the offer never listed is refused. A rule that can refuse a land play goes there; a land is never cast (CR 305.9, the 601.2a stage); `LandPlayGuardTests` fails on a second commit. An effect that puts a land onto the battlefield is not a land play (CR 305.4).

### Cancelling a cast or activation (CR 601.2, 602.2b, 732.1)

`CancelCastCommand` (the one command, for casts and activations) backs out and rewinds: nothing is paid or tapped, nothing goes on the stack, no "cast"/"activated" event, and `PriorityLoop` asks the same player again. `RemoteAgent` lists it only at prompts that come before costs are paid:

- a **cast's** modes, X and targets (`Stack.BeingCast`) and its mana payment;
- a **non-mana activated or loyalty ability's** targets and X (and modes, should one be announced at activation), while `GameContext.ActivatingPlayer` is the player (set by `TurnDriver` through `GameContext.BeginActivation`, ended before the mana step), then its sacrifice-cost and mana prompts;
- never at **resolution-time** prompts (an ability or spell choosing on resolution, X at resolution, an upkeep payment) or a **triggered** ability's targets (CR 603.3d).

Dispatchers that collect targets must not swallow `CastCancelledException` as an illegal action (it is an `InvalidOperationException`): rethrow it so `PriorityLoop` sees it. Bots (`IPlayerAgent`s that are not `RemoteAgent`) never send it.

### Abilities + effects

`Majik.Core/Abilities/` — the four ability shapes (`ActivatedAbility`, `TriggeredAbility` + `TriggerManager`, `StaticAbility` + `StaticAbilityManager`, `ReplacementEffect` + `ReplacementEffectManager`) plus `ManaAbility`. Effects live under `Majik.Core/Effects/` (each `IEffect` is its own class; one-shot effects are also built inline via `Fx.Inline`). Costs (`Majik.Core/Costs/`), targeting (`Majik.Core/Targeting/`), spells (`Majik.Core/Spells/`) are separate subsystems composed by the cast and activation stages and by `ManaAbilityActivator` in `Majik.Core/Services/`.

### Cards + zones

Card hierarchy: `Card` -> `Permanent` -> `Creature` / `Artifact` / `Enchantment` / `Land` / `Planeswalker`; plus `Instant` / `Sorcery`. Types under `Majik.Core/Cards/Types/`. Zones (`Majik.Core/Zones/`) are managed by `ZoneManager` + `ZoneService`; movement always goes through these, so every move is offered to the `ReplacementBus` (`Majik.Core/Effects/`) and announced once by a `CardMovedEvent` carrying last-known information (Rule 603.10). Characteristics come from the Rule 613 layers in `ContinuousEffectsService` (`ActiveEffects` on cards).

There is one battlefield (CR 403.1), and `player.Zones.Battlefield` is what that player **controls** (CR 110.2), whoever owns it: read "you control" from your own list, and "you own" from every player's list by `Owner`. Do not read a card's owner's list for control, and do not keep a second "controlled by" scan (`ControlledBattlefieldGuardTests`). Setting a permanent's controller moves it to that player's list, makes it unable to attack until their next turn without haste (CR 302.6) and removes it from combat (CR 506.4); a control-changing continuous effect is a `ControlEffect` (CR 613.1b, 613.7), never a bare layer-2 class.

The layer engine that replaces it is `Majik.Core/Layers/` (structural step 6, #4584): `LayerEngine.Compute(BoardState, effects)` is a pure function that gives the characteristics of every object of a board in one pass, from effects that are data (`ContinuousEffectDef`: a `Selector` read from the view under construction, one `LayerPart` type per sublayer, a duration). A part's type is its layer; nothing takes a layer number. Within a sublayer the order is characteristic-defining abilities, then timestamp, unless one effect depends on another (CR 613.8, #4586): the engine finds that itself, by trying the other part on a copy of the rows and looking whether the first would still exist, apply to the same objects and do the same to them. Nothing declares a dependency; do not add one to an effect, a part or a selector. What a kind of filter, selector or quantity reads from the view (`Reads`) and what a part's layer lets it change (`Changes`) are facts about that one kind, which let the engine skip a trial that cannot matter; a new kind states them and gets a case in `CharacteristicSetGuardTests`. `Layers/Legacy/LegacyBoard.Capture(game)` is the only code there that reads a game: it wraps every legacy `ContinuousEffect` class as an opaque part until the class is ported. **Nothing reads the view yet** (the switch is step 6.10, #4592): a new effect still registers with `ContinuousEffectsService`. The engine's power and toughness effects are data already (step 6.6, #4588): make one with `Effects/PtEffects` (a `ContinuousEffectDef` carried by `DefinedEffect` or `DefinedStaticEffect`), not with a new class. So are its type and colour effects (step 6.7, #4589): `Effects/TypeEffects` and `Effects/ColorEffects`. And its effects that give or take a keyword or take all abilities (step 6.8, #4590): `Effects/AbilityEffects`. The service reads that data from the live game in `Effects/LiveDefinition`, so a new kind of filter or quantity gets its reading there and a case in `PtEffectsAsDataTests`, and a new kind of type or colour change one in `TypeAndColorEffectsAsDataTests`. Data-only tests of the engine are in `Majik.Core.Tests/Layers/` (`LayerBoard`); `MAJIK_LAYER_TIMING=1` with filter `Category=LayerTiming` (`Majik.Bot.Tests`, `-c Release`) times it on the gate's boards and compares it with the legacy answers.

**Shadow mode** (step 6.5, #4587): `Majik.TestSupport/LayerShadow` is a game observer that compares the view with the legacy answers for every battlefield and stack object, at each decision and step after an invalidation, and changes nothing (it reads inside `ContinuousEffectsService.Observe`). It runs in the layer matrix (`[LayerShadowed]`, required on every matrix class), the invariant soak (every game) and the full-game gate (every chaos game and one bot game for each deck, `FullGameGateTests.IsShadowed`, to keep the gate's time); an unlisted difference fails each. `Majik.TestSupport/layer-shadow-differences.tsv` lists the differences that pass, by effect class and characteristic with the item that removes each; it only falls. Do not add a second comparison of the two systems.

Every CR 613.7 timestamp comes from the game's `TimestampAuthority` (`Game.Timestamps`, #4585), for the legacy layer system and the layer engine alike. An object is stamped as it enters a zone, by the `Card.Zone` setter (`Card.Timestamp`, CR 613.7d), and again as it becomes attached, is turned face up or face down, or transforms (CR 613.7e-g); a counter as it is put on (`CounterCollection.Since`, CR 613.7c); an effect as it is created (`ContinuousEffect.CreatedAt`, CR 613.7b). The effect of a permanent's own static ability has the permanent's stamp, not the time its C# object was built (`ContinuousEffect.Timestamp`, CR 613.7a). An effect that puts several objects into a zone at once does it inside `Timestamps.Together()`, which leaves their stamps in APNAP order (CR 613.7m). Do not make a `Timestamp` or keep another counter to order effects by: the constructor is banned outside the authority, and `TimestampAuthorityGuardTests` looks for a second source.

### Keyword parsing (data side, not gameplay)

`Majik.Core/CardData/Parsing/`:
- `KeywordRegistry` — catalog of known keywords (Official / Parameterized / Custom / CardName).
- `KeywordParser` — lightweight tokenizer used by the binders to recognize keyword lines on Scryfall oracle text.

Per-card behaviour lives in the named factories under `Majik.Core/CardData/Factories/` (dispatched via `[CardName]` attributes + `Majik.Core.SourceGen`) and the spell templates under `Majik.Core/CardData/SpellTemplates/`.

## Testing

xUnit + FluentAssertions + Moq. Tests mirror source folder layout under `Majik.Core.Tests/`. Arrange with `TestGame` (`Majik.TestSupport/`, a real game built by `GameBuilder`): do not construct players or services in a new test. Its `README.md` lists the API and how to rewrite an old arrange step; the folders not migrated yet still use `Majik.Core.Tests/Helpers/`. Rules-engine tests live under `Majik.Core.Tests/Rules/`.

A contained engine fault (`EngineDiagnostics.Report`, the facade's own included) is read with `using var faults = EngineDiagnostics.Collect();`, opened before the game starts: it holds the faults of the calling flow's games only (#5023). The process-wide `EngineDiagnostics.Reported`, `GameFacade.OnEngineDiagnostic` and `GameFacade.OnEventHandlerError` are the host's, and the build fails on them in a test project; for event-handler exceptions set your own game's `facade.EventBus.OnHandlerError`.

No test depends on the wall clock (#5136): wait for the task or signal itself (a bound only a hang reaches may guard it), move a `FakeTimeProvider` where the code takes a `TimeProvider`, and write a performance check as `Benchmark.Within`, which holds its limit only with `MAJIK_BENCHMARKS=1`. `WallClockInTestsGuardTests` fails on a new `Thread.Sleep`, `Task.Delay`, wait with a timeout, loop that compares the clock or `Stopwatch` in a test project (#5141); a bound only a hang reaches is a named length of at least a minute. The older sites are in `wall-clock-test-sites.tsv`, which only shrinks.

A static field that can change is shared by every game in the process, parallel tests' included: keep state on the game or its objects, and declare a lookup table with a read-only type. `ProcessWideStateInventoryTests` (`Majik.Core.Api.Tests`) lists what exists and only shrinks (#5136). A test bounds a bot search by iterations, never by milliseconds or the shared search gate (`BotDecidesByWorkNotTimeGuardTests`).

## Validation suites

- `Majik.Core.Api.Tests/DeckValidation/`: per-deck tables (`*-validation.tsv`) of printed lines, proved by `[Validates("Card", line)]` real-game tests; unproved lines are listed in `UnprovedLines.cs` with an open issue each. See its `README.md`.
- **Done records** (`Majik.Core/CardData/Records/`, #4886; owner decision #4884): a card is refused (`CardImplementation.NotProved`, summary "Not yet proved in a game") until its record proves every printed line in a real game. That is every card of the pool, with a definition or built from its text alone (#4937): teaching a binder or a spell template more text releases no card by itself. One generated file for each card with a definition and for each other card a test claims a line of: each printed line (line 0 is the characteristics), the `[Validates("Card", line)]` tests that claim it, and a hash of the printed card, so errata take the proof away. To prove a card: write the real-game tests in `Majik.Core.Api.Tests` with `[Validates]` on each (the card need be in no deck), run `MAJIK_UPDATE_CARD_RECORDS=1` with filter `CardRecordGuardTests`, build again and commit the card's file. `CardRecordGuardTests` fails on a playable card of the pool without a complete record, a card with a definition and no record file, a record that differs from the tests and the card data, and a named test that plays no game. The test projects build games that play unproved cards (`ProvingGames`, a module initializer in each); a test of the refusal asks for a player's game (`new TestGame(playersGame: true)`, or `GameOptions.UnprovedCardsArePlayable = false`). The pool's `IsImplemented` flag does not read the records, so the sweeps over implemented cards still cover unproved ones; the deck check (`DeckCheck`, `CardPlayability`) and `BotDeckAvailability` do. The refusal is one of `CardImplementation.RefusalOf`'s, with its summary for a player. `GameOptions.UnprovedCardsArePlayable` is internal: no client, server or bot host can set it. `BotDeckCatalog.Archetypes` is the decks a player can be offered, the ones a game plays in full; `BotDeckCatalog.AllArchetypes` is every list, for the bot's models, the full-game gate and the audits. A `[Validates]` test that is skipped or wrapped in `ExpectedFailure` proves no line.
- `Majik.Core.Api.Tests/IndependentReprove/`: probes that replay the decks' lines through wire commands only.
- `Majik.Core.Tests/Multiplayer/`: the three-seat table `three-seat-proofs.tsv` (#4812), one row per wording (`OpponentWording`: each opponent, target opponent, each player, an opponent, defending player) of every printed line of an implemented card that names opponents, proved by `[ThreeSeatProof]` / `[ThreeSeatCase]` real-game tests at three seats. A new card whose text names opponents makes the table stale: regenerate it with `MAJIK_UPDATE_THREE_SEAT_TABLE=1` (filter `ThreeSeatTableTests`) and add its proof. An unproved "each opponent", "target opponent", "each player" or "an opponent" line is listed in `UnprovedThreeSeatLines` with an open issue; the unproved "defending player" rows only fall, counted against main (no number is checked in).
- `Majik.Bot.Tests/FullGameGate/`: bot-vs-bot full-game gate over every archetype pair (no fault, zone desync or no-change action; known failures allow-listed by signature) and the opt-in deck soak (`MAJIK_DECK_SOAK=1`, `Category=DeckSoak`).
- **Three-seat refusal** (#4817, owner decision #4885): the three-seat table is `Majik.Core/CardData/three-seat-proofs.tsv`; it lives with the engine, which reads the embedded copy, so build again after regenerating it. A game that began with three or more seats (CR 800.1) refuses a card with an unproved row (`ThreeSeatProofs`, `CardImplementation.NotProvedAtItsTable`, summary "Not yet proved with three or more players."); a game of two seats does not ask, and the test projects' proving games play it. It is one of `CardImplementation.RefusalOf`'s refusals, so the snapshot, `CardPlayability` and the deck check agree. Ask the deck check and the bot decks for the table the deck will sit at (`DeckCheck.Problems(..., seats)`, `CardPlayability.RefusedIn(..., seats)`, `BotDeckAvailability.Of(archetype, cards, seats)`, `BotCommanderDeck.Problems(cards, seats)`); without a number they answer for two seats.

## Planning docs

Historical phase docs (`KEYWORDS_*.md`, `MECHANICS_GAP.md`, `ROADMAP.md`, etc.) live under `docs/archive/`. They document prior decisions but are **not authoritative** — when they conflict with the code, the code wins. Don't update or create new phase docs unless explicitly asked.
