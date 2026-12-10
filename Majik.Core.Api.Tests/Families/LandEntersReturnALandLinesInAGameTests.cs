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
/// enters, return a land you control to its owner's hand." (the bounce
/// lands): a triggered ability of the land's own (CR 603.6a) that targets
/// nothing, so the land is chosen as the ability resolves (CR 608.2d) from
/// every land its controller controls then, this land among them. Every card
/// with a definition that prints the line is played in a real game: alone it
/// returns itself; beside other lands its controller chooses any one of
/// them or itself; a land an opponent controls and a permanent that is no
/// land are not offered; the ability is not optional; and the land goes to
/// its owner's hand by the zone service's move, so it is announced and
/// replacement effects apply (CR 614, 603.10a). A land its controller
/// controls and does not own is offered and returns to its owner's hand; one
/// they own and an opponent controls is not offered; and the bounce land
/// under the control of a player who does not own it asks that player (CR
/// 108.3, 109.5). The citation is
/// <c>family:land-enters-return-a-land(you control)</c>.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class LandEntersReturnALandLinesInAGameTests
{
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public const string Line = "When this land enters, return a land you control to its owner's hand.";

    public static readonly LineFamily Family = new("land-enters-return-a-land", (_, text) => Read(text), NotYet);

    /// <summary>"you control" for the line; null for any other line.</summary>
    public static string? Read(string text) => text == Line ? "you control" : null;

    public static TheoryData<string> Cards() => Family.Cards();

    [Theory]
    [MemberData(nameof(Cards))]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseOne<ICard>))]
    public async Task EveryBounceLandLine_ReturnsALandItsControllerChooses_ThisLandAmongThem(string name)
    {
        Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once");

        // Played from the hand, and put onto the battlefield by an effect.
        foreach (var played in new[] { true, false })
        {
            // Alone, it is the only land its controller controls: it returns itself.
            var alone = await Entered(name, played, _ => { }, offered => offered.Single());
            (alone.Offered ?? [name]).Should().Equal([name], $"{name} is the one land its controller controls as the ability resolves");
            alone.Refused.Should().Be(0);
            alone.Returned.Should().BeSameAs(alone.Land, $"{name} returns itself when it is the only land (CR 608.2d)");

            // Beside other lands, its controller chooses: another land, or this one.
            foreach (var pick in new[] { "Forest", "Darksteel Citadel", name })
            {
                var chosen = await Entered(name, played, Others, offered => offered.Single(c => c.Name == pick));
                chosen.Offered.Should().BeEquivalentTo([name, "Forest", "Darksteel Citadel"],
                    "every land its controller controls, this one too; no creature, and no land of an opponent");
                chosen.Refused.Should().Be(0);
                chosen.Returned.Name.Should().Be(pick, "the land its controller chose is the one returned");
            }

            // "Return a land": not "you may". Naming none is refused, and one is still returned.
            var unanswered = await Entered(name, played, Others, _ => null);
            unanswered.Refused.Should().Be(1, $"{name}'s controller may not name none");
            unanswered.Returned.Should().NotBeNull($"{name}'s ability is not optional");
        }

        // "You" is the land's controller: an opponent who plays it chooses among their own lands.
        using (var game = new TestGame())
        {
            var forest = game.Place(game.Alice, "Forest");
            var island = game.Place(game.Bob, "Island");
            IReadOnlyList<ICard>? offered = null;
            game.Script(game.Bob).QueueFromBattlefield(candidates =>
            {
                offered = candidates.ToList();
                return island;
            });
            game.Script(game.Alice).QueueFromBattlefield(_ => throw new InvalidOperationException($"{name}'s controller chooses, not an opponent"));

            var land = await game.EnterAsync(game.Bob, name);
            await game.ResolveAsync();

            offered.Should().BeEquivalentTo([island, land], "the lands its controller controls");
            game.Bob.Zones.Hand.GetCards().Should().Equal([island]);
            (forest.Zone, land.Zone).Should().Be((ZoneType.Battlefield, ZoneType.Battlefield));
            game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        }

        // #5020 — "a land you control" is control, not ownership (CR 109.5), and the
        // land returns to its owner's hand (CR 108.3).
        using (var game = new TestGame())
        {
            var borrowed = ControlledNotOwned.Put(game, owner: game.Bob, controller: game.Alice, "Forest");
            var lent = ControlledNotOwned.Put(game, owner: game.Alice, controller: game.Bob, "Island");
            IReadOnlyList<ICard>? offered = null;
            game.Script(game.Alice).QueueFromBattlefield(candidates =>
            {
                offered = candidates.ToList();
                return borrowed;
            });

            var land = await game.EnterAsync(game.Alice, name);
            await game.ResolveAsync();

            offered.Should().BeEquivalentTo(new ICard[] { borrowed, land }, "the lands its controller controls, whoever owns them");
            game.Bob.Zones.Hand.GetCards().Should().Equal([borrowed], "it returns to its owner's hand");
            game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
            (land.Zone, lent.Zone).Should().Be((ZoneType.Battlefield, ZoneType.Battlefield));
        }

        // The bounce land itself under the control of a player who does not own it.
        using (var game = new TestGame())
        {
            var forest = game.Place(game.Alice, "Forest");
            var island = game.Place(game.Bob, "Island");
            IReadOnlyList<ICard>? offered = null;
            game.Script(game.Bob).QueueFromBattlefield(candidates =>
            {
                offered = candidates.ToList();
                return candidates.Single(c => c.Name == name);
            });
            game.Script(game.Alice).QueueFromBattlefield(_ => throw new InvalidOperationException($"{name}'s controller chooses, not its owner"));

            var land = ControlledNotOwned.Put(game, owner: game.Alice, controller: game.Bob, name);
            await game.ResolveAsync();

            offered.Should().BeEquivalentTo(new ICard[] { island, land }, "the lands its controller controls");
            game.Alice.Zones.Hand.GetCards().Should().Equal([land], "it returns to its owner's hand");
            game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
            (forest.Zone, island.Zone).Should().Be((ZoneType.Battlefield, ZoneType.Battlefield));
        }

        // CR 603.6a — it is this land's entering that triggers it, not another land's.
        using (var game = new TestGame())
        {
            var land = game.Place(game.Alice, name);
            var other = await game.EnterAsync(game.Alice, "Wastes");
            await game.EnterAsync(game.Bob, "Wastes");
            await game.ResolveAsync();
            (land.Zone, other.Zone).Should().Be((ZoneType.Battlefield, ZoneType.Battlefield), $"{name}'s trigger is its own entering");
            game.Players.SelectMany(p => p.Zones.Hand.GetCards()).Should().BeEmpty();
        }
    }

    private static void Others(TestGame game)
    {
        game.Place(game.Alice, "Forest");
        game.Place(game.Alice, "Darksteel Citadel");
        game.Place(game.Alice, "Grizzly Bears");
        game.Place(game.Bob, "Island");
        game.Place(game.Bob, "Darksteel Citadel");
    }

    /// <summary>The bounce land enters with <paramref name="arrange"/>'s
    /// permanents beside it and its ability resolves: the land, the lands its
    /// controller was offered and the one returned.</summary>
    private static async Task<(Permanent Land, IReadOnlyList<string>? Offered, ICard Returned, int Refused)> Entered(
        string name, bool played, Action<TestGame> arrange, Func<IReadOnlyList<ICard>, ICard?> choose)
    {
        using var game = new TestGame();
        var refused = 0;
        game.Game.Services.Decisions.Refused += _ => refused++;
        arrange(game);
        var before = game.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).ToList();
        var moved = game.Record<CardMovedEvent>();
        IReadOnlyList<string>? offered = null;
        game.Script(game.Alice).QueueFromBattlefield(candidates =>
        {
            offered = candidates.Select(c => c.Name).ToList();
            return choose(candidates);
        });

        var land = (Permanent)game.Game.CreateCard(game.Alice, name);
        if (played)
        {
            game.Place(game.Alice, land, ZoneType.Hand);
            (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(land))).Should().BeTrue($"{name} is played");
        }
        else await game.EnterAsync(game.Alice, land);

        // CR 603.3b — the ability waits on the stack: nothing is returned as the land enters.
        land.Zone.Should().Be(ZoneType.Battlefield);
        before.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield, $"{name}'s ability has not resolved yet");
        offered.Should().BeNull("the land is chosen as the ability resolves (CR 608.2d)");

        await game.ResolveAsync();

        // With one land to return there is nothing to choose; with more, its controller is asked.
        if (before.Any(c => c.Controller == game.Alice && c is Land))
            offered.Should().NotBeNull($"{name}'s controller is asked which land");
        var all = before.Append(land).ToList();
        var returned = all.Where(c => c.Zone != ZoneType.Battlefield).Should().ContainSingle("one land is returned, and nothing else moves").Subject;
        returned.Zone.Should().Be(ZoneType.Hand);
        game.Alice.Zones.Hand.GetCards().Should().Equal([returned], "it is returned to its owner's hand");
        returned.Controller.Should().Be(game.Alice);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
        moved.Where(e => e.ToZone == ZoneType.Hand).Should().ContainSingle().Which.FromZone.Should().Be(ZoneType.Battlefield);
        game.Services.Stack.GetAll().Should().BeEmpty();
        (game.Alice.LifeTotal, game.Bob.LifeTotal).Should().Be((20, 20));
        return (land, offered, returned, refused);
    }
}
