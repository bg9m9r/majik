using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// CR 305.7 — "Nonbasic lands are Mountains." A nonbasic land under Blood
/// Moon loses every ability from its rules text and has only "{T}: Add {R}"
/// (CR 305.6); it gets them back when Blood Moon leaves. Real games through
/// <see cref="GameFacade"/>, deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BloodMoonInAGameTests
{
    private sealed record Look(bool OptCastable, bool MutavaultOffered, string VentsMana, string TriomeMana);

    [Fact]
    public async Task NonbasicLands_TapOnlyForRed_AndGetTheirAbilitiesBackWhenBloodMoonLeaves()
    {
        // Alice casts Blood Moon off three Mountains on turn 1. Her other
        // lands: Steam Vents (her only blue source), Raugrin Triome, Mutavault,
        // Forest. In hand Opt ({U}) and Nature's Claim ({G}: destroy target
        // artifact or enchantment). The looks are on her turn 3.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Blood Moon", "Opt", "Nature's Claim" },
                Battlefield: new[] { "Mountain", "Mountain", "Mountain", "Steam Vents", "Raugrin Triome", "Mutavault", "Forest" }),
            new Seat());
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var vents = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Steam Vents");
        var triome = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Raugrin Triome");
        var mutavault = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mutavault");
        var opt = t.In(t.Alice, ZoneType.Hand, "Opt");
        var claim = t.In(t.Alice, ZoneType.Hand, "Nature's Claim");
        var animate = mutavault.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        t.PreferTargets.Add(moon.InstanceId);

        string Mana(Permanent land) => string.Join(",",
            EffectiveManaAbilities.For(land, t.Facade.ContinuousEffects)
                .Select(a => a.ManaGenerated.ToString()).Distinct().Order());

        // Mana is floated before each look, so Mutavault's {1} is affordable
        // and only Blood Moon can keep the ability from being offered.
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest");
        Look? under = null, after = null;
        bool? forced = null;
        bool? animatedAfterForce = null;
        var tappedAfterForce = -1;
        await t.RunAsync(maxTurns: 3, alice: p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            // Turn 1: cast Blood Moon off the three Mountains. The looks are on
            // Alice's next turn, with every land untapped.
            if (moon.Zone == ZoneType.Hand) return LiveTable.Cast(moon);
            if (!t.BobHadATurn) return null;
            var la = p.LegalActions;
            Look Now() => new Look(
                la?.CastableCardIds.Contains(opt.InstanceId) == true,
                la?.ActivatableAbilities.Any(a => a.PermanentInstanceId == mutavault.InstanceId && a.AbilityId == animate.Id) == true,
                Mana(vents), Mana(triome));
            if (moon.Zone == ZoneType.Battlefield)
            {
                // Float {G} from the Forest (basic, so untouched by Blood Moon).
                if (!((Permanent)forest).IsTapped && under is null) return new ActivateManaAbilityCommand(forest.InstanceId, "G");
                if (under is null) { under = Now(); }
                // Mutavault's animation, sent anyway, is refused (CR 602.5c): the
                // prompt stays open, so this same one is answered below.
                forced ??= t.Facade.SubmitAsync(
                    new ActivateAbilityCommand(mutavault.InstanceId, animate.Id) { PlayerId = t.Alice.Id }).IsFaulted;
                if (animatedAfterForce is null)
                {
                    animatedAfterForce = t.Facade.ContinuousEffects.Compute(mutavault).Types.Contains(Majik.Core.Cards.Types.CardType.Creature);
                    tappedAfterForce = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(c => c.IsTapped);
                }
                return claim.Zone == ZoneType.Hand ? LiveTable.Cast(claim) : null;
            }
            // Blood Moon is gone: float {W} from the Triome, then look.
            if (!triome.IsTapped) return new ActivateManaAbilityCommand(triome.InstanceId, "W");
            after ??= Now();
            return null;
        });
        under.Should().NotBeNull();
        under!.VentsMana.Should().Be("R", "Steam Vents is only a Mountain: {T}: Add {R}");
        under.TriomeMana.Should().Be("R", "Raugrin Triome is only a Mountain");
        under.OptCastable.Should().BeFalse("no land makes blue mana under Blood Moon");
        under.MutavaultOffered.Should().BeFalse("Mutavault has lost its activated ability");
        forced.Should().BeTrue("the engine takes only the actions it offers");
        animatedAfterForce.Should().BeFalse("Mutavault's animation, sent anyway, is refused (CR 602.5c)");
        tappedAfterForce.Should().Be(1, "a refused activation pays nothing: only the Forest, tapped for {G}, is tapped");

        moon.Zone.Should().Be(ZoneType.Graveyard, "Nature's Claim destroys Blood Moon");
        after.Should().NotBeNull();
        after!.VentsMana.Should().Contain("U", "Steam Vents taps for {U} or {R} again");
        after.TriomeMana.Should().Contain("W", "Raugrin Triome taps for {U}, {R} or {W} again");
        after.OptCastable.Should().BeTrue("Steam Vents makes blue mana again");
        after.MutavaultOffered.Should().BeTrue("Mutavault's ability is back");
    }

    [Fact]
    public async Task BojukaBog_EnteringUnderBloodMoon_ExilesNothing()
    {
        // Bojuka Bog is a Mountain with no abilities as it enters, so its
        // enters-trigger does not trigger (CR 305.7, 603.6a).
        // Alice casts Blood Moon on turn 1 and plays the Bog on turn 3.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Blood Moon", "Bojuka Bog" }, Battlefield: new[] { "Mountain", "Mountain", "Mountain" }),
            new Seat(Graveyard: new[] { "Grizzly Bears", "Lightning Bolt" }));
        var moon = t.In(t.Alice, ZoneType.Hand, "Blood Moon");
        var bog = t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");

        await t.RunAsync(maxTurns: 3, alice: _ =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (moon.Zone == ZoneType.Hand) return LiveTable.Cast(moon);
            return t.BobHadATurn && bog.Zone == ZoneType.Hand ? new PlayLandCommand(bog.InstanceId) : null;
        });

        moon.Zone.Should().Be(ZoneType.Battlefield);

        bog.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.Zones.Graveyard.GetCards().Should().HaveCount(2, "Bog's enters-trigger is gone under Blood Moon");
        t.Problems.Should().BeEmpty();
    }
}
