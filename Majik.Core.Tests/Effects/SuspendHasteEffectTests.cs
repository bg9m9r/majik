using FluentAssertions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;
using Creature = Majik.Core.Cards.Creature;

namespace Majik.Core.Tests.Effects;

/// <summary>
/// CR 702.62a — "If you cast a creature spell this way, it gains haste until
/// you lose control of the spell or the permanent it becomes."
/// </summary>
public class SuspendHasteEffectTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private Creature OnBattlefield() => _game.Place(_alice, new Creature("Keldon Halberdier", "4R", 4, 1));

    [Fact]
    public void Haste_AppliesWhileTheCasterControlsIt()
    {
        var creature = OnBattlefield();
        var haste = AbilityEffects.GrantUntilYouLoseControl(creature, "Haste", _alice);

        haste.IsActive().Should().BeTrue();
        haste.AppliesTo(creature).Should().BeTrue();
    }

    [Fact]
    public void Haste_Ends_WhenAnotherPlayerGainsControl_AndDoesNotReturn()
    {
        var creature = OnBattlefield();
        var haste = AbilityEffects.GrantUntilYouLoseControl(creature, "Haste", _alice);

        creature.ChangeController(_bob);
        haste.IsActive().Should().BeFalse("Alice lost control of it");
        haste.IsLive().Should().BeFalse();
        _game.Services.Effects.Register(haste);
        _game.Services.Effects.Compute(creature).Keywords.Should().NotContain("Haste");

        creature.ChangeController(_alice);
        haste.IsActive().Should().BeFalse("\"until you lose control\": the haste ended for good");
    }

    [Fact]
    public void Haste_Ends_WhenItLeavesTheBattlefield()
    {
        var creature = OnBattlefield();
        var haste = AbilityEffects.GrantUntilYouLoseControl(creature, "Haste", _alice);

        _game.Services.Zones.MoveCard(creature, ZoneType.Battlefield, ZoneType.Graveyard);
        haste.IsActive().Should().BeFalse();
    }
}
