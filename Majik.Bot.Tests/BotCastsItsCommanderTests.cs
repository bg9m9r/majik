using FluentAssertions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Rules;
using Majik.TestSupport;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>#4769 — a bot seat casts its commander from the command zone
/// (CR 903.8), and no cast it is offered is reversed.</summary>
public class BotCastsItsCommanderTests
{
    private static readonly string[] Commanders =
        ["Kari Zev, Skyship Raider", "Pia Nalaar", "Pashalik Mons", "Krenko, Mob Boss"];

    private static TestSeat Seat(int i) =>
        new(Deck: Enumerable.Repeat("Mountain", 40).ToArray(), Commanders: [Commanders[i]]);

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task EveryBot_CastsItsCommander(int seats)
    {
        using var game = new TestGame(format: GameFormat.Commander,
            alice: Seat(0), bob: Seat(1),
            carol: seats > 2 ? Seat(2) : null,
            dave: seats > 3 ? Seat(3) : null);
        foreach (var (player, i) in game.Players.Select((p, i) => (p, i)))
        {
            game.SetAgent(player, BotSeat.Create(player, "Default", 1 + i));
        }
        var casts = game.Record<SpellCastEvent>();
        var reversed = game.Record<CastReversedEvent>();

        await game.PlayFromStartAsync(game.Alice, turns: 6 * seats);

        reversed.Should().BeEmpty("an offered cast is executable");
        casts.Select(c => c.Spell.Card.Name).Should().Contain(Commanders.Take(seats));
        foreach (var info in game.Game.Commanders.Commanders)
        {
            game.Game.Commanders.CastsFromCommandZone(info.Card, info.Owner).Should().BeGreaterThan(0, info.Name);
        }
    }
}
