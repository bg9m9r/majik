using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #5092 — Desert, Restless Ridgeline and Restless Vinestalk read their targets
/// from their phrase: every player's creatures (CR 115.1, 601.2c), and only
/// attacking ones where the line says "attacking" (CR 506.2, 508.1k).
/// </summary>
public class AttackingCreatureTargetsTests
{
    [Fact]
    public async Task Desert_OffersAnOpponentsAttackingCreature_AndNotOneThatIsNotAttacking()
    {
        using var game = new TestGame();
        var desert = (Permanent)game.Place(game.Alice, "Desert");
        var attacker = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var home = (Permanent)game.Place(game.Bob, "Serra Angel");
        game.SetTurn(game.Bob, StepStateType.EndOfCombat);
        LiveAttack.Declare(game.Bob, game.Alice, attacker);
        var ping = desert.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count > 0);

        (await game.ActivateAsync(game.Alice, ping, attacker)).Should().BeTrue();
        await game.ResolveAsync();

        game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(new object[] { attacker })
            .And.NotContain(home);
        attacker.Damage.Should().Be(1);
    }

    [Fact]
    public async Task RestlessRidgeline_OffersOnlyAnotherAttackingCreature()
    {
        using var game = new TestGame();
        var land = Animated(game, "Restless Ridgeline");
        var attacker = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var home = (Permanent)game.Place(game.Alice, "Llanowar Elves");
        var theirs = (Permanent)game.Place(game.Bob, "Serra Angel");
        attacker.Tap();

        await Attack(game, land, attacker);

        game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(new object[] { attacker })
            .And.NotContain(new object[] { land, home, theirs });
        attacker.IsTapped.Should().BeFalse("\"untap that creature\"");
        ((CreatureCharacteristics)game.Services.Effects.Compute(attacker)).Power.Should().Be(4);
    }

    [Fact]
    public async Task RestlessVinestalk_OffersAnOpponentsCreature_AndSetsItsBase()
    {
        using var game = new TestGame();
        var land = Animated(game, "Restless Vinestalk");
        var theirs = (Permanent)game.Place(game.Bob, "Serra Angel");

        await Attack(game, land, theirs);

        game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().Contain(theirs).And.NotContain(land);
        var angel = (CreatureCharacteristics)game.Services.Effects.Compute(theirs);
        angel.Power.Should().Be(3);
        angel.Toughness.Should().Be(3);
    }

    private static Permanent Animated(TestGame game, string name)
    {
        game.SetTurn(game.Alice, StepStateType.DeclareAttackers);
        var land = (Permanent)game.Place(game.Alice, name);
        foreach (var effect in land.Abilities.OfType<ActivatedAbility>().Single(a => a.TargetRequests.Count == 0
                     && a.Effects.Count > 0).Effects)
            effect.Execute();
        land.IsEffectivelyCreature().Should().BeTrue();
        return land;
    }

    /// <summary>The land and <paramref name="also"/> (when it is Alice's)
    /// attack Bob; the land's attack trigger is put on the stack with
    /// <paramref name="target"/> chosen, and resolves.</summary>
    private static async Task Attack(TestGame game, Permanent land, Permanent target)
    {
        var attackers = ReferenceEquals(target.Controller, game.Alice) ? new[] { land, target } : new[] { land };
        LiveAttack.Declare(game.Alice, game.Bob, attackers);
        game.Services.EventBus.Publish(new CreatureAttacksEvent(land, game.Bob));
        game.Script(game.Alice).QueueTargets([target]);
        var agents = game.Players.ToDictionary(p => p, p => (IPlayerAgent)game.Script(p));
        await game.Services.Triggers.PutPendingTriggersOnStackAsync(game.Alice, agents, game.Context(game.Alice));
        await game.ResolveAsync();
    }
}
