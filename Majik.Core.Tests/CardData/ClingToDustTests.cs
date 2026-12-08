using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Majik.Core.Payments;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Tests for Cling to Dust (Theros Beyond Death, {B}, Instant).
///
/// "Exile target card from a graveyard. If it was a creature card, you gain
/// 3 life. Otherwise, you draw a card.
/// Escape—{3}{B}, Exile five other cards from your graveyard."
///
/// The effect here; the cast, the targets and escape in real games are in
/// Majik.Core.Api.Tests (CostsPaidWithCardsInAGameTests).
/// </summary>
public class ClingToDustTests
{
    private readonly TestGame _game = new();
    private Majik.Core.Events.IEventBus _bus => _game.Services.EventBus;
    private Majik.Core.Stack.Stack _stack => _game.Services.Stack;
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    [Fact]
    public void ClingToDust_Identity_Instant_B()
    {
        var ctd = (Instant)_game.Game.CreateCard(_alice, "Cling to Dust");

        ctd.Name.Should().Be("Cling to Dust");
        ctd.ManaCost.Should().Be("{B}");
        ctd.HasType(CardType.Instant).Should().BeTrue();
        ctd.Owner.Should().BeSameAs(_alice);
        ctd.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_ClingToDust()
    {
        var card = NamedCardFactory.Create("Cling to Dust", _alice);

        card.Should().BeOfType<Instant>();
        card.Name.Should().Be("Cling to Dust");
        card.HasType(CardType.Instant).Should().BeTrue();
        card.ManaCost.Should().Be("{B}");
        card.Owner.Should().BeSameAs(_alice);
    }

    [Fact]
    public void BuildSpellDefinition_HasOneRequiredGraveyardTarget_AndNoModes()
    {
        var def = ClingToDustFactory.BuildSpellDefinition(_alice, t => t);

        def.Modes.Should().BeEmpty("the printed card is not modal");
        var request = def.TargetRequests.Should().ContainSingle().Subject;
        (request.MinTargets, request.MaxTargets).Should().Be((1, 1));
    }

    private void Resolve(ICard target)
    {
        var def = ClingToDustFactory.BuildSpellDefinition(_alice, t => t);
        var chosen = new ChosenSpellParams(
            ModeIndex: null,
            X: null,
            Targets: new IReadOnlyList<object>[] { new object[] { target } },
            Mana: PaymentPlan.Empty,
            AllPlayers: new[] { _alice, _bob });
        foreach (var eff in def.EffectFactory(chosen)) eff.Execute();
    }

    [Fact]
    public void CreatureCard_IsExiled_AndTheCasterGainsThreeLife()
    {
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        _game.Place(_bob, bears, ZoneType.Graveyard);
        var top = _game.Place(_alice, new Card("AliceTop", ""), ZoneType.Library);
        var life = _alice.LifeTotal;

        Resolve(bears);

        bears.Zone.Should().Be(ZoneType.Exile);
        _bob.Zones.Exile.GetCards().Should().Contain(bears);
        _alice.LifeTotal.Should().Be(life + 3, "it was a creature card: 3 life, not its mana value");
        top.Zone.Should().Be(ZoneType.Library, "no card is drawn for a creature card");
    }

    [Fact]
    public void NoncreatureCard_IsExiled_AndTheCasterDrawsACard()
    {
        var bolt = new Instant("Lightning Bolt", "{R}");
        _game.Place(_bob, bolt, ZoneType.Graveyard);
        var top = _game.Place(_alice, new Card("AliceTop", ""), ZoneType.Library);
        var life = _alice.LifeTotal;

        Resolve(bolt);

        bolt.Zone.Should().Be(ZoneType.Exile);
        top.Zone.Should().Be(ZoneType.Hand, "otherwise, you draw a card");
        _alice.LifeTotal.Should().Be(life, "no life is gained or lost");
    }

    [Fact]
    public void TargetNoLongerInAGraveyard_DoesNothing()
    {
        // CR 608.2b — illegal target at resolution.
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        _game.Place(_bob, bears);
        var life = _alice.LifeTotal;

        Resolve(bears);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        _alice.LifeTotal.Should().Be(life);
    }

    // -----------------------------------------------------------------
    // BuildAlternativeCost — CR 702.138 Escape factory exposure
    // -----------------------------------------------------------------

    [Fact]
    public void ClingToDust_BuildAlternativeCost_ReturnsEscapeAltCost_WithPrintedShape()
    {
        var cost = ClingToDustFactory.BuildAlternativeCost();

        cost.ExileFromGraveyardCount.Should().Be(5,
            "Cling to Dust's printed Escape rider exiles 5 OTHER graveyard cards");
        // {3}{B} = 3 generic + 1 black.
        cost.AlternativeManaCost.Generic.Should().Be(3);
        cost.AlternativeManaCost.Black.Should().Be(1);
    }
}
