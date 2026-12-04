# CLAUDE.md

Guidance for Claude Code (claude.ai/code) working in this repository.

## Project

**Majik** — open-source Magic: The Gathering rules engine in C# / .NET 10. UI-agnostic, event-driven, state-machine based.

Solution: `Majik.sln`. Top-level projects:

- `Majik.Core/` — engine library. Ships the Modern card pool embedded at `CardData/Embedded/modern-cards.json.gz`.
- `Majik.Core.Api/` — DTOs + JSON contracts shared with clients.
- `Majik.Core.SourceGen/` — Roslyn source generator that emits the `[CardName]` -> factory dispatch table consumed by `Majik.Core`.
- `Majik.Server/` — ASP.NET Core host. REST + SignalR `/hubs/match` + OpenAPI.
- `Majik.Bot/` — game-playing bot (EV search, decision policies).
- `Majik.Console/` — diagnostic CLI. Subcommands: `export-modern-cards` (regenerates the embedded card seed) and `tune-bot-weights` (offline self-play optimizer for `ArchetypeWeights`). Not a gameplay UI.
- `Majik.*.Tests/` — xUnit + FluentAssertions + Moq. 20,000+ tests across the engine, API, server, and bot suites. `Majik.Bot.Tests.Integration` exists for bot-vs-bot smoke but is mostly skipped — treat it as supplementary.

## Common commands

```bash
dotnet build Majik.sln
dotnet test  Majik.sln
dotnet test  Majik.Core.Tests/Majik.Core.Tests.csproj
dotnet test  --filter "FullyQualifiedName~StateBasedActionsTests.LegendRule"
dotnet test  --filter "FullyQualifiedName=Majik.Core.Tests.Rules.LegendRuleTests.LegendRule_AppliesOnlyToCreaturesAndPlaneswalkers"

dotnet run --project Majik.Console -- export-modern-cards <path-to-scryfall-all-cards.json>
```

## OpenAPI contract (portal integration)

`Majik.Server` emits its OpenAPI document at `/openapi/v1.json` (`AddOpenApi()` + `MapOpenApi()` in `Program.cs`). The portal commits that document as `majik.portal/openapi.json` and regenerates its typed Angular client from the committed copy via `npm run openapi` (`openapi:fetch` curls the deployed `/openapi/v1.json`, then `ng-openapi-gen` regenerates `src/app/core/api/`).

`Majik.Server.Tests/OpenApiContractDriftTests.cs` is the **contract-drift gate**: it GETs `/openapi/v1.json` on an in-process test host, normalizes it (sorted keys; the volatile `servers` host and `info.version` stripped), and diffs against the committed snapshot `Majik.Server.Tests/Snapshots/openapi.v1.json`. Any DTO / event / endpoint change that alters the contract fails this test in core CI — at PR time, in one repo — so a forgotten portal `npm run openapi` is caught here instead of breaking at runtime.

When this gate fails (or you intentionally change the contract):

1. Regenerate `Majik.Server.Tests/Snapshots/openapi.v1.json` from the emitted document.
2. In `majik.portal`, run `npm run openapi` to refresh `openapi.json` + the generated client.
3. Ship the API change **first** (api-first deploy ordering) so the portal never builds against a contract the deployed API hasn't shipped yet.

## Card data

The engine reads its Modern-legal pool from a gzipped JSON resource embedded in `Majik.Core`:

- **Resource:** `Majik.Core/CardData/Embedded/modern-cards.json.gz` (~22k rows, ~1.8 MB compressed).
- **Loader:** `Majik.Core/CardData/EmbeddedCardRepository.cs` — the only `ICardRepository` implementation. Reads the gzipped JSON into an in-memory `Dictionary<string, CardEntity>` once at startup. No database, no HTTP hop.
- **`IsImplemented` flag:** **derived at load time** from the `[CardName]` factory registry (`Majik.Core/CardData/Factories/ImplementedCardNames.cs`) — `EmbeddedCardRepository` overrides whatever the gz stored. The flag stored in the seed is human-inspectable only, never authoritative. No runtime mutation surface.

Because `IsImplemented` is recomputed from code, **a card PR that only adds a `[CardName]` factory does NOT need to regenerate `modern-cards.json.gz`** — the flag flips on automatically. This deliberately ends the binary-seed merge-conflict treadmill (every regen used to conflict with every other open card PR). Only regenerate the seed on a **Scryfall data refresh** (new cards / errata).

To refresh from a Scryfall bulk export:

```bash
dotnet run --project Majik.Console -- export-modern-cards <path-to-scryfall-all-cards.json>
```

`Majik.Console/Commands/ExportModernCardsCommand.cs` filters to Modern legal/restricted, dedupes by name (highest `released_at` wins), stores `IsImplemented` (via the same `ImplementedCardNames` source of truth, for inspection), writes the gzipped JSON, and round-trips through `EmbeddedCardRepository` as a sanity check. Commit the regenerated `.json.gz` (only needed on a data refresh, not per card PR).

## Adding card behaviour

- **Named factory:** create a class under `Majik.Core/CardData/Factories/` with `[CardName("Card Name")]`. `Majik.Core.SourceGen.NamedCardFactoryGenerator` wires it into the dispatch table at build time — no manual registration.
- **Spell template:** for plain-vanilla spells the binders under `Majik.Core/CardData/SpellTemplates/` may already cover the oracle text via regex; check there first before writing a named factory.

Adding a factory flips `IsImplemented` automatically — it is derived from the `[CardName]` registry at load time (`ImplementedCardNames`). **No need to regenerate `modern-cards.json.gz`** for a card PR; that file is only regenerated on a Scryfall data refresh.

## Rules authority

The official Magic: The Gathering Comprehensive Rules (2025-11-14) are the source of truth for game-logic decisions. The text is **not redistributed in this repository** — it is copyrighted by Wizards of the Coast LLC. Download the latest TXT from <https://magic.wizards.com/en/rules> and (optionally) place it at `MagicCompRules 20251114.txt` (gitignored). `RULES_REFERENCE.md` indexes the most-touched rules. Cite rule numbers (e.g. `Rule 704.5j`) when implementing or reviewing rules code.

## Architecture

### Game state machine + turn/phase/step flow

- `GameStateMachine` — `Initializing | Mulligan | Playing | GameOver` (`Majik.Core/StateMachine/`). The only live state machine.
- Turn-level (phase) and step-level flow is **not** a state machine — in the live engine (`GameFacade` → `GameDriver` → `TurnDriver`) it's driven directly by `TurnDriver`, which emits the typed `PhaseStateChangedEvent` per CR-505 phase + `StepStartedEvent` per step. The vocabulary lives in two enums that now match the Comprehensive Rules: `PhaseStateType` (= MTG phases: TurnBeginning/PreCombatMain/Combat/PostCombatMain/TurnEnding) and `StepStateType` (= MTG steps: Untap/Upkeep/Draw/…/Cleanup).

Phases are pluggable (`Majik.Core/Game/Phases/`). The sequence supports MTG's extra-turn / extra-phase / extra-step insertion (Rule 500.7–9). `TurnDriver` + `PriorityManager` coordinate the live flow.

### Engine entry point

The live engine is **`Majik.Core.Api.GameFacade`** → **`GameDriver`** → **`TurnDriver`**. `GameFacade.Create` builds the facade + driver; the server reaches it via `ServerGameFactory`/`GameRegistry`. Shared subsystems (`ZoneService`, `StateBasedActions`, `StackResolver`, `CombatManager`, `ContinuousEffectsService`, `GameStateMachine`) are composed into this path. New gameplay surfaces are coordinated through `GameFacade`/`TurnDriver`.

(There is no `Game` aggregate root — an earlier `Domain.Aggregates.Game` + `PhaseManager` parallel design was vestigial and removed; the engine has only the facade/driver path above.)

### Event bus

`IEventBus` / `EventBus` in `Majik.Core/Events/`. Public `GameEvent` subclasses (`CardDrawnEvent`, `GameStateChangedEvent`, `LifeChangedEvent`, `TurnStartedEvent`, `StepStartedEvent`). The game-lifecycle channel (`GameStateChangedEvent`: Initializing/Mulligan/Playing/GameOver) is kept separate from the phase/step channel (`PhaseStateChangedEvent` / `StepStartedEvent`). Domain-internal events under `Majik.Core/Domain/DomainEvents/` (`SpellCastEvent`, `PriorityPassedEvent`, `StackObjectResolvedEvent`). Engine is UI-agnostic — clients subscribe.

**DEBUG fail-fast:** `GameFacade` wires `EventBus.OnHandlerError` to a rethrowing sink in DEBUG builds (`GameFacadeErrorSinkInitializer`). Event-handler bodies must not throw on normal execution paths — a throw in DEBUG crashes the process immediately so the bug surfaces during development / tests. Release builds leave the sink null (silent swallow) to preserve live-game isolation. If you add a handler that can throw under ordinary conditions you will see an unhandled-exception crash in tests before it reaches production.

### Stack + priority + SBAs

- `Majik.Core/Stack/Stack.cs` — spell/ability stack holding `IStackObject`s.
- `PriorityManager` + `StackResolver` (`Majik.Core/Services/`) — priority-passing + resolution loop.
- `Majik.Core/Rules/StateBasedActions.cs` — SBAs (Rule 704), run before any player gets priority.
- `Majik.Core/Rules/ActionValidator.cs` + `RulesEngine.cs` — action validation.

### Cancelling a cast or activation (CR 601.2, 602.2b, 732.1)

`CancelCastCommand` (the one command, for casts and activations) backs out and rewinds: nothing is paid or tapped, nothing goes on the stack, no "cast"/"activated" event, and `PriorityLoop` asks the same player again. `RemoteAgent` lists it only at prompts that come before costs are paid:

- a **cast's** modes, X and targets (`Stack.BeingCast`) and its mana payment;
- a **non-mana activated or loyalty ability's** targets and X (and modes, should one be announced at activation), while `GameContext.ActivatingPlayer` is the player (set by `TurnDriver` / `GameFacade` `DispatchActivate` / `DispatchLoyalty` through `GameContext.BeginActivation`, ended before the mana step), then its sacrifice-cost and mana prompts;
- never at **resolution-time** prompts (an ability or spell choosing on resolution, X at resolution, an upkeep payment) or a **triggered** ability's targets (CR 603.3d).

Dispatchers that collect targets must not swallow `CastCancelledException` as an illegal action (it is an `InvalidOperationException`): rethrow it so `PriorityLoop` sees it. Bots (`IPlayerAgent`s that are not `RemoteAgent`) never send it.

### Abilities + effects

`Majik.Core/Abilities/` — the four ability shapes (`ActivatedAbility`, `TriggeredAbility` + `TriggerManager`, `StaticAbility` + `StaticAbilityManager`, `ReplacementEffect` + `ReplacementEffectManager`) plus `ManaAbility`. Effects live under `Majik.Core/Effects/` (each `IEffect` is its own class; one-shot effects are also built inline via `Fx.Inline`). Costs (`Majik.Core/Costs/`), targeting (`Majik.Core/Targeting/`), spells (`Majik.Core/Spells/`) are separate subsystems composed by `SpellCaster`, `AbilityActivator`, `ManaAbilityActivator` in `Majik.Core/Services/`.

### Cards + zones

Card hierarchy: `Card` -> `Permanent` -> `Creature` / `Artifact` / `Enchantment` / `Land` / `Planeswalker`; plus `Instant` / `Sorcery`. Types under `Majik.Core/Cards/Types/`. Zones (`Majik.Core/Zones/`) are managed by `ZoneManager` + `ZoneService`; movement always goes through these so events fire.

### Keyword parsing (data side, not gameplay)

`Majik.Core/CardData/Parsing/`:
- `KeywordRegistry` — catalog of known keywords (Official / Parameterized / Custom / CardName).
- `KeywordParser` — lightweight tokenizer used by the binders to recognize keyword lines on Scryfall oracle text.

Per-card behaviour lives in the named factories under `Majik.Core/CardData/Factories/` (dispatched via `[CardName]` attributes + `Majik.Core.SourceGen`) and the spell templates under `Majik.Core/CardData/SpellTemplates/`.

## Testing

xUnit + FluentAssertions + Moq. Tests mirror source folder layout under `Majik.Core.Tests/`. Shared fixtures: `Majik.Core.Tests/Helpers/TestDataBuilder.cs` + `TestEventBus.cs` — use these instead of hand-rolling setup. Rules-engine tests live under `Majik.Core.Tests/Rules/`.

## Planning docs

Historical phase docs (`KEYWORDS_*.md`, `MECHANICS_GAP.md`, `ROADMAP.md`, etc.) live under `docs/archive/`. They document prior decisions but are **not authoritative** — when they conflict with the code, the code wins. Don't update or create new phase docs unless explicitly asked.
