using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Effects;
public sealed class ArchitectPublicTopTests
{
    [Theory]
    [InlineData("Courser of Kruphix", 1)]
    [InlineData("Mystic Forge", 0)]
    public void PublicRevealAndPrivateLookHaveDifferentLookBackSemantics(string source, int expected)
    {
        using var game = new TestGame(carol: new TestSeat());
        using var scope = game.Game.EnterScope();
        var permanent = game.Place(game.Alice, source);
        game.Place(game.Alice, "Forest", ZoneType.Library);
        var top = game.Alice.Zones.Library.GetCards().First();
        LibraryTopPlayPermissions.IsTopRevealed(game.Alice).Should().BeTrue();
        var ability = new TriggeredAbility(permanent, game.Alice,
            Triggers.OnVisibleObjectPutIntoHandOrLibrary((m, _) => ReferenceEquals(m.Card, top)));
        game.Services.Triggers.RegisterTriggeredAbility(ability);
        var firings = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Services.Zones.MoveCardsTo([new(permanent,ZoneType.Exile),new(top,ZoneType.Hand)]);
        firings.Count(f => ReferenceEquals(f.Ability, ability)).Should().Be(expected);
    }
}
