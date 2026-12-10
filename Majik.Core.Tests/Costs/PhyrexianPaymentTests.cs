using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Costs;

/// <summary>
/// #3885 review — Phyrexian payment below the game: the payment never pays a
/// lethal split left to it, the mana pool pays a pip it was not told to pay
/// with life only with mana, and a minimum (Trinisphere) applies to the mana
/// left after the pips paid with life are announced (CR 107.4f, 119.4,
/// 601.2b, 601.2f).
/// </summary>
public class PhyrexianPaymentTests
{
    private readonly TestGame _game = new();

    private void Basic(Player p, string name)
    {
        var land = (Land)NamedCardFactory.Create(name, p);
        land.ChangeController(p);
        _game.Place(p, land);
    }

    [Theory]
    [InlineData(2, false, 2)] // 2 life at 2 would lose the game: not paid
    [InlineData(3, true, 1)]
    public void AutoPay_NeverPaysLethalLife(int life, bool pays, int lifeAfter)
    {
        var payer = _game.Alice;
        payer.SetLifeTotal(life);
        var resolver = new ManaPaymentResolver();

        resolver.Pay(payer, ManaCost.Parse("{R/P}"), Array.Empty<ICard>()).Should().Be(pays);

        payer.LifeTotal.Should().Be(lifeAfter);
    }

    [Fact]
    public void AutoPay_PaysWithMana_BeforeLife()
    {
        var payer = _game.Alice;
        Basic(payer, "Mountain");

        var resolver = new ManaPaymentResolver();
        resolver.TryAutoSelectSources(payer, ManaCost.Parse("{R/P}"), out var picked).Should().BeTrue();
        resolver.Pay(payer, ManaCost.Parse("{R/P}"), picked.Sources).Should().BeTrue();

        payer.LifeTotal.Should().Be(20, "auto-pay picks the Mountain: the split with the least life first");
    }

    [Fact]
    public void TheNamedSplit_IsTheOnlyOne_EvenWhenManaCouldPay()
    {
        var payer = _game.Alice;
        Basic(payer, "Mountain");

        new ManaPaymentResolver().Pay(payer, ManaCost.Parse("{R/P}"), Array.Empty<ICard>(), phyrexianLife: [ManaColor.Red])
            .Should().BeTrue();

        payer.LifeTotal.Should().Be(18);
    }

    [Fact]
    public void ThePool_PaysAnUnsplitPip_OnlyWithManaOfItsColour()
    {
        var red = ManaCounts.None.Add(ManaCost.Parse("{R}"));
        var green = ManaCounts.None.Add(ManaCost.Parse("{G}"));

        red.CanPay(ManaCost.Parse("{R/P}")).Should().BeTrue();
        red.Pay(ManaCost.Parse("{R/P}")).Success.Should().BeTrue();
        red.Pay(ManaCost.Parse("{R/P}")).NewPool.Total.Should().Be(0);
        green.CanPay(ManaCost.Parse("{R/P}")).Should().BeFalse("the pool never pays a pip with life (CR 107.4f)");
        green.Pay(ManaCost.Parse("{R/P}")).Success.Should().BeFalse();
    }

    [Fact]
    public void AMinimum_AppliesToTheManaLeft_AfterThePipsPaidWithLife()
    {
        // Gut Shot {R/P} under Trinisphere: the total is raised to three.
        var raised = ManaCost.Parse("{R/P}").WithGeneric(2).WithMinimumTotal(3);

        raised.PayPhyrexian([ManaColor.Red]).Should().Be(ManaCost.Parse("{3}"), "the pip paid with life is not mana (CR 601.2b, 601.2f)");
        raised.PayPhyrexian([]).Should().Be(ManaCost.Parse("{2}{R}"));
        ManaCost.Parse("{1}{R/P}").WithMinimumTotal(3).PayPhyrexian([ManaColor.Red]).Should().Be(ManaCost.Parse("{3}"));
        ManaCost.Parse("{R}").WithMinimumTotal(3).MinimumTotal.Should().Be(0, "only a cost with a Phyrexian pip keeps the minimum");
    }
}
