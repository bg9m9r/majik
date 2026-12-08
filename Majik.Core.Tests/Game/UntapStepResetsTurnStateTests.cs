using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.TestSupport;
using Xunit;
using Creature = Majik.Core.Cards.Creature;

public class UntapStepResetsTurnStateTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;

    [Fact]
    public void ResetTurnState_ClearsLoyaltyFlagAndSummoningSickness()
    {
        var pw = _game.Place(_alice, new Planeswalker("Jace", "2UU", 4));
        new LoyaltyAbility(pw, +1, () => { }).Activate();
        pw.HasSummoningSickness = true;
        pw.LoyaltyAbilityActivatedThisTurn.Should().BeTrue();

        pw.ResetTurnState();

        pw.LoyaltyAbilityActivatedThisTurn.Should().BeFalse();
        pw.HasSummoningSickness.Should().BeFalse();
    }

    [Fact]
    public void ResetTurnState_CallableOnAnyPermanent()
    {
        var bear = _game.Place(_alice, new Creature("Bear", "1G", 2, 2));
        bear.HasSummoningSickness = true;
        bear.ResetTurnState();
        bear.HasSummoningSickness.Should().BeFalse();
    }
}
