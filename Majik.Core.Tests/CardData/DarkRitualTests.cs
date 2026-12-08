using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="DarkRitualFactory"/>.
///
/// Dark Ritual (Alpha and many reprints, {B}, Instant):
///   "Add {B}{B}{B}."
///
/// Covers:
///   - Card identity (name, instant type, mana cost, owner/controller).
///   - <see cref="NamedCardFactory"/> dispatch by name.
///   - Resolve: adds three black mana to the controller's mana pool.
///   - Resolve is idempotent across multiple casts in the same step
///     (mana stacks — CR 106.4).
/// </summary>
public class DarkRitualTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void DarkRitual_HasExpectedShape()
    {
        // Not in the card data, so TestGame cannot build it by name: factory calls.
        var card = DarkRitualFactory.Create(_alice);

        card.Name.Should().Be("Dark Ritual");
        card.ManaCost.Should().Be("{B}");
        card.HasType(CardType.Instant).Should().BeTrue();
        card.Owner.Should().BeSameAs(_alice);
        card.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_DarkRitual()
    {
        var card = NamedCardFactory.Create("Dark Ritual", _alice);

        card.Should().BeOfType<Instant>();
        card.Name.Should().Be("Dark Ritual");
        card.HasType(CardType.Instant).Should().BeTrue();
        card.ManaCost.Should().Be("{B}");
        card.Owner.Should().BeSameAs(_alice);
    }

    [Fact]
    public void Resolve_AddsThreeBlackMana()
    {
        // Pool starts empty; resolution drops {B}{B}{B} into it.
        _alice.ManaPool.Total.Should().Be(0);

        var effect = DarkRitualFactory.BuildResolveEffect(_alice).Single();
        effect.Execute();

        _alice.ManaPool.Black.Should().Be(3);
        _alice.ManaPool.White.Should().Be(0);
        _alice.ManaPool.Blue.Should().Be(0);
        _alice.ManaPool.Red.Should().Be(0);
        _alice.ManaPool.Green.Should().Be(0);
        _alice.ManaPool.Colorless.Should().Be(0);
        _alice.ManaPool.Total.Should().Be(3);
    }

    [Fact]
    public void Resolve_TwoCopiesInSameStep_StackToSixBlack()
    {
        // CR 106.4 — mana from multiple ritual resolutions accumulates
        // in the same pool until the end of the current step/phase.
        var effect1 = DarkRitualFactory.BuildResolveEffect(_alice).Single();
        var effect2 = DarkRitualFactory.BuildResolveEffect(_alice).Single();

        effect1.Execute();
        effect2.Execute();

        _alice.ManaPool.Black.Should().Be(6);
        _alice.ManaPool.Total.Should().Be(6);
    }
}
