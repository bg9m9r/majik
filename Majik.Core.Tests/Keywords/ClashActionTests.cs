using Majik.Core.Zones;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Keywords;

/// <summary>
/// Engine-level tests for <see cref="ClashAction"/> (CR 701.32 — Clash).
///
/// Covers the full keyword-action sequence:
/// - Each clashing player reveals the top card of their library, then puts it
///   on the top OR bottom of that library (their choice, CR 701.32a/b/c).
/// - "A player wins if their card had a greater mana value" (CR 701.32d) —
///   strictly greater; a tie wins for NEITHER player.
/// - An empty library reveals nothing (mana value 0 for that player,
///   CR 701.32a — "If there are no cards in their library, the player reveals
///   no cards").
/// </summary>
public class ClashActionTests
{
    private readonly TestGame _game = new();
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;

    private static Card Spell(string name, string cost) =>
        new Sorcery(name, cost);

    // -----------------------------------------------------------------------
    // CR 701.32d — initiator's card has greater mana value → initiator wins.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Clash_InitiatorGreaterManaValue_InitiatorWins()
    {
        _game.Place(_alice, Spell("Big", "{4}{G}"), ZoneType.Library); // mv 5, top
        _game.Place(_bob, Spell("Small", "{G}"), ZoneType.Library);    // mv 1, top

        var result = await ClashAction.ClashAsync(
            initiator: _alice,
            other: _bob,
            decisions: new Majik.Core.Decisions.AgentDecisions(p => ReferenceEquals(p, _alice) ? new ScriptedAgent() : new ScriptedAgent()),
            game: null);

        result.InitiatorWon.Should().BeTrue(
            "CR 701.32d — Alice's revealed card had the greater mana value");
        result.InitiatorManaValue.Should().Be(5);
        result.OtherManaValue.Should().Be(1);
    }

    // -----------------------------------------------------------------------
    // CR 701.32d — equal mana value → NEITHER wins (strictly greater).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Clash_EqualManaValue_InitiatorDoesNotWin()
    {
        _game.Place(_alice, Spell("A", "{1}{G}"), ZoneType.Library); // mv 2
        _game.Place(_bob, Spell("B", "{1}{R}"), ZoneType.Library);   // mv 2

        var result = await ClashAction.ClashAsync(
            initiator: _alice,
            other: _bob,
            decisions: new Majik.Core.Decisions.AgentDecisions(p => ReferenceEquals(p, _alice) ? new ScriptedAgent() : new ScriptedAgent()),
            game: null);

        result.InitiatorWon.Should().BeFalse(
            "CR 701.32d — a tie is not 'greater'; neither player wins");
    }

    // -----------------------------------------------------------------------
    // CR 701.32c — each player chooses top or bottom independently.
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Clash_KeepOnTop_LeavesRevealedCardOnTop()
    {
        var top = Spell("Top", "{2}{G}");
        var below = Spell("Below", "{G}");
        _game.Place(_alice, top, ZoneType.Library);   // top
        _game.Place(_alice, below, ZoneType.Library); // second
        _game.Place(_bob, Spell("BobTop", "{G}"), ZoneType.Library);

        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueueClashTopOrBottom(keepOnTop: true);

        await ClashAction.ClashAsync(
            initiator: _alice,
            other: _bob,
            decisions: new Majik.Core.Decisions.AgentDecisions(p => ReferenceEquals(p, _alice) ? aliceAgent : new ScriptedAgent()),
            game: null);

        _alice.Zones.Library.GetCards().First().Should().Be(top,
            "CR 701.32c — Alice chose to keep her revealed card on top");
    }

    [Fact]
    public async Task Clash_PutOnBottom_MovesRevealedCardToBottom()
    {
        var top = Spell("Top", "{2}{G}");
        var below = Spell("Below", "{G}");
        _game.Place(_alice, top, ZoneType.Library);   // top
        _game.Place(_alice, below, ZoneType.Library); // second
        _game.Place(_bob, Spell("BobTop", "{G}"), ZoneType.Library);

        var aliceAgent = new ScriptedAgent();
        aliceAgent.QueueClashTopOrBottom(keepOnTop: false);

        await ClashAction.ClashAsync(
            initiator: _alice,
            other: _bob,
            decisions: new Majik.Core.Decisions.AgentDecisions(p => ReferenceEquals(p, _alice) ? aliceAgent : new ScriptedAgent()),
            game: null);

        var lib = _alice.Zones.Library.GetCards().ToList();
        lib.First().Should().Be(below,
            "CR 701.32c — Alice put her revealed card on the bottom, so the " +
            "next card is now on top");
        lib.Last().Should().Be(top,
            "CR 701.32c — the revealed card is now on the bottom of the library");
    }

    // -----------------------------------------------------------------------
    // CR 701.32a — empty library reveals nothing (mana value 0).
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Clash_OtherPlayerEmptyLibrary_InitiatorWinsWithAnyCard()
    {
        _game.Place(_alice, Spell("A", "{G}"), ZoneType.Library); // mv 1
        // Bob's library is empty → reveals nothing, mana value 0.

        var result = await ClashAction.ClashAsync(
            initiator: _alice,
            other: _bob,
            decisions: new Majik.Core.Decisions.AgentDecisions(p => ReferenceEquals(p, _alice) ? new ScriptedAgent() : new ScriptedAgent()),
            game: null);

        result.OtherManaValue.Should().Be(0,
            "CR 701.32a — an empty library reveals no card (mana value 0)");
        result.InitiatorWon.Should().BeTrue(
            "CR 701.32d — Alice's mv 1 beats Bob's empty-library mv 0");
    }

    [Fact]
    public async Task Clash_BothEmptyLibraries_InitiatorDoesNotWin()
    {
        var result = await ClashAction.ClashAsync(
            initiator: _alice,
            other: _bob,
            decisions: new Majik.Core.Decisions.AgentDecisions(p => ReferenceEquals(p, _alice) ? new ScriptedAgent() : new ScriptedAgent()),
            game: null);

        result.InitiatorManaValue.Should().Be(0);
        result.OtherManaValue.Should().Be(0);
        result.InitiatorWon.Should().BeFalse(
            "CR 701.32d — 0 is not greater than 0; neither player wins");
    }
}
