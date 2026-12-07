using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Services;
using Xunit;
using Majik.TestSupport;

public class SBACompletenessTests
{
    private readonly TestGame _game = new();
    private StateBasedActions _sba => _game.Services.StateBasedActions;

    [Fact]
    public void EmptyLibrary_DrawAttempt_PlayerLoses()
    {
        var alice = _game.Alice;
        alice.TriedToDrawFromEmptyLibrary = true;

        _sba.CheckStateBasedActions(new[] { alice }, System.Array.Empty<ICard>());

        alice.HasLost.Should().BeTrue();
    }

    [Fact]
    public void TenPoison_PlayerLoses()
    {
        var alice = _game.Alice;
        alice.PoisonCounters = 10;

        _sba.CheckStateBasedActions(new[] { alice }, System.Array.Empty<ICard>());

        alice.HasLost.Should().BeTrue();
    }

    [Fact]
    public void NinePoison_PlayerLives()
    {
        var alice = _game.Alice;
        alice.PoisonCounters = 9;

        _sba.CheckStateBasedActions(new[] { alice }, System.Array.Empty<ICard>());

        alice.HasLost.Should().BeFalse();
    }
}
