using Majik.Core.CardData;
using Majik.Core.Random;
using Majik.Core.Simulation;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.Factories;
using Majik.Core.Costs;
using Majik.Core.Definitions;
using Majik.Core.Events;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.Game;
using Majik.Core.Game.Casting;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Payments;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

public sealed class FilteredCastResolutionCostProbeTests
{
    [Fact]
    public async Task ThreeSacrificesCanIncludeTheCreatureThatReducedTheLockedInCost()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var reducer = game.Place(payer, "Goblin Electromancer");
        var bears = game.Place(payer, "Grizzly Bears");
        var elf = game.Place(payer, "Llanowar Elves");
        var spell = game.Place(payer, new Majik.Core.Cards.Instant("Cost probe", "{1}"), ZoneType.Hand);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [
            new SacrificeACreatureAdditionalCost(), new SacrificeACreatureAdditionalCost(), new SacrificeACreatureAdditionalCost()] };
        game.SetTurn(payer);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        Majik.Core.Payments.TotalCost.ForCast(spell, payer, game.Context(payer).AllPlayers, additional: definition.AdditionalCosts).Mana.IsZero.Should().BeTrue();
        var agent = game.Script(payer);
        agent.QueueChoice(options => [options.Single(o => ReferenceEquals(o, reducer))]);
        agent.QueueChoice(options => [options.Single(o => ReferenceEquals(o, bears))]);
        var stack = await flow.CastAsync(payer, spell, definition, agent, game.Context(payer),
            payment: CastPayment.InFlow(Majik.Core.Payments.PaymentContext.For(payer)));
        stack.PaidObjects.Should().HaveCount(3);
        stack.PaidObjects.SelectMany(p => p.Objects).Select(p => p.Object).Distinct().Should().HaveCount(3);
        reducer.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Graveyard);
        elf.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task VariableDiscardCannotNominateTheCardAlreadyNeededForAnotherPart()
    {
        using var game = new TestGame(carol: new());
        var payer = game.Carol;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var creature = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var land = game.Place(payer, "Forest", ZoneType.Hand);
        var definition = SpellDefinition.Of() with {
            AdditionalCosts = [DiscardFilteredCost.CreatureCard(), new DiscardXCardsAdditionalCost()]
        };
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        game.SetTurn(payer);
        var discards = game.Record<DiscardedEvent>();
        var sawVariable = false;
        game.Script(payer).QueueChoice(options => {
            sawVariable = true;
            options.Should().NotContain(creature, "the filtered discard must use the only creature");
            return [land];
        });
        await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer));
        sawVariable.Should().BeTrue();
        discards.Should().HaveCount(2).And.OnlyContain(e => ReferenceEquals(e.Source, spell));
        creature.Zone.Should().Be(ZoneType.Graveyard);
        land.Zone.Should().Be(ZoneType.Graveyard);
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CastRefusesWhenTheNextManaSourceLeaves(bool mustDiscard, bool returns)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, new Instant("Payment probe", "{R}{G}"), ZoneType.Hand);
        var first = game.Place(payer, new Land("Red well"));
        var second = game.Place(payer, new Land("Green well"));
        if (mustDiscard)
        {
            second.AddAbility(new ManaAbility(second, payer, ManaCost.Parse("{G}"),
                ManaRead.Cost(() => !second.IsTapped), ManaAbilityCosts.Pays(new DiscardACardCost())));
            game.Place(payer, "Island", ZoneType.Hand);
        }
        else second.AddAbility(new ManaAbility(second, payer, ManaCost.Parse("{G}")));

        var firstResolved = false;
        first.AddAbility(new ManaAbility(first, payer, ManaCost.Parse("{R}"), () => !first.IsTapped,
            _ =>
            {
                firstResolved = true;
                game.Services.Zones.Sacrifice(second, payer, new(first, IsCost: true));
                if (returns)
                    Fx.ReturnFromGraveyardToBattlefield(second, payer, game.Services.Zones);
            }) { CostSacrificesOrDiscards = true });
        var bears = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        game.SetTurn(payer);
        game.Script(payer).QueueManaFrom(first, second);

        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [DiscardFilteredCost.CreatureCard()] };
        var cast = () => flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer),
            payment: CastPayment.InFlow(PaymentContext.For(payer)));
        await cast.Should().ThrowAsync<InvalidOperationException>().WithMessage("*mana payment failed*");
        spell.Zone.Should().Be(ZoneType.Hand);
        firstResolved.Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task SharedCreatureDiscardHasTwoCastingReceipts()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var shared = DiscardFilteredCost.CreatureCard();
        var definition = SpellDefinition.Of() with { AdditionalCosts = [shared, shared] };
        var bears = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var elf = game.Place(payer, "Llanowar Elves", ZoneType.Hand);
        var discards = game.Record<DiscardedEvent>();
        game.SetTurn(payer);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var onStack = await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer));
        onStack.PaidObjects.Select(part => part.PartIndex).Should().Equal(0, 1);
        onStack.PaidObjects.SelectMany(part => part.Objects).Select(obj => obj.View.Name)
            .Should().BeEquivalentTo(new[] { bears.Name, elf.Name });
        discards.Should().HaveCount(2).And.OnlyContain(e => ReferenceEquals(e.Source, spell));
    }

    [Fact]
    public async Task ManaAbilityDiscardsTwoAndLeavesTheSpellsNamedCard()
    {
        using var game = new TestGame(carol: new());
        var payer = game.Carol;
        var source = game.Place(payer, new Artifact("Mana outlet", "{1}"));
        var manaCost = new DiscardFilteredCost(ObjectFilter.Is(CardType.Creature), 2);
        source.AddAbility(new ManaAbility(source, payer, ManaCost.Parse("{G}"), () => manaCost.CanPay(payer),
            ManaAbilityCosts.Pays(manaCost)));
        var spell = game.Place(payer, new Instant("Payment probe", "{G}"), ZoneType.Hand);
        var wurm = game.Place(payer, "Craw Wurm", ZoneType.Hand);
        game.Place(payer, "Llanowar Elves", ZoneType.Hand);
        game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [new DiscardFilteredCost(ObjectFilter.Named("Craw Wurm"))] };
        var discards = game.Record<DiscardedEvent>();
        game.SetTurn(payer);
        game.Script(payer).QueueManaFrom(source);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var stack = await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer),
            payment: CastPayment.InFlow(PaymentContext.For(payer)));
        discards.Should().HaveCount(3).And.OnlyContain(e => ReferenceEquals(e.Source, ReferenceEquals(e.Card, wurm) ? spell : source));
        stack.PaidObjects.Should().ContainSingle().Which.Objects.Should().ContainSingle().Which.View.Name.Should().Be(wurm.Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task DiscardXPaysTheAnnouncedNumberAfterReservingTheCreature(int x)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var bears = game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        game.Place(payer, "Forest", ZoneType.Hand);
        var variable = new DiscardXCardsAdditionalCost();
        var definition = SpellDefinition.Of() with { HasVariableX = true, XInManaCost = false,
            AdditionalCosts = [variable, DiscardFilteredCost.CreatureCard()] };
        game.SetTurn(payer);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var onStack = await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer), preChosenX: x);
        onStack.ChosenX.Should().Be(x);
        variable.Discarded.Should().HaveCount(x);
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ReturningAPermanentLeavesTheOnlyArtifactForSacrifice()
    {
        using var game = new TestGame(carol: new());
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var artifact = game.Place(game.Carol, new Artifact("Required artifact", "{1}"));
        using (game.Game.EnterScope()) artifact.ChangeController(payer);
        var forest = game.Place(payer, "Forest");
        var bounce = new ReturnAPermanentAdditionalCost();
        var definition = SpellDefinition.Of() with { AdditionalCosts = [bounce,
            new SacrificeFilteredCost(ObjectFilter.Is(CardType.Artifact), 1, "sacrifice an artifact")] };
        game.SetTurn(payer);
        var sacrifices = game.Record<PermanentSacrificedEvent>();
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer));
        bounce.Returned.Should().BeSameAs(forest);
        artifact.Zone.Should().Be(ZoneType.Graveyard);
        game.Carol.Zones.Graveyard.GetCards().Should().Contain(artifact);
        sacrifices.Should().ContainSingle().Which.Cause.Should().Be(new SacrificeCause(spell, IsCost: true));
    }

    [Fact]
    public async Task CastingCannotTapTheOnlyManaCreatureTwice()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var elf = game.Place(payer, "Llanowar Elves");
        game.Place(payer, "Grizzly Bears", ZoneType.Hand);
        var spell = game.Place(payer, new Instant("Payment probe", "{G}"), ZoneType.Hand);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [DiscardFilteredCost.CreatureCard(),
            new TapUntappedPermanentsAdditionalCost(1, "a creature", p => p.IsEffectivelyCreature())] };
        game.SetTurn(payer, turn: 2);
        var total = TotalCost.ForCast(spell, payer, game.Context(payer).AllPlayers, additional: definition.AdditionalCosts);
        var context = PaymentContext.For(payer);
        Payment.IsPayable(total, context).Should().BeFalse();
        var forest = game.Place(payer, "Forest");
        Payment.Offers(total, context).Select(o => o.Source).Should().Equal(forest);
        game.Script(payer).QueueManaFrom(forest);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer),
            payment: CastPayment.InFlow(context));
        ((Permanent)elf).IsTapped.Should().BeTrue();
        ((Permanent)forest).IsTapped.Should().BeTrue();
    }

    [Fact]
    public async Task BargainUsesThePermanentItsCasterChooses()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var first = game.Place(payer, new Artifact("First artifact", "{1}"));
        var second = game.Place(payer, new Artifact("Second artifact", "{1}"));
        var bargain = new BargainAdditionalCost(spell);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [bargain] };
        game.SetTurn(payer);
        game.Script(payer).QueueChoice(options =>
        {
            options.Should().BeEquivalentTo(new object[] { first, second });
            return [second];
        });
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var onStack = await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer));

        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(ZoneType.Graveyard);
        bargain.Sacrificed.Should().BeSameAs(second);
        onStack.PaidObjects.Should().ContainSingle().Which.Objects.Should().ContainSingle()
            .Which.View.Name.Should().Be(second.Name);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 2)]
    public async Task NeoformAndItsCopyReadTheSacrificeAsItLeft(bool faceDown, int manaValue)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var bears = game.Place(payer, new Creature("Grizzly Bears", "{1}{G}", 2, 2));
        var other = game.Place(payer, new Creature("Craw Wurm", "{4}{G}{G}", 6, 4));
        if (faceDown) bears.MarkFaceDown();
        var low = game.Place(payer, new Creature("Llanowar Elves", "{G}", 1, 1), ZoneType.Library);
        var high = game.Place(payer, new Creature("Hill Giant", "{2}{R}", 3, 3), ZoneType.Library);
        var another = game.Place(game.Bob, new Creature("Second hit", faceDown ? "{G}" : "{2}{G}", 2, 2), ZoneType.Library);
        var card = game.Place(payer, "Neoform", ZoneType.Hand);
        var cast = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var agent = game.Script(payer);
        agent.QueueChoice(options => [options.Single(p => ReferenceEquals(p, bears))]);
        var hit = faceDown ? low : high;
        agent.QueueChoice(options => [options.Single(p => ReferenceEquals(p, hit))]);
        game.Script(game.Bob).QueueChoice(options => [options.Single(p => ReferenceEquals(p, another))]);
        game.SetTurn(payer);

        var spell = await cast.CastAsync(payer, card, NeoformFactory.BuildSpellDefinition(payer, game.Services.Zones),
            agent, game.Context(payer));
        var fork = SandboxGame.From(game.Players, new GameRandom(1), _ => new ScriptedAgent(), game.Services.Stack,
            cardRepo: EmbeddedCardRepository.Shared);
        ((Majik.Core.Spells.Spell)fork.State.Stack!.Top!).PaidObjects.Should().Equal(spell.PaidObjects);
        var paid = spell.PaidObjects.Should().ContainSingle().Which.Objects.Should().ContainSingle().Which.View;
        paid.ManaValue.Should().Be(manaValue);
        paid.Name.Should().Be(faceDown ? "" : "Grizzly Bears");
        var beforeReturn = bears.Ref;
        await game.Services.Zones.MoveCardAsync(bears, ZoneType.Graveyard, ZoneType.Battlefield,
            ResolutionContext.For(payer, null, null, chosenTargets: null), payer);
        bears.Ref.Should().NotBe(beforeReturn);
        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, spell, game.Bob);
        ((Majik.Core.Spells.Spell)game.Services.Stack.Top!).PaidObjects.Should().Equal(spell.PaidObjects);
        await game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Battlefield);
        other.Zone.Should().Be(ZoneType.Battlefield);
        hit.Zone.Should().Be(ZoneType.Battlefield);
        another.Zone.Should().Be(ZoneType.Battlefield);
        another.Controller.Should().Be(game.Bob);
        (faceDown ? high : low).Zone.Should().Be(ZoneType.Library);
    }

    [Fact]
    public async Task EldritchEvolutionCopyUsesTheReceiptWithoutExilingTheOriginal()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var sacrificed = game.Place(payer, new Creature("Craw Wurm", "{4}{G}{G}", 6, 4));
        sacrificed.MarkFaceDown();
        var card = game.Place(payer, "Eldritch Evolution", ZoneType.Hand);
        var originalHit = game.Place(payer, "Llanowar Elves", ZoneType.Library);
        var hit = game.Place(game.Bob, "Grizzly Bears", ZoneType.Library);
        var tooExpensive = game.Place(game.Bob, "Hill Giant", ZoneType.Library);
        game.SetTurn(payer);
        game.Script(payer).QueueChoice(options => [options.Single(p => ReferenceEquals(p, originalHit))]);
        game.Script(game.Bob).QueueChoice(options =>
        {
            options.Should().BeEquivalentTo(new object[] { hit });
            return [hit];
        });

        var cast = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var spell = await cast.CastAsync(payer, card, EldritchEvolutionFactory.BuildSpellDefinition(payer, card, game.Services.Zones),
            game.Script(payer), game.Context(payer));
        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, spell, game.Bob);
        await game.Services.Resolver.ResolveTopAsync(game.Services.Stack, game.Script, game.Context(game.Bob));

        game.Services.Stack.Top.Should().BeSameAs(spell);
        card.Zone.Should().Be(ZoneType.Stack);
        hit.Zone.Should().Be(ZoneType.Battlefield);
        tooExpensive.Zone.Should().Be(ZoneType.Library);
        await game.ResolveAsync();
        card.Zone.Should().Be(ZoneType.Exile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisturbingMirthLetsItsControllerDeclineOrSelectTheSecondPermanent(bool pay)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var first = game.Place(payer, new Creature("First", "{G}", 1, 1));
        var second = game.Place(payer, new Creature("Second", "{4}{G}", 4, 4));
        game.Place(payer, "Forest", ZoneType.Library);
        game.Place(payer, "Forest", ZoneType.Library);
        game.SetTurn(payer);
        game.Script(payer).QueueYesNo(pay);
        if (pay) game.Script(payer).QueueChoice(options => [options.Single(p => ReferenceEquals(p, second))]);

        await game.EnterAsync(payer, "Disturbing Mirth");
        await game.ResolveAsync();

        first.Zone.Should().Be(ZoneType.Battlefield);
        second.Zone.Should().Be(pay ? ZoneType.Graveyard : ZoneType.Battlefield);
        payer.Zones.Hand.GetCards().Should().HaveCount(pay ? 2 : 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BristlebudFarmerLetsItsControllerDeclineOrSelectTheSecondFood(bool pay)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var farmer = game.Place(payer, "Bristlebud Farmer");
        var first = TokenFactory.CreateFood(payer, game.Services.Zones);
        var second = TokenFactory.CreateFood(payer, game.Services.Zones);
        foreach (var n in Enumerable.Range(1, 3))
            game.Place(payer, new Instant($"Spell {n}", "{G}"), ZoneType.Library);
        game.SetTurn(payer);
        game.Script(payer).QueueYesNo(pay);
        if (pay) game.Script(payer).QueueChoice(options => [options.Single(p => ReferenceEquals(p, second))]);
        var sacrifices = game.Record<PermanentSacrificedEvent>();

        game.Services.EventBus.Publish(new CreatureAttacksEvent((Permanent)farmer, game.Bob));
        await game.ResolveAsync();

        first.Zone.Should().Be(ZoneType.Battlefield);
        sacrifices.Select(e => e.SacrificedCard).Should().Equal(pay ? [second] : Array.Empty<ICard>());
        payer.Zones.Library.GetCards().Should().HaveCount(pay ? 0 : 3);
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(2, 3)]
    [InlineData(3, null)]
    public async Task DreadnoughtPowerCanBePaidWithOneTwoOrThreeCreatures(int count, int? maximum)
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var source = new Creature("Phyrexian Dreadnought", "{1}", 12, 12);
        var cost = new CostDef.Sacrifice(ObjectFilter.Is(CardType.Creature), 1, "creatures with total power 12 or greater",
            new ObjectCostGroup(MinimumTotalPower: 12, Range: new(maximum))).Bind(new CostContext(source, payer));
        source.AddAbility(new TriggeredAbility(source, payer, Triggers.OnEnterBattlefieldSelf(source),
            effects: [new Effect("Sacrifice Phyrexian Dreadnought unless you sacrifice creatures with total power 12 or greater",
                async ctx =>
                {
                    var offer = PaymentOffer.SacrificeUnless(payer, ManaCost.Zero, source, otherCosts: [cost]);
                    if (!await ResolutionPayment.TryPayAsync(offer, ctx)) Fx.Sacrifice(source);
                })]));
        var eligible = new[] { 12, 6, 6, 4, 4, 4 }
            .Select((power, idx) => game.Place(payer, new Creature($"Creature {idx}", "", power, 4))).ToArray();
        var choices = count switch { 1 => eligible[..1], 2 => eligible[1..3], _ => eligible[3..6] };
        game.SetTurn(payer);
        game.Script(payer).QueueYesNo(true);
        foreach (var choice in choices)
            game.Script(payer).QueueChoice(options => [options.Single(p => ReferenceEquals(p, choice))]);
        game.Script(payer).QueueChoice(_ => []);

        await game.EnterAsync(payer, source);
        await game.ResolveAsync();

        source.Zone.Should().Be(ZoneType.Battlefield);
        eligible.Where(p => p.Zone == ZoneType.Graveyard).Should().Equal(choices);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolutionChoosesFromTheHandLeftByTheManaAbility(bool emptyHand)
    {
        using var game = new TestGame(carol: new());
        var payer = game.Carol;
        var source = game.Place(game.Alice, new Artifact("Payment offer", "{1}"));
        var well = game.Place(payer, new Land("Red well"));
        var first = game.Place(payer, "Forest", ZoneType.Hand);
        var second = game.Place(payer, "Mountain", ZoneType.Hand);
        well.AddAbility(new ManaAbility(well, payer, ManaCost.Parse("{R}"), () => true, p =>
        {
            Fx.DiscardCard(p, first, wasCost: true, source: well);
            if (emptyHand) Fx.DiscardCard(p, second, wasCost: true, source: well);
        }) { CostSacrificesOrDiscards = true });
        PaymentReceipt? receipt = null;
        var ability = new ActivatedAbility(source, game.Alice, effects: [new Effect("offer payment", async ctx =>
        {
            receipt = await ResolutionPayment.PayWithReceiptAsync(PaymentOffer.LoseLifeUnless(
                payer, ManaCost.Parse("{R}"), 5, source, [DiscardFilteredCost.LandCard()]), ctx);
        })]);
        source.AddAbility(ability);
        game.SetTurn(game.Alice);
        var discards = game.Record<DiscardedEvent>();
        game.Script(payer).QueueYesNo(true);
        game.Script(payer).QueueManaFrom(well);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeTrue();
        await game.ResolveAsync();
        receipt!.Paid.Should().Be(!emptyHand);
        discards.Should().HaveCount(2);
        discards.Should().OnlyContain(e => ReferenceEquals(e.Source, emptyHand || ReferenceEquals(e.Card, first) ? well : source));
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

    [Fact]
    public async Task AnUnpayableChoiceCannotDefaultToManaOutsideTheLockedTotal()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var bears = game.Place(payer, "Grizzly Bears");
        var either = new SacrificeCreatureOrPayManaAdditionalCost(ManaCost.Parse("{3}"));
        var definition = SpellDefinition.Of() with { AdditionalCosts = [
            new SacrificeACreatureAdditionalCost(), either] };
        game.SetTurn(payer);
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        var cast = () => flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer),
            payment: CastPayment.InFlow(PaymentContext.For(payer)));

        string? Refusal() => CastPipeline.DryRun(new CastProposal
            { Card = spell, Caster = payer, Definition = definition },
            new CastDryContext(game.Context(payer), new ManaAvailability(PaymentContext.For(payer)), null));
        Refusal().Should().NotBeNull();
        await cast.Should().ThrowAsync<InvalidOperationException>();
        spell.Zone.Should().Be(ZoneType.Hand);
        bears.Zone.Should().Be(ZoneType.Battlefield);
        either.PaidMana.Should().BeFalse();

        game.AddMana(payer, "CCC");
        Refusal().Should().BeNull();
        either.ChosenOption.Should().BeNull();
        await cast();
        either.PaidMana.Should().BeTrue();
        payer.ManaPool.Total.Should().Be(0);
        bears.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task EarlierOptionLeavesTheOnlyCreatureForTheLaterChoice()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var land = game.Place(payer, "Forest", ZoneType.Hand);
        var bears = game.Place(payer, "Grizzly Bears");
        var first = new SacrificeCreatureOrDiscardCardAdditionalCost();
        var second = new SacrificeCreatureOrPayManaAdditionalCost(ManaCost.Parse("{3}"));
        var definition = SpellDefinition.Of() with { AdditionalCosts = [first, second] };
        game.SetTurn(payer);
        var discards = game.Record<DiscardedEvent>();
        var sacrifices = game.Record<PermanentSacrificedEvent>();
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer),
            payment: CastPayment.InFlow(PaymentContext.For(payer)));

        first.Discarded.Should().BeSameAs(land);
        second.Sacrificed.Should().BeSameAs(bears);
        discards.Should().ContainSingle().Which.Source.Should().BeSameAs(spell);
        sacrifices.Should().ContainSingle().Which.Cause.Should().Be(new SacrificeCause(spell, IsCost: true));
    }

    [Fact]
    public async Task AGroupedSacrificeHasTheSpellAsCauseFromTheOfferThroughPayment()
    {
        using var game = new TestGame();
        var payer = game.Alice;
        var spell = game.Place(payer, "Memnite", ZoneType.Hand);
        var bears = game.Place(payer, "Grizzly Bears");
        var sacrifice = new SacrificeFilteredCost(ObjectFilter.Is(CardType.Creature), 1, "sacrifice a creature");
        var choice = new OneOfAdditionalCost([sacrifice, new DiscardACardAdditionalCost()], null);
        var definition = SpellDefinition.Of() with { AdditionalCosts = [choice] };
        var sacrifices = game.Record<PermanentSacrificedEvent>();
        game.SetTurn(payer);
        SpellSupport.CannotBeCast(spell, payer, (_, _) => definition).Should().BeFalse();
        sacrifice.Selection.PaymentBy(payer).Cause.Should().Be(new SacrificeCause(spell, IsCost: true));
        var flow = new SpellCastFlow(game.Services.Stack, game.Services.Zones, game.Services.EventBus);
        await flow.CastAsync(payer, spell, definition, game.Script(payer), game.Context(payer));
        bears.Zone.Should().Be(ZoneType.Graveyard);
        sacrifices.Should().ContainSingle().Which.Cause.Should().Be(new SacrificeCause(spell, IsCost: true));
    }
}
