using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4241 — CR 205.1b, 613.1d, 613.4b. A noncreature artifact an effect makes a creature (Karn's +1, Ensoul
/// Artifact, Tezzeret's Touch) is a creature in a real game: it shows the type, has the set power and
/// toughness, and is a creature for the rules that ask. The artifact is cast during the game, the way a
/// permanent that joins the battlefield takes the game's layers.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class AnimatedNoncreatureArtifactInAGameTests
{
    private static string[] Wastes(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    private static CardSnapshotDto Snap(LiveTable t, ICard c) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards).Single(x => x.InstanceId == c.InstanceId);

    [Fact]
    public async Task KarnPlusOne_OnAnArtifactCastThisGame_MakesItAnArtifactCreature_WithPowerAndToughnessEqualToItsManaValue()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mind Stone", "Karn, the Great Creator"], Battlefield: Wastes(6)), new Seat());
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        var karn = (Planeswalker)t.In(t.Alice, ZoneType.Hand, "Karn, the Great Creator");
        t.PreferTargets.Add(stone.InstanceId);
        CardSnapshotDto? seen = null;
        bool? creature = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(stone), () => LiveTable.Cast(karn),
            () => new ActivateLoyaltyAbilityCommand(karn.InstanceId, karn.EffectiveAbilities.OfType<LoyaltyAbility>().First(a => a.LoyaltyChange == 1).Id),
            () => { seen = Snap(t, stone); creature = ((Permanent)stone).IsEffectivelyCreature(); return null; }));
        t.Problems.Should().BeEmpty();
        seen.Should().NotBeNull();
        seen!.Types.Should().Contain(["Artifact", "Creature"]);
        (seen.Power, seen.Toughness).Should().Be((2, 2));
        creature.Should().BeTrue();
    }

    [Fact]
    public async Task GuardianIdol_OnceItIsInPlay_BecomesA2x2GolemArtifactCreature_UntilEndOfTurn()
    {
        // The class beyond Karn: a noncreature artifact animating itself ("{2}: This artifact becomes a 2/2 Golem
        // artifact creature until end of turn"). The Idol is cast during the game.
        var t = LiveTable.Create(new Seat(Hand: ["Guardian Idol"], Battlefield: Wastes(4)), new Seat());
        var idol = (Permanent)t.In(t.Alice, ZoneType.Hand, "Guardian Idol");
        var ability = idol.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        CardSnapshotDto? before = null, during = null;
        var activated = false;
        bool? creature = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(idol), () =>
        {
            before = Snap(t, idol);
            activated = true;
            return new ActivateAbilityCommand(idol.InstanceId, ability.Id);
        }, () => { during = Snap(t, idol); creature = idol.IsEffectivelyCreature(); return null; }));
        t.Problems.Should().BeEmpty();
        activated.Should().BeTrue();
        before!.Types.Should().NotContain("Creature");
        during!.Types.Should().Contain(["Artifact", "Creature"]);
        (during.Power, during.Toughness).Should().Be((2, 2));
        creature.Should().BeTrue();
    }
}
