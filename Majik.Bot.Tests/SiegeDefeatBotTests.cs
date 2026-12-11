using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Services;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>CR 310.11b. A bot takes the free cast a defeated Siege offers.</summary>
[Trait("Category", "Guard")]
public sealed class SiegeDefeatBotTests
{
    [Fact]
    public async Task ABotCastsTheBackOfItsDefeatedSiege()
    {
        using var game = new TestGame();
        game.SetAgent(game.Alice, new BotPlayerAgent(game.Alice, new BotConfig("Burn")));
        var siege = (Battle)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
        game.Services.Triggers.Withdraw(game.Services.Triggers.QueuedSince(0));
        var casts = game.Record<SpellCastEvent>();

        using (game.Game.EnterScope()) CountersService.RemoveAll(siege, CounterType.Defense);
        await game.ResolveAsync();

        casts.Should().ContainSingle();
        siege.Name.Should().Be("Lightshield Array");
    }

    // Every Siege in the pool: the one ability, with nothing written per card.
    [Fact]
    public async Task EverySiegeInThePool_IsDefeatedAndItsBackIsCast()
    {
        var rows = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(row => row.Faces.Count == 2 && row.Print.Faces[0].Printed.Subtypes.Contains(CardSubtype.Siege))
            .ToList();
        rows.Should().HaveCount(36);
        foreach (var row in rows)
        {
            using var game = new TestGame(alice: new(Deck: ["Plains", "Plains", "Plains", "Plains"]));
            game.SetAgent(game.Alice, new BotPlayerAgent(game.Alice, new BotConfig("Burn")));
            var siege = (Battle)await game.EnterAsync(game.Alice, row.Name);
            game.Services.Triggers.Withdraw(game.Services.Triggers.QueuedSince(0));
            var cast = new List<string>();
            game.Services.EventBus.Subscribe<SpellCastEvent>(e =>
            {
                if (ReferenceEquals(e.Spell.Card, siege)) cast.Add(e.Spell.Card.Name);
            });

            using (game.Game.EnterScope()) CountersService.RemoveAll(siege, CounterType.Defense);
            await game.ResolveAsync();

            cast.Should().Equal([row.Faces[1].Name], row.Name);
        }
    }
}
