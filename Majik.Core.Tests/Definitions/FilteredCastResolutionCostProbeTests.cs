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
        var paid = spell.PaidObjects.Should().ContainSingle().Which.Objects.Should().ContainSingle().Which.View;
        paid.ManaValue.Should().Be(manaValue);
        paid.Name.Should().Be(faceDown ? "" : "Grizzly Bears");
        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, spell, game.Bob);
        ((Majik.Core.Spells.Spell)game.Services.Stack.Top!).PaidObjects.Should().Equal(spell.PaidObjects);
        await game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Graveyard);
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
}
