using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// Majik-Gaming-LLC/majik.client#114 — <see cref="LegalActionsDto.UnavailableAbilities"/>
/// lists every activated and loyalty ability of a permanent the player controls
/// that is not offered now, with a short reason, so a client can grey it out.
/// Real games through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class UnavailableAbilitiesInAGameTests
{
    private static Dictionary<Guid, string> Unavailable(PromptDto p, Permanent who) =>
        (p.LegalActions!.UnavailableAbilities ?? []).Where(u => u.PermanentInstanceId == who.InstanceId)
            .ToDictionary(u => u.AbilityId, u => u.Reason);

    [Fact]
    public async Task Grist_AfterItsPlusOne_EveryLoyaltyAbilityIsListedAsUsedThisTurn_AndOnTheOpponentsTurnAsSorcerySpeed()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Grist, the Hunger Tide"]),
            new Seat(Battlefield: ["Craw Wurm"]));
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grist, the Hunger Tide");
        var loyalty = grist.Abilities.OfType<LoyaltyAbility>().Select(a => a.Id).ToList();
        Dictionary<Guid, string>? before = null, afterUse = null, onBobsTurn = null;
        IReadOnlyList<AbilityRefDto>? offeredAfterUse = null;
        var used = false;

        await t.RunAsync(maxTurns: 2, alice: p =>
        {
            if (!t.AliceTurn)
            {
                onBobsTurn ??= Unavailable(p, grist);
                return null;
            }
            if (!t.IsMain || t.StackCount > 0) return null;
            if (!used)
            {
                before = Unavailable(p, grist);
                used = true;
                var plus = grist.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1);
                return new ActivateLoyaltyAbilityCommand(grist.InstanceId, plus.Id);
            }
            if (afterUse is null)
            {
                afterUse = Unavailable(p, grist);
                offeredAfterUse = p.LegalActions!.ActivatableAbilities.Where(a => a.PermanentInstanceId == grist.InstanceId).ToList();
            }
            return null;
        });

        loyalty.Should().HaveCount(3);
        before.Should().NotBeNull();
        before!.Keys.Should().NotContain(grist.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == 1).Id,
            "the +1 is offered, so it is not unavailable");
        afterUse.Should().NotBeNull("Alice had priority in her main phase after the +1 resolved");
        offeredAfterUse.Should().BeEmpty("CR 606.3: one loyalty ability per turn");
        afterUse!.Keys.Should().BeEquivalentTo(loyalty);
        afterUse.Values.Should().AllBe("Loyalty ability already used this turn");
        onBobsTurn.Should().NotBeNull("Alice gets priority on Bob's turn");
        onBobsTurn!.Keys.Should().BeEquivalentTo(loyalty);
        onBobsTurn.Values.Should().AllBe("Only as a sorcery", "CR 606.3: loyalty abilities are activated at sorcery speed");
    }

    [Fact]
    public async Task CostsThatCannotBePaid_AreNamed_MindStoneTappedOrShortOfMana_YawgmothWithNothingToSacrifice()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Mind Stone", "Yawgmoth, Thran Physician"]),
            new Seat(Battlefield: ["Craw Wurm"]));
        var stone = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var yawg = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Yawgmoth, Thran Physician");
        Dictionary<Guid, string>? stoneUntapped = null, stoneTapped = null, yawgs = null;
        var step = 0;

        await t.RunAsync(maxTurns: 1, alice: p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step++)
            {
                case 0:
                    stoneUntapped = Unavailable(p, stone);
                    yawgs = Unavailable(p, yawg);
                    // Tap the Stone for mana (CR 605): its draw ability now needs it untapped.
                    return new ActivateManaAbilityCommand(stone.InstanceId, "C");
                case 1:
                    stoneTapped = Unavailable(p, stone);
                    return null;
                default:
                    return null;
            }
        });

        var draw = stone.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility).Id;
        stoneUntapped.Should().NotBeNull();
        stoneUntapped![draw].Should().Be("Not enough mana", "{1},{T}: the Stone can't pay the {1} it taps for");
        stoneTapped.Should().NotBeNull();
        stoneTapped![draw].Should().Be("Tapped");
        yawgs.Should().NotBeNull();
        yawgs!.Values.Should().Contain("Can't pay the cost", "Yawgmoth has no other creature to sacrifice");
        yawgs.Keys.Should().BeSubsetOf(yawg.Abilities.OfType<IActivatedAbility>().Select(a => a.Id));
    }
}
