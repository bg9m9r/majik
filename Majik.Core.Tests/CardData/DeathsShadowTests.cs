using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// End-to-end tests for Death's Shadow — Creature — Avatar {B},
/// "Death's Shadow gets -X/-X, where X is your life total." A layer 7c
/// modification of the printed 13/13 (CR 613.4c, #4476), not a
/// characteristic-defining ability.
///
/// Validates:
///   * Card identity + dispatch.
///   * The modification tracks the controller's life total live.
///   * Past 13 life the values go negative; a negative life total gives X = 0 (CR 107.1b).
/// </summary>
public class DeathsShadowTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private IEventBus _bus => _game.Services.EventBus;
    private ContinuousEffectsService _effects => _game.Services.Effects;
    private ZoneService _zones => _game.Services.Zones;

    public DeathsShadowTests()
    {
        // Wire the effects service to the bus so its CR-613 memoization cache
        // invalidates on game events (matches the live ContinuousEffectsService bus wiring).
    }

    private Creature WireShadow(Player owner)
    {
        var shadow = (Creature)_game.Game.CreateCard(owner, "Death's Shadow");
        shadow.ActiveEffects = _effects;
        return shadow;
    }

    // -----------------------------------------------------------------------
    // Card identity
    // -----------------------------------------------------------------------

    [Fact]
    public void DeathsShadow_IsAvatarCreature_AtCostB()
    {
        var shadow = (Creature)_game.Game.CreateCard(_alice, "Death's Shadow");

        shadow.Name.Should().Be("Death's Shadow");
        shadow.HasType(CardType.Creature).Should().BeTrue();
        shadow.HasSubtype(CardSubtype.Avatar).Should().BeTrue();
        shadow.ManaCost.Should().Be("{B}");
        shadow.BasePower.Should().Be(13);
        shadow.BaseToughness.Should().Be(13);
        shadow.Owner.Should().BeSameAs(_alice);
        shadow.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_DeathsShadow()
    {
        var shadow = NamedCardFactory.Create("Death's Shadow", _alice);

        shadow.Should().BeOfType<Creature>();
        shadow.Name.Should().Be("Death's Shadow");
        shadow.HasSubtype(CardSubtype.Avatar).Should().BeTrue();
    }

    // -----------------------------------------------------------------------
    // Layer 7c — "-X/-X" tracks the controller's life live
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(20, -7)]
    [InlineData(13, 0)]
    [InlineData(12, 1)]
    [InlineData(1, 12)]
    [InlineData(0, 13)]
    [InlineData(-3, 13)]
    public void DeathsShadow_IsThirteenLessYourLifeTotal(int life, int expected)
    {
        _alice.LifeTotal = life;
        var shadow = WireShadow(_alice);
        _zones.MoveCard(shadow, ZoneType.Library, ZoneType.Battlefield, _alice);

        shadow.Power.Should().Be(expected);
        shadow.Toughness.Should().Be(expected);
    }

    [Fact]
    public void DeathsShadow_OffTheBattlefield_IsAThirteenThirteen()
    {
        var shadow = WireShadow(_alice);

        shadow.Power.Should().Be(13);
        shadow.Toughness.Should().Be(13);
    }

    [Fact]
    public void DeathsShadow_TracksLifeChanges_Live()
    {
        // The ability is evaluated every Compute, so life-total changes are
        // picked up without moving the card.
        _alice.LifeTotal = 20;
        var shadow = WireShadow(_alice);
        _zones.MoveCard(shadow, ZoneType.Library, ZoneType.Battlefield, _alice);

        shadow.Power.Should().Be(-7);

        // In production life loss flows through PlayerService, which fires a
        // LifeChangedEvent that invalidates the memoization cache. This test
        // pokes Player.LoseLife directly (no service/bus), so publish the
        // event the production path would emit so the value is re-read.
        var beforeFirst = _alice.LifeTotal;
        _alice.LoseLife(15); // 20 -> 5
        _bus.Publish(new LifeChangedEvent(_alice, beforeFirst, _alice.LifeTotal));
        shadow.Power.Should().Be(8);
        shadow.Toughness.Should().Be(8);

        var beforeSecond = _alice.LifeTotal;
        _alice.LoseLife(5); // 5 -> 0
        _bus.Publish(new LifeChangedEvent(_alice, beforeSecond, _alice.LifeTotal));
        shadow.Power.Should().Be(13);
        shadow.Toughness.Should().Be(13);
    }
}
