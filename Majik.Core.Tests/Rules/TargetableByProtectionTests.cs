using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// #3892 — CR 702.16b: the one target filter (<see cref="TargetCollection.TargetableOnly"/>,
/// <see cref="TargetCandidateService.IsTargetableBy"/>) reads protection through
/// <see cref="Majik.Core.Rules.Protection.IsProtectedFrom"/> for every kind of
/// source: a card, or an activated ability whose source is a card (the prompt
/// has no spell card then). With no source at all, only protection from
/// everything applies.
/// </summary>
public class TargetableByProtectionTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private Creature OnBattlefield(Creature c, Player controller)
    {
        c.SetOwner(controller); c.SetController(controller);
        c.SetZone(ZoneType.Battlefield);
        controller.Zones.Battlefield.AddCard(c);
        return c;
    }

    [Fact]
    public void AnActivatedAbilitysSource_IsReadForProtection()
    {
        var lavamancer = OnBattlefield(GrimLavamancerFactory.Create(_alice), _alice);
        var ability = lavamancer.Abilities.OfType<IActivatedAbility>().First();
        var red = OnBattlefield(new Creature("Bears", "{1}{G}", 2, 2), _bob);
        red.AddAbility(new ProtectionAbility("red"));
        var white = OnBattlefield(new Creature("Wall", "{1}{W}", 0, 4), _bob);
        white.AddAbility(new ProtectionAbility("white"));
        var plain = OnBattlefield(new Creature("Lions", "{W}", 2, 1), _bob);

        var pool = TargetCollection.TargetableOnly(new object[] { red, white, plain, _bob }, _alice, ability);

        pool.Should().BeEquivalentTo(new object[] { white, plain, _bob },
            "Grim Lavamancer is red, not white: only protection from red stops its ability");
    }

    [Fact]
    public void WithNoSource_OnlyProtectionFromEverything_Applies()
    {
        var everything = OnBattlefield(new Creature("Progenitus", "{W}{W}{U}{U}{B}{B}{R}{R}{G}{G}", 10, 10), _bob);
        everything.AddAbility(new ProtectionAbility("everything"));
        var red = OnBattlefield(new Creature("Bears", "{1}{G}", 2, 2), _bob);
        red.AddAbility(new ProtectionAbility("red"));

        TargetCandidateService.IsTargetableBy(everything, _alice, null).Should().BeFalse();
        TargetCandidateService.IsTargetableBy(red, _alice, null).Should().BeTrue();
    }
}
