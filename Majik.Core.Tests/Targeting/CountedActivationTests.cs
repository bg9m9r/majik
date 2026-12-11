using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Primitives;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Stack;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TargetingGuards;

public sealed class CountedActivationTests
{
    private const string Fixed = "{0}: Two target creatures each get +2/+2 until end of turn.";
    private const string Optional = "{0}: Up to two target creatures each get +2/+2 until end of turn.";
    private const string Joined = "{0}: This creature and up to one other target creature each get +2/+2 until end of turn.";

    private static Creature Bear(TestGame game, bool opponent = false) =>
        (Creature)game.Place(opponent ? game.Bob : game.Alice, "Grizzly Bears");

    private static Creature Source(TestGame game, string line)
    {
        var tree = Grammar.Engine.ReadLine<ActivatedAbilityDef>(line, new CardEntity { Name = "Source", TypeLine = "Creature" }, out _);
        tree.Should().NotBeNull();
        return game.Place(game.Alice, (Creature)DefinitionBuild.Build(
            CardDefinition.Creature("Source", "{R}", 2, 2).WithAbility(tree!).Build(), game.Alice));
    }

    private static Task<bool> Activate(TestGame game, Permanent source, params object[] targets)
    {
        game.Script(game.Alice).QueueTargets(targets);
        return game.ActAsync(game.Alice, new PriorityAction.ActivateAbility(source.Abilities.OfType<ActivatedAbility>().Single(), []));
    }

    [Theory]
    [InlineData("leave")]
    [InlineData("return")]
    [InlineData("hexproof")]
    [InlineData("protection")]
    public async Task OneIllegalPickLeavesTheOtherPickLegal(string change)
    {
        using var game = new TestGame();
        var source = Source(game, Fixed);
        var first = change == "protection"
            ? (Creature)game.Place(game.Bob, "Savannah Lions")
            : Bear(game, opponent: true);
        var second = Bear(game);

        (await Activate(game, source, first, second)).Should().BeTrue();
        switch (change)
        {
            case "leave": game.Leave(first, ZoneType.Exile); break;
            case "return":
                game.Leave(first, ZoneType.Exile);
                game.Services.Zones.MoveCard(first, ZoneType.Exile, ZoneType.Battlefield, game.Bob);
                break;
            case "hexproof": game.Services.Effects.Register(AbilityEffects.GrantUntilEndOfTurn(first, "Hexproof")); break;
            case "protection":
                var brave = game.Place(game.Bob, "Brave the Elements", ZoneType.Hand);
                game.AddMana(game.Bob, "W");
                game.Script(game.Bob).QueuePriority(new PriorityAction.CastSpell(brave, []));
                game.Script(game.Bob).QueueMode(3); // red
                break;
        }

        await game.ResolveAsync();
        first.GetEffectivePower().Should().Be(2);
        second.GetEffectivePower().Should().Be(4);
        source.GetEffectivePower().Should().Be(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task UpToTwoAcceptsEveryCount(int count)
    {
        using var game = new TestGame();
        var source = Source(game, Optional);
        var targets = new[] { Bear(game), Bear(game) };
        (await Activate(game, source, targets.Take(count).Cast<object>().ToArray())).Should().BeTrue();
        await game.ResolveAsync();
        targets.Select(c => c.GetEffectivePower()).Should().Equal(Enumerable.Range(0, 2).Select(i => i < count ? 4 : 2));
    }

    [Theory]
    [InlineData("zero", 4, 2)]
    [InlineData("one", 4, 4)]
    [InlineData("target leaves", 2, 2)]
    [InlineData("source leaves", 2, 4)]
    public async Task JoinedSubjectKeepsItsSourceAndTargetRoles(string change, int sourcePower, int targetPower)
    {
        using var game = new TestGame();
        var source = Source(game, Joined);
        var target = Bear(game);
        (await Activate(game, source, change == "zero" ? [] : [target])).Should().BeTrue();
        if (change == "target leaves") game.Leave(target, ZoneType.Exile);
        if (change == "source leaves") game.Leave(source, ZoneType.Exile);
        await game.ResolveAsync();
        source.GetEffectivePower().Should().Be(sourcePower);
        target.GetEffectivePower().Should().Be(targetPower);
    }

    [Fact]
    public async Task OneTargetPhraseRefusesTheSameObjectTwice()
    {
        using var game = new TestGame();
        var source = Source(game, Fixed);
        var target = Bear(game);
        (await Activate(game, source, target, target)).Should().BeFalse();
        game.Services.Stack.Count.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparateTargetPhrasesUseTheirOwnSlotsAndRelation(bool other)
    {
        using var game = new TestGame();
        var target = Bear(game);
        var source = (Creature)DefinitionBuild.Build(CardDefinition.Creature("Source", "", 2, 2)
            .WithAbility(new ActivatedAbilityDef(Seq.Of<CostDef>(new CostDef.Mana("{0}")),
                Seq.Of(TargetSpec.Creature(), other ? TargetSpec.Creature().DistinctFrom(0) : TargetSpec.Creature()),
                new EffectDef.Sequence(Seq.Of<EffectDef>(
                    new EffectDef.ModifyPt(new Affected.Target(0), new QuantityDef.Fixed(2), new QuantityDef.Fixed(2), DurationDef.UntilEndOfTurn),
                    new EffectDef.ModifyPt(new Affected.Target(1), new QuantityDef.Fixed(3), new QuantityDef.Fixed(3), DurationDef.UntilEndOfTurn))),
                TimingDef.AnyTime)).Build(), game.Alice);
        game.Place(game.Alice, source);
        game.Script(game.Alice).QueueTargets([target]);
        game.Script(game.Alice).QueueTargets([target]);
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateAbility(source.Abilities.OfType<ActivatedAbility>().Single(), [])))
            .Should().Be(!other);
        await game.ResolveAsync();
        target.GetEffectivePower().Should().Be(other ? 2 : 7);
    }

    [Fact]
    public async Task RedirectAndCopyChangeOnlyTheChosenPositionAndRetainOldIdentities()
    {
        using var game = new TestGame();
        var source = Source(game, Fixed);
        var originalFirst = Bear(game);
        var originalSecond = Bear(game);
        var redirected = Bear(game);
        var copied = Bear(game);
        var events = game.Record<TargetsChosenEvent>();

        (await Activate(game, source, originalFirst, originalSecond)).Should().BeTrue();
        var stack = game.Services.Stack;
        var activation = (StackActivation)stack.Top!;
        var context = game.Context(game.Alice);
        var bus = game.Services.EventBus;
        OntoTheStack.TryRedirectActivation(stack, activation, bus, context, 0, 0, originalSecond).Should().BeFalse();
        OntoTheStack.TryRedirectActivation(stack, activation, bus, context, 0, 0, redirected).Should().BeTrue();
        game.Leave(originalSecond, ZoneType.Exile);
        game.Services.Zones.MoveCard(originalSecond, ZoneType.Exile, ZoneType.Battlefield, game.Alice);
        game.Script(game.Alice).QueueTargets([copied]);
        game.Script(game.Alice).QueueTargets([]);
        var decisions = new Majik.Core.Decisions.AgentDecisions(player => game.Script(player));
        var copy = await OntoTheStack.CopyActivationAsync(stack, activation, game.Alice, bus, context, decisions);
        copy.ChosenTargets.Single().Should().Equal(copied, originalSecond);

        await game.ResolveAsync();
        events.Select(e => e.Targets.OfType<Target>().Select(t => t.TargetObject).ToArray())
            .Should().BeEquivalentTo(new object[][] { [originalFirst, originalSecond], [redirected], [copied] },
                options => options.WithStrictOrdering());
        originalFirst.GetEffectivePower().Should().Be(2);
        originalSecond.GetEffectivePower().Should().Be(2);
        redirected.GetEffectivePower().Should().Be(4);
        copied.GetEffectivePower().Should().Be(4);
    }

    [Fact]
    public async Task SpellskiteChangesTheChosenPositionOfAMultiTargetActivation()
    {
        using var game = new TestGame();
        var source = Source(game, Fixed);
        var first = Bear(game);
        var second = Bear(game);
        var skite = (Creature)game.Place(game.Bob, "Spellskite");
        game.AddMana(game.Bob, "U");

        (await Activate(game, source, first, second)).Should().BeTrue();
        var activation = game.Services.Stack.TargetableEntries().Single();
        game.Script(game.Bob).QueueMode(1);
        (await game.ActivateAsync(game.Bob, skite.Abilities.OfType<ActivatedAbility>().Single(), activation))
            .Should().BeTrue();
        await game.ResolveAsync();

        first.GetEffectivePower().Should().Be(4);
        second.GetEffectivePower().Should().Be(2);
        skite.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task BothTargetsTriggerWardAndBecomeTargetedAbilities()
    {
        using var game = new TestGame();
        var source = Source(game, Fixed);
        var first = (Creature)game.Place(game.Bob, "Tolarian Terror");
        var second = (Creature)game.Place(game.Bob, "Tolarian Terror");
        var fired = new List<Creature>();
        foreach (var creature in new[] { first, second })
        {
            game.Services.Triggers.RegisterTriggeredAbility(new TriggeredAbility(creature, game.Bob,
                new EventTriggerCondition<TargetsChosenEvent>((e, _) =>
                    e.Targets.OfType<Target>().Any(t => ReferenceEquals(t.TargetObject, creature))),
                effects: [Fx.Inline("Record target", () => { fired.Add(creature); })]));
        }

        (await Activate(game, source, first, second)).Should().BeTrue();
        game.Services.Triggers.PendingCount.Should().Be(4);
        await game.ResolveAsync();
        fired.Should().BeEquivalentTo([first, second]);
        first.GetEffectivePower().Should().Be(5);
        second.GetEffectivePower().Should().Be(5);
    }
}
