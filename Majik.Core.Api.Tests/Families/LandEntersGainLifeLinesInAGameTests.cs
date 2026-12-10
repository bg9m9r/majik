using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4999 — the family of printed lines that are wholly "When this land
/// enters, you gain N life." (the life-gain lands): a triggered ability of
/// the land's own (CR 603.6a). Every card with a definition that prints the
/// line is played in a real game: as the land enters, played or put onto the
/// battlefield by an effect, the ability goes on the stack and nothing is
/// gained yet (CR 603.3b); as it resolves its controller gains exactly N life
/// (CR 119.3) and no other player does; it triggers once, for this land only,
/// and still resolves when the land has left the battlefield (CR 603.6a,
/// 113.7a); under the control of a player who does not own it, that player
/// gains the life (CR 109.5). The citation is <c>family:land-enters-gain-life(1)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class LandEntersGainLifeLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("land-enters-gain-life", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(@"^When this land enters, you gain ([1-9][0-9]?) life\.$", RegexOptions.CultureInvariant);

    /// <summary>"1" for "When this land enters, you gain 1 life."; null for any other line.</summary>
    public static string? Read(string text) => Shape.Match(text) is { Success: true } m ? m.Groups[1].Value : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryLifeGainLandLine_GainsItsControllerThePrintedLife_AsItsTriggerResolves(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var n = int.Parse(line.Parameters, CultureInfo.InvariantCulture);

        // Played from the hand, and put onto the battlefield by an effect.
        foreach (var played in new[] { true, false })
        {
            using var game = new TestGame(alice: new(Life: 7), bob: new(Life: 9), carol: new(Life: 11));
            var life = game.Record<LifeChangedEvent>();
            var land = (Permanent)game.Game.CreateCard(game.Alice, name);
            if (played)
            {
                game.Place(game.Alice, land, ZoneType.Hand);
                (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue($"{name} is played");
            }
            else await game.EnterAsync(game.Alice, land);

            // CR 603.3b — the ability waits on the stack; nothing is gained as the land enters.
            land.Zone.Should().Be(ZoneType.Battlefield);
            game.Players.Select(p => p.LifeTotal).Should().Equal([7, 9, 11], $"{name}'s ability has not resolved yet");
            life.Should().BeEmpty();

            await game.ResolveAsync();

            game.Players.Select(p => p.LifeTotal).Should().Equal([7 + n, 9, 11], $"{name}'s controller gains {n} life (CR 119.3), and no other player");
            life.Should().ContainSingle($"{name} triggers once").Which.Should().BeEquivalentTo(
                new { Player = game.Alice, PreviousLife = 7, NewLife = 7 + n });
            game.Services.Stack.GetAll().Should().BeEmpty();
            land.Zone.Should().Be(ZoneType.Battlefield, "the line does nothing to the land");
            game.Players.SelectMany(p => p.Zones.Hand.GetCards()).Should().BeEmpty("the line draws nothing");
        }

        // "You" is the land's controller, not its owner (CR 109.5, 603.3a; #5020).
        using (var game = new TestGame(alice: new(Life: 7), bob: new(Life: 9)))
        {
            ControlledNotOwned.Put(game, owner: game.Alice, controller: game.Bob, name);
            await game.ResolveAsync();
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((7, 9 + n), $"{name}'s controller gains the life, not its owner");
        }

        // An opponent who has the land of their own gains the life.
        using (var game = new TestGame(alice: new(Life: 7), bob: new(Life: 9)))
        {
            await game.EnterAsync(game.Bob, name);
            await game.ResolveAsync();
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((7, 9 + n), $"{name} gains its own controller the life");
        }

        // CR 603.6a — it is this land's entering that triggers it, once: not another
        // land's, a creature's or an opponent's land's, and not its own being there.
        using (var game = new TestGame())
        {
            game.Place(game.Alice, name);
            await game.EnterAsync(game.Alice, "Wastes");
            await game.EnterAsync(game.Alice, "Grizzly Bears");
            await game.EnterAsync(game.Bob, "Wastes");
            await game.ResolveAsync();
            (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20), $"{name}'s trigger is its own entering");
        }

        // CR 113.7a — once it has triggered, the ability resolves without its source.
        using (var game = new TestGame())
        {
            var land = await game.EnterAsync(game.Alice, name);
            using (game.Game.EnterScope()) game.Services.Zones.MoveCard(land, ZoneType.Battlefield, ZoneType.Graveyard);
            await game.ResolveAsync();
            game.Alice.LifeTotal.Should().Be(20 + n, $"{name}'s ability exists independently of the land once it has triggered");
        }
    }
}
