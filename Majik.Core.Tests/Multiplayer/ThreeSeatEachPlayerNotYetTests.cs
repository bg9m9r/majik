using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4814 — the "each player" lines that cannot be proved at three seats
/// today, each for a reason that has nothing to do with the number of seats
/// and has its own open issue (<see cref="UnprovedThreeSeatLines.EachPlayer"/>).
/// Each test states the printed outcome and expects it to fail: the day the
/// engine gets it right the test fails, the marker goes, the test takes a
/// <see cref="ThreeSeatProofAttribute"/> and the line leaves the list.
/// </summary>
public class ThreeSeatEachPlayerNotYetTests
{
    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player[] Everyone => [Alice, Bob, Carol];

    private void GiveLibrary(Player player, int cards)
    {
        for (var i = 0; i < cards; i++) _game.Place(player, "Island", ZoneType.Library);
    }

    // ── A game builds the card without its restriction (#4786, #4790) ───

    [Fact]
    public async Task ArchonOfEmeria_EachPlayerCastsOnlyOneSpellATurn()
    {
        _game.Place(Alice, "Archon of Emeria");

        var secondCasts = new List<bool>();
        var turn = 1;
        foreach (var player in Everyone)
        {
            _game.SetTurn(player, StepStateType.PreCombatMain, turn++);
            var first = _game.Place(player, "Lightning Bolt", ZoneType.Hand);
            var second = _game.Place(player, "Lightning Bolt", ZoneType.Hand);
            _game.AddMana(player, "RR");
            var other = ReferenceEquals(player, Bob) ? Carol : Bob;

            (await _game.CastAsync(player, first, other)).Should().BeTrue($"{player.Name}'s first spell this turn");
            await _game.ResolveAsync();
            secondCasts.Add(await _game.CastAsync(player, second, other));
            await _game.ResolveAsync();
        }

        ExpectedFailure.Because(4786, () =>
            secondCasts.Should().Equal([false, false, false], "each of the three players is held to one spell a turn"));
    }

    [Fact]
    public async Task SpiritOfTheLabyrinth_EachPlayerDrawsNoMoreThanOneCardATurn()
    {
        _game.Place(Alice, "Spirit of the Labyrinth");
        foreach (var player in Everyone) GiveLibrary(player, 3);

        var turn = 1;
        foreach (var player in Everyone)
        {
            // Divination: draw two cards.
            _game.SetTurn(player, StepStateType.PreCombatMain, turn++);
            var draw = _game.Place(player, "Divination", ZoneType.Hand);
            _game.AddMana(player, "2U");
            (await _game.CastAsync(player, draw)).Should().BeTrue();
            await _game.ResolveAsync();
        }

        ExpectedFailure.Because(4790, () =>
        {
            foreach (var player in Everyone) player.Zones.Hand.Count.Should().Be(1, $"{player.Name} is a player too");
        });
    }

    // ── A discard the player does not choose (#4970) ────────────────────

    /// <summary>The line is proved (every player draws and discards); what
    /// is missing is the choice: each player chooses their own discard
    /// (CR 701.9), the active player first (CR 101.4, #4780).</summary>
    [Fact]
    public async Task GeierReachSanitarium_EachPlayerChoosesTheirDiscard()
    {
        var asked = new List<string>();
        foreach (var player in Everyone)
        {
            GiveLibrary(player, 1);
            _game.Place(player, "Forest", ZoneType.Hand);
            _game.Script(player).QueueFromHand(hand => { asked.Add(player.Name); return hand[0]; });
        }
        var sanitarium = _game.Place(Alice, "Geier Reach Sanitarium");
        _game.AddMana(Alice, "2");

        (await _game.ActivateAsync(Alice, sanitarium.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility)))
            .Should().BeTrue();
        await _game.ResolveAsync();

        ExpectedFailure.Because(4970, () => asked.Should().BeEquivalentTo(["Alice", "Bob", "Carol"]));
    }

    // ── Cards the engine refuses for another reason ─────────────────────

    [Theory]
    [InlineData("Blasphemous Edict", "3BB", 4877)]
    [InlineData("Burning Inquiry", "R", 4931)]
    [InlineData("Exhume", "1B", 4795)]
    [InlineData("Reforge the Soul", "3RR", 4405)]
    [InlineData("Show and Tell", "2U", 4795)]
    [InlineData("Wheel of Fortune", "2R", 4795)]
    public async Task ACardNotImplementedInFull_IsRefused_AtAnyNumberOfSeats(string card, string mana, int issue)
    {
        var spell = _game.Place(Alice, card, ZoneType.Hand);
        _game.AddMana(Alice, mana);

        var cast = await _game.CastAsync(Alice, spell);

        ExpectedFailure.Because(issue, () => cast.Should().BeTrue());
        Majik.Core.CardData.CardImplementation.IsPlayable(spell, out var reason).Should().BeFalse();
        reason.Should().Contain(issue == 4795 || issue == 4405 ? "not supported yet" : $"#{issue}");
    }
}
