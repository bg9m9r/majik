using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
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
    [Validates("Faithless Looting", 1)]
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

    /// <summary>The order is the printed one (CR 608.2c): with no other card
    /// in hand, the two cards discarded are the two just drawn. A discard made
    /// first would find an empty hand and leave both drawn cards in it.</summary>
    [Fact]
    public async Task FaithlessLooting_WithNoOtherCardInHand_DiscardsTheTwoCardsItDrew()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Faithless Looting"], Battlefield: ["Mountain"]), new Seat());
        var looting = t.In(t.Alice, ZoneType.Hand, "Faithless Looting");
        var library = -1;
        var graveyard = -1;

        await t.RunAsync(t.InMain(() =>
        {
            library = t.Alice.Zones.Library.Count;
            graveyard = t.Alice.Zones.Graveyard.Count;
            return LiveTable.Cast(looting);
        }), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Library.Count.Should().Be(library - 2, "draw two cards");
        t.Alice.Zones.Hand.Count.Should().Be(0, "then discard two cards: the two drawn");
        t.Alice.Zones.Graveyard.Count.Should().Be(graveyard + 3, "the two cards discarded and the spell");
    }

    [Fact]
    [Validates("Faithful Mending", 1)]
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

    [Theory]
    [InlineData("Faithless Looting", "Mountain,Mountain,Mountain")]
    [InlineData("Faithful Mending", "Plains,Island,Island")]
    [Validates("Faithless Looting", 2)]
    [Validates("Faithful Mending", 2)]
    public async Task Flashback_CastsFromTheGraveyardForItsCost_ThenExilesTheCard(string name, string lands)
    {
        var t = LiveTable.Create(new Seat(Hand: ["Lightning Bolt", "Shock"], Battlefield: lands.Split(','),
            Graveyard: [name]), new Seat());
        var card = t.In(t.Alice, ZoneType.Graveyard, name);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        t.PreferTargets.Add(bolt.InstanceId);
        t.PreferTargets.Add(shock.InstanceId);
        var library = -1;

        await t.RunAsync(FlashbackOnce(t, card, () => library = t.Alice.Zones.Library.Count), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Exile, "a spell cast with flashback is exiled (CR 702.34a)");
        t.Alice.Zones.Library.Count.Should().Be(library - 2, "draw two cards");
        bolt.Zone.Should().Be(ZoneType.Graveyard, "then discard two cards");
        shock.Zone.Should().Be(ZoneType.Graveyard);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped)
            .Should().Be(3, "the flashback cost is three mana");
    }

    [Theory]
    [InlineData("Faithless Looting", "Mountain,Mountain")]
    [InlineData("Faithful Mending", "Plains,Island")]
    public async Task Flashback_IsNotOfferedWithoutItsCost(string name, string lands)
    {
        var t = LiveTable.Create(new Seat(Battlefield: lands.Split(','), Graveyard: [name]), new Seat());
        var card = t.In(t.Alice, ZoneType.Graveyard, name);
        var asked = false;

        await t.RunAsync(FlashbackOnce(t, card, () => asked = true), maxTurns: 1);

        asked.Should().BeTrue("the main phase was reached");
        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Graveyard, "two lands cannot pay a three-mana flashback cost");
    }

    /// <summary>At the first main-phase priority, casts <paramref name="card"/>
    /// by the flashback option if the game offers one.</summary>
    private static Func<PromptDto, GameCommand?> FlashbackOnce(LiveTable t, ICard card, Action before)
    {
        var done = false;
        return p =>
        {
            if (done || !t.AliceTurn || t.Facade.CurrentPhase != StepStateType.PreCombatMain
                || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
            done = true;
            before();
            var option = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == card.InstanceId);
            return option is null ? null : new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, option.Id);
        };
    }

    // Refused while its cycling was never offered; cycling is now built from
    // the keyword line for every card (#4863), so the spell is cast.
    [Fact]
    public async Task WanderInDeath_ReturnsUpToTwoTargetCreatureCards_NowItsCyclingIsOffered()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Wander in Death"], Battlefield: ["Swamp", "Swamp", "Swamp"],
            Graveyard: ["Grizzly Bears", "Ornithopter"]), new Seat());
        var wander = t.In(t.Alice, ZoneType.Hand, "Wander in Death");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        var thopter = t.In(t.Alice, ZoneType.Graveyard, "Ornithopter");
        t.TargetAnswer = _ => new ChooseTargetsCommand(new[] { bears.InstanceId, thopter.InstanceId });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(wander)), maxTurns: 1);

        t.Problems.Should().BeEmpty();
        wander.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Hand, "up to two targets: both are returned");
        thopter.Zone.Should().Be(ZoneType.Hand);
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
