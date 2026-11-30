using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards.Types;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4141 — CR 603.5: a "you may" triggered ability asks its controller as it
/// resolves, through the prompt every client sees; on a no, nothing happens.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    // Kor Firewalker (Burn sideboard, #3827): "Whenever a player casts a red
    // spell, you may gain 1 life." Alice is asked; she says yes and gains 1,
    // or no and gains nothing.
    [Theory]
    [Validates("Kor Firewalker", 2)]
    [InlineData(true, 21)]
    [InlineData(false, 20)]
    public async Task KorFirewalker_ARedSpell_AsksTheController_AndGainsOnlyOnYes(bool yes, int aliceLife)
    {
        var alice = new Seat
        {
            Battlefield = ["Kor Firewalker"], Hand = ["Lightning Bolt"], Lands = [CardSubtype.Mountain],
            No = yes ? [] : ["Kor Firewalker"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);

        await Play(t, alice, bob, 1, 0, new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] });

        t.Questions.Should().Contain(q => q.StartsWith("A:") && q.Contains("Kor Firewalker"),
            "the trigger's controller is asked (CR 603.5)");
        t.Bob.LifeTotal.Should().Be(17);
        t.Alice.LifeTotal.Should().Be(aliceLife);
    }
}
