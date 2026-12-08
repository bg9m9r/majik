using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4813 — the "target opponent" lines that cannot be proved at three seats
/// today, each for a reason that has nothing to do with the number of seats
/// and has its own open issue (<see cref="UnprovedThreeSeatLines.TargetOpponent"/>).
/// Each test states the printed outcome and expects it to fail: the day the
/// engine gets it right the test fails, the marker goes, the test takes a
/// <see cref="ThreeSeatProofAttribute"/> and the line leaves the list.
/// </summary>
public class ThreeSeatTargetOpponentNotYetTests
{
    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    // ── "Whenever you attack": the declaration announces nothing (#3953) ──

    [Fact]
    public async Task HiredClaw_WhenYouAttackWithALizard_DamagesTheTargetedOpponent()
    {
        var claw = (Creature)_game.Place(Alice, "Hired Claw");
        foreach (var player in _game.Players)
        {
            _game.Place(player, "Island", ZoneType.Library);
            _game.Place(player, "Island", ZoneType.Library);
        }
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(claw, Bob)]));
        _game.Script(Alice).QueueTargets([Carol]);

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(19, "the Claw's combat damage");
        ExpectedFailure.Because(3953, () => Carol.LifeTotal.Should().Be(19, "the trigger's target"));
    }

    // ── Control of a player does nothing in a real game (#4569) ─────────

    [Fact]
    public async Task EmrakulThePromisedEnd_YouControlTheTargetedOpponentsNextTurn()
    {
        var emrakul = _game.Place(Alice, "Emrakul, the Promised End", ZoneType.Hand);
        _game.AddMana(Alice, "13");
        _game.Script(Alice).QueueTargets([Carol]);

        (await _game.ActAsync(Alice, new PriorityAction.CastSpell(emrakul, []))).Should().BeTrue();
        await _game.ResolveAsync();

        // The target is asked for and both opponents are offered…
        _game.Script(Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo([Bob, Carol]);
        // …but nothing takes the turn over.
        var control = _game.Services.ControlPlayers;
        control.HasPendingControl(Bob).Should().BeFalse("Bob was not the target");
        ExpectedFailure.Because(4569, () =>
            control.HasPendingControl(Carol).Should().BeTrue("Carol's next turn is Alice's to control"));
    }

    // ── Lonis has no activated ability (#4958) ──────────────────────────

    [Fact]
    public void Lonis_HasTheAbilityThatTargetsAnOpponent()
    {
        var lonis = _game.Place(Alice, "Lonis, Cryptozoologist");

        ExpectedFailure.Because(4958, () =>
            lonis.Abilities.OfType<IActivatedAbility>().Where(a => a is not IManaAbility).Should().NotBeEmpty(
                "\"{T}, Sacrifice X Clues: Target opponent reveals the top X cards of their library\""));
    }

    // ── Cards the engine refuses for another reason ─────────────────────

    [Theory]
    [InlineData("Alms of the Vein", "2B", 4237)]
    [InlineData("Archive Trap", "3UU", 4877)]
    [InlineData("Collective Brutality", "1B", 4043)]
    [InlineData("Collective Defiance", "1RR", 4233)]
    [InlineData("Dai Li Indoctrination", "1B", 4043)]
    [InlineData("Harsh Scrutiny", "B", 4043)]
    [InlineData("Jeskai Charm", "URW", 4233)]
    [InlineData("Pelakka Predation // Pelakka Caverns", "2B", 3641)]
    [InlineData("Risk Factor", "2R", 4859)]
    public async Task ACardNotImplementedInFull_IsRefused_AtAnyNumberOfSeats(string card, string mana, int issue)
    {
        var spell = _game.Place(Alice, card, ZoneType.Hand);
        _game.AddMana(Alice, mana);
        _game.Script(Alice).QueueTargets([Carol]);

        var cast = await _game.ActAsync(Alice, new PriorityAction.CastSpell(spell, [], MdfcBackFace: false));

        ExpectedFailure.Because(issue, () => cast.Should().BeTrue());
        Carol.LifeTotal.Should().Be(20);
        Carol.Zones.Graveyard.Count.Should().Be(0);
    }
}
