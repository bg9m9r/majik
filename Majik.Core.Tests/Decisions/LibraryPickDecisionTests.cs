using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #5171 — card code takes a card from a library through the decisions
/// channel. "None" is an answer where the rules allow it (CR 701.23b) and is
/// refused where a card must be taken ("put one of them", CR 608.2d); a controlled
/// player's search is answered by the controller (CR 720.1).
/// </summary>
public sealed class LibraryPickDecisionTests
{
    /// <summary>A person's seat that first answers "none", then takes the last card offered.</summary>
    private sealed class DeclinesOnce : StubAgent, IPlayerAgent
    {
        public int Asked { get; private set; }

        SeatKind IPlayerAgent.Kind => SeatKind.Remote;

        public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default) =>
            Task.FromResult(PriorityAction.Pass);

        public Task<ICard?> ChooseLibraryPickAsync(
            GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, CancellationToken ct = default) =>
            Task.FromResult(++Asked == 1 ? null : candidates[^1]);
    }

    /// <summary>
    /// Sea Gate Oracle: "put one of them into your hand" (CR 608.2d). The
    /// prompt cannot say a card must be taken (#5199), so "none" is not
    /// refused: the card takes the first.
    /// </summary>
    [Fact]
    public async Task ACardThatMustBeTaken_IsTaken_WhenTheSeatAnswersNone()
    {
        using var game = new TestGame();
        var library = new[] { "Forest", "Island", "Mountain" }
            .Select(name => game.Place(game.Alice, name, ZoneType.Library)).ToList();
        var oracle = game.Place(game.Alice, "Sea Gate Oracle", ZoneType.Hand);
        game.AddMana(game.Alice, "2U");
        await game.CastAsync(game.Alice, oracle);
        var seat = new DeclinesOnce();
        game.SetAgent(game.Alice, seat);

        await game.ResolveAsync();

        seat.Asked.Should().Be(1, "an answer the prompt allows is not refused");
        library[0].Zone.Should().Be(ZoneType.Hand);
    }

    /// <summary>"Your library and/or graveyard": the record shows the library
    /// searched and the candidate that is not in it.</summary>
    [Fact]
    public async Task ASearchThatAlsoOffersAGraveyardCard_ShowsItWithTheLibrary()
    {
        using var game = new TestGame();
        var library = game.Place(game.Alice, "Forest", ZoneType.Library);
        var buried = game.Place(game.Alice, "Island", ZoneType.Graveyard);
        var seat = new Records();

        await seat.SearchLibraryAsync(game.Alice, null, [buried], "card");

        var asked = seat.Asked.Should().BeOfType<ChooseOne<ICard>>().Subject;
        asked.Context.Reason.Should().Be(DecisionReason.LibrarySearch);
        asked.Shown.Should().Equal(library, buried);
        asked.Options.Should().Equal(buried);
    }

    private sealed class Records : IDecisions
    {
        public Decision? Asked { get; private set; }

        public Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct = default)
        {
            Asked = decision;
            return Task.FromResult(decision.Fallback);
        }

        public bool IsSeated(Majik.Core.Players.Player player) => true;
    }

    /// <summary>A search for a card with a stated quality may find nothing.</summary>
    [Fact]
    public async Task ASearchForAStatedQuality_MayFindNothing()
    {
        using var game = new TestGame();
        var forest = game.Place(game.Alice, "Forest", ZoneType.Library);
        var tutor = game.Place(game.Alice, "Sylvan Scrying", ZoneType.Hand);
        game.AddMana(game.Alice, "1G");
        await game.CastAsync(game.Alice, tutor);
        var seat = new DeclinesOnce();
        game.SetAgent(game.Alice, seat);

        await game.ResolveAsync();

        seat.Asked.Should().Be(1);
        forest.Zone.Should().Be(ZoneType.Library);
    }

    [Fact]
    public async Task TheSearchOfAControlledPlayer_IsMadeByTheController()
    {
        using var game = new TestGame();
        var (alice, bob) = (game.Alice, game.Bob);
        game.Place(bob, "Forest", ZoneType.Library);
        var island = game.Place(bob, "Island", ZoneType.Library);
        var explorer = game.Place(alice, "Veteran Explorer");
        game.Services.ControlPlayers.GrantControl(alice, bob);
        game.Services.ControlPlayers.ConsumeControlFor(bob, out _).Should().BeTrue();
        // Alice's own library is empty, so both picks she makes are for Bob.
        game.Script(alice).QueueLibraryPick(_ => island);
        game.Script(alice).QueueLibraryPick(_ => null);
        var blade = game.Place(alice, "Doom Blade", ZoneType.Hand);
        game.AddMana(alice, "1B");

        await game.CastAsync(alice, blade, explorer);
        await game.ResolveAsync();

        island.Zone.Should().Be(ZoneType.Battlefield, "Alice chooses what Bob finds");
        game.Script(alice).LibraryPicksSeen.Should().HaveCount(2);
        game.Script(bob).LibraryPicksSeen.Should().BeEmpty();
    }
}
