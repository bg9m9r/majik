using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Costs;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// The "As an additional cost to cast this spell, pay X life." class
/// (CR 601.2b, 601.2f, 119.4): every card in the pool with the wording has a
/// cast definition that pays X as life through
/// <see cref="PayXLifeAdditionalCost"/>, and pays X as mana only when its
/// mana cost has {X}. Real games: Majik.Core.Api.Tests PayXLifeInAGameTests.
/// </summary>
[Trait("Category", "Guard")]
public class PayXLifeAdditionalCostClassTests
{
    private readonly TestGame _game = new();

    private static readonly Regex ClassWording = new(
        @"as an additional cost to cast this spell, pay x life", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Cards of the class not yet carrying the cost. Shrink-only.</summary>
    private static readonly string[] NotYet = [];

    [Fact]
    public void EveryCardOfTheClass_PaysXLifeAsACost_OrIsListed()
    {
        var repo = new EmbeddedCardRepository();
        var cls = repo.Search(null, false, int.MaxValue)
            .Where(c => c.OracleText is { } o && ClassWording.IsMatch(o))
            .Where(c => !Majik.Core.Tests.CardData.RefreshedCards.IsRefused(c))
            .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        cls.Select(c => c.Name).Should().Contain(new[] { "Toxic Deluge", "Vicious Rivalry", "Bond of Agony", "Fix What's Broken" });

        var missing = new List<string>();
        foreach (var card in cls)
        {
            var ok = NamedSpellDefinitions.TryGet(card.Name, out var build);
            var def = ok ? build(new SpellBindContext(card, _game.Alice, x => x, null, null)) : null;
            var carries = def is { HasVariableX: true }
                && def.AdditionalCostsOrEmpty.OfType<PayXLifeAdditionalCost>().Any()
                && def.XInManaCost == card.ManaCost!.Contains("{X}", StringComparison.Ordinal);
            if (!carries) missing.Add(card.Name);
        }

        missing.Except(NotYet).Should().BeEmpty("a card of the class pays X life as a cost, X as mana only with {X}");
        NotYet.Except(missing).Should().BeEmpty("a fixed card leaves the list (shrink-only)");
    }

    [Fact]
    public void PayingXLife_NeedsXLife_AndZeroIsAlwaysPayable()
    {
        var p = _game.Alice;
        p.SetLifeTotal(3);
        var cost = new PayXLifeAdditionalCost();

        cost.SetX(0);
        cost.CanPay(p).Should().BeTrue("CR 119.4 — paying 0 life is always possible");
        cost.SetX(4);
        cost.CanPay(p).Should().BeFalse("CR 119.4 — 4 life can't be paid from 3");
        cost.Pay(p).Should().BeFalse();
        p.LifeTotal.Should().Be(3);
        cost.SetX(3);
        cost.Pay(p).Should().BeTrue();
        p.LifeTotal.Should().Be(0);
    }
}
