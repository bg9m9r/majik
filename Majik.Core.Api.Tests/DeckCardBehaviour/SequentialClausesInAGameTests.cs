using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3936 — a sentence of instructions joined by commas ("Draw two cards, then
/// discard two cards") is followed in order, every instruction of it (CR
/// 608.2c). Before, the binder kept only the first and dropped the rest.
/// Real games through <see cref="GameFacade"/>, deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SequentialClausesInAGameTests
{
    [Fact]
    public async Task FaithlessLooting_DrawsTwo_ThenDiscardsTheTwoCardsItsCasterChooses()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Faithless Looting", "Lightning Bolt", "Shock", "Opt"], Battlefield: ["Mountain"]), new Seat());
        var looting = t.In(t.Alice, ZoneType.Hand, "Faithless Looting");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var opt = t.In(t.Alice, ZoneType.Hand, "Opt");
        t.PreferTargets.Add(bolt.InstanceId);
        t.PreferTargets.Add(shock.InstanceId);
        var library = -1;

        await t.RunAsync(t.InMain(() => { library = t.Alice.Zones.Library.Count; return LiveTable.Cast(looting); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Library.Count.Should().Be(library - 2, "draw two cards");
        bolt.Zone.Should().Be(ZoneType.Graveyard, "its caster chose to discard it (CR 701.9a)");
        shock.Zone.Should().Be(ZoneType.Graveyard, "its caster chose to discard it");
        opt.Zone.Should().Be(ZoneType.Hand);
        t.Alice.Zones.Hand.Count.Should().Be(3, "Opt and the two cards drawn");
        looting.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task FaithfulMending_GainsTwoLife_DrawsTwo_ThenDiscardsTwo()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Faithful Mending", "Lightning Bolt", "Shock"], Battlefield: ["Plains", "Island"]), new Seat());
        var mending = t.In(t.Alice, ZoneType.Hand, "Faithful Mending");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        t.PreferTargets.Add(bolt.InstanceId);
        t.PreferTargets.Add(shock.InstanceId);
        var library = -1;

        await t.RunAsync(t.InMain(() => { library = t.Alice.Zones.Library.Count; return LiveTable.Cast(mending); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(22, "you gain 2 life");
        t.Alice.Zones.Library.Count.Should().Be(library - 2, "draw two cards");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
        shock.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Hand.Count.Should().Be(2, "the two cards drawn");
    }

    [Fact]
    public async Task Deliberate_ScriesTwo_ThenDrawsACard()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Deliberate"], Battlefield: ["Island", "Island"]), new Seat());
        var deliberate = t.In(t.Alice, ZoneType.Hand, "Deliberate");
        var library = -1;

        await t.RunAsync(t.InMain(() => { library = t.Alice.Zones.Library.Count; return LiveTable.Cast(deliberate); }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        List<Guid> scried;
        lock (t.Prompts)
            scried = t.Prompts.Where(p => p.ScryView is not null).SelectMany(p => p.ScryView!).Select(c => c.InstanceId).ToList();
        scried.Should().HaveCount(2, "scry 2 looks at the top two");
        t.Alice.Zones.Library.Count.Should().Be(library - 1, "then draw a card");
        var drawn = t.Alice.Zones.Hand.GetCards().Should().ContainSingle().Subject;
        // The seat kept both on top in the order shown: the draw, made after
        // the scry (CR 608.2c), takes the first of them.
        drawn.InstanceId.Should().Be(scried[0], "the card drawn is the one the scry left on top");
    }

    [Fact]
    public async Task MacabreWaltz_ReturnsUpToTwoTargetCreatureCards_ThenDiscardsACard()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Macabre Waltz", "Lightning Bolt"], Battlefield: ["Swamp", "Swamp"],
            Graveyard: ["Grizzly Bears", "Ornithopter"]), new Seat());
        var waltz = t.In(t.Alice, ZoneType.Hand, "Macabre Waltz");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        var thopter = t.In(t.Alice, ZoneType.Graveyard, "Ornithopter");
        t.TargetAnswer = _ => new ChooseTargetsCommand(new[] { bears.InstanceId, thopter.InstanceId });
        t.PreferTargets.Add(bolt.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(waltz)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Hand, "up to two targets: both are returned");
        thopter.Zone.Should().Be(ZoneType.Hand);
        bolt.Zone.Should().Be(ZoneType.Graveyard, "then discard a card: its caster chose the Bolt");
    }
}
