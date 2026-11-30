using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4131 review (6, 7) — Thespian's Stage's "{2}, {T}: This land becomes a
/// copy of target land, except it has this ability" in a real game with the
/// deck-built card. Auto-pay pays the {2} with the free Wastes, not with
/// Barbarian Ring, whose mana deals 1 damage (#4105). The Stage then has the
/// Ring's name (CR 707.2) and keeps the copy ability (CR 707.9b).
/// <para>Not here: the copy does not yet tap for the Ring's {R} (a copy gets
/// no mana ability of what it copies, and keeps its own {C}): #4194.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ThespiansStageInAGameTests
{
    [Fact]
    public async Task TheStage_CopiesBarbarianRing_PaidWithoutTheRing()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Barbarian Ring", "Thespian's Stage", "Wastes", "Wastes"],
                Wastes: 0),
            new Seat());
        var stage = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Thespian's Stage");
        var ring = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Barbarian Ring");
        var copy = stage.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);
        t.PreferTargets.Add(ring.InstanceId);
        var copied = false;
        var ringTappedForTheCopy = (bool?)null;
        var lifeAfterCopy = 0;
        string? nameAfterCopy = null;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!copied)
            {
                if (p.LegalActions?.ActivatableAbilities.Any(a => a.AbilityId == copy.Id) != true) return null;
                copied = true;
                t.ManaAnswer = _ => null; // auto-pay the {2}
                return new ActivateAbilityCommand(stage.InstanceId, copy.Id);
            }
            if (ringTappedForTheCopy is null)
            {
                ringTappedForTheCopy = ring.IsTapped;
                lifeAfterCopy = t.Alice.LifeTotal;
                nameAfterCopy = t.Facade.ContinuousEffects.Compute(stage).Name;
                return null;
            }
            return null;
        });

        t.Problems.Should().BeEmpty();
        copied.Should().BeTrue();
        ringTappedForTheCopy.Should().BeFalse("the Wastes pay {2}; the Ring's mana deals damage");
        lifeAfterCopy.Should().Be(20);
        nameAfterCopy.Should().Be("Barbarian Ring", "the Stage is a copy of the Ring (CR 707.2)");
        stage.Abilities.OfType<ActivatedAbility>().Should().Contain(a => a.Id == copy.Id, "it keeps the copy ability (CR 707.9b)");
    }
}
