using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4818 — the shortcuts a one-opponent game hid, each played at three seats:
/// a target is asked for, "that much" is each firing's own, and "your next
/// turn" is counted past two other players.
/// </summary>
public class ThreeSeatCardShortcutTests
{
    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player[] Everyone => [Alice, Bob, Carol];

    private void GiveLibrary(Player player, int cards, string name = "Island")
    {
        for (var i = 0; i < cards; i++) _game.Place(player, name, ZoneType.Library);
    }

    private async Task DoAsync(Action what)
    {
        _game.PushSpell(Alice, new Sorcery("Probe", "{0}"), new Effect("probe", what));
        await _game.ResolveAsync();
    }

    private static IActivatedAbility Activated(Card card) =>
        card.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

    // ── Priest of Forgotten Gods: "any number of target players" ────────

    private (Card Priest, Dictionary<Player, Card> Bears) Priest()
    {
        var priest = _game.Place(Alice, "Priest of Forgotten Gods");
        _game.Place(Alice, "Memnite");
        _game.Place(Alice, "Memnite");
        GiveLibrary(Alice, 1);
        _game.SetTurn(Alice);
        return (priest, new() { [Bob] = _game.Place(Bob, "Grizzly Bears"), [Carol] = _game.Place(Carol, "Grizzly Bears") });
    }

    [Fact]
    public async Task PriestOfForgottenGods_HitsOnlyTheChosenPlayer()
    {
        var (priest, bears) = Priest();

        (await _game.ActivateAsync(Alice, Activated(priest), Carol)).Should().BeTrue();
        await _game.ResolveAsync();

        Carol.LifeTotal.Should().Be(18);
        bears[Carol].Zone.Should().Be(ZoneType.Graveyard);
        Bob.LifeTotal.Should().Be(20, "Bob was not a target");
        bears[Bob].Zone.Should().Be(ZoneType.Battlefield);
        Alice.LifeTotal.Should().Be(20);
        Alice.Zones.Hand.GetCards().Should().ContainSingle("she draws");
    }

    [Fact]
    public async Task PriestOfForgottenGods_WithNoTarget_StillDraws()
    {
        var (priest, bears) = Priest();
        _game.Script(Alice).QueueTargets([]);

        (await _game.ActivateAsync(Alice, Activated(priest))).Should().BeTrue();
        await _game.ResolveAsync();

        Everyone.Select(p => p.LifeTotal).Should().AllBeEquivalentTo(20);
        bears.Values.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield);
        Alice.Zones.Hand.GetCards().Should().ContainSingle();
    }

    // ── Scavenging Ooze: "target card from a graveyard" ─────────────────

    [Fact]
    public async Task ScavengingOoze_ExilesTheChosenCardOfAnyPlayersGraveyard()
    {
        var ooze = (Permanent)_game.Place(Alice, "Scavenging Ooze");
        var own = _game.Place(Alice, "Grizzly Bears", ZoneType.Graveyard);
        var bolt = _game.Place(Bob, "Lightning Bolt", ZoneType.Graveyard);
        var carols = _game.Place(Carol, "Grizzly Bears", ZoneType.Graveyard);
        _game.AddMana(Alice, "GG");

        (await _game.ActivateAsync(Alice, Activated((Card)ooze), carols)).Should().BeTrue();
        await _game.ResolveAsync();

        carols.Zone.Should().Be(ZoneType.Exile);
        own.Zone.Should().Be(ZoneType.Graveyard);
        ooze.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        Alice.LifeTotal.Should().Be(21);
        _game.Script(Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(new object[] { own, bolt, carols });

        (await _game.ActivateAsync(Alice, Activated((Card)ooze), bolt)).Should().BeTrue();
        await _game.ResolveAsync();

        bolt.Zone.Should().Be(ZoneType.Exile);
        ooze.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "it was not a creature card");
        Alice.LifeTotal.Should().Be(21);
    }

    // ── Text-built "destroy target land" ────────────────────────────────

    [Fact]
    public async Task DestroyTargetLand_FromText_DestroysTheChosenLand()
    {
        var lands = Everyone.ToDictionary(p => p, p => _game.Place(p, "Forest"));
        _game.Script(Alice).QueueTargets([lands[Carol]]);

        _game.Enter(Alice, "Ogre Arsonist");
        await _game.ResolveAsync();

        lands[Carol].Zone.Should().Be(ZoneType.Graveyard);
        lands[Bob].Zone.Should().Be(ZoneType.Battlefield);
        lands[Alice].Zone.Should().Be(ZoneType.Battlefield);
        _game.Script(Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(lands.Values, "any player's land is a legal target");
    }

    // ── "That much" is each firing's own (CR 603.2, 608.2h) ─────────────

    [Theory]
    [InlineData("Exquisite Blood")]
    [InlineData("Bloodthirsty Conqueror")]
    public async Task TwoLosses_BeforeEitherResolves_EachGainsItsOwnAmount(string card)
    {
        _game.Place(Alice, card);

        await DoAsync(() =>
        {
            Fx.LoseLife(Bob, 3);
            Fx.LoseLife(Carol, 5);
        });

        Alice.LifeTotal.Should().Be(28, "3 and 5, not the later amount twice");
    }

    [Theory]
    [InlineData("Vito, Thorn of the Dusk Rose")]
    [InlineData("Enduring Tenacity")]
    [InlineData("Sanguine Bond")]
    public async Task TwoGains_BeforeEitherResolves_EachDrainsItsOwnAmount(string card)
    {
        _game.Place(Alice, card);
        _game.Script(Alice).QueueTargets([Carol]);
        _game.Script(Alice).QueueTargets([Carol]);

        await DoAsync(() =>
        {
            Fx.GainLife(Alice, 2);
            Fx.GainLife(Alice, 5);
        });

        Carol.LifeTotal.Should().Be(13);
        Bob.LifeTotal.Should().Be(20);
    }

    // ── Questing Beast: "target planeswalker that player controls" ──────

    [Fact]
    public async Task QuestingBeast_TheControllerChoosesWhichPlaneswalker()
    {
        var beast = (Permanent)_game.Place(Alice, "Questing Beast");
        var bobs = (Permanent)_game.Place(Bob, "Karn, Scion of Urza");
        var first = (Permanent)_game.Place(Carol, "Jace Beleren");
        var second = (Permanent)_game.Place(Carol, "Chandra, Torch of Defiance");
        foreach (var walker in new[] { bobs, first, second })
            CountersService.Add(walker, CounterType.Loyalty, 6, replacements: null);
        var before = second.Counters.Count(CounterType.Loyalty);
        var firstBefore = first.Counters.Count(CounterType.Loyalty);
        var bobsBefore = bobs.Counters.Count(CounterType.Loyalty);
        GiveLibrary(Alice, 1);
        _game.Script(Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(beast, Carol)]));
        _game.Script(Alice).QueueTargets([second]);

        await _game.RunTurnAsync(Alice);

        second.Counters.Count(CounterType.Loyalty).Should().Be(before - 4);
        first.Counters.Count(CounterType.Loyalty).Should().Be(firstBefore);
        bobs.Counters.Count(CounterType.Loyalty).Should().Be(bobsBefore);
        _game.Script(Alice).TargetRequestsSeen.Should().ContainSingle()
            .Which.LegalCandidates.Should().BeEquivalentTo(new object[] { first, second });
    }

    // ── "Until the end of your next turn" (CR 500.7, 611.2a) ────────────

    // #3789 — a cast of these has no rules yet, so their effect is resolved by
    // a spell of the game's own; the duration is the one every live card uses
    // (ExilePlayPermission).
    [Theory]
    [InlineData("Light Up the Stage")]
    [InlineData("Reckless Impulse")]
    [InlineData("Wrenn's Resolve")]
    public async Task ExiledCards_StayPlayableThroughBothOpponentsTurns(string name)
    {
        foreach (var player in Everyone) GiveLibrary(player, 8);
        _game.SetTurn(Alice);
        var effects = name switch
        {
            "Light Up the Stage" => LightUpTheStageFactory.BuildResolveEffect(Alice),
            "Reckless Impulse" => RecklessImpulseFactory.BuildResolveEffect(Alice),
            _ => WrennsResolveFactory.BuildResolveEffect(Alice),
        };

        _game.PushSpell(Alice, new Sorcery(name, "{1}{R}"), [.. effects]);
        await _game.ResolveAsync();

        var exiled = Alice.Zones.Exile.GetCards().OfType<Card>().Where(c => c.Name == "Island").ToList();
        exiled.Should().HaveCount(2);
        void Playable(bool still, string when) => exiled.Should().OnlyContain(
            c => ReferenceEquals(c.RuntimeExileCastAllowedCaster, Alice) == still, when);

        await _game.RunTurnAsync(Bob, turn: 2);
        Playable(true, "Bob's turn is not Alice's next turn");
        await _game.RunTurnAsync(Carol, turn: 3);
        Playable(true, "nor is Carol's");
        await _game.RunTurnAsync(Alice, turn: 4);
        Playable(false, "it ended at the cleanup of Alice's next turn");
    }

    [Theory]
    [InlineData("Mishra's Bauble")]
    [InlineData("Urza's Bauble")]
    public async Task Bauble_DrawsAtTheVeryNextUpkeep_WhoeversTurnItIs(string name)
    {
        foreach (var player in Everyone) GiveLibrary(player, 4);
        var bauble = _game.Place(Alice, name);
        _game.SetTurn(Alice);

        (await _game.ActivateAsync(Alice, Activated(bauble), Carol)).Should().BeTrue();
        await _game.ResolveAsync();
        Alice.Zones.Hand.GetCards().Should().BeEmpty();

        await _game.RunTurnAsync(Bob, turn: 2);
        Alice.Zones.Hand.GetCards().Should().ContainSingle("Bob's upkeep is the next turn's");
        await _game.RunTurnAsync(Carol, turn: 3);
        Alice.Zones.Hand.GetCards().Should().ContainSingle("it draws once");
    }

    [Fact]
    public async Task WildernessReclamation_UntapsAtItsControllersEndStepOnly()
    {
        foreach (var player in Everyone) GiveLibrary(player, 4);
        _game.Place(Alice, "Wilderness Reclamation");
        var land = (Permanent)_game.Place(Alice, "Forest");
        land.Tap();

        await _game.RunTurnAsync(Bob, turn: 2);
        land.IsTapped.Should().BeTrue("Bob's end step is not Alice's");
        await _game.RunTurnAsync(Carol, turn: 3);
        land.IsTapped.Should().BeTrue("nor is Carol's");

        _game.SetTurn(Alice, turn: 4);
        await _game.BeginStepAsync(StepStateType.End);
        land.IsTapped.Should().BeFalse();
    }

    [Theory]
    [InlineData("Glimmervoid")]
    [InlineData("Dress Down")]
    [InlineData("Underworld Breach")]
    public async Task SacrificedAtTheEndStep_OnAnotherPlayersTurn(string name)
    {
        foreach (var player in Everyone) GiveLibrary(player, 4);
        var card = _game.Place(Alice, name);

        await _game.RunTurnAsync(Carol, turn: 3);

        card.Zone.Should().Be(ZoneType.Graveyard, "\"the end step\" is every player's (CR 513.1a)");
    }
}
