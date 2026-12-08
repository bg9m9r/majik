using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Game;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4137, for every entry of <see cref="SplitCards"/>: a split card outside
/// the stack has both halves' names, "Wear // Tear" (CR 709.4a), and shows
/// both halves' mana costs, "{1}{R} // {W}"; its mana value is their total
/// (CR 709.4b). Real games with the deck-built card, whichever factory
/// built it (the left half's or the combined name's).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SplitCardNameAndCostOutsideTheStackTests
{
    public static TheoryData<string> Cards()
    {
        var data = new TheoryData<string>();
        foreach (var spec in SplitCards.All) data.Add(spec.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cards))]
    public void InHandAndGraveyard_TheCardHasBothNamesAndBothCosts(string name)
    {
        var spec = SplitCards.Named(name)!;
        var t = LiveTable.Create(new Seat(Hand: [name], Graveyard: [name]), new Seat());
        var inHand = t.In(t.Alice, ZoneType.Hand, name);
        var inGraveyard = t.In(t.Alice, ZoneType.Graveyard, name);
        var me = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id);

        var expectedCost = $"{spec.Left.Cost.ToBraceString()} // {spec.Right.Cost.ToBraceString()}";
        var expectedValue = spec.FusedCost.TotalValue;
        foreach (var (card, snap, where) in new[]
        {
            (inHand, me.Hand.Cards.Single(c => c.InstanceId == inHand.InstanceId), "in hand"),
            (inGraveyard, me.Graveyard.Cards.Single(c => c.InstanceId == inGraveyard.InstanceId), "in the graveyard"),
        })
        {
            card.Name.Should().Be(name, $"{where} the engine names both halves (CR 709.4a)");
            snap.Name.Should().Be(name, $"{where} the snapshot names both halves (CR 709.4a)");
            snap.ManaCost.Should().Be(expectedCost, $"{where} the snapshot shows both halves' costs (CR 709.4a)");
            snap.ManaValue.Should().Be(expectedValue, $"{where} the mana value is both halves' total (CR 709.4b)");
            SplitCards.For(card).Should().BeSameAs(spec);
        }
    }
}
