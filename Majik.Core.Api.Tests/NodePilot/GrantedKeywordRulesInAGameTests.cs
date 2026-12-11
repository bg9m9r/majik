using FluentAssertions;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// L11 (majik#5382): every keyword the <c>keyword.granted</c> reader accepts is
/// proved as a keyword an effect gives (CR 702.1, 613.1f): a vanilla creature is
/// given it until end of turn by the engine's own grant, and the keyword's rule
/// (CR 702) is seen in a real combat or a real targeting check. The banding and
/// flanking rules have their own games in <see cref="BandingAndFlankingInAGameTests"/>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class GrantedKeywordRulesInAGameTests
{
    private static Permanent Given(Permanent creature, string keyword)
    {
        EffectDef.GrantKeywords.GrantTo(creature, keyword);
        if (!keyword.StartsWith("protection from ", StringComparison.Ordinal))
            creature.HasEffectiveKeyword(keyword).Should().BeTrue($"{creature.Name} was given {keyword}");
        return creature;
    }

    private static Task<CombatKeywordLinesInAGameTests.Fought> Fight(
        TestGame g, Player attacker, IReadOnlyList<Permanent> attackers, params (Permanent Blocker, Permanent Attacker)[] blocks) =>
        CombatKeywordLinesInAGameTests.Fight(g, attacker, attackers, blocks);

    private static Permanent Put(TestGame g, Player p, string name) => CombatKeywordLinesInAGameTests.Other(g, p, name);

    [Fact, ExpectsContainedFault]
    public async Task Flying_IsBlockedOnlyByFlyingOrReach_CR702_9b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var attacker = Given(Put(g, g.Alice, "Grizzly Bears"), "flying");
        var bears = Put(g, g.Bob, "Grizzly Bears");
        var fought = await Fight(g, g.Alice, [attacker], (bears, attacker));
        fought.Blocks.Should().BeEmpty();
        fought.Refused.Should().ContainSingle().Which.Should().Contain("can't block");
    }

    [Fact]
    public async Task Reach_BlocksAFlyingCreature_CR702_17b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var crow = Put(g, g.Bob, "Storm Crow");
        var blocker = Given(Put(g, g.Alice, "Grizzly Bears"), "reach");
        var fought = await Fight(g, g.Bob, [crow], (blocker, crow));
        fought.Blocked(blocker, crow).Should().BeTrue();
    }

    [Fact]
    public async Task Vigilance_AttackingDoesNotTap_CR702_20b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "vigilance");
        var other = Put(g, g.Alice, "Hill Giant");
        await Fight(g, g.Alice, [card, other]);
        card.IsTapped.Should().BeFalse();
        other.IsTapped.Should().BeTrue();
    }

    [Fact, ExpectsContainedFault]
    public async Task Haste_AttacksTheTurnItArrived_CR702_10b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var hasty = (Permanent)g.Place(g.Alice, "Grizzly Bears", ZoneType.Hand);
        var slow = (Permanent)g.Place(g.Alice, "Hill Giant", ZoneType.Hand);
        foreach (var land in new[] { "Forest", "Forest", "Mountain", "Mountain", "Mountain", "Mountain" }) g.Place(g.Alice, land);
        var given = false;
        g.Script(g.Alice).QueuePriorityAt(StepStateType.PreCombatMain, _ => new PriorityAction.CastSpell(hasty, []));
        for (var i = 0; i < 8; i++)
            g.Script(g.Alice).QueuePriorityAt(StepStateType.PreCombatMain, ctx =>
            {
                if (ctx.Stack.Count > 0) return PriorityAction.Pass;
                if (hasty.Zone == ZoneType.Battlefield && !given) { Given(hasty, "haste"); given = true; }
                return slow.Zone == ZoneType.Hand ? new PriorityAction.CastSpell(slow, []) : PriorityAction.Pass;
            });
        var fought = await Fight(g, g.Alice, [hasty, slow]);
        fought.Attacked(hasty).Should().BeTrue();
        fought.Attacked(slow).Should().BeFalse();
    }

    [Fact]
    public async Task Lifelink_GainsLifeForDamage_CR702_15b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "lifelink");
        var fought = await Fight(g, g.Alice, [card]);
        fought.DealtBy(card, g.Bob).Should().Be(2);
        g.Alice.LifeTotal.Should().Be(22);
    }

    [Fact]
    public async Task Trample_AssignsTheRestToThePlayer_CR702_19b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Hill Giant"), "trample");
        var blocker = Put(g, g.Bob, "Memnite");
        var fought = await Fight(g, g.Alice, [card], (blocker, card));
        fought.DealtBy(card, blocker).Should().Be(1);
        fought.DealtBy(card, g.Bob).Should().Be(2);
    }

    [Fact]
    public async Task Deathtouch_AnyDamageDestroys_CR702_2b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "deathtouch");
        var wall = Put(g, g.Bob, "Wall of Stone");
        await Fight(g, g.Alice, [card], (wall, card));
        wall.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task FirstStrike_DealsDamageFirst_CR702_7b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "first strike");
        var blocker = Put(g, g.Bob, "Hill Giant");
        var fought = await Fight(g, g.Alice, [card], (blocker, card));
        fought.DealtBy(card, blocker).Should().Be(2);
        card.Zone.Should().Be(ZoneType.Graveyard, "the 3/3 survives the first-strike damage and kills it");
        var plain = Put(g, g.Bob, "Memnite");
        _ = plain;
    }

    [Fact]
    public async Task DoubleStrike_DealsDamageTwice_CR702_4b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "double strike");
        var fought = await Fight(g, g.Alice, [card]);
        fought.Damage.Count(d => ReferenceEquals(d.Source, card) && d.TargetPlayer == g.Bob).Should().Be(2);
        g.Bob.LifeTotal.Should().Be(16);
    }

    [Fact, ExpectsContainedFault]
    public async Task Menace_NeedsTwoBlockers_CR702_111b()
    {
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "menace");
            var one = Put(g, g.Bob, "Hill Giant");
            Put(g, g.Bob, "Memnite");
            var fought = await Fight(g, g.Alice, [card], (one, card));
            fought.Blocks.Should().BeEmpty();
            fought.Refused.Should().ContainSingle().Which.Should().Contain("or more creatures");
        }
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "menace");
            var one = Put(g, g.Bob, "Hill Giant");
            var two = Put(g, g.Bob, "Memnite");
            var fought = await Fight(g, g.Alice, [card], (one, card), (two, card));
            fought.Blocked(one, card).Should().BeTrue();
            fought.Blocked(two, card).Should().BeTrue();
        }
    }

    [Fact, ExpectsContainedFault]
    public async Task Defender_CannotAttack_CR702_3b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "defender");
        var other = Put(g, g.Alice, "Hill Giant");
        var fought = await Fight(g, g.Alice, [card, other]);
        fought.Attacked(card).Should().BeFalse();
        fought.Attacked(other).Should().BeTrue();
    }

    [Fact, ExpectsContainedFault]
    public async Task Fear_IsBlockedOnlyByArtifactOrBlack_CR702_36b()
    {
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "fear");
            var green = Put(g, g.Bob, "Giant Spider");
            var fought = await Fight(g, g.Alice, [card], (green, card));
            fought.Blocks.Should().BeEmpty();
            fought.Refused.Should().ContainSingle();
        }
        foreach (var blockerName in new[] { "Memnite", "Walking Corpse" })
        {
            using var g = CombatKeywordLinesInAGameTests.NewGame();
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "fear");
            var ok = Put(g, g.Bob, blockerName);
            var fought = await Fight(g, g.Alice, [card], (ok, card));
            fought.Blocked(ok, card).Should().BeTrue(blockerName);
        }
    }

    [Fact, ExpectsContainedFault]
    public async Task Intimidate_IsBlockedOnlyByArtifactOrSharingAColour_CR702_13b()
    {
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "intimidate");
            var red = Put(g, g.Bob, "Hill Giant");
            var fought = await Fight(g, g.Alice, [card], (red, card));
            fought.Blocks.Should().BeEmpty();
            fought.Refused.Should().ContainSingle();
        }
        foreach (var blockerName in new[] { "Memnite", "Giant Spider" })
        {
            using var g = CombatKeywordLinesInAGameTests.NewGame();
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "intimidate");
            var ok = Put(g, g.Bob, blockerName);
            var fought = await Fight(g, g.Alice, [card], (ok, card));
            fought.Blocked(ok, card).Should().BeTrue(blockerName);
        }
    }

    [Fact, ExpectsContainedFault]
    public async Task Shadow_BlocksAndIsBlockedOnlyByShadow_CR702_28b()
    {
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "shadow");
            var bears = Put(g, g.Bob, "Grizzly Bears");
            var fought = await Fight(g, g.Alice, [card], (bears, card));
            fought.Blocks.Should().BeEmpty();
            fought.Refused.Should().ContainSingle();
        }
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), "shadow");
            var shade = Given(Put(g, g.Bob, "Grizzly Bears"), "shadow");
            var fought = await Fight(g, g.Alice, [card], (shade, card));
            fought.Blocked(shade, card).Should().BeTrue();
        }
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var plain = Put(g, g.Alice, "Grizzly Bears");
            var shade = Given(Put(g, g.Bob, "Grizzly Bears"), "shadow");
            var fought = await Fight(g, g.Alice, [plain], (shade, plain));
            fought.Blocks.Should().BeEmpty("a creature with shadow can block only creatures with shadow");
        }
    }

    [Fact]
    public async Task Infect_DamageToAPlayerIsPoison_CR702_90b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "infect");
        await Fight(g, g.Alice, [card]);
        g.Bob.PoisonCounters.Should().Be(2);
        g.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task Wither_DamageToACreatureIsMinusCounters_CR702_80b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "wither");
        var wall = Put(g, g.Bob, "Wall of Stone");
        await Fight(g, g.Alice, [card], (wall, card));
        wall.Counters.Count(Majik.Core.Counters.CounterType.MinusOneMinusOne).Should().Be(2);
    }

    [Fact]
    public async Task Indestructible_SurvivesLethalDamage_CR702_12b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "indestructible");
        var giant = Put(g, g.Bob, "Hill Giant");
        var fought = await Fight(g, g.Alice, [card], (giant, card));
        fought.DealtBy(giant, card).Should().Be(3);
        card.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Theory, ExpectsContainedFault]
    [InlineData("islandwalk", "Island")]
    [InlineData("swampwalk", "Swamp")]
    [InlineData("forestwalk", "Forest")]
    [InlineData("mountainwalk", "Mountain")]
    [InlineData("plainswalk", "Plains")]
    public async Task Landwalk_IsUnblockableWhileTheDefenderControlsThatLand_CR702_14c(string keyword, string land)
    {
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), keyword);
            var blocker = Put(g, g.Bob, "Memnite");
            Put(g, g.Bob, land);
            var fought = await Fight(g, g.Alice, [card], (blocker, card));
            fought.Blocks.Should().BeEmpty();
            fought.Refused.Should().ContainSingle();
        }
        using (var g = CombatKeywordLinesInAGameTests.NewGame())
        {
            var card = Given(Put(g, g.Alice, "Grizzly Bears"), keyword);
            var blocker = Put(g, g.Bob, "Memnite");
            var fought = await Fight(g, g.Alice, [card], (blocker, card));
            fought.Blocked(blocker, card).Should().BeTrue();
        }
    }

    [Fact]
    public void Hexproof_ChosenByNoOpponentButItsController_CR702_11b()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "hexproof");
        var bolt = g.Place(g.Bob, "Lightning Bolt", ZoneType.Hand);
        var own = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);
        Targetability.CanTarget(card, g.Bob, bolt).Should().BeFalse();
        Targetability.CanTarget(card, g.Alice, own).Should().BeTrue();
    }

    [Fact]
    public void Shroud_ChosenByNoOne_CR702_18a()
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), "shroud");
        var bolt = g.Place(g.Bob, "Lightning Bolt", ZoneType.Hand);
        var own = g.Place(g.Alice, "Lightning Bolt", ZoneType.Hand);
        Targetability.CanTarget(card, g.Bob, bolt).Should().BeFalse();
        Targetability.CanTarget(card, g.Alice, own).Should().BeFalse();
    }

    [Theory]
    [InlineData("white", "Swords to Plowshares")]
    [InlineData("blue", "Unsummon")]
    [InlineData("black", "Doom Blade")]
    [InlineData("red", "Lightning Bolt")]
    [InlineData("green", "Giant Growth")]
    public void ProtectionFromAColour_CannotBeTargetedByThatColour_CR702_16b(string colour, string sourceName)
    {
        using var g = CombatKeywordLinesInAGameTests.NewGame();
        var card = Given(Put(g, g.Alice, "Grizzly Bears"), $"protection from {colour}");
        var source = g.Place(g.Bob, sourceName, ZoneType.Hand);
        Targetability.CanTarget(card, g.Bob, source).Should().BeFalse();
        var other = g.Place(g.Bob, colour == "red" ? "Giant Growth" : "Lightning Bolt", ZoneType.Hand);
        Targetability.CanTarget(card, g.Bob, other).Should().BeTrue();
    }
}
