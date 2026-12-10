using System.Text.Json;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// PLAN 07 — golden-JSON tests locking the EXACT camelCase wire shape
/// (key set + values) of each typed payload record. These complement the
/// behavioural assertions in <see cref="EventPayloadTests"/> by pinning the
/// full property set, so a record-field rename or an accidental
/// null-serialization change is caught immediately. The frontend reducer
/// reads these exact keys.
/// </summary>
public class EventPayloadGoldenTests
{
    private static IReadOnlyList<string> Keys(JsonElement e)
        => e.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToList();

    [Fact]
    public void LifeChangedPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var payload = EventPayloadBuilder.Build(new LifeChangedEvent(alice, 20, 17));

        Keys(payload).Should().BeEquivalentTo(new[] { "playerId", "previous", "current" });
        payload.GetProperty("playerId").GetGuid().Should().Be(alice.Id);
        payload.GetProperty("previous").GetInt32().Should().Be(20);
        payload.GetProperty("current").GetInt32().Should().Be(17);
    }

    [Fact]
    public void CardRevealedPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var card = new Card("Lightning Bolt", "R") { Owner = alice };
        var payload = EventPayloadBuilder.Build(
            new CardRevealedEvent(card, alice, ZoneType.Hand, "reveal-effect"));

        Keys(payload).Should().BeEquivalentTo(
            new[] { "cardId", "cardName", "playerId", "from", "reason" });
        payload.GetProperty("cardId").GetGuid().Should().Be(card.InstanceId);
        payload.GetProperty("cardName").GetString().Should().Be("Lightning Bolt");
        payload.GetProperty("playerId").GetGuid().Should().Be(alice.Id);
        payload.GetProperty("from").GetString().Should().Be("Hand");
        payload.GetProperty("reason").GetString().Should().Be("reveal-effect");
    }

    [Fact]
    public void CardRevealedPayload_ALook_IsMaskedForAnyoneButItsViewerAndTheOwner()
    {
        var game = new TestGame(carol: new());
        var alice = game.Alice;
        var bob = game.Bob;
        var carol = game.Carol;
        var card = new Card("Lightning Bolt", "R") { Owner = bob };
        var look = new CardRevealedEvent(card, bob, ZoneType.Hand, "look", new[] { alice });

        EventPayloadBuilder.RequiresPerViewerMasking(look).Should().BeTrue();
        foreach (var viewer in new[] { alice, bob })
        {
            var seen = EventPayloadBuilder.Build(look, viewer);
            Keys(seen).Should().BeEquivalentTo(new[] { "cardId", "cardName", "playerId", "from", "reason", "viewerIds" });
            seen.GetProperty("cardId").GetGuid().Should().Be(card.InstanceId);
        }
        var masked = EventPayloadBuilder.Build(look, carol);
        masked.GetProperty("cardId").GetGuid().Should().Be(Guid.Empty);
        masked.GetProperty("cardName").GetString().Should().Be("(hidden)");
        masked.GetProperty("hidden").GetBoolean().Should().BeTrue();
        masked.GetProperty("viewerIds")[0].GetGuid().Should().Be(alice.Id);
    }

    [Fact]
    public void StepStartedPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var payload = EventPayloadBuilder.Build(
            new StepStartedEvent(Majik.Core.StateMachine.StepStateType.Upkeep, alice));

        Keys(payload).Should().BeEquivalentTo(new[] { "step", "playerId" });
        payload.GetProperty("playerId").GetGuid().Should().Be(alice.Id);
    }

    [Fact]
    public void GameStateChangedPayload_Golden()
    {
        var payload = EventPayloadBuilder.Build(new GameStateChangedEvent(
            Majik.Core.StateMachine.GameStateType.Initializing,
            Majik.Core.StateMachine.GameStateType.Playing));

        Keys(payload).Should().BeEquivalentTo(new[] { "from", "to" });
        payload.GetProperty("from").GetString().Should().Be("Initializing");
        payload.GetProperty("to").GetString().Should().Be("Playing");
    }

    [Fact]
    public void TurnStateChangedPayload_Golden()
    {
        var payload = EventPayloadBuilder.Build(new PhaseStateChangedEvent(
            Majik.Core.StateMachine.PhaseStateType.TurnBeginning,
            Majik.Core.StateMachine.PhaseStateType.PreCombatMain));

        Keys(payload).Should().BeEquivalentTo(new[] { "from", "to" });
        payload.GetProperty("from").GetString().Should().Be("TurnBeginning");
        payload.GetProperty("to").GetString().Should().Be("PreCombatMain");
    }

    [Fact]
    public void TurnStartedPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var payload = EventPayloadBuilder.Build(new TurnStartedEvent(alice, 3));

        Keys(payload).Should().BeEquivalentTo(new[] { "playerId", "turn" });
        payload.GetProperty("playerId").GetGuid().Should().Be(alice.Id);
        payload.GetProperty("turn").GetInt32().Should().Be(3);
    }

    [Fact]
    public void TurnEndedPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var payload = EventPayloadBuilder.Build(new TurnEndedEvent(alice, 3));

        Keys(payload).Should().BeEquivalentTo(new[] { "playerId", "turn" });
    }

    [Fact]
    public void ExtraPhaseAddedPayload_Golden()
    {
        var payload = EventPayloadBuilder.Build(
            new ExtraPhaseAddedEvent(Majik.Core.StateMachine.StepStateType.PostCombatMain));

        Keys(payload).Should().BeEquivalentTo(new[] { "phase" });
        payload.GetProperty("phase").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Fact]
    public void PlayerLostPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var payload = EventPayloadBuilder.Build(new PlayerLostEvent(alice, Majik.Core.Game.LeaveReason.Conceded, 4));

        // #4778 — how the player left the game and on which turn (CR 104.3a, 800.4a).
        Keys(payload).Should().BeEquivalentTo(new[] { "playerId", "reason", "turn" });
        payload.GetProperty("playerId").GetGuid().Should().Be(alice.Id);
        payload.GetProperty("reason").GetString().Should().Be("Conceded");
        payload.GetProperty("turn").GetInt32().Should().Be(4);
    }

    [Fact]
    public void StackObjectPayload_SpellCast_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bolt = new Instant("Lightning Bolt", "R") { Owner = alice };
        var spell = new Majik.Core.Spells.Spell(bolt, alice);
        var payload = EventPayloadBuilder.Build(new SpellCastEvent(spell));

        // SpellCast carries the backing-card identity.
        Keys(payload).Should().BeEquivalentTo(
            new[] { "stackId", "controllerId", "kind", "description", "cardId", "cardName" });
        payload.GetProperty("kind").GetString().Should().Be("Spell");
        payload.GetProperty("cardId").GetGuid().Should().Be(bolt.InstanceId);
        payload.GetProperty("cardName").GetString().Should().Be("Lightning Bolt");
        payload.GetProperty("description").GetString().Should().Be("Lightning Bolt");
    }

    [Fact]
    public void StackObjectPayload_StackObjectAdded_Golden_NoCardKeys()
    {
        // StackObjectAdded/Resolved deliberately omit card identity even for
        // a spell — the null CardId/CardName drop out (legacy wire parity).
        var game = new TestGame();
        var alice = game.Alice;
        var bolt = new Instant("Bolt", "R") { Owner = alice };
        var spell = new Majik.Core.Spells.Spell(bolt, alice);
        var payload = EventPayloadBuilder.Build(new StackObjectAddedEvent(spell));

        Keys(payload).Should().BeEquivalentTo(
            new[] { "stackId", "controllerId", "kind", "description" });
        payload.TryGetProperty("cardId", out _).Should().BeFalse();
        payload.TryGetProperty("cardName", out _).Should().BeFalse();
    }

    [Fact]
    public void DamageDealtPayload_Golden()
    {
        var game = new TestGame();
        var caster = game.Alice;
        var victim = game.Bob;
        var e = new DamageDealtEvent(
            sourceCard: null, sourcePlayer: caster,
            targetCard: null, targetPlayer: victim,
            amount: 3, damageType: DamageType.Spell);
        var payload = EventPayloadBuilder.Build(e);

        Keys(payload).Should().BeEquivalentTo(new[]
        {
            "sourceInstanceId", "targetInstanceId", "targetIsPlayer", "amount", "damageType",
            "sourceName", // C16: null here, the source is a player
        });
        payload.GetProperty("sourceInstanceId").GetGuid().Should().Be(caster.Id);
        payload.GetProperty("targetInstanceId").GetGuid().Should().Be(victim.Id);
        payload.GetProperty("targetIsPlayer").GetBoolean().Should().BeTrue();
        payload.GetProperty("amount").GetInt32().Should().Be(3);
        payload.GetProperty("damageType").GetString().Should().Be("Spell");
    }

    [Fact]
    public void CounterAddedPayload_Golden()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bear = game.Place(alice, new Creature("Grizzly Bears", "1G", 2, 2));
        var e = new CounterAddedEvent(bear, Majik.Core.Counters.CounterType.PlusOnePlusOne, 2);
        var payload = EventPayloadBuilder.Build(e);

        // controllerId present (non-null) on this path.
        Keys(payload).Should().BeEquivalentTo(new[]
        {
            "targetInstanceId", "counterType", "amount", "controllerId",
        });
        payload.GetProperty("targetInstanceId").GetGuid().Should().Be(bear.InstanceId);
        payload.GetProperty("counterType").GetString().Should().Be("+1/+1");
        payload.GetProperty("amount").GetInt32().Should().Be(2);
        payload.GetProperty("controllerId").GetGuid().Should().Be(alice.Id);
    }

    [Fact]
    public void CardMovedPayload_MaskedGolden_ExactlyFourKeys()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var card = new Creature("Tarmogoyf", "1G", 4, 5) { Owner = alice };
        var payload = EventPayloadBuilder.Build(
            new CardMovedEvent(card, ZoneType.Hand, ZoneType.Library), bob);

        Keys(payload).Should().BeEquivalentTo(new[] { "ownerId", "from", "to", "hidden" });
        payload.GetProperty("hidden").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void CardMovedPayload_RevealedGolden_NoHiddenKey()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bear = new Creature("Grizzly Bears", "1G", 2, 2) { Owner = alice };
        var payload = EventPayloadBuilder.Build(
            new CardMovedEvent(bear, ZoneType.Hand, ZoneType.Battlefield), viewer: null);

        Keys(payload).Should().BeEquivalentTo(new[]
        {
            "cardId", "cardName", "ownerId", "manaCost", "types", "from", "to",
            "power", "toughness", "tapped", "summoningSickness", "abilities",
            "producedManaColors", "counters",
        });
        payload.TryGetProperty("hidden", out _).Should().BeFalse();
    }

    [Fact]
    public void CardMovedPayload_RevealedLand_DropsNullPowerToughness()
    {
        // A non-creature (no P/T) revealed move drops power/toughness via
        // null-omitting serialization — the portal reads them defensively.
        var game = new TestGame();
        var alice = game.Alice;
        var land = new Card("Forest", "") { Owner = alice };
        var payload = EventPayloadBuilder.Build(
            new CardMovedEvent(land, ZoneType.Hand, ZoneType.Graveyard), viewer: null);

        payload.TryGetProperty("power", out _).Should().BeFalse();
        payload.TryGetProperty("toughness", out _).Should().BeFalse();
        payload.GetProperty("cardName").GetString().Should().Be("Forest");
    }

    [Fact]
    public void CardDrawnPayload_MaskedGolden_ExactlyTwoKeys()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var bob = game.Bob;
        var card = new Card("Island", "") { Owner = alice };
        var payload = EventPayloadBuilder.Build(new CardDrawnEvent(card, alice), bob);

        Keys(payload).Should().BeEquivalentTo(new[] { "playerId", "hidden" });
        payload.GetProperty("hidden").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public void CardDrawnPayload_RevealedGolden_NoHiddenKey()
    {
        var game = new TestGame();
        var alice = game.Alice;
        var card = new Card("Lightning Bolt", "R") { Owner = alice };
        var payload = EventPayloadBuilder.Build(new CardDrawnEvent(card, alice), viewer: null);

        Keys(payload).Should().BeEquivalentTo(
            new[] { "cardId", "cardName", "playerId", "manaCost", "types" });
        payload.TryGetProperty("hidden", out _).Should().BeFalse();
    }
}
