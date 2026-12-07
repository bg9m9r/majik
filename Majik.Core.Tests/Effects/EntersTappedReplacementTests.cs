using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

public class EntersTappedReplacementTests
{
    private readonly TestGame _game = new();

    [Fact]
    public void Land_WithEntersTappedReplacement_EntersTapped()
    {
        var rep = _game.Services.Replacements;
        var zones = _game.Services.Zones;

        var alice = _game.Alice;
        var land = _game.Place(alice, NamedCardFactory.Create("Mountain", alice), ZoneType.Hand);

        // Register: "if Mountain would enter the battlefield, it enters tapped"
        rep.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, land) && i.ToZone == ZoneType.Battlefield,
            (i, _) => i with { EntersTapped = true }));

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: alice);

        ((Permanent)land).IsTapped.Should().BeTrue();
        land.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public void Land_NoReplacement_EntersUntapped()
    {
        var zones = _game.Services.Zones;

        var alice = _game.Alice;
        var land = _game.Place(alice, NamedCardFactory.Create("Forest", alice), ZoneType.Hand);

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: alice);

        ((Permanent)land).IsTapped.Should().BeFalse();
    }

    [Fact]
    public void ReplacementCancelled_CardDoesNotMove()
    {
        var rep = _game.Services.Replacements;
        var zones = _game.Services.Zones;

        var alice = _game.Alice;
        var land = _game.Place(alice, NamedCardFactory.Create("Mountain", alice), ZoneType.Hand);

        // "Cards can't enter the battlefield" — silly hypothetical, just tests cancellation.
        rep.Register<ZoneMoveIntent>(new LambdaReplacement<ZoneMoveIntent>(
            (i, _) => i.ToZone == ZoneType.Battlefield,
            (_, _) => null));

        zones.MoveCardTo(land, ZoneType.Battlefield, controller: alice);

        land.Zone.Should().Be(ZoneType.Hand);
    }
}
