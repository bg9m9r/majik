using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// Unit tests for <see cref="WrennsResolveFactory"/>: identity, dispatch and
/// "exile the top two; until the end of your next turn you may play them".
/// </summary>
public class WrennsResolveTests
{
    private readonly Player _alice = new("Alice", 20);

    // -----------------------------------------------------------------------
    // Identity + dispatch
    // -----------------------------------------------------------------------

    [Fact]
    public void WrennsResolve_Identity()
    {
        var c = WrennsResolveFactory.Create(_alice);

        c.Name.Should().Be("Wrenn's Resolve");
        c.ManaCost.Should().Be("{1}{R}");
        c.HasType(CardType.Sorcery).Should().BeTrue();
        c.Owner.Should().BeSameAs(_alice);
        c.Controller.Should().BeSameAs(_alice);
    }

    [Fact]
    public void NamedCardFactory_Dispatches_WrennsResolve()
    {
        var card = NamedCardFactory.Create("Wrenn's Resolve", _alice);

        card.Should().BeOfType<Sorcery>();
        card.Name.Should().Be("Wrenn's Resolve");
        card.HasType(CardType.Sorcery).Should().BeTrue();
        card.ManaCost.Should().Be("{1}{R}");
        card.Owner.Should().BeSameAs(_alice);
    }

    // -----------------------------------------------------------------------
    // Resolve: exile two, playable
    // -----------------------------------------------------------------------

    [Fact]
    public void Resolve_ExilesTheTopTwo_AndTheCasterMayCastThem()
    {
        var cards = new[] { "Top1", "Top2", "Top3" }.Select(name => new Instant(name, "{R}")).ToList();
        foreach (var card in cards)
        {
            card.SetOwner(_alice);
            _alice.Zones.Library.AddCard(card);
        }

        foreach (var effect in WrennsResolveFactory.BuildResolveEffect(_alice)) effect.Execute();

        _alice.Zones.Exile.GetCards().Should().Equal(cards[0], cards[1]);
        _alice.Zones.Library.GetCards().Should().Equal(cards[2]);
        _alice.Zones.Hand.GetCards().Should().BeEmpty("they are not drawn");
        cards.Take(2).Should().OnlyContain(c => ReferenceEquals(c.RuntimeExileCastAllowedCaster, _alice));
    }
}
