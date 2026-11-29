using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates.Templates.Counter;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// A counterspell that says where the spell it counters goes ("If that spell
/// is countered this way, exile it instead ..." / "... put it into its
/// owner's hand instead ...") puts it there, through the oracle templates
/// that bind these cards in a real game (issue 3604).
/// </summary>
public class CounterDestinationRiderTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);

    private const string ForceOfNegation =
        "If it's not your turn, you may exile a blue card from your hand rather than pay this spell's mana cost.\n" +
        "Counter target noncreature spell. If that spell is countered this way, exile it instead of putting it into its owner's graveyard.";

    private const string NoMoreLies =
        "Counter target spell unless its controller pays {3}. If that spell is countered this way, exile it instead of putting it into its owner's graveyard.";

    private const string Remand =
        "Counter target spell. If that spell is countered this way, put it into its owner's hand instead of into that player's graveyard.\nDraw a card.";

    private (Majik.Core.Stack.Stack Stack, Majik.Core.Spells.Spell Spell, Instant Card) BobsBoltOnTheStack()
    {
        var stack = new Majik.Core.Stack.Stack();
        var bolt = new Instant("Lightning Bolt", "R") { Owner = _bob, Controller = _bob };
        bolt.SetZone(ZoneType.Stack);
        var spell = new Majik.Core.Spells.Spell(bolt, _bob);
        stack.Push(spell);
        return (stack, spell, bolt);
    }

    private void Resolve(string name, string oracle, Majik.Core.Stack.Stack stack, object target)
    {
        var def = OracleSpellBinder.Bind(new CardEntity { Name = name, ManaCost = "{1}{U}", OracleText = oracle },
            _alice, raw => raw, stack);
        def.Should().NotBeNull();
        var chosen = new ChosenSpellParams(null, null, new IReadOnlyList<object>[] { new[] { target } }, ManaPayment.Empty);
        foreach (var e in def!.EffectFactory(chosen)) e.Execute();
    }

    [Theory]
    [InlineData(ForceOfNegation, ZoneType.Exile)]
    [InlineData(NoMoreLies, ZoneType.Exile)]
    [InlineData(Remand, ZoneType.Hand)]
    [InlineData("Counter target spell.", ZoneType.Graveyard)]
    [InlineData("Counter target noncreature spell.", ZoneType.Graveyard)]
    public void TheDestination_IsReadFromTheOracleText(string oracle, ZoneType expected) =>
        CounterSpellFactory.CounteredDestination(oracle).Should().Be(expected);

    [Fact]
    public void ForceOfNegation_ExilesTheSpellItCounters()
    {
        var (stack, spell, bolt) = BobsBoltOnTheStack();

        Resolve("Force of Negation", ForceOfNegation, stack, spell);

        stack.GetAll().Should().BeEmpty();
        bolt.Zone.Should().Be(ZoneType.Exile);
        _bob.Zones.Exile.GetCards().Should().Contain(bolt);
        _bob.Zones.Graveyard.GetCards().Should().NotContain(bolt);
    }

    [Fact]
    public void NoMoreLies_ExilesTheSpell_WhenItsControllerCannotPay()
    {
        var (stack, spell, bolt) = BobsBoltOnTheStack();

        Resolve("No More Lies", NoMoreLies, stack, spell);

        bolt.Zone.Should().Be(ZoneType.Exile);
    }

    [Fact]
    public void Remand_ReturnsTheSpellToItsOwnersHand()
    {
        var (stack, spell, bolt) = BobsBoltOnTheStack();

        Resolve("Remand", Remand, stack, spell);

        bolt.Zone.Should().Be(ZoneType.Hand);
        _bob.Zones.Hand.GetCards().Should().Contain(bolt);
    }

    [Fact]
    public void Remand_WhoseTargetLeftTheStack_DoesNothing_AndDrawsNoCard()
    {
        var (stack, spell, bolt) = BobsBoltOnTheStack();
        var card = new Instant("Opt", "{U}") { Owner = _alice, Controller = _alice };
        card.SetZone(ZoneType.Library);
        _alice.Zones.Library.AddCard(card);
        stack.Pop();
        bolt.SetZone(ZoneType.Graveyard);
        _bob.Zones.Graveyard.AddCard(bolt);

        Resolve("Remand", Remand, stack, spell);

        bolt.Zone.Should().Be(ZoneType.Graveyard);
        card.Zone.Should().Be(ZoneType.Library, "CR 608.2b — its only target is illegal, so Remand does nothing");
    }

    [Fact]
    public void ATargetThatIsNoLongerOnTheStack_IsNotMoved()
    {
        // CR 608.2b — the Bolt already left the stack (here: it resolved and
        // went to the graveyard), so the counter does nothing to it.
        var (stack, spell, bolt) = BobsBoltOnTheStack();
        stack.Pop();
        bolt.SetZone(ZoneType.Graveyard);
        _bob.Zones.Graveyard.AddCard(bolt);

        Resolve("Force of Negation", ForceOfNegation, stack, spell);

        bolt.Zone.Should().Be(ZoneType.Graveyard);
        _bob.Zones.Exile.GetCards().Should().NotContain(bolt);
    }
}
