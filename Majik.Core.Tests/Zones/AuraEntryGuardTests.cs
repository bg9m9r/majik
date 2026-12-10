using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Zones;

[Trait("Category", "Guard")]
public sealed class AuraEntryGuardTests
{
    [Theory]
    [InlineData("sync")]
    [InlineData("awaited")]
    [InlineData("direct")]
    [InlineData("simultaneous direct")]
    [InlineData("simultaneous move")]
    [InlineData("new object")]
    [InlineData("token copy")]
    [InlineData("specified undefined")]
    public async Task EveryBattlefieldEntryRefusesAnAuraWithoutALegalHost(string route)
    {
        using var game = new TestGame();
        var you = game.Alice;
        var before = game.Place(you, "Mountain", ZoneType.Library);
        var aura = (Permanent)game.Place(you, "Pacifism", ZoneType.Library);
        var after = game.Place(you, "Forest", ZoneType.Library);
        var identity = aura.Ref;
        var moves = game.Record<CardMovedEvent>();
        var zones = game.Services.Zones;
        switch (route)
        {
            case "sync":
                zones.MoveCardTo(aura, ZoneType.Battlefield);
                break;
            case "awaited":
                await zones.MoveCardToAsync(aura, ZoneType.Battlefield, new ResolutionContext(you, null, game.Context(you), []));
                break;
            case "direct":
            case "simultaneous direct":
                using (route == "direct" ? null : zones.Simultaneously())
                {
                    you.Zones.Library.RemoveCard(aura);
                    you.Zones.Battlefield.AddCard(aura);
                }
                break;
            case "simultaneous move":
                zones.MoveCardsTo([new(aura, ZoneType.Battlefield)]);
                break;
            case "new object":
                var token = new Enchantment("Pacifism", "1W", subtypes: [CardSubtype.Aura]) { Owner = you, IsToken = true };
                zones.PutNewObjectOntoBattlefield(token, you);
                token.Zone.Should().Be(ZoneType.None);
                break;
            case "token copy":
                TokenFactory.CreateCopies(aura, you).Should().BeEmpty();
                break;
            case "specified undefined":
                game.Place(you, "Grizzly Bears");
                game.Place(you, "Runeclaw Bear");
                game.Script(you).QueueFromPile(_ => throw new InvalidOperationException("A specified host requires zero questions"));
                TokenFactory.CreatePredefined(PredefinedToken.RoyalRole, you).Should().BeEmpty();
                break;
        }
        moves.Should().BeEmpty();
        aura.Ref.Should().Be(identity);
        you.Zones.Library.CardsView.Should().Equal(before, aura, after);
    }

    [Fact]
    public void DetachedTappedEntryAlsoPreservesARefusedCard()
    {
        using var game = new TestGame();
        var player = game.Alice;
        using var detached = ZoneServiceRegistry.PushScope();
        ZoneServiceRegistry.Get(player).Should().BeNull();
        var aura = new Enchantment("Pacifism", "1W", subtypes: [CardSubtype.Aura]) { Owner = player };
        player.Zones.Hand.AddCard(aura);
        var before = aura.Ref;

        ZoneService.PutOntoBattlefieldTapped(aura, player, zones: null);

        player.Zones.Hand.ContainsCard(aura).Should().BeTrue();
        player.Zones.Battlefield.ContainsCard(aura).Should().BeFalse();
        aura.Ref.Should().Be(before);
        aura.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void ASpecifiedIllegalCreatureNeverPromptsForASubstitute()
    {
        using var game = new TestGame();
        var protectedHost = (Permanent)game.Place(game.Bob, "Grizzly Bears");
        protectedHost.AddAbility(new ProtectionAbility("enchantments"));
        game.Place(game.Alice, "Runeclaw Bear");
        game.Place(game.Alice, "Slippery Bogle");
        game.Script(game.Alice).QueueFromPile(_ => throw new InvalidOperationException("A specified host is final"));
        var moves = game.Record<CardMovedEvent>();
        TokenFactory.CreatePredefined(PredefinedToken.RoyalRole, game.Alice, attachedTo: protectedHost).Should().BeEmpty();
        moves.Should().BeEmpty();
    }

    [Fact]
    public void ADirectAddAndNewObjectJoinTheSameEvent()
    {
        using var game = new TestGame();
        var owner = game.Alice;
        var aura = (Permanent)game.Place(owner, "Pacifism", ZoneType.Exile);
        var host = (Permanent)game.Place(owner, "Grizzly Bears");
        var moves = game.Record<CardMovedEvent>();
        IReadOnlyList<Permanent> tokens;
        using (game.Services.Zones.Simultaneously())
        {
            owner.Zones.Exile.RemoveCard(aura);
            owner.Zones.Battlefield.AddCard(aura);
            tokens = TokenFactory.CreateCopies(aura, owner);
            moves.Should().BeEmpty();
            aura.Zone.Should().Be(ZoneType.Exile);
        }
        tokens.Should().ContainSingle().Which.Enchanted.Should().BeSameAs(host);
        aura.Enchanted.Should().BeSameAs(host);
        moves.Should().HaveCount(2);
        moves[0].Simultaneous.Should().NotBeNull().And.BeSameAs(moves[1].Simultaneous);
    }
}
