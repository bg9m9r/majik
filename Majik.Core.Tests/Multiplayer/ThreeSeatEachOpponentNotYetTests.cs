using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Abilities;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4812 — the "each opponent" lines that cannot be proved at three seats
/// today, each for a reason that has nothing to do with the number of seats
/// and has its own open issue (<see cref="UnprovedThreeSeatLines.EachOpponent"/>).
/// Each test states the printed outcome and expects it to fail: the day the
/// engine gets it right the test fails, the marker goes, the test takes a
/// <see cref="ThreeSeatProofAttribute"/> and the line leaves the list.
/// </summary>
public class ThreeSeatEachOpponentNotYetTests
{
    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    private void GiveLibrary(Player player, int cards)
    {
        for (var i = 0; i < cards; i++) _game.Place(player, "Island", ZoneType.Library);
    }

    // ── "Whenever you gain life": a life change announces nothing (#4617) ──

    [Theory]
    [InlineData("Cliffhaven Vampire")]
    [InlineData("Marauding Blight-Priest")]
    public async Task WhenYouGainLife_EachOpponentLosesOne(string card)
    {
        _game.Place(Alice, card);
        _game.Enter(Alice, "Lone Missionary"); // you gain 4 life

        await _game.ResolveAsync();

        Alice.LifeTotal.Should().Be(24);
        ExpectedFailure.Because(4617, () =>
        {
            Bob.LifeTotal.Should().Be(19);
            Carol.LifeTotal.Should().Be(19);
        });
    }

    [Fact]
    public async Task LunarConvocation_AtYourEndStep_IfYouGainedLife_EachOpponentLosesOne()
    {
        _game.Place(Alice, "Lunar Convocation");
        _game.Enter(Alice, "Lone Missionary");
        await _game.ResolveAsync();

        await _game.BeginStepAsync(StepStateType.End);

        Alice.LifeTotal.Should().Be(24);
        ExpectedFailure.Because(4617, () =>
        {
            Bob.LifeTotal.Should().Be(19);
            Carol.LifeTotal.Should().Be(19);
        });
    }

    // ── "Whenever you attack": the declaration announces nothing (#3953) ──

    [Fact]
    public async Task Adeline_WhenYouAttack_MakesAHumanAttackingEachOpponent()
    {
        var adeline = (Creature)_game.Place(Alice, "Adeline, Resplendent Cathar");
        foreach (var player in _game.Players) GiveLibrary(player, 2);
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(adeline, Bob)]));

        await _game.RunTurnAsync(Alice);

        ExpectedFailure.Because(3953, () =>
        {
            Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Human").Should().Be(2, "one for each opponent");
            Carol.LifeTotal.Should().Be(19, "the second Human attacks Carol");
        });
    }

    [Fact]
    public async Task SoaringThoughtThief_WhenRoguesAttack_EachOpponentMillsTwo()
    {
        var thief = (Creature)_game.Place(Alice, "Soaring Thought-Thief");
        foreach (var player in _game.Players) GiveLibrary(player, 4);
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(thief, Bob)]));

        await _game.RunTurnAsync(Alice);

        Alice.Zones.Graveyard.Count.Should().Be(0);
        ExpectedFailure.Because(3953, () =>
        {
            Bob.Zones.Graveyard.Count.Should().Be(2);
            Carol.Zones.Graveyard.Count.Should().Be(2);
        });
    }

    // ── Static abilities ────────────────────────────────────────────────

    [Fact]
    public async Task Teferi_EachOpponentCastsOnlyAtSorcerySpeed()
    {
        _game.Enter(Alice, "Teferi, Time Raveler");

        // The restriction is on both opponents and not on Alice…
        using (_game.Game.EnterScope())
        {
            Majik.Core.Rules.CastingRestrictions.MustCastAtSorcerySpeed(Bob).Should().BeTrue();
            Majik.Core.Rules.CastingRestrictions.MustCastAtSorcerySpeed(Carol).Should().BeTrue();
            Majik.Core.Rules.CastingRestrictions.MustCastAtSorcerySpeed(Alice).Should().BeFalse();
        }

        // …but a cast is not held to it (#4422), so the printed outcome fails.
        var refused = new List<bool>();
        foreach (var opponent in new[] { Bob, Carol })
        {
            var bolt = _game.Place(opponent, "Lightning Bolt", ZoneType.Hand);
            _game.AddMana(opponent, "R");
            refused.Add(!await _game.CastAsync(opponent, bolt, Alice));
        }
        ExpectedFailure.Because(4422, () =>
            refused.Should().Equal([true, true], "it is Alice's turn, and Bob and Carol are her opponents"));
    }

    [Fact]
    public async Task Narset_EachOpponentDrawsNoMoreThanOneCardATurn()
    {
        _game.Enter(Alice, "Narset, Parter of Veils");
        foreach (var player in _game.Players) GiveLibrary(player, 3);

        foreach (var player in _game.Players)
        {
            // Divination: draw two cards.
            var draw = _game.Place(player, "Divination", ZoneType.Hand);
            _game.AddMana(player, "2U");
            _game.SetTurn(player);
            (await _game.CastAsync(player, draw)).Should().BeTrue();
            await _game.ResolveAsync();
        }

        Alice.Zones.Hand.Count.Should().Be(2);
        // A deck builds Narset without her static ability (#4789).
        ExpectedFailure.Because(4789, () =>
        {
            Bob.Zones.Hand.Count.Should().Be(1);
            Carol.Zones.Hand.Count.Should().Be(1);
        });
    }

    // ── Ashiok's −1 implements text the card does not have (#4832) ──────

    [Fact]
    public async Task Ashiok_ExilesEachOpponentsGraveyard()
    {
        var ashiok = _game.Place(Alice, "Ashiok, Dream Render");
        var mine = _game.Place(Alice, "Grizzly Bears", ZoneType.Graveyard);
        var bobs = _game.Place(Bob, "Grizzly Bears", ZoneType.Graveyard);
        var carols = _game.Place(Carol, "Grizzly Bears", ZoneType.Graveyard);
        GiveLibrary(Alice, 4);
        var minusOne = ashiok.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -1);
        _game.Script(Alice).QueueTargets([Alice]);

        await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(minusOne, []));
        await _game.ResolveAsync();

        mine.Zone.Should().Be(ZoneType.Graveyard);
        ExpectedFailure.Because(4832, () =>
        {
            bobs.Zone.Should().Be(ZoneType.Exile);
            carols.Zone.Should().Be(ZoneType.Exile);
        });
    }

    // ── Cards the engine refuses: bound with part of their text missing ──

    [Theory]
    [InlineData("Atarka's Command", "RG", 4233)]
    [InlineData("Creeping Chill", "3B", 4237)]
    [InlineData("Kaya's Guile", "1WB", 4043)]
    [InlineData("Liliana's Triumph", "1B", 4043)]
    public async Task ACardNotImplementedInFull_IsRefused_AtAnyNumberOfSeats(string card, string mana, int issue)
    {
        var spell = _game.Place(Alice, card, ZoneType.Hand);
        _game.AddMana(Alice, mana);

        var cast = await _game.CastAsync(Alice, spell);

        ExpectedFailure.Because(issue, () => cast.Should().BeTrue());
        Majik.Core.CardData.CardImplementation.IsPlayable(spell, out var reason).Should().BeFalse();
        reason.Should().Contain($"#{issue}");
    }
}
