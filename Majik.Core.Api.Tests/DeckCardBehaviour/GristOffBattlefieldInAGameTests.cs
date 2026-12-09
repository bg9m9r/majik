using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.TestSupport;
using System.Text.RegularExpressions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4171: "As long as Grist, the Hunger Tide isn't on the battlefield, it's a
/// 1/1 Insect creature in addition to its other types." A static ability that
/// functions outside the battlefield (CR 113.6, 604.1, 604.3): in hand, on the
/// stack, in the graveyard and in the library Grist is a Legendary Planeswalker
/// Creature - Grist Insect 1/1, in the engine and in the client snapshot; on
/// the battlefield it is only a planeswalker with loyalty 3.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class GristOffBattlefieldInAGameTests
{
    private const string Grist = "Grist, the Hunger Tide";
    private static readonly string[] OffBattlefieldTypes = ["Planeswalker", "Creature"];
    private static readonly string[] OffBattlefieldSubtypes = ["Grist", "Insect"];

    private static void IsTheOffBattlefieldGrist(CardSnapshotDto s, string where)
    {
        s.Types.Should().BeEquivalentTo(OffBattlefieldTypes, $"Grist {where} is a Planeswalker Creature (CR 604.3)");
        s.Subtypes.Should().BeEquivalentTo(OffBattlefieldSubtypes, $"Grist {where} is an Insect in addition to its other types");
        s.Supertypes.Should().BeEquivalentTo(["Legendary"], where);
        (s.Power, s.Toughness).Should().Be(((int?)1, (int?)1), $"Grist {where} is a 1/1");
    }

    [Fact]
    [Validates(Grist, 1)]
    public void InHandAndInTheGraveyard_GristIsA1_1InsectCreature_InTheSnapshot()
    {
        var t = LiveTable.Create(new Seat(Hand: [Grist], Graveyard: [Grist]), new Seat());
        var me = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id);

        IsTheOffBattlefieldGrist(me.Hand.Cards.Single(c => c.Name == Grist), "in hand");
        IsTheOffBattlefieldGrist(me.Graveyard.Cards.Single(c => c.Name == Grist), "in the graveyard");
    }

    [Fact]
    [Validates(Grist, 1)]
    public void InEveryZoneButTheBattlefield_TheEngineSeesACreatureCard_OnTheBattlefieldItIsOnlyAPlaneswalker()
    {
        var t = LiveTable.Create(
            new Seat(Hand: [Grist], Graveyard: [Grist], Library: [Grist], Battlefield: [Grist]), new Seat());
        foreach (var zone in new[] { ZoneType.Hand, ZoneType.Graveyard, ZoneType.Library })
        {
            var card = t.Alice.Zones.GetZone(zone).GetCards().First(c => c.Name == Grist);
            card.HasType(CardType.Creature).Should().BeTrue($"in the {zone} Grist is a creature card");
            card.CardTypes.Should().Contain([CardType.Creature, CardType.Planeswalker], zone.ToString());
            card.HasSubtype(CardSubtype.Insect).Should().BeTrue(zone.ToString());
            card.Subtypes.Should().Contain([CardSubtype.Insect, CardSubtype.Grist], zone.ToString());
        }

        var onField = (Planeswalker)t.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == Grist);
        onField.HasType(CardType.Creature).Should().BeFalse();
        onField.CardTypes.Should().BeEquivalentTo([CardType.Planeswalker]);
        onField.Subtypes.Should().BeEquivalentTo([CardSubtype.Grist]);
        onField.Loyalty.Should().Be(3);
        var snap = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id)
            .Battlefield.Cards.Single(c => c.InstanceId == onField.InstanceId);
        snap.Types.Should().BeEquivalentTo(["Planeswalker"], "on the battlefield Grist is only a planeswalker");
        snap.Subtypes.Should().BeEquivalentTo(["Grist"]);
        snap.Power.Should().BeNull();
        snap.Toughness.Should().BeNull();
        snap.Loyalty.Should().Be(3);
        onField.Abilities.OfType<Majik.Core.Abilities.LoyaltyAbility>().Should().HaveCount(3, "its three loyalty abilities are unchanged");
    }

    [Fact]
    [Validates(Grist, 1)]
    public async Task OnTheStack_GristIsACreatureSpell_AndOnTheBattlefieldItIsNot()
    {
        var t = LiveTable.Create(new Seat(Hand: [Grist], Battlefield: ["Swamp", "Forest", "Wastes"]), new Seat());
        var grist = t.In(t.Alice, ZoneType.Hand, Grist);
        CardSnapshotDto? onStack = null;
        bool? creatureSpell = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (t.StackCount == 0 && onStack is null) return LiveTable.Cast(grist);
            if (t.StackCount > 0 && onStack is null)
            {
                onStack = t.Facade.GetStateFor(t.Alice.Id)!.Stack.First(s => s.Card?.InstanceId == grist.InstanceId).Card;
                creatureSpell = grist.HasType(CardType.Creature);
            }
            return null;
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        onStack.Should().NotBeNull();
        IsTheOffBattlefieldGrist(onStack!, "on the stack");
        creatureSpell.Should().BeTrue("a creature spell check counts Grist on the stack");
        grist.Zone.Should().Be(ZoneType.Battlefield);
        grist.HasType(CardType.Creature).Should().BeFalse("once it resolves it is not a creature");
    }

    [Fact]
    [Validates(Grist, 1)]
    public async Task AMilledGrist_IsACreatureCard_DredgersInsightMayTakeIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dredger's Insight"], Battlefield: ["Forest", "Forest"],
                Library: ["Shock", Grist, "Pyroclasm", "Island", "Mountain"]),
            new Seat());
        var insight = t.In(t.Alice, ZoneType.Hand, "Dredger's Insight");
        var grist = t.In(t.Alice, ZoneType.Library, Grist);
        var shock = t.In(t.Alice, ZoneType.Library, "Shock");
        t.PreferTargets.Add(grist.InstanceId);

        await t.RunAsync(t.InMain(() =>
        {
            foreach (var (name, i) in new[] { "Shock", Grist, "Pyroclasm", "Island" }.Select((n, i) => (n, i)))
            {
                var c = t.Alice.Zones.Library.GetCards().First(x => x.Name == name);
                t.Alice.Zones.Library.RemoveCard(c);
                t.Alice.Zones.Library.InsertCardAt(i, c);
            }
            return LiveTable.Cast(insight);
        }));

        t.Problems.Should().BeEmpty();
        var eligible = t.Prompts.Where(p => p.RevealView is not null).SelectMany(p => p.RevealView!.EligibleInstanceIds).ToList();
        eligible.Should().Contain(grist.InstanceId, "a milled Grist is a creature card");
        eligible.Should().NotContain(shock.InstanceId);
        grist.Zone.Should().Be(ZoneType.Hand, "the chosen Grist is put into hand");
    }

    /// <summary>The class guard (#4171): every card of the pool whose Oracle text
    /// gives it a body "as long as it isn't on the battlefield" is built with
    /// that body off the battlefield. A card of the pool with such a line that is
    /// not listed here, or listed and not built so, fails.</summary>
    [Fact]
    public void EveryPoolCardWithAnOffBattlefieldBody_HasItInTheEngine()
    {
        var repo = new EmbeddedCardRepository();
        var body = new Regex(@"[Aa]s long as [^,]+ isn't on the battlefield, it's an? (\d+)/(\d+) ([\w ]+) creature in addition to its other types", RegexOptions.Compiled);
        var found = repo.Search(null, false, int.MaxValue).Where(c => c.OracleText is not null && body.IsMatch(c.OracleText)).Select(c => c.Name).OrderBy(n => n).ToList();

        found.Should().Equal([Grist], "a new card with an off-battlefield body needs its own proof here");
        foreach (var name in found)
        {
            var m = body.Match(repo.GetByName(name)!.OracleText!);
            using var game = new TestGame();
            var owner = game.Alice;
            var card = (Card)game.Game.CreateCard(owner, name);
            foreach (var zone in new[] { ZoneType.Hand, ZoneType.Library, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Stack })
            {
                game.Place(owner, card, zone);
                card.HasType(CardType.Creature).Should().BeTrue($"{name} in {zone}");
                card.HasSubtype(Enum.Parse<CardSubtype>(m.Groups[3].Value.Trim())).Should().BeTrue($"{name} in {zone}");
                var c = (Card)card;
                (c.OffBattlefieldPower, c.OffBattlefieldToughness).Should().Be(((int?)int.Parse(m.Groups[1].Value), (int?)int.Parse(m.Groups[2].Value)));
            }
            game.Place(owner, card, ZoneType.Battlefield);
            card.HasType(CardType.Creature).Should().BeFalse($"{name} on the battlefield");
        }
    }
}
