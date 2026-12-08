# Majik engine

[![SonarQube Cloud](https://sonarcloud.io/images/project_badges/sonarcloud-light.svg)](https://sonarcloud.io/summary/new_code?id=bg9m9r_majik)
[![Security Rating](https://sonarcloud.io/api/project_badges/measure?project=bg9m9r_majik&metric=security_rating)](https://sonarcloud.io/summary/new_code?id=bg9m9r_majik)
[![Coverage](https://sonarcloud.io/api/project_badges/measure?project=bg9m9r_majik&metric=coverage)](https://sonarcloud.io/summary/new_code?id=bg9m9r_majik)

Open-source Magic: The Gathering rules engine in C# / .NET 10. UI-agnostic, event-driven, state-machine based.

The only client is the Godot desktop client, [`Majik-Gaming-LLC/majik.client`](https://github.com/Majik-Gaming-LLC/majik.client). It runs this engine in-process through `Majik.Core.Api.GameFacade` and the `Majik.Core.Api` DTOs, prompts, events and commands.

Legacy, not the current direction:

- The Angular web portal (`majik.portal`) is deprecated and being removed.
- `Majik.Server` (REST + SignalR) is the old server contract. It is kept building until its future is decided (Majik-Gaming-LLC/majik#3565). Do not build new features on it.

## Rules authority

The Magic: The Gathering Comprehensive Rules (**2025-11-14**) are canonical for every gameplay decision. The text is not redistributed here: download it from <https://magic.wizards.com/en/rules> and, optionally, put it at `MagicCompRules 20251114.txt` (gitignored). Code and reviews cite rule numbers (for example `Rule 704.5j`). [`RULES_REFERENCE.md`](./RULES_REFERENCE.md) indexes the most-touched rules.

## Status

Status and task lists live on the project board, not in this repository: <https://github.com/users/bg9m9r/projects/4>.

## Projects

Solution: `Majik.sln`.

| Project | What it is |
|---|---|
| `Majik.Core` | The engine library: state machines, stack, priority, state-based actions, abilities, effects, zones, cards, card data. Embeds the Modern card pool. |
| `Majik.Core.Api` | The engine's public surface: `GameFacade`, DTOs, prompts, events and commands shared with clients. |
| `Majik.Core.SourceGen` | Roslyn source generator that builds the `[CardName]` to factory dispatch table. |
| `Majik.Bot` | The game-playing bot (heuristic and search strategies, decision policies, opponent model). `BotSeat` is the one place a bot seat is built. |
| `Majik.Bot.Probes` | Strength-probe heads and ladder panel used by `Majik.Console probe`. |
| `Majik.Server` | Legacy ASP.NET Core host: REST, SignalR (`/hubs/match`, `/hubs/notifications`), OpenAPI at `/openapi/v1.json`. Profiles, decks and matches use MongoDB. |
| `Majik.Console` | Developer CLI, not a game UI. Commands: `export-modern-cards`, `tune-bot-weights`, `probe`. |
| `Majik.Core.Tests` | Engine tests (rules, effects, zones, keywords, simulation). |
| `Majik.Core.Api.Tests` | Tests through the facade: real games over the wire commands, the deck validation suites and independent re-proof probes. |
| `Majik.Bot.Tests` | Bot tests, the full-game gate and the opt-in deck soak. |
| `Majik.Bot.Tests.Integration` | Bot-vs-bot and fuzz tests; mostly skipped. |
| `Majik.Server.Tests` | Legacy server tests, including the OpenAPI contract-drift snapshot. |

Tests use xUnit, FluentAssertions and Moq.

## Build and test

Needs the .NET SDK pinned in `global.json` (10.0.x). Warnings are errors.

```bash
dotnet build Majik.sln

# Whole solution
dotnet test Majik.sln

# One project, or one test class
dotnet test Majik.Core.Tests/Majik.Core.Tests.csproj
dotnet test Majik.Core.Tests/Majik.Core.Tests.csproj --filter "FullyQualifiedName~StateBasedActionsTests"
```

CI (`.github/workflows/ci.yml`) runs the test assemblies one after another in Release, with `Category!=Scanner` for `Majik.Core.Tests` and `Category!=DeckCoverage` for `Majik.Core.Api.Tests`; those two categories run in separate steps.

## Architecture

- **Entry point.** `GameFacade` (`Majik.Core.Api`) builds a game and a `GameDriver`, which drives turns through `TurnDriver`. It composes the players, the state machine, the stack, `PriorityManager`, `StackResolver`, `CombatFlow`, `ContinuousEffectsService`, `StateBasedActions`, the `ZoneService` and the `EventBus`. Clients send commands and answer prompts; they never touch engine objects directly.
- **State machine and turns** (`Majik.Core/StateMachine/`, `Majik.Core/Game/`). `GameStateMachine` has four states: Initializing, Mulligan, Playing, GameOver. Phase and step flow is driven directly by `TurnDriver`, which publishes `PhaseStateChangedEvent` and `StepStartedEvent`. Phases are pluggable, so extra turns, phases and steps can be inserted (Rule 500.7-9).
- **Stack, priority and state-based actions.** `Stack`, `PriorityManager`, `StackResolver` and `StateBasedActions` (Rule 704, checked before any player gets priority). `ActionValidator` and `RulesEngine` decide what is legal.
- **Event bus.** `IEventBus` / `EventBus` (`Majik.Core/Events/`) carries the public `GameEvent` types that clients subscribe to. In DEBUG builds a throwing event handler fails fast; release builds contain the error.
- **Zone service funnel.** Every zone move goes through `ZoneService`, which announces each move once with a `CardMovedEvent`, carrying last-known information of the object that left (Rule 603.10). A move is first offered to the replacement bus, so a replacement can change the destination or cancel it. Each zone change makes one new object (Rule 400.7).
- **Replacement effects.** `ReplacementBus` (`Majik.Core/Effects/`) takes an intent object (for example `ZoneMoveIntent`) before the change is committed and applies the matching replacement effects (Rule 614). Each replacement fires at most once per intent (Rule 616.1c).
- **Layers.** `ContinuousEffectsService` (reached as `ActiveEffects` on cards) computes characteristics by the Rule 613 layers, with dependency ordering (Rule 613.8). Creature power and toughness are read through it.
- **Abilities and effects** (`Majik.Core/Abilities/`, `Majik.Core/Effects/`). Activated, triggered, static and mana abilities, plus replacement effects. Each effect is a class, or is built inline with `Fx.Inline`. The cast and activation stages and `ManaAbilityActivator` compose costs, targeting and effects.
- **Cards.** `Card`, `Permanent`, and the type classes under `Majik.Core/Cards/Types/`. Per-card behaviour is a named factory (`[CardName("...")]` under `Majik.Core/CardData/Factories/`), a JSON definition, or a spell template (`Majik.Core/CardData/SpellTemplates/`, oracle-text binders).
- **Bot** (`Majik.Bot`). Plays through the same `IPlayerAgent` interface a human client uses. `BotSeat` builds the bot for a seat (default strategy `heuristic`, also `mcts`); the desktop client, the full-game gate and the legacy server all build it there, so tests exercise the bot a player meets.

## Card pool

The Modern card pool is a gzipped JSON resource, `Majik.Core/CardData/Embedded/modern-cards.json.gz` (about 22k rows), loaded in memory by `EmbeddedCardRepository`. There is no database, no cards service and no persistent disk for cards.

A card's `IsImplemented` flag is derived at load time from the `[CardName]` factory registry, so a card PR that adds a factory does not regenerate the resource. Regenerate it only on a Scryfall data refresh:

```bash
dotnet run --project Majik.Console -- export-modern-cards <path-to-scryfall-all-cards.json>
```

The command keeps modern legal and restricted cards, dedupes by name (latest release wins), writes the resource and round-trips it through `EmbeddedCardRepository` as a check. [`MODERN_COVERAGE.md`](./MODERN_COVERAGE.md) tracks card coverage.

### Adding a card

```csharp
[CardName("Lightning Bolt")]
public sealed class LightningBoltFactory : NamedCardFactory
{
    public override Card Build(CardEntity entity) => /* ... */;
}
```

`Majik.Core.SourceGen` picks the attribute up at build time. Check the spell templates first: many plain spells need no factory.

## Validation suites

"Implemented" is not "validated". Two suites prove cards by playing real games.

- **Deck validation** (`Majik.Core.Api.Tests/DeckValidation/`). For each validated deck (Burn, Yawgmoth) a generated table (`*-validation.tsv`) has one row per printed line of each card, naming the tests that prove it. A test proves a line with `[Validates("Card", line)]`; line 0 is the card's characteristics. Lines no test proves yet are listed in `UnprovedLines.cs`, each naming an open issue; `DeckValidationTableTests` fails if the list and the tests disagree. See `DeckValidation/README.md`.
- **Independent re-proof** (`Majik.Core.Api.Tests/IndependentReprove/`). Probes that replay each deck's lines through `LiveTable`, sending only wire commands a client could send.
- **Full-game gate** (`Majik.Bot.Tests/FullGameGate/`). Every ordered pair of bot deck archetypes, two seeds each, the real bot on both seats: no fault, no zone desync (every card in exactly one zone), no handler exception, no action that changes nothing. Known failures are allow-listed by signature, each naming an issue.
- **Deck soak** (opt-in, not in CI). 200 seeded games per validated deck, with the same checks:

  ```bash
  MAJIK_DECK_SOAK=1 dotnet test Majik.Bot.Tests -c Release --filter "Category=DeckSoak"
  ```

  Optional variables: `MAJIK_DECK_SOAK_DECKS` (default `Yawg,Burn`), `MAJIK_DECK_SOAK_GAMES` (per seat, default 100), `MAJIK_GATE_SHARDS`, `MAJIK_DECK_SOAK_SUMMARY`. Without `MAJIK_DECK_SOAK=1` the test returns at once.

## Legacy server

`Majik.Server` exposes REST endpoints (`/cards`, `/decks`, `/me`, `/matches`, `/healthz`, `/version`), SignalR hubs at `/hubs/match` and `/hubs/notifications`, and OpenAPI at `/openapi/v1.json`. `Majik.Server.Tests/OpenApiContractDriftTests.cs` compares that document with the snapshot folder `Majik.Server.Tests/Snapshots/openapi/`. Profiles, decks and matches use MongoDB; with no connection string those endpoints return 503. `docker-compose.dev.yml` starts a local MongoDB, and `render.yaml` is the old Render blueprint. Neither is a current deployment target.

```bash
docker compose -f docker-compose.dev.yml up -d
dotnet run --project Majik.Server        # http://localhost:5057
```

## Contributing

See [`CONTRIBUTING.md`](./CONTRIBUTING.md). All commits carry a DCO `Signed-off-by` trailer (`git commit -s`). Historical planning docs under [`docs/archive/`](./docs/archive/) are not authoritative: code wins when they disagree.

## License

Source code is licensed under the [Apache License, Version 2.0](./LICENSE). Third-party attributions, including the Scryfall-sourced card metadata, are in [`NOTICE`](./NOTICE).

Magic: The Gathering is a trademark of Wizards of the Coast. Majik is not affiliated with, endorsed by or sponsored by Wizards of the Coast.

Majik is unofficial Fan Content permitted under the [Wizards Fan Content Policy](https://company.wizards.com/en/legal/fancontentpolicy). Portions of the materials used are property of Wizards of the Coast LLC. The Comprehensive Rules text is not redistributed in this repository. The `modern-cards.json.gz` resource contains card metadata sourced from [Scryfall](https://scryfall.com/) under their data terms; this project does not re-license Wizards' or Scryfall's material. No card images are stored in this repository.
