using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3844, #3761 — the class "activated abilities of [filter] can't be activated" (CR 602.5, 605.1a),
/// beyond Karn and Cursed Totem: a deck-built Collector Ouphe (Null Rod's text) stops artifact mana abilities; Damping Matrix, whose
/// text exempts mana abilities, stops the others and leaves mana abilities alone. Real games, cast cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ActivationRestrictionClassInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    private static async Task<(bool Mana, bool Other, bool Control)> Offered(string restrictor, int wastes, params string[] extra)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [restrictor], Battlefield: ["Mind Stone", "Expedition Map", .. Wastes(wastes), .. extra]), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, restrictor);
        var stone = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var map = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Expedition Map");
        var other = map.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        bool? control = null, mana = null, otherOffered = null;
        await t.RunAsync(t.InMain(() => { control = t.Prompts.Last().LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == other.Id); return LiveTable.Cast(card); }, () =>
        {
            var actions = t.Prompts.Last().LegalActions;
            mana = ((IManaAbility)stone.Abilities.OfType<IManaAbility>().Single()) is var m && !Majik.Core.Rules.ActivatedAbilityRestrictions.IsManaAbilityRestricted(m);
            otherOffered = actions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == map.InstanceId && a.AbilityId == other.Id);
            return null;
        }));
        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Battlefield);
        return (mana!.Value, otherOffered!.Value, control!.Value);
    }

    [Fact]
    public async Task CollectorOuphe_DeckBuilt_StopsAnArtifactsManaAbility_AndItsOtherActivatedAbilities()
    {
        var (mana, other, control) = await Offered("Collector Ouphe", 1, "Forest");
        control.Should().BeTrue("the control: Expedition Map's ability is offered before the Rod");
        other.Should().BeFalse("CR 602.5: activated abilities of artifacts can't be activated");
        mana.Should().BeFalse("CR 605.1a: a mana ability is an activated ability; Null Rod has no exemption");
    }

    [Fact]
    public async Task DampingMatrix_StopsOtherActivatedAbilities_ButNotManaAbilities()
    {
        var (mana, other, control) = await Offered("Damping Matrix", 3);
        control.Should().BeTrue();
        other.Should().BeFalse("CR 602.5: activated abilities of artifacts can't be activated");
        mana.Should().BeTrue("'unless they're mana abilities' (CR 605.1a)");
    }
}
