using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Bot.Evaluation;
using Majik.Bot.Search;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Bot.Tests.Search;

/// <summary>
/// Verifies the determinization plumbing in <see cref="EngineSimulator"/>: when a
/// root's <see cref="SimState.WorldSeed"/> is set, each sandbox clone has its hidden
/// zones resampled from the opponent decklist before it is searched; when WorldSeed
/// is null the perfect-info path is untouched (the clone keeps the opponent's ACTUAL
/// hand). Exercised through the test-only <c>DebugSampledOpponentHand</c> hook so the
/// wiring is observable without driving a whole game.
/// </summary>
public class EngineSimulatorDeterminizationTests
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static readonly ScryfallCardFactory Factory = new(Repo);

    private static ICard Build(string name, Player owner) => owner.Game!.CreateCard(owner, name);

    /// <summary>
    /// Two-seat board: searched seat with a known hand + library; opponent with a
    /// hand of distinctive ACTUAL cards (so the perfect-info path is recognisable)
    /// plus a small library. Fixed Ids survive the clone.
    /// </summary>
    private static SimState BuildRoot(out Player self, out Player opp, int? worldSeed = null)
    {
        var game = new TestGame();
        self = game.Alice;
        opp = game.Bob;

        foreach (var n in new[] { "Mountain", "Lightning Bolt" })
            game.Place(self, Build(n, self), ZoneType.Hand);
        foreach (var n in new[] { "Mountain", "Mountain", "Goblin Guide", "Lightning Bolt" })
            game.Place(self, Build(n, self), ZoneType.Library);

        // Opponent ACTUAL hand: distinctive cards that are NOT in the Burn decklist,
        // so the perfect-info assertion (hand unchanged) is meaningful — a resample
        // would necessarily replace them with Burn cards.
        var actualHand = new[] { "Island", "Counterspell", "Llanowar Elves" };
        foreach (var n in actualHand)
            game.Place(opp, Build(n, opp), ZoneType.Hand);
        foreach (var n in new[] { "Island", "Island", "Counterspell" })
            game.Place(opp, Build(n, opp), ZoneType.Library);

        var players = new[] { self, opp };
        var root = SimState.Capture(
            livePlayers: players,
            activePlayer: self,
            turnNumber: 2,
            phase: PhaseStateType.PreCombatMain,
            searchedSeat: self);

        return worldSeed is int seed
            ? root.WithDeterminization(BotDeckCatalog.Get("Burn"), seed)
            : root;
    }

    private static EngineSimulator NewSim() => new(ArchetypeWeights.Default);

    [Fact]
    public void DebugSampledOpponentHand_WithDeterminization_DrawsFromDecklist_PreservingHandSize()
    {
        var root = BuildRoot(out _, out var opp, worldSeed: 11);
        var burn = BotDeckCatalog.Get("Burn");
        var realHandCount = opp.Zones.Hand.GetCards().Count();

        var sampled = NewSim().DebugSampledOpponentHand(root);

        sampled.Should().HaveCount(realHandCount);
        sampled.Should().OnlyContain(n => burn.Contains(n));
    }

    [Fact]
    public void DebugSampledOpponentHand_PerfectInfo_KeepsActualOpponentHand()
    {
        var root = BuildRoot(out _, out var opp); // WorldSeed null
        var actual = opp.Zones.Hand.GetCards().Select(c => c.Name).OrderBy(n => n).ToList();

        var sampled = NewSim().DebugSampledOpponentHand(root).OrderBy(n => n).ToList();

        sampled.Should().Equal(actual);
    }

    [Fact]
    public void DebugSampledOpponentHand_SameSeed_IsDeterministic()
    {
        var rootA = BuildRoot(out _, out _, worldSeed: 11);
        var rootB = BuildRoot(out _, out _, worldSeed: 11);

        var a = NewSim().DebugSampledOpponentHand(rootA);
        var b = NewSim().DebugSampledOpponentHand(rootB);

        a.Should().Equal(b);
    }
}
