using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Rules;

/// <summary>
/// CR 606.3, 602.5 — a loyalty ability is an activated ability, so a static
/// "activated abilities of [filter] can't be activated" stops it when its
/// planeswalker matches the filter, and a name restriction (Pithing Needle)
/// stops it too. Every path that offers or activates a loyalty ability asks
/// <see cref="LoyaltyAbility.CanActivate"/>.
/// </summary>
public sealed class LoyaltyAbilityRestrictionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Planeswalker Walker(Player controller, string name = "Jace") =>
        _game.Place(controller, new Planeswalker(name, "2UU", 4));

    [Fact]
    public void AStaticWhoseFilterMatchesThePlaneswalker_StopsItsLoyaltyAbility_AndUndoingItRestoresIt()
    {
        var restrictor = Walker(_alice, "Restrictor");
        var walker = Walker(_bob);
        var plus = new LoyaltyAbility(walker, +1, () => { });
        plus.CanActivate().Should().BeTrue("the control: nothing restricts it");

        var undo = StaticActivationRestriction.Register(restrictor, (c, _) => ReferenceEquals(c, walker), includeManaAbilities: true);
        plus.CanActivate().Should().BeFalse("CR 602.5: a loyalty ability is an activated ability");

        undo();
        plus.CanActivate().Should().BeTrue();
        ActivatedAbilityRestrictions.RestrictionCount.Should().Be(0, "the undo removes every rail it registered");
    }

    [Fact]
    public void KarnsFilter_StopsAnOpponentsArtifactPlaneswalker_NotItsControllersOwn()
    {
        var karn = Walker(_alice, "Karn, the Great Creator");
        var theirs = Walker(_bob);
        var mine = Walker(_alice, "Mine");
        theirs.AddCardType(CardType.Artifact);
        mine.AddCardType(CardType.Artifact);
        using var _ = new Disposer(OpponentArtifactActivatedSuppressionEffect.Register(karn));

        new LoyaltyAbility(theirs, +1, () => { }).CanActivate().Should().BeFalse("an artifact an opponent of Karn's controller controls");
        new LoyaltyAbility(mine, +1, () => { }).CanActivate().Should().BeTrue("Karn's controller's own artifact");
    }

    [Fact]
    public void ANameRestriction_StopsTheNamedPlaneswalkersLoyaltyAbility()
    {
        var walker = Walker(_bob);
        var token = new object();
        ActivatedAbilityRestrictions.AddNameRestriction(token, "Jace");
        new LoyaltyAbility(walker, +1, () => { }).CanActivate().Should().BeFalse("Pithing Needle: a loyalty ability is not a mana ability");
        ActivatedAbilityRestrictions.RemoveNameRestriction(token);
        new LoyaltyAbility(walker, +1, () => { }).CanActivate().Should().BeTrue();
    }

    private sealed class Disposer(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
