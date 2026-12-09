using Majik.Core.Game.Offering;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3882 / #3888 — every move into a graveyard goes through one path that
/// consults the replacement effects (CR 614) and announces the move exactly
/// once (CR 603.6c, 603.10a), including the moves a cost, a keyword or a card
/// makes itself (<see cref="GraveyardZone"/>). Real games, deck-built cards.
/// <list type="bullet">
///   <item>Announced: a sacrifice (an outlet, a self-sacrifice, a token)
///   fires "dies" triggers once each: Doomed Traveler, Young Wolf's undying,
///   Blood Artist (#3883).</item>
///   <item>Replaced: with Rest in Peace on the battlefield, a milled card, a
///   surveilled card, a sacrificed fetch land, an evoked creature, a token, a
///   discarded card and a sacrificed creature are exiled instead, and a
///   creature exiled instead did not die.</item>
/// </list>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class GraveyardFunnelInAGameTests
{
    private static ActivateAbilityCommand Activate(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    /// <summary>Activate <paramref name="outlet"/> (Viscera Seer: "Sacrifice a
    /// creature: Scry 1"), sacrificing <paramref name="victim"/>.</summary>
    private static Func<GameCommand?> Sacrifice(LiveTable t, ICard outlet, Func<ICard> victim) => () =>
    {
        t.PreferTargets.Insert(0, victim().InstanceId);
        return Activate(outlet);
    };

    private static int Tokens(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsToken: true });

    private static List<CardMovedEvent> Moves(LiveTable t)
    {
        var moves = new List<CardMovedEvent>();
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => { lock (moves) moves.Add(e); });
        return moves;
    }

    // =====================================================================
    // a sacrifice is announced, once
    // =====================================================================

    [Fact]
    public async Task VisceraSeer_SacrificingDoomedTraveler_MakesOneSpirit_AndTheMoveIsAnnouncedOnce()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Doomed Traveler"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        var moves = Moves(t);

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => traveler)));

        t.Problems.Should().BeEmpty();
        traveler.Zone.Should().Be(ZoneType.Graveyard);
        Tokens(t.Alice).Should().Be(1, "Doomed Traveler died once: one Spirit token (CR 603.6c)");
        moves.Count(m => ReferenceEquals(m.Card, traveler) && m.ToZone == ZoneType.Graveyard).Should().Be(1, "the move is announced exactly once");
    }

    [Fact]
    [Validates("Young Wolf", 1)]
    public async Task VisceraSeer_SacrificingYoungWolfTwice_ItReturnsOnce_ThenStaysDead()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Young Wolf"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var returned = false;

        await t.RunAsync(t.InMain(
            Sacrifice(t, seer, () => wolf),
            () => { returned = wolf.Zone == ZoneType.Battlefield && ((Permanent)wolf).Counters.Count(CounterType.PlusOnePlusOne) == 1; return null; },
            Sacrifice(t, seer, () => wolf)));

        t.Problems.Should().BeEmpty();
        returned.Should().BeTrue("undying: it had no +1/+1 counter, so it returns with one (CR 702.93a)");
        wolf.Zone.Should().Be(ZoneType.Graveyard, "the second time it had a +1/+1 counter: undying does not return it");
    }

    [Fact]
    [Validates("Young Wolf", 1)]
    public async Task VisceraSeer_SacrificingYoungWolf_ItReturnsWithAPlusOneCounter()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Young Wolf"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var wolf = t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => wolf)));

        t.Problems.Should().BeEmpty();
        wolf.Zone.Should().Be(ZoneType.Battlefield, "undying returns it (CR 702.93a)");
        ((Permanent)wolf).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    [Fact]
    public async Task BloodArtist_ASacrificedCreatureAndASacrificedToken_EachDrainOnce()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Blood Artist", "Doomed Traveler"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        t.PreferTargets.Add(t.Bob.Id);
        ICard? spirit = null;

        await t.RunAsync(t.InMain(
            Sacrifice(t, seer, () => traveler),
            Sacrifice(t, seer, () => spirit = t.Alice.Zones.Battlefield.GetCards().First(c => c is Permanent { IsToken: true }))));

        t.Problems.Should().BeEmpty();
        spirit.Should().NotBeNull();
        t.Bob.LifeTotal.Should().Be(18, "two deaths, Doomed Traveler and its Spirit token: Blood Artist drains 1 for each, once");
        t.Alice.LifeTotal.Should().Be(22);
    }

    [Fact]
    public async Task BloodArtist_OnItsOwnDeath_Drains()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Blood Artist"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var artist = t.In(t.Alice, ZoneType.Battlefield, "Blood Artist");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => artist)));

        t.Problems.Should().BeEmpty();
        artist.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(19, "Whenever Blood Artist or another creature dies (CR 603.10a: it sees its own death)");
        t.Alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public async Task BloodArtist_WhenAnOpponentsCreatureIsBolted_Drains()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Blood Artist", "Mountain"]), new Seat(Battlefield: ["Grizzly Bears"]));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");

        await t.RunAsync(t.InMain(() => { t.PreferTargets.Insert(0, bears.InstanceId); t.PreferTargets.Add(t.Bob.Id); return LiveTable.Cast(bolt); }));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(19);
        t.Alice.LifeTotal.Should().Be(21);
    }

    [Fact]
    public async Task MoggFanatic_SacrificingItself_DealsOne_AndBloodArtistDrainsOnce()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mogg Fanatic", "Blood Artist"]), new Seat());
        var fanatic = t.In(t.Alice, ZoneType.Battlefield, "Mogg Fanatic");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => Activate(fanatic)));

        t.Problems.Should().BeEmpty();
        fanatic.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(18, "1 from Mogg Fanatic, 1 from Blood Artist");
        t.Alice.LifeTotal.Should().Be(21);
    }

    // =====================================================================
    // Rest in Peace line 2: "If a card or token would be put into a
    // graveyard from anywhere, exile it instead." — every way in
    // =====================================================================

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ASacrificedCreature_IsExiled_AndDidNotDie()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Rest in Peace", "Viscera Seer", "Doomed Traveler", "Blood Artist"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(Sacrifice(t, seer, () => traveler)));

        t.Problems.Should().BeEmpty();
        traveler.Zone.Should().Be(ZoneType.Exile);
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        Tokens(t.Alice).Should().Be(0, "exiled instead, it never died: no Spirit");
        t.Bob.LifeTotal.Should().Be(20, "and Blood Artist saw no death");
    }

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ASacrificedToken_IsExiled()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Viscera Seer", "Doomed Traveler"], Library: ["Rest in Peace"]), new Seat());
        var seer = t.In(t.Alice, ZoneType.Battlefield, "Viscera Seer");
        var traveler = t.In(t.Alice, ZoneType.Battlefield, "Doomed Traveler");
        var moves = Moves(t);
        ICard? spirit = null;

        // Doomed Traveler dies first (no Rest in Peace yet), then Rest in Peace
        // is put onto the battlefield (from the library) and the Spirit token is sacrificed.
        await t.RunAsync(t.InMain(
            Sacrifice(t, seer, () => traveler),
            () => { t.PlaceBuilt(t.Alice, BuiltRestInPeace(t)); return null; },
            Sacrifice(t, seer, () => spirit = t.Alice.Zones.Battlefield.GetCards().First(c => c is Permanent { IsToken: true }))));

        t.Problems.Should().BeEmpty();
        spirit.Should().NotBeNull();
        moves.Where(m => ReferenceEquals(m.Card, spirit)).Select(m => m.ToZone).Should().Equal(new[] { ZoneType.Battlefield, ZoneType.Exile },
            "the token entered once as it was created (#3929), then would be put into a graveyard: exiled instead (CR 111.7 then ends it)");
    }

    private static ICard BuiltRestInPeace(LiveTable t)
    {
        var card = t.Alice.Zones.Library.GetCards().First(c => c.Name == "Rest in Peace");
        t.Alice.Zones.Library.RemoveCard(card);
        return card;
    }

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ThoughtScour_MilledCardsAndTheSpell_AreExiled()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Thought Scour"], Battlefield: ["Rest in Peace", "Island"]), new Seat());
        var scour = t.In(t.Alice, ZoneType.Hand, "Thought Scour");
        var exiledBefore = t.Alice.Zones.Exile.Count;

        await t.RunAsync(t.InMain(() => { t.PreferTargets.Insert(0, t.Alice.Id); return LiveTable.Cast(scour); }));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.Zones.Exile.Count.Should().Be(exiledBefore + 3, "two milled cards and Thought Scour itself");
    }

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ConsidersSurveiledCard_IsExiled()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Consider"], Battlefield: ["Rest in Peace", "Island"]), new Seat());
        var consider = t.In(t.Alice, ZoneType.Hand, "Consider");
        t.SurveilToGraveyard = true;
        var exiledBefore = t.Alice.Zones.Exile.Count;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(consider)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.Zones.Exile.Count.Should().Be(exiledBefore + 2, "the surveilled card put into the graveyard, and Consider itself");
    }

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ASacrificedFetchLand_IsExiled()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Rest in Peace", "Wooded Foothills"], Library: ["Mountain"]), new Seat());
        var fetch = t.In(t.Alice, ZoneType.Battlefield, "Wooded Foothills");

        await t.RunAsync(t.InMain(() => Activate(fetch)));

        t.Problems.Should().BeEmpty();
        fetch.Zone.Should().Be(ZoneType.Exile);
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(19, "Pay 1 life");
    }

    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_AnEvokedMulldrifter_IsExiled()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mulldrifter"], Battlefield: ["Rest in Peace", "Island", "Island", "Island"]), new Seat());
        var drifter = t.In(t.Alice, ZoneType.Hand, "Mulldrifter");
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == drifter.InstanceId && o.Id == CastOptions.EvokeId) != true) return null;
            sent = true;
            return new CastSpellCommand(drifter.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: CastOptions.EvokeId);
        });

        t.Problems.Should().BeEmpty();
        sent.Should().BeTrue("evoke is offered");
        drifter.Zone.Should().Be(ZoneType.Exile, "evoke sacrifices it (CR 702.74a): exiled instead");
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
    }

    /// <summary>A cleanup discard to the maximum hand size (CR 514.1).
    /// (Thrill of Possibility's own discard is lost to a partial template bind
    /// in the deck build, #3538, so it cannot prove this line yet.)</summary>
    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_ACardDiscardedToHandSize_IsExiled()
    {
        var t = LiveTable.Create(new Seat(Hand: Enumerable.Repeat("Grizzly Bears", 9).ToArray(), Battlefield: ["Rest in Peace"]), new Seat());

        await t.RunAsync(_ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Hand.Count.Should().Be(7);
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.Zones.Exile.GetCards().Count(c => c.Name == "Grizzly Bears").Should().Be(2, "the two discarded cards: exiled instead");
    }

    /// <summary>CR 616.1: two replacement effects apply to the same move (Rest
    /// in Peace and Leyline of the Void, both on a creature going to Bob's
    /// graveyard). One is applied, the creature is exiled once, and the other
    /// then no longer applies (it is no longer going to a graveyard).</summary>
    [Fact]
    [Validates("Rest in Peace", 2)]
    public async Task RestInPeace_AndLeylineOfTheVoid_ApplyToOneMove_ItIsExiledOnce()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Lightning Bolt"], Battlefield: ["Rest in Peace", "Leyline of the Void", "Mountain"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var moves = Moves(t);

        await t.RunAsync(t.InMain(() => { t.PreferTargets.Insert(0, bears.InstanceId); return LiveTable.Cast(bolt); }));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Exile);
        moves.Where(m => ReferenceEquals(m.Card, bears)).Select(m => m.ToZone).Should().Equal(new[] { ZoneType.Exile }, "one move, announced once");
    }
}
