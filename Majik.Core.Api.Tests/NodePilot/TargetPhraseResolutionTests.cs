using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Tests.Families;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoiningCombatMakesAnIdleTargetIllegal(bool becomesBlocker)
    {
        using var game = new TestGame();
        var source = Bearer(game, "Target nonattacking, nonblocking creature");
        var target = (Permanent)game.Place(becomesBlocker ? game.Bob : game.Alice, "Grizzly Bears");
        var combat = LiveAttack.Declare(game.Alice, game.Bob, source);
        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, ability, target)).Should().BeTrue();

        if (becomesBlocker) combat.PutBlocking(target, source);
        else combat.PutAttacking(target, AttackTarget.From(game.Bob)!.Value);
        await game.ResolveAsync();
        target.GetEffectivePower().Should().Be(2);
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

        var chooser = new TargetChooser(game.Alice, source) { SourceObject = source.Ref };
        ScenarioKit.Leave(game, source);
        game.Services.Zones.MoveCardTo(source, ZoneType.Battlefield);
        LiveAttack.Declare(game.Alice, game.Bob, source);
        LiveAttack.Block(target, source);
        Majik.Core.Game.SpellCastFlow.ModeUnavailableReasons(1, ability.TargetRequests, game.Context(game.Alice), chooser)
            .Single().Should().NotBeNull("the later incarnation cannot supply a target for the original source's mode");
        await game.ResolveAsync();

        target.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public void AnotherTargetCanBeTheSourceCardsLaterIncarnation()
    {
        using var game = new TestGame();
        var source = Bearer(game, "Another target creature");
        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        var original = new TargetChooser(game.Alice, source) { SourceObject = source.Ref };
        var context = game.Context(game.Alice);
        var spec = ability.TargetRequests.Single().Spec;
        TargetEvaluator.Candidates(spec, context, original).Should().BeEmpty();

        ScenarioKit.Leave(game, source);
        game.Services.Zones.MoveCardTo(source, ZoneType.Battlefield);
        TargetEvaluator.Candidates(spec, context, original).Should().Equal(source);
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

    [Theory]
    [InlineData("artifact creature or black creature", "Artifact creature|Black creature")]
    [InlineData("artifact or non-Aura enchantment", "Artifact creature|Saga|Their Saga|Enchantment creature|Artifact")]
    [InlineData("black creature or black planeswalker", "Black creature|Black planeswalker")]
    [InlineData("red creature or red planeswalker", "Red creature|Red planeswalker")]
    [InlineData("Saga or enchantment creature you control", "Saga|Enchantment creature")]
    public async Task IndependentBranches_OfferAndResolveEachPrintedAlternative(string phrase, string expected)
    {
        using var game = new TestGame();
        var source = Bearer(game, "Target " + phrase, "gains indestructible");
        var artifactCreature = game.Place(game.Alice, new Creature("Artifact creature", "", 2, 2));
        artifactCreature.AddCardType(CardType.Artifact);
        var enchantmentCreature = game.Place(game.Alice, new Creature("Enchantment creature", "", 2, 2));
        enchantmentCreature.AddCardType(CardType.Enchantment);
        game.Place(game.Alice, new Artifact("Artifact", ""));
        game.Place(game.Alice, new Creature("Black creature", "{B}", 2, 2));
        game.Place(game.Bob, new Creature("Red creature", "{R}", 2, 2));
        game.Place(game.Alice, new Planeswalker("Black planeswalker", "{B}", 3));
        game.Place(game.Bob, new Planeswalker("Red planeswalker", "{R}", 3));
        game.Place(game.Alice, new Enchantment("Saga", "", subtypes: [CardSubtype.Saga]));
        game.Place(game.Bob, new Enchantment("Their Saga", "", subtypes: [CardSubtype.Saga]));
        var aura = game.Place(game.Alice, new Enchantment("Aura", "", subtypes: [CardSubtype.Aura]));
        aura.AddAbility(new KeywordAbility("Enchant creature", aura, game.Alice));
        aura.AttachTo(artifactCreature);

        var ability = source.Abilities.OfType<ActivatedAbility>().Single();
        var request = ability.TargetRequests.Single();
        var context = game.Context(game.Alice);
        var offered = TargetEvaluator.Candidates(request.Spec, context, new TargetChooser(game.Alice, source));
        offered.Cast<Permanent>().Select(p => p.Name).Should().BeEquivalentTo(expected.Split('|'));
        var bot = new Majik.Bot.BotPlayerAgent(game.Alice, new Majik.Bot.BotConfig("Burn", RandomSeed: 1));
        var picks = await TargetCollection.CollectAsync(ability.TargetRequests, source, context, bot,
            throwOnInsufficient: true, verb: "activate", chooser: game.Alice);
        offered.Should().Contain(picks.Single().Single());

        foreach (var target in offered.Cast<Permanent>())
        {
            game.AddMana(game.Alice, "1");
            (await game.ActivateAsync(game.Alice, ability, target)).Should().BeTrue();
            await game.ResolveAsync();
            target.HasEffectiveKeyword("indestructible").Should().BeTrue(target.Name);
        }
    }

    private static Permanent Bearer(TestGame game, string target, string effect = "gets +1/+0")
    {
        var row = new CardEntity { Name = "Probe", TypeLine = "Creature" };
        var line = Grammar.Engine.ReadLine<ActivatedAbilityDef>(
            $"{{1}}: {target} {effect} until end of turn.", row, out _)!;
        var definition = CardDefinition.Creature(row.Name, "", 2, 4).WithAbility(line).Build();
        return (Permanent)game.Place(game.Alice, DefinitionBuild.Build(definition, game.Alice));
    }
}
