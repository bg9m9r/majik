using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Review of #3931 (R1) — CR 601.2f: while X is not yet chosen, the offer and
/// the castability check read an X spell's cost with X = 0 and every tax and
/// minimum applied. Under Trinisphere, Wrath of the Skies {X}{W}{W} costs at
/// least three mana, so it is not offered with two Plains (it was offered,
/// then reversed at payment) and is cast with three for X = 0. Real games,
/// deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class UnchosenXUnderAMinimumInAGameTests
{
    private static int TappedLands(Majik.Core.Players.Player p) =>
        p.Zones.Battlefield.GetCards().Count(c => c.HasType(CardType.Land) && ((Permanent)c).IsTapped);

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task WrathOfTheSkies_UnderTrinisphere_IsCastableOnlyWithThreeMana(int plains, bool castable)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Wrath of the Skies"], Battlefield: Enumerable.Repeat("Plains", plains).ToArray()),
            new Seat(Battlefield: ["Trinisphere"]));
        t.XAnswer = 0;
        var wrath = t.In(t.Alice, ZoneType.Hand, "Wrath of the Skies");
        bool? offered = null;
        CastOptionDto? option = null;
        var sent = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || wrath.Zone != ZoneType.Hand) return null;
            offered ??= p.LegalActions?.CastableCardIds.Contains(wrath.InstanceId) == true;
            option ??= p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == wrath.InstanceId);
            if (sent || offered != true) return null;
            sent = true;
            return LiveTable.Cast(wrath);
        }, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        offered.Should().Be(castable, castable
            ? "three mana pays {X}{W}{W} with X = 0 raised to three by Trinisphere"
            : "with X = 0 the total is raised to three by Trinisphere; two Plains cannot pay it");
        if (!castable)
        {
            wrath.Zone.Should().Be(ZoneType.Hand);
            TappedLands(t.Alice).Should().Be(0);
            return;
        }
        option!.ManaCost.Should().Be("{X}{1}{W}{W}", "the offer shows the total with the minimum applied");
        wrath.Zone.Should().Be(ZoneType.Graveyard, "cast for X = 0 and resolved");
        TappedLands(t.Alice).Should().Be(3, "X = 0 costs three under Trinisphere");
    }
}
