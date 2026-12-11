using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Effects;
using Majik.Core.Targeting;
using Majik.Core.Stack;
using Majik.Core.Game;
using Majik.Core.Game.Offering;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Payments;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

public sealed class FilteredObjectCostProbeTests
{
    [Fact]
    public async Task ErebossEmissary_OnlyAcceptsCreatureCardsInHand()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Erebos's Emissary", "{3}{B}", 3, 3)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.Discard(1, ObjectFilter.Is(CardType.Creature))),
                Seq.Of<TargetSpec>(),
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.Of(2)),
                TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var unrelated = game.Place(alice, new Artifact("Mind Stone", "{2}"), ZoneType.Hand);
        game.SetTurn(alice);

        new OfferDryRun(game.Context(alice), game.Services.Effects).WhyNotActivate(AbilityOf(source)).Should().NotBeNull();
        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeFalse();
        unrelated.Zone.Should().Be(ZoneType.Hand);

        var creature = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        new OfferDryRun(game.Context(alice), game.Services.Effects).WhyNotActivate(AbilityOf(source)).Should().BeNull();
        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();
        await game.ResolveAsync();

        creature.Zone.Should().Be(ZoneType.Graveyard);
        unrelated.Zone.Should().Be(ZoneType.Hand);
        source.GetEffectivePower().Should().Be(5);
    }

    [Fact]
    public async Task SlaughterPriestOfMogis_ExcludesTheCopiedSourceOnlyFromTheCreatureBranch()
    {
        using var game = new TestGame(carol: new(), dave: new());
        var alice = game.Alice;
        var bob = game.Bob;
        var definition = CardDefinition.Creature("Slaughter-Priest of Mogis", "{B}{R}", 2, 2)
            .Activated(c => c.Mana("{2}").Sacrifice(
                    (ObjectFilter.Is(CardType.Creature) & ObjectFilter.Other) | ObjectFilter.Is(CardType.Enchantment),
                    "another creature or an enchantment"),
                _ => { }, EffectDef.Grant(new Affected.ThisObject(), "First strike"));
        var original = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var copy = TokenFactory.CreateCopies(original, alice, 1, game.Services.Zones).Single();
        var carolsBear = game.Place(game.Carol, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var dave = game.Players[3];
        var davesBear = game.Place(dave, new Creature("Runeclaw Bear", "{1}{G}", 2, 2));
        game.Services.Effects.Register(ControlEffects.Gain(copy, bob));
        game.SetTurn(bob);
        game.AddMana(bob, "CC");

        (await game.ActivateAsync(bob, AbilityOf(copy))).Should().BeFalse();

        var bobsOmen = game.Place(bob, new Enchantment("Omen of the Sea", "{1}{U}"));
        (await game.ActivateAsync(bob, AbilityOf(copy))).Should().BeTrue();
        await game.ResolveAsync();

        bobsOmen.Zone.Should().Be(ZoneType.Graveyard);
        copy.HasEffectiveKeyword("First strike").Should().BeTrue();
        foreach (var survivor in new[] { original, carolsBear, davesBear })
            survivor.Zone.Should().Be(ZoneType.Battlefield);
        // The enchantment branch does not exclude the source.
        game.Services.Effects.Register(TypeEffects.AddType(copy, CardType.Enchantment));
        game.AddMana(bob, "CC");
        var sacrifices = game.Record<PermanentSacrificedEvent>();
        (await game.ActivateAsync(bob, AbilityOf(copy))).Should().BeTrue();
        sacrifices.Should().ContainSingle().Which.SacrificedCard.Should().BeSameAs(copy);
    }

    [Fact]
    public async Task HedronDetonator_RequiresTwoArtifacts()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var filter = ObjectFilter.Is(CardType.Artifact);
        var definition = CardDefinition.Creature("Hedron Detonator", "{2}{R}", 2, 3)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.TapSelf(), new CostDef.Sacrifice(filter, 2, "two artifacts")),
                Seq.Of<TargetSpec>(),
                new EffectDef.ExileTopForPlay(1),
                TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var first = game.Place(alice, new Artifact("Chromatic Star", "{1}"));
        var nearMiss = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeFalse();
        source.IsTapped.Should().BeFalse();

        var second = game.Place(alice, new Artifact("Chromatic Sphere", "{1}"));
        var batches = game.Record<CardsMovedTogetherEvent>();
        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();

        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
        nearMiss.Zone.Should().Be(ZoneType.Battlefield);
        source.IsTapped.Should().BeTrue();
        batches.Should().ContainSingle().Which.Moves.Moves.Should().HaveCount(2);
    }

    [Fact]
    public void TwoArtifactsRejectDuplicateNominationBeforeMoving()
    {
        using var game = new TestGame();
        var first = game.Place(game.Alice, new Artifact("Mind Stone", "{2}"));
        var second = game.Place(game.Alice, new Artifact("Sol Ring", "{1}"));
        var cost = SacrificeFilteredCost.TwoArtifacts();
        cost.ChoosePermanents([first, first]);

        Action pay = () => cost.Pay(game.Alice);

        pay.Should().Throw<Majik.Core.Domain.Exceptions.InvalidPlayerActionException>();
        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task TwoDiscardedCardsLeaveTogether()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Sphinx of the Chimes", "{4}{U}{U}", 5, 6)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.Discard(2, !ObjectFilter.Is(CardType.Land))),
                Seq.Of<TargetSpec>(), new EffectDef.ExileTopForPlay(1), TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        game.Place(alice, new Artifact("Mind Stone", "{2}"), ZoneType.Hand);
        game.Place(alice, "Forest", ZoneType.Hand);
        game.SetTurn(alice);
        var batches = game.Record<CardsMovedTogetherEvent>();

        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();

        batches.Should().ContainSingle().Which.Moves.Moves.Should().HaveCount(2);
    }

    [Fact]
    public async Task ReplacedDiscardStillPays()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Erebos's Emissary", "{3}{B}", 3, 3)
            .WithAbility(new ActivatedAbilityDef(
                Seq.Of<CostDef>(new CostDef.Discard(1, ObjectFilter.Is(CardType.Creature))),
                Seq.Of<TargetSpec>(),
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.Of(2)),
                TimingDef.AnyTime));
        var source = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        var card = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        game.Services.Zones.Replacements!.Register(new LambdaReplacement<ZoneMoveIntent>(
            (move, _) => ReferenceEquals(move.Card, card) && move.ToZone == ZoneType.Graveyard,
            (move, _) => move with { ToZone = ZoneType.Exile }));
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, AbilityOf(source))).Should().BeTrue();
        await game.ResolveAsync();

        card.Zone.Should().Be(ZoneType.Exile);
        source.GetEffectivePower().Should().Be(5);
    }

    [Fact]
    public async Task FailingLaterCostReversesAFilteredSacrifice()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Creature("Hedron Detonator", "{2}{R}", 2, 3));
        var first = game.Place(alice, new Artifact("Chromatic Star", "{1}"));
        var second = game.Place(alice, new Artifact("Chromatic Sphere", "{1}"));
        var filter = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Artifact), 2, "two artifacts");
        var sacrifice = filter.Bind(new CostContext(source, alice));
        var ability = new ActivatedAbility(source, alice, costs: [sacrifice, new FailingCost()]);
        source.AddAbility(ability);
        game.SetTurn(alice);
        var before = first.Ref;

        (await game.ActivateAsync(alice, ability)).Should().BeFalse();

        first.Zone.Should().Be(ZoneType.Battlefield);
        first.Ref.Should().Be(before);
        second.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Stack.Top.Should().BeNull();
    }

    [Fact]
    public async Task DoomCannonReadsEachSourcesOwnChoice()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var definition = CardDefinition.Creature("Doom Cannon probe", "{6}", 3, 3)
            .Activated(c => c.Sacrifice(ObjectFilter.Is(CardType.Creature) & ObjectFilter.OfChosenCreatureType,
                "a creature of the chosen type"), _ => { },
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(1)));
        var original = game.Place(alice, (Creature)DefinitionBuild.Build(definition, alice));
        new CreatureTypeChoice(original).Choose("Elf");
        var copy = TokenFactory.CreateCopies(original, alice, 1, game.Services.Zones).Single();
        var elf = game.Place(alice, "Elvish Mystic", ZoneType.Battlefield);
        var goblin = game.Place(alice, "Goblin Guide", ZoneType.Battlefield);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, AbilityOf(copy))).Should().BeFalse();

        new CreatureTypeChoice(copy).Choose("Goblin");
        (await game.ActivateAsync(alice, AbilityOf(copy))).Should().BeTrue();
        goblin.Zone.Should().Be(ZoneType.Graveyard);
        elf.Zone.Should().Be(ZoneType.Battlefield);
        await game.ResolveAsync();
        (await game.ActivateAsync(alice, AbilityOf(original))).Should().BeTrue();
        elf.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task PaidViewSurvivesSubsequentMovesAndAnAbilityCopy()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Artifact("Witch's Oven", "{1}"));
        var creature = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var reference = creature.Ref;
        game.Services.Effects.Register(PtEffects.PumpUntilEndOfTurn(creature, 3, 3));
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "a creature")
            .Bind(new CostContext(source, alice));
        var reads = new List<PaidObject>();
        var ability = new ActivatedAbility(source, alice, costs: [cost],
            effects: [Effect.WithContext("read the sacrificed creature", ctx => reads.Add(ctx.PaidObjects.Single().Objects.Single()))]);
        source.AddAbility(ability);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();
        game.Services.Zones.MoveCard(creature, ZoneType.Graveyard, ZoneType.Hand);
        game.Services.Zones.MoveCard(creature, ZoneType.Hand, ZoneType.Battlefield, alice);
        OntoTheStack.CopyActivation(game.Services.Stack, (StackActivation)game.Services.Stack.Top!, alice, game.Services.EventBus);
        await game.ResolveAsync();

        reads.Should().HaveCount(2).And.OnlyContain(paid => paid.Object == reference && paid.View.Power == 5);
        creature.GetEffectivePower().Should().Be(2);
    }

    [Fact]
    public async Task SeparateSlotsAndDifferentNamesOfferOnlyChoicesThatCanFinishTheGroup()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Artifact("Transmutation Font", "{5}"));
        var artifact = game.Place(alice, new Artifact("Walking Ballista", "{X}{X}"));
        var artifactCreature = game.Place(alice, new Creature("Walking Ballista", "{X}{X}", 1, 1));
        var viable = game.Place(alice, new Artifact("Mind Stone", "{2}"));
        game.Services.Effects.Register(TypeEffects.AddType(artifactCreature, CardType.Artifact));
        var group = new ObjectCostGroup([ObjectFilter.Is(CardType.Artifact), ObjectFilter.Is(CardType.Creature)],
            CostNames.Different);
        var cost = new CostDef.Sacrifice(ObjectFilter.Other, 2, "an artifact and a creature with different names", group)
            .Bind(new CostContext(source, alice));
        var ability = new ActivatedAbility(source, alice, costs: [cost]);
        source.AddAbility(ability);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();

        viable.Zone.Should().Be(ZoneType.Graveyard);
        artifactCreature.Zone.Should().Be(ZoneType.Graveyard);
        artifact.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task CombinedPowerGatesTheOfferAndTheBotsChoices()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var source = game.Place(alice, new Artifact("Power payment probe", "{1}"));
        var tooSmall = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var first = game.Place(alice, new Creature("Craw Wurm", "{4}{G}{G}", 6, 4));
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 2, "two creatures with total power 12",
            new ObjectCostGroup(MinimumTotalPower: 12)).Bind(new CostContext(source, alice));
        var ability = new ActivatedAbility(source, alice, costs: [cost]);
        source.AddAbility(ability);
        game.SetTurn(alice);
        var offer = new OfferDryRun(game.Context(alice), game.Services.Effects);
        offer.WhyNotActivate(ability).Should().NotBeNull();

        var second = game.Place(alice, new Creature("Colossal Dreadmaw", "{4}{G}{G}", 6, 6));
        offer.WhyNotActivate(ability).Should().BeNull();
        game.SetAgent(alice, new HeuristicBotAgent());

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();
        tooSmall.Zone.Should().Be(ZoneType.Battlefield);
        first.Zone.Should().Be(ZoneType.Graveyard);
        second.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public void SuspectedIsRefusedEvenInAnAlternativeBranch()
    {
        using var game = new TestGame();
        var source = new Creature("Rune-Brand Juggler", "{B}{R}", 2, 2);
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Artifact) | ObjectFilter.Suspected, 1,
            "an artifact or a suspected creature");
        var bind = () => cost.Bind(new CostContext(source, game.Alice));

        bind.Should().Throw<NotSupportedException>().WithMessage("*suspected*#5560*");
    }

    [Fact]
    public async Task CastingCannotDiscardTheSpellBeingCast()
    {
        using var game = new TestGame();
        var alice = game.Alice;
        var spell = game.Place(alice, "Memnite", ZoneType.Hand);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [DiscardFilteredCost.CreatureCard()] };
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        game.SetTurn(alice);
        var cast = () => flow.CastAsync(alice, spell, definition, game.Script(alice), game.Context(alice));

        await cast.Should().ThrowAsync<InvalidOperationException>();
        spell.Zone.Should().Be(ZoneType.Hand);
        var card = game.Place(alice, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);

        var onStack = await cast();
        onStack.PaidObjects.Should().ContainSingle().Which.Objects.Should()
            .ContainSingle().Which.View.Name.Should().Be("Grizzly Bears");
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task PaymentOnResolutionUsesThePayersHand()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        var source = game.Place(alice, new Enchantment("Painful Quandary", "{3}{B}{B}"));
        var alicesCreature = game.Place(alice, new Creature("Llanowar Elves", "{G}", 1, 1), ZoneType.Hand);
        var bobsCreature = game.Place(bob, new Creature("Grizzly Bears", "{1}{G}", 2, 2), ZoneType.Hand);
        var bobsLand = game.Place(bob, "Forest", ZoneType.Hand);
        PaymentReceipt? receipt = null;
        var ability = new ActivatedAbility(source, alice, effects: [new Effect("discard unless", async ctx =>
        {
            receipt = await ResolutionPayment.PayWithReceiptAsync(
                PaymentOffer.LoseLifeUnless(bob, ManaCost.Zero, 5, source, [DiscardFilteredCost.CreatureCard()]), ctx);
        })]);
        source.AddAbility(ability);
        game.Script(bob).QueueYesNo(true);
        game.SetTurn(alice);

        (await game.ActivateAsync(alice, ability)).Should().BeTrue();
        await game.ResolveAsync();

        receipt!.PaidObjects.Should().ContainSingle().Which.Objects.Should()
            .ContainSingle().Which.View.Name.Should().Be("Grizzly Bears");
        alicesCreature.Zone.Should().Be(ZoneType.Hand);
        bobsLand.Zone.Should().Be(ZoneType.Hand);
        bobsCreature.Zone.Should().Be(ZoneType.Graveyard);
    }

    private sealed class FailingCost : ICost
    {
        public string Description => "pay a later cost";
        public bool CanPay(Player player) => true;
        public void Pay(Player player) => throw new InvalidOperationException("Payment refused.");
    }

    private static ActivatedAbility AbilityOf(Permanent source) => source.Abilities.OfType<ActivatedAbility>().Single();
}
