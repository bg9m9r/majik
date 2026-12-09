using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// majik.project#124 — the family of the printed line "As this land enters,
/// you may pay 2 life. If you don't, it enters tapped." (the shock lands): a
/// replacement effect of the land's own with a choice made as it enters
/// (CR 614.1c, 614.12). Every card with a definition that prints the line is
/// played in a real game: its controller pays 2 life and it enters untapped,
/// or does not and it enters tapped; the same when an effect puts it onto the
/// battlefield; and a player with less than 2 life cannot pay (CR 119.4).
/// The citation is <c>family:pay-life-or-enters-tapped(2)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PayLifeOrEntersTappedLinesInAGameTests
{
    public const string Line = "As this land enters, you may pay 2 life. If you don't, it enters tapped.";

    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("pay-life-or-enters-tapped", (_, text) => text == Line ? "2" : null, NotYet);

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryShockLandLine_EntersUntappedForTwoLife_OrTapped(string name)
    {
        // Played as a land, the life paid.
        using (var game = new TestGame())
        {
            var land = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
            var paid = game.Record<LifePaidEvent>();
            var arrived = ArrivalOf(game, land);
            game.Script(game.Alice).QueueYesNo(true);
            (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue($"{name} is played");
            land.Zone.Should().Be(ZoneType.Battlefield);
            arrived().Should().BeFalse($"{name}'s controller paid 2 life: it enters untapped (CR 614.1c)");
            land.IsTapped.Should().BeFalse();
            game.Alice.LifeTotal.Should().Be(18, "2 life is paid (CR 119.4)");
            paid.Should().ContainSingle().Which.Amount.Should().Be(2);
            game.Bob.LifeTotal.Should().Be(20);
        }

        // Played as a land, the life kept.
        using (var game = new TestGame())
        {
            var land = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
            var arrived = ArrivalOf(game, land);
            game.Script(game.Alice).QueueYesNo(false);
            (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue($"{name} is played");
            arrived().Should().BeTrue($"{name}'s controller did not pay: it is tapped as it enters, not afterwards (CR 614.1c)");
            land.IsTapped.Should().BeTrue();
            game.Alice.LifeTotal.Should().Be(20);
        }

        // Put onto the battlefield by an effect: the same choice (CR 614.12).
        foreach (var pay in new[] { true, false })
        {
            using var game = new TestGame();
            var land = (Permanent)game.Game.CreateCard(game.Alice, name);
            var arrived = ArrivalOf(game, land);
            game.Script(game.Alice).QueueYesNo(pay);
            await game.EnterAsync(game.Alice, land);
            arrived().Should().Be(!pay, $"{name} put onto the battlefield by an effect asks the same choice");
            game.Alice.LifeTotal.Should().Be(pay ? 18 : 20);
        }

        // With 1 life, 2 life cannot be paid (CR 119.4): it enters tapped.
        using (var game = new TestGame(alice: new(Life: 1)))
        {
            var land = (Permanent)game.Place(game.Alice, name, ZoneType.Hand);
            game.Script(game.Alice).QueueYesNo(true);
            (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue();
            land.IsTapped.Should().BeTrue($"a player with 1 life cannot pay 2 life for {name} (CR 119.4)");
            game.Alice.LifeTotal.Should().Be(1);
        }
    }

    /// <summary>Whether the card was tapped when its move to the battlefield was announced.</summary>
    private static Func<bool?> ArrivalOf(TestGame game, Permanent card)
    {
        bool? tapped = null;
        game.Services.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield && tapped is null) tapped = card.IsTapped;
        });
        return () => tapped;
    }
}
