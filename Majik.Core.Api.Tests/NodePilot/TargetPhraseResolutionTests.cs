using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Combat;
using Majik.Core.Definitions;
using Majik.Core.Stack;
using Majik.Core.Targeting;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.NodePilot;

[Trait("NotAGuard", "plays target legality in a game")]
public sealed class TargetPhraseResolutionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAttackerEnteringOrLeavingCombat_ChangesTheRecheck_CR506_5(bool otherLeaves)
    {
        using var game = new TestGame();
        var source = Bearer(game, "Target creature that's attacking alone");
        var target = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var other = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var combat = LiveAttack.Declare(game.Alice, game.Bob, target);
        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, ability, target)).Should().BeTrue();

        combat.PutAttacking(other, AttackTarget.From(game.Bob)!.Value);
        if (otherLeaves) other.RemoveFromCombat();
        await game.ResolveAsync();

        target.GetEffectivePower().Should().Be(otherLeaves ? 3 : 2);
    }

    [Fact]
    public async Task CopyOfAnActivation_KeepsTheOriginalAttackerAsItsSource_CR707_10b()
    {
        using var game = new TestGame();
        var source = Bearer(game, "Target creature blocking this creature");
        var other = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        var wrong = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        LiveAttack.Declare(game.Alice, game.Bob, source, other);
        LiveAttack.Block(target, source);
        LiveAttack.Block(wrong, other);

        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, ability, target)).Should().BeTrue();
        var original = (StackActivation)game.Services.Stack.Top!;
        var copy = OntoTheStack.CopyActivation(game.Services.Stack, original, game.Bob, game.Services.EventBus);
        copy.Source.Should().BeSameAs(source);
        copy.SourceObject.Should().Be(original.SourceObject);
        await game.ResolveAsync();

        target.GetEffectivePower().Should().Be(4);
        wrong.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task ReturningToCombatDoesNotRestoreTheOriginalSourceObject_CR400_7()
    {
        using var game = new TestGame();
        var source = Bearer(game, "Target creature blocking this creature");
        var target = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        LiveAttack.Declare(game.Alice, game.Bob, source);
        LiveAttack.Block(target, source);
        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, ability, target)).Should().BeTrue();

        ScenarioKit.Leave(game, source);
        game.Services.Zones.MoveCardTo(source, ZoneType.Battlefield);
        LiveAttack.Declare(game.Alice, game.Bob, source);
        LiveAttack.Block(target, source);
        await game.ResolveAsync();

        target.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task CommanderDesignation_DoesNotCopyWithThePermanent_CR903_3()
    {
        using var game = new TestGame();
        var source = Bearer(game, "Target commander");
        var commander = (Permanent)game.Place(game.Alice, "Isamaru, Hound of Konda");
        game.Game.Commanders.Designate(commander, game.Alice, cards: null);
        var copy = Assert.Single(TokenFactory.CreateCopies(commander, game.Bob, 1, game.Services.Zones));
        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        var chooser = new TargetChooser(game.Alice, source);
        TargetEvaluator.Candidates(ability.TargetRequests.Single().Spec, game.Context(game.Alice), chooser)
            .Should().Equal(commander);

        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, ability, commander)).Should().BeTrue();
        await game.ResolveAsync();

        commander.GetEffectivePower().Should().Be(3);
        copy.GetEffectivePower().Should().Be(2);
    }

    private static Permanent Bearer(TestGame game, string target)
    {
        var row = new CardEntity { Name = "Probe", TypeLine = "Creature" };
        var line = Grammar.Engine.ReadLine<ActivatedAbilityDef>(
            $"{{1}}: {target} gets +1/+0 until end of turn.", row, out _)!;
        var definition = CardDefinition.Creature(row.Name, "", 2, 4).WithAbility(line).Build();
        return (Permanent)game.Place(game.Alice, DefinitionBuild.Build(definition, game.Alice));
    }
}
