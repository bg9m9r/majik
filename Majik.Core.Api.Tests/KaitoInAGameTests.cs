using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Kaito, Bane of Nightmares (issue 3636): "During your turn, as long as
/// Kaito has one or more loyalty counters on him, he's a 3/4 Ninja creature
/// and has hexproof." Played in real games through <see cref="GameFacade"/>
/// with remote seats. Kaito is cast on Alice's first turn; turn 2 is Bob's,
/// turn 3 Alice's.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private const string Kaito = "Kaito, Bane of Nightmares";

    private static Seat KaitoSeat(params string[] attackers) => new()
    {
        Hand = [Kaito],
        Lands = [CardSubtype.Island, CardSubtype.Island, CardSubtype.Swamp, CardSubtype.Swamp],
        Attackers = attackers,
    };

    /// <summary>Kaito as the opponent's client sees him, once per turn.</summary>
    private static Dictionary<int, CardSnapshotDto> WatchKaito(Table t, ICard kaito)
    {
        var byTurn = new Dictionary<int, CardSnapshotDto>();
        var previous = t.Observe;
        t.Observe = p =>
        {
            previous?.Invoke(p);
            if (kaito.Zone != ZoneType.Battlefield) return;
            var state = t.Facade.GetStateFor(t.Bob.Id)!;
            var snap = state.Players.SelectMany(pl => pl.Battlefield.Cards).FirstOrDefault(c => c.InstanceId == kaito.InstanceId);
            if (snap is not null) lock (byTurn) byTurn.TryAdd(state.TurnNumber, snap);
        };
        return byTurn;
    }

    private static bool HasHexproof(ICard kaito) =>
        kaito is Permanent p && p.ActiveEffects?.Compute(p).Keywords.Contains("Hexproof") == true;

    [Fact]
    public Task Kaito_IsA34NinjaCreatureWithHexproof_OnlyOnHisControllersTurn_InTheStateAClientReceives() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Kaito, Bane of Nightmares", Kaito_IsA34NinjaCreatureWithHexproof_OnlyOnHisControllersTurn_InTheStateAClientReceives_WhenCast);

    private async Task Kaito_IsA34NinjaCreatureWithHexproof_OnlyOnHisControllersTurn_InTheStateAClientReceives_WhenCast()
    {
        var alice = KaitoSeat();
        var bob = new Seat();
        var t = Build(alice, bob);
        var kaito = t.Find(t.Alice, Kaito, ZoneType.Hand)!;
        var byTurn = WatchKaito(t, kaito);
        var hexproof = new Dictionary<int, bool>();
        var watch = t.Observe;
        t.Observe = p =>
        {
            watch?.Invoke(p);
            if (kaito.Zone == ZoneType.Battlefield)
                lock (hexproof) hexproof.TryAdd(t.Facade.GetState().TurnNumber, HasHexproof(kaito));
        };

        await Play(t, alice, bob, 3, 0, new Step(true, Kaito, () => true));

        byTurn.Keys.Should().Contain([1, 2, 3]);
        foreach (var turn in new[] { 1, 3 })
        {
            byTurn[turn].Types.Should().BeEquivalentTo(["Planeswalker", "Creature"], $"turn {turn} is Alice's");
            (byTurn[turn].Power, byTurn[turn].Toughness).Should().Be((3, 4));
            byTurn[turn].Counters!["Loyalty"].Should().BePositive("he keeps his loyalty while he is a creature");
            hexproof[turn].Should().BeTrue();
        }
        byTurn[2].Types.Should().BeEquivalentTo(["Planeswalker"], "on Bob's turn he is a planeswalker only");
        byTurn[2].Power.Should().BeNull();
        byTurn[2].Toughness.Should().BeNull();
        byTurn[2].Counters!["Loyalty"].Should().Be(4);
        hexproof[2].Should().BeFalse();
    }

    /// <summary>On his controller's turn an opponent cannot target him with a
    /// creature spell (hexproof); on the opponent's turn he is not a creature,
    /// so creature removal still cannot target him, but "any target" can.</summary>
    [Fact]
    public Task Kaito_CannotBeTargetedByAnOpponentOnHisTurn_AndIsAPlaneswalkerTargetOnTheirs() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Kaito, Bane of Nightmares", Kaito_CannotBeTargetedByAnOpponentOnHisTurn_AndIsAPlaneswalkerTargetOnTheirs_WhenCast);

    private async Task Kaito_CannotBeTargetedByAnOpponentOnHisTurn_AndIsAPlaneswalkerTargetOnTheirs_WhenCast()
    {
        var alice = KaitoSeat();
        var bob = new Seat
        {
            Hand = ["Murder", "Lightning Bolt"],
            Lands = [CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Mountain],
        };
        var t = Build(alice, bob);
        var kaito = t.Find(t.Alice, Kaito, ZoneType.Hand)!;
        var murder = t.Find(t.Bob, "Murder", ZoneType.Hand)!;
        var bolt = t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand)!;
        var murderOffered = new HashSet<int>();
        var boltOffered = new HashSet<int>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Bob.Id || kaito.Zone != ZoneType.Battlefield || p.LegalActions is not { } legal) return;
            var turn = t.Facade.GetState().TurnNumber;
            lock (murderOffered) if (legal.CastableCardIds.Contains(murder.InstanceId)) murderOffered.Add(turn);
            lock (boltOffered) if (legal.CastableCardIds.Contains(bolt.InstanceId)) boltOffered.Add(turn);
        };

        await Play(t, alice, bob, 2, 0,
            new Step(true, Kaito, () => true),
            new Step(false, "Lightning Bolt", () => t.Facade.GetState().TurnNumber == 2) { Targets = [Kaito], Expected = true });

        murderOffered.Should().BeEmpty("Kaito is the only creature: hexproof on Alice's turn, not a creature on Bob's");
        boltOffered.Should().Contain(2, "on Bob's turn Kaito is a planeswalker, a legal \"any target\"");
        t.Alice.LifeTotal.Should().Be(20, "the Bolt was aimed at Kaito");
        ((Planeswalker)kaito).Loyalty.Should().Be(1, "three damage to a planeswalker removes three loyalty counters");
    }

    /// <summary>On his controller's turn he can attack (he has been under her
    /// control since the turn began, CR 302.6); damage dealt to him removes
    /// loyalty counters and is also marked on him as a creature (CR 120.3).</summary>
    [Fact]
    public Task Kaito_AttacksOnHisTurn_AndDamageToHimRemovesLoyaltyAndIsMarked() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Kaito, Bane of Nightmares", Kaito_AttacksOnHisTurn_AndDamageToHimRemovesLoyaltyAndIsMarked_WhenCast);

    private async Task Kaito_AttacksOnHisTurn_AndDamageToHimRemovesLoyaltyAndIsMarked_WhenCast()
    {
        var alice = KaitoSeat(Kaito);
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Blocks = [("Grizzly Bears", Kaito)] };
        var t = Build(alice, bob);
        var kaito = (Planeswalker)t.Find(t.Alice, Kaito, ZoneType.Hand)!;
        var bears = t.Find(t.Bob, "Grizzly Bears", ZoneType.Battlefield)!;
        int? loyaltyAfterCombat = null, markedAfterCombat = null;
        t.Observe = p =>
        {
            var state = t.Facade.GetState();
            if (state.TurnNumber == 3 && state.Phase is "PostCombatMain" && loyaltyAfterCombat is null)
            {
                loyaltyAfterCombat = kaito.Loyalty;
                markedAfterCombat = kaito.MarkedDamage;
            }
        };

        await Play(t, alice, bob, 3, 0, new Step(true, Kaito, () => true));

        bears.Zone.Should().Be(ZoneType.Graveyard, "a 3/4 Kaito deals 3 combat damage to the blocking 2/2");
        loyaltyAfterCombat.Should().Be(2, "2 damage removes two of his four loyalty counters");
        markedAfterCombat.Should().Be(2, "the damage is also marked on him as a creature");
        kaito.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>On the opponent's turn he can be attacked as a planeswalker.</summary>
    [Fact]
    public Task Kaito_CanBeAttackedOnTheOpponentsTurn() =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync("Kaito, Bane of Nightmares", Kaito_CanBeAttackedOnTheOpponentsTurn_WhenCast);

    private async Task Kaito_CanBeAttackedOnTheOpponentsTurn_WhenCast()
    {
        var alice = KaitoSeat();
        var bob = new Seat { Battlefield = ["Grizzly Bears"], Attackers = ["Grizzly Bears"], AttackPlaneswalker = Kaito };
        var t = Build(alice, bob);
        var kaito = (Planeswalker)t.Find(t.Alice, Kaito, ZoneType.Hand)!;

        await Play(t, alice, bob, 2, 0, new Step(true, Kaito, () => true));

        kaito.Loyalty.Should().Be(2, "the 2/2 dealt 2 combat damage to the planeswalker");
        t.Alice.LifeTotal.Should().Be(20);
    }
}
