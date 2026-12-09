using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.CardData;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.TestSupport;
using Majik.Core.Zones;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #5274 batch 1 — the shared binders and keyword helpers build an ability for
/// the player the card was built for (its owner), but "you" in the effects is
/// the controller of the ability as it resolves (CR 109.5, 603.3a; for a
/// leaves-the-battlefield trigger, the controller it had as it left, CR 603.10a).
/// Each test builds for Alice and resolves for Bob, who has taken the card.
/// The class is every ability (<c>GrantedAbilityPlayerCaptureGuardTests</c>); a
/// real game with a steal is <c>StolenCaptainLanneryStormInAGameTests</c>.
/// </summary>
public sealed class BindersActForTheResolvingControllerTests : IDisposable
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private ResolutionContext AsBob() => new(_bob, null, null, Array.Empty<IReadOnlyList<object>>());

    private static async Task Run(IAbility ability, ResolutionContext ctx)
    {
        foreach (var effect in ability switch
        {
            TriggeredAbility t => t.Effects,
            ActivatedAbility a => a.Effects,
            _ => throw new ArgumentException("not an ability"),
        })
        {
            await effect.ExecuteAsync(ctx);
        }
    }

    private void StockLibrary(Player player, int cards)
    {
        for (var i = 0; i < cards; i++)
        {
            _game.Place(player, "Mountain", ZoneType.Library);
        }
    }

    /// <summary>Bob controls Alice's creature when it dies: the dies trigger
    /// built for Alice is Bob's, and so is its life.</summary>
    [Fact]
    public void ADiesTrigger_OfAStolenCreature_GainsLifeForTheThief()
    {
        var stack = _game.Services.Stack;
        var triggers = _game.Services.Triggers;
        var creature = new Creature("Sad Bear", "1G", 2, 2) { Owner = _alice };
        _game.Place(_bob, creature);
        var entity = new CardEntity { Name = "Sad Bear", OracleText = "When ~ dies, you gain 2 life." };
        foreach (var ability in OracleTriggeredAbilityBinder.Bind(creature, entity, controller: _alice))
            creature.AddAbility(ability);
        triggers.BindCard(creature);

        _game.Services.EventBus.Publish(new CardMovedEvent(creature, ZoneType.Battlefield, ZoneType.Graveyard));
        triggers.PutPendingTriggersOnStack(_bob);
        stack.Pop()!.Resolve();

        _bob.LifeTotal.Should().Be(22);
        _alice.LifeTotal.Should().Be(20);
    }

    /// <summary>The effects of a "gain life", "draw", "Treasure" line read "you"
    /// from the resolution, whichever line of the card they are in.</summary>
    [Fact]
    public async Task AnAttackTrigger_BuiltForAlice_ResolvesForBob()
    {
        StockLibrary(_alice, 3);
        StockLibrary(_bob, 3);
        var creature = new Creature("Raider", "1R", 2, 2) { Owner = _alice };
        _game.Place(_bob, creature);
        var entity = new CardEntity
        {
            Name = "Raider",
            OracleText = "Whenever ~ attacks, you gain 1 life and draw a card and create a Treasure token.",
        };

        var ability = OracleTriggeredAbilityBinder.Bind(creature, entity, controller: _alice).Single();
        await Run(ability, AsBob());

        _bob.LifeTotal.Should().Be(21);
        _alice.LifeTotal.Should().Be(20);
        _bob.Zones.Hand.Count.Should().Be(1);
        _alice.Zones.Hand.Count.Should().Be(0);
        _bob.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Treasure");
        _alice.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    /// <summary>A Blitz creature that dies draws for the controller it had as it
    /// died (CR 603.10a); it has no controller once it is in the graveyard.</summary>
    [Fact]
    public async Task ABlitzDiesTrigger_DrawsForTheControllerOfTheResolvingTrigger()
    {
        StockLibrary(_alice, 2);
        StockLibrary(_bob, 2);
        var creature = new Creature("Blitzer", "1R", 2, 2) { Owner = _alice };
        _game.Place(_alice, creature, ZoneType.Graveyard);
        var trigger = BlitzFactory.BuildDiesTrigger(creature);

        await Run(trigger, AsBob());

        _bob.Zones.Hand.Count.Should().Be(1);
        _alice.Zones.Hand.Count.Should().Be(0);
    }

    /// <summary>An activated ability a card is given (the imprint family) is
    /// built for the controller the bearer has then; "you" is the controller
    /// of the activation (CR 109.5).</summary>
    [Theory]
    [InlineData("{T}: Draw a card.")]
    [InlineData("{T}: You gain 3 life.")]
    [InlineData("{T}: Scry 1.")]
    public async Task AGivenActivatedAbility_BuiltForAlice_ActsForTheActivator(string line)
    {
        StockLibrary(_alice, 3);
        StockLibrary(_bob, 3);
        var bearer = new Creature("Bearer", "2", 1, 1) { Owner = _alice };
        _game.Place(_bob, bearer);

        var ability = OracleActivatedAbilityBinder.RebuildActivatedAbilities(line, bearer, _alice).Single();
        var top = _bob.Zones.Library.GetCards().First();
        await Run(ability, AsBob());

        if (line.Contains("Draw", StringComparison.Ordinal))
        {
            _bob.Zones.Hand.Count.Should().Be(1);
            _alice.Zones.Hand.Count.Should().Be(0);
        }
        else if (line.Contains("gain", StringComparison.OrdinalIgnoreCase))
        {
            _bob.LifeTotal.Should().Be(23);
            _alice.LifeTotal.Should().Be(20);
        }
        else
        {
            // Scry with no agent sends the card it looked at to the bottom of Bob's library.
            _bob.Zones.Library.GetCards().Last().Should().BeSameAs(top);
            _alice.Zones.Library.Count.Should().Be(3);
        }
    }

    /// <summary>The land's sacrifice-and-draw ability, built for Alice.</summary>
    [Fact]
    public async Task AHorizonLandsDraw_BuiltForAlice_DrawsForTheActivator()
    {
        StockLibrary(_alice, 2);
        StockLibrary(_bob, 2);
        var land = new Land("Horizon Land", null) { Owner = _alice };
        _game.Place(_bob, land);

        HorizonLandBinder.AttachSacDraw(land, _alice);
        var ability = land.Abilities.OfType<ActivatedAbility>().Single();
        await Run(ability, AsBob());

        _bob.Zones.Hand.Count.Should().Be(1);
        _alice.Zones.Hand.Count.Should().Be(0);
    }

    /// <summary>The cycling draw reads the controller of the activation.</summary>
    [Fact]
    public async Task ACyclingDraw_BuiltForAlice_DrawsForTheActivator()
    {
        StockLibrary(_alice, 2);
        StockLibrary(_bob, 2);
        var card = new Creature("Cycler", "1", 1, 1) { Owner = _alice };
        _game.Place(_alice, card, ZoneType.Hand);

        var ability = CyclingFactory.AddAbility(card, new ManaCostCost("2"));
        await Run(ability, AsBob());

        _bob.Zones.Hand.Count.Should().Be(1);
        _alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Should().BeSameAs(card, "only the cycled card is there");
    }

    public void Dispose() => _game.Dispose();
}
