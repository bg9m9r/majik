using FluentAssertions;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Tests.Players.Agents;

/// <summary>
/// CR 115.1 / 601.2c — a chosen mode's "target …" needs a target. A modal
/// factory definition gives each mode's request a minimum of 0 so an
/// unchosen mode does not gate the cast; once the mode is chosen, its
/// request demands one target (Boros Charm's "deals 4 damage to target
/// player or planeswalker" was cast with no target and did nothing).
/// "up to" and "any number" stay optional.
/// </summary>
public class ChosenModeMinimumTargetsTests
{
    private static TargetRequest Request(string description, int min, int max, int? printed = null) =>
        new(description, min, max, Array.Empty<object>(), PrintedMinTargets: printed);

    [Theory]
    [InlineData("target player or planeswalker")]
    [InlineData("target creature")]
    [InlineData("target card in a graveyard")]
    public void AChosenModesTarget_IsRequired(string description) =>
        Request(description, 0, 1).AsChosenMode().MinTargets.Should().Be(1);

    [Theory]
    [InlineData("up to one target creature")]
    [InlineData("up to X target cards from graveyards")]
    [InlineData("any number of target creatures")]
    public void UpToAndAnyNumber_StayOptional(string description) =>
        Request(description, 0, 3).AsChosenMode().MinTargets.Should().Be(0);

    [Fact]
    public void AModeWithNoTarget_AsksForNone() =>
        Request("no target", 0, 0).AsChosenMode().MinTargets.Should().Be(0);

    [Fact]
    public void APrintedMinimum_Wins() =>
        Request("target creature", 0, 2, printed: 2).AsChosenMode().MinTargets.Should().Be(2);
}
