using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4122 — Static Prison (Boros Energy) does what its text says: "When this
/// enchantment enters, exile target nonland permanent an opponent controls
/// until this enchantment leaves the battlefield. You get {E}{E}. At the
/// beginning of your first main phase, sacrifice this enchantment unless you
/// pay {E}." Its factory used to build a different text (stasis counters,
/// "permanents enter tapped"), and its enters ability exiled nothing.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class StaticPrisonInAGameTests
{
    private static async Task<LiveTable> CastPrison(string target, bool payEnergy = true, int turns = 1)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Static Prison"], Battlefield: ["Plains"]),
            new Seat(Battlefield: ["Grizzly Bears", "Mind Stone", "Ghostly Prison"]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, target).InstanceId);
        t.YesNoAnswer = payEnergy;
        var prison = t.In(t.Alice, ZoneType.Hand, "Static Prison");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(prison)), maxTurns: turns);
        t.Problems.Should().BeEmpty();
        return t;
    }

    private static ZoneType? ZoneOf(LiveTable t, string name) =>
        t.Bob.Zones.Battlefield.GetCards().Concat(t.Bob.Zones.Exile.GetCards()).Concat(t.Bob.Zones.Graveyard.GetCards())
            .FirstOrDefault(c => c.Name == name)?.Zone;

    private static ZoneType? PrisonZone(LiveTable t) =>
        t.Alice.Zones.Battlefield.GetCards().Concat(t.Alice.Zones.Graveyard.GetCards()).Concat(t.Alice.Zones.Exile.GetCards())
            .FirstOrDefault(c => c.Name == "Static Prison")?.Zone;

    [Theory]
    [InlineData("Grizzly Bears")]
    [InlineData("Mind Stone")]
    [InlineData("Ghostly Prison")]
    public async Task Enters_ExilesTheTargetNonlandPermanent_AndAliceGetsTwoEnergy(string target)
    {
        var t = await CastPrison(target);

        ZoneOf(t, target).Should().Be(ZoneType.Exile);
        PrisonZone(t).Should().Be(ZoneType.Battlefield);
        t.Alice.EnergyCounters.Should().Be(2, "you get {E}{E}");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should().NotContain(p => p.Counters.Count(Majik.Core.Counters.CounterType.Stasis) > 0,
            "the stasis-counter text is not the card's");
    }

    [Fact]
    public async Task FirstMainPhase_PayingEnergy_KeepsIt_AndTheCardStaysExiled()
    {
        var t = await CastPrison("Grizzly Bears", payEnergy: true, turns: 3);

        PrisonZone(t).Should().Be(ZoneType.Battlefield);
        t.Alice.EnergyCounters.Should().Be(1, "{E} was paid at the beginning of Alice's next first main phase");
        ZoneOf(t, "Grizzly Bears").Should().Be(ZoneType.Exile);
    }

    [Fact]
    public async Task FirstMainPhase_NotPaying_SacrificesIt_AndTheCardReturns()
    {
        var t = await CastPrison("Grizzly Bears", payEnergy: false, turns: 3);

        PrisonZone(t).Should().Be(ZoneType.Graveyard, "it is sacrificed unless {E} is paid");
        t.Alice.EnergyCounters.Should().Be(2);
        ZoneOf(t, "Grizzly Bears").Should().Be(ZoneType.Battlefield, "the exile lasts until Static Prison leaves the battlefield (CR 610.3)");
        t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").Controller.Should().BeSameAs(t.Bob);
    }

    /// <summary>With no energy there is nothing to pay: Alice is not asked,
    /// Static Prison is sacrificed and the exiled card returns.</summary>
    [Fact]
    public async Task FirstMainPhase_NoEnergy_NothingIsAsked_ItIsSacrificed_AndTheCardReturns()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Static Prison"], Battlefield: ["Plains"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        t.YesNoAnswer = true;
        var prison = t.In(t.Alice, ZoneType.Hand, "Static Prison");
        // Alice's energy is spent on Bob's turn, so she has none at her next first main phase.
        await t.RunAsync(t.InMain(() => LiveTable.Cast(prison)),
            bob: _ => { if (t.Alice.EnergyCounters > 0) t.Alice.PayEnergy(t.Alice.EnergyCounters); return null; },
            maxTurns: 3);
        t.Problems.Should().BeEmpty();

        t.Prompts.Where(p => p.PlayerId == t.Alice.Id && p.YesNoView is { } q && q.Question.Contains("Static Prison"))
            .Should().BeEmpty("with no energy there is no payment to ask about");
        PrisonZone(t).Should().Be(ZoneType.Graveyard);
        ZoneOf(t, "Grizzly Bears").Should().Be(ZoneType.Battlefield, "the exile ends when Static Prison leaves (CR 610.3)");
    }

    /// <summary>CR 610.3c: Static Prison leaves the battlefield before its enters
    /// ability resolves (Bob destroys it in response), so the "until this leaves"
    /// exile does nothing. The target is never exiled; Alice still gets {E}{E}.</summary>
    [Fact]
    public async Task Enters_PrisonDestroyedInResponse_ExilesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Static Prison"], Battlefield: ["Plains"]),
            new Seat(Hand: ["Nature's Claim"], Battlefield: ["Grizzly Bears", "Forest"]));
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var prison = t.In(t.Alice, ZoneType.Hand, "Static Prison");
        var bearsMoves = new List<ZoneType>();
        t.Facade.EventBus.Subscribe<Majik.Core.Events.CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, bears)) lock (bearsMoves) bearsMoves.Add(e.ToZone);
        });
        var responded = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(prison)),
            bob: _ =>
            {
                if (responded || prison.Zone != ZoneType.Battlefield
                    || t.Facade.LiveStack.Top is not Majik.Core.Abilities.ITriggeredAbility { Source: var src }
                    || !ReferenceEquals(src, prison)) return null;
                responded = true;
                t.PreferTargets.Clear();
                t.PreferTargets.Add(prison.InstanceId);
                return LiveTable.Cast(t.In(t.Bob, ZoneType.Hand, "Nature's Claim"));
            });
        t.Problems.Should().BeEmpty();

        responded.Should().BeTrue("Bob destroyed Static Prison with its enters ability on the stack");
        PrisonZone(t).Should().Be(ZoneType.Graveyard);
        bearsMoves.Should().NotContain(ZoneType.Exile, "the source left before the ability resolved, so the exile does nothing (CR 610.3c)");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        t.Alice.EnergyCounters.Should().Be(2, "the rest of the ability still resolves: you get {E}{E}");
    }

    [Fact]
    public async Task OnBobsTurn_NothingIsAsked_AndItStays()
    {
        var t = await CastPrison("Grizzly Bears", payEnergy: false, turns: 2);

        PrisonZone(t).Should().Be(ZoneType.Battlefield, "the trigger is at the beginning of ITS CONTROLLER's first main phase");
        t.Alice.EnergyCounters.Should().Be(2);
    }
}
