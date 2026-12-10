# Majik.TestSupport

`TestGame` is a real game for a test: `GameBuilder` builds it and the game's own
`GameDriver` runs it. A test arranges a position, acts, and reads the result. It
does not construct players or services.

```csharp
public class BoltTests
{
    private readonly TestGame _game = new();

    [Fact]
    public async Task Bolt_DealsThree()
    {
        var bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
        _game.AddMana(_game.Alice, "R");

        await _game.CastAsync(_game.Alice, bolt, _game.Bob);
        await _game.ResolveAsync();

        _game.Bob.LifeTotal.Should().Be(17);
    }
}
```

It starts on Alice's turn 1, precombat main, with empty zones (except a given
deck), nothing shuffled and no opening hand.

## The API

| Need | Call |
|---|---|
| Two seats; a third to fifth | `new TestGame()`; `new TestGame(carol: new(), dave: new(), erin: new())` (`Players[3]`, `Players[4]`) |
| Life totals, deck (top first), sideboard | `new TestGame(alice: new(Deck: ["Mountain"]), bob: new(Life: 3))` |
| A format other than Modern | `new TestGame(format: GameFormat.Legacy)` |
| A seating drawn at random (CR 806.3) | `new TestGame(…, seatingSeed: 3)`: `Players` is the seating, `Alice`, `Bob` and `Carol` are still the seats as listed |
| A Commander game (40 life; the commanders start in the command zone) | `new TestGame(format: GameFormat.Commander, alice: new(Commanders: ["Isamaru, Hound of Konda"]), bob: new(Commanders: […]))`; `CommandersOf(player)` |
| A card already in a zone | `Place(player, card, zone)`; `Place(player, "Card Name", zone)` |
| A card that enters now (event, replacements, triggers, summoning sickness) | `Enter(player, card)`; `Enter(player, "Card Name")` |
| The same, asking the choices made as it enters ("choose a card name", "pay 2 life or it enters tapped") | `await EnterAsync(player, card)`; `await EnterAsync(player, "Card Name")` |
| A spell already on the stack | `PushSpell(controller, card, effects…)` |
| Mana in a pool | `AddMana(player, "2U")` |
| A position in the middle of a combat (the game's `Game.Combat`) | `LiveAttack.Declare(attackingPlayer, playerOrPlaneswalker, attackers…)`; `LiveAttack.Block(blocker, attackers…)`; `LiveAttack.NoBlocks(player)`; `LiveAttack.End(player)` |
| Turn, step, active player | `SetTurn(player, step, turn)` |
| Answers to prompts | `Script(player).Queue…`; `SetAgent(player, agent)` |
| Cast, activate, any other priority action | `CastAsync`, `ActivateAsync`, `ActAsync` |
| Everyone passes until the stack is empty | `ResolveAsync()` |
| Move on to a step; a whole turn | `BeginStepAsync(step)`; `RunTurnAsync(player)` |
| The game from its start: shuffle, mulligans, opening hands, then turns | `PlayFromStartAsync(startingPlayer, turns)`; give every seat a deck |
| The game goes on in turn order from the position set up (a player's turns are skipped once they have left, CR 800.4k) | `PlayOnAsync(activePlayer, turn, lastTurn)` |
| State-based actions | `CheckStateBasedActions()` |
| The context a player is given | `Context(player)` |
| Events from now on | `Record<TEvent>()` |
| A service, when the service is the subject | `Services.Zones`, `Services.Stack`, … |

A script passes priority, keeps its opening hand, declares no attackers or
blockers, orders triggers as listed and leaves mana to the engine unless
something is queued. An unqueued
target, X, mode or yes/no throws.

`CastAsync`, `ActivateAsync` and `ActAsync` return false when the engine refused
the action (a refused cast or activation leaves the stack as it was). A refused
loyalty ability is dropped without a notice, so assert on the stack for those.

Combat: queue `Script(p).QueueAttackers(plan)` and `Script(p).QueueBlockers(plan)`,
then `RunTurnAsync(p)`; the declarations are turn-based actions, which
`BeginStepAsync` does not take. If a test needs combat in the middle of a turn
that the harness cannot express, extend `TestGame` (one way to do each thing);
do not add a local helper that builds services.

Create a `TestGame` in a synchronous method (a field initializer, the test class
constructor, or the test itself). Its scope is put on that async flow; an `async`
helper would not hand it back to its caller. One game per test; dispose it only
when a test makes many in a loop.

## Rewriting an old arrange step

| Old | New |
|---|---|
| `Player _alice = new("Alice", 20);` | `TestGame _game = new();` and `Player _alice => _game.Alice;` |
| `new Player("P", life)` in one test | `new TestGame(alice: new(Life: life)).Alice` |
| `new Player("Alice") { PoisonCounters = 9 }` | `var alice = _game.Alice; alice.PoisonCounters = 9;` |
| `{ Owner = p, Controller = p, Zone = Battlefield }`, with or without `Zones.Battlefield.AddCard`, `SetZone`, `ActiveEffects = …` | `_game.Place(p, new Creature(…))` |
| The same for hand, library (first placed is on top), graveyard, exile, stack | `_game.Place(p, card, ZoneType.Hand)` |
| `XFactory.Create(p)` put into a zone | `_game.Place(p, "Card Name", zone)`, cast to the card class if needed |
| Card added to the hand, then moved to the battlefield; `zones.MoveCardTo(card, Battlefield, p)` | `_game.Enter(p, card)` |
| A test that asserts summoning sickness | `_game.Enter(…)`, not `Place` |
| `card.SetZone(Graveyard)` (with or without list edits and a hand-published event) | `_game.Services.Zones.MoveCard(card, from, to)` |
| `new EventBus()`, `new Stack(bus)`, `new ZoneService(…)`, `new TriggerManager(…)`, `new StateBasedActions(…)`, `new StackResolver(…)`, `new ReplacementBus()`, `new ContinuousEffectsService()` | `_game.Services.…`; a field becomes a property: `ZoneService _zones => _game.Services.Zones;` |
| `new Spell(card, p, effects)` and `stack.Push(spell)` | `_game.PushSpell(p, card, effects)` |
| `new GameContext(…)` | `_game.Context(self)` |
| `bus.Subscribe<T>(list.Add)` | `_game.Record<T>()` |
| `Mock<IEventBus>` handed to a service, with `Verify` assertions | Keep the mock and the assertions; mirror the game's events to it: `_game.Services.EventBus.Subscribe<T>(_busMock.Object.Publish);` |
| `new ScriptedAgent()` and `AgentRegistry.Set(p, agent)` | `_game.Script(p)` |
| A test of "no agent is registered" | `AgentRegistry.Remove(p)` after creating the game |
| `XRegistry.PushScope()`, `XRestrictions.Clear()` for the registries a game owns | Delete: the game's scope isolates them |
| `DeckCardBuilder.Build(…)` with services of its own | `_game.Game.CreateCard(p, "Card Name")` |
| A `static` helper that builds cards | An instance method using `_game` |

`SpellCaster`, `SpellCastFlow` and `ActivationPipeline` are per-action objects, not
game services: a test of one may construct it over `_game.Services`.

A test whose subject is a service's own constructor (for example
`StateBasedActions` with a replaced check list) still constructs that one type,
over the game's other services, and has a row with the reason in its project's
`BannedApiFunnels.tsv`.

The build bans the old arrange steps (`Majik.Core.Analyzers/README.md`). A file
that still uses them is counted in its project's `BannedApiBaseline.tsv`; when you
migrate it, run `python scripts/banned-api-baseline.py --update`. No total is
checked in: the guard compares the sums with main's (`Ratchet.cs`, #4869).

## Traps

- **Setting a card's zone by hand does nothing for a seated player.** In a game,
  the zone service makes the move, so `Zone = ZoneType.Battlefield` and
  `SetZone` are ignored for the battlefield, graveyard, exile and library. A test
  that kept such a line can pass without testing anything. A new one does not
  compile (`Majik-Gaming-LLC/majik#4665`); one in a file you migrate is still counted in the
  baseline, so remove every one, and when a migrated test asserts that something
  did *not* happen, check that the card is in the zone the test thinks it is in.
- **`Zones.X.AddCard` is a real move** in a game: it announces, replaces and
  triggers. Use `Place` for a starting position.
- **Order matters for what a card arrives with.** Set up transient state that
  decides its entry counters (loyalty) before `Place`.

## When a migrated test fails

The old setup was not the engine a game runs, so a new failure is a real defect.

1. If the cause is in the harness or in the rewrite, fix it there.
2. Otherwise fix the engine, or file an issue with acceptance criteria and wrap
   the assertions in `ExpectedFailure.Because(issue, () => …)`: the test then
   also fails on a non-assertion error, and when the engine starts to pass it.
3. Never restore the hand-built setup.

Assertions do not change in a migration; only the arrange step does.
