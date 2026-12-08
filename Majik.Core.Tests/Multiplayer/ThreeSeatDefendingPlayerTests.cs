using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4781 — "defending player" is the player the attacking creature attacks
/// (CR 508.5, 802.2a). Alice attacks Carol, the third seat, so a shortcut to
/// "the opponent" reaches Bob. Each proof plays the card built by name and is
/// claimed in <c>three-seat-proofs.tsv</c>.
/// </summary>
public class ThreeSeatDefendingPlayerTests
{
    private const OpponentWordings Defending = OpponentWordings.DefendingPlayer;

    private readonly TestGame _game = new(carol: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;

    public ThreeSeatDefendingPlayerTests()
    {
        for (var i = 0; i < 3; i++) _game.Place(Alice, "Island", ZoneType.Library);
    }

    private Permanent Put(Player player, string name) => (Permanent)_game.Place(player, name);

    private void Attack(params (Permanent Attacker, object Defender)[] attacks) =>
        _game.Script(Alice).QueueAttackers(new CombatPlan(
            attacks.Select(a => new AttackerDeclaration(a.Attacker, a.Defender)).ToList()));

    /// <summary>Reads the board once the attack triggers have resolved.</summary>
    private void AtBlocks(Action read) =>
        _game.Script(Alice).QueuePriorityAt(StepStateType.DeclareBlockers, _ =>
        {
            read();
            return PriorityAction.Pass;
        });

    private async Task<Permanent> Animate(string manland)
    {
        var land = Put(Alice, manland);
        foreach (var basic in new[] { "Plains", "Swamp", "Swamp", "Swamp" }) Put(Alice, basic);
        _game.SetTurn(Alice, StepStateType.PreCombatMain, turn: 2);
        (await _game.ActivateAsync(Alice, land.Abilities.OfType<ActivatedAbility>().Single()))
            .Should().BeTrue();
        await _game.ResolveAsync();
        return land;
    }

    [Fact]
    [ThreeSeatProof("Bane of Bala Ged", 1, Defending)]
    public async Task BaneOfBalaGed_ExilesTwoOfTheAttackedPlayersPermanents()
    {
        var bane = Put(Alice, "Bane of Bala Ged");
        var bobs = new[] { Put(Bob, "Grizzly Bears"), Put(Bob, "Grizzly Bears") };
        var kept = Put(Carol, "Grizzly Bears");
        var carols = new[] { Put(Carol, "Grizzly Bears"), Put(Carol, "Grizzly Bears") };
        Attack((bane, Carol));
        foreach (var chosen in carols)
            _game.Script(Carol).QueueChoice(options => options.Where(o => ReferenceEquals(o, chosen)).ToList());

        await _game.RunTurnAsync(Alice);

        carols.Should().OnlyContain(c => c.Zone == ZoneType.Exile, "Carol chose them");
        kept.Zone.Should().Be(ZoneType.Battlefield);
        bobs.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield);
    }

    [Fact]
    [ThreeSeatProof("Fear of Falling", 2, Defending)]
    public async Task FearOfFalling_TargetsACreatureOfTheAttackedPlayer()
    {
        var fear = Put(Alice, "Fear of Falling");
        var bobs = Put(Bob, "Hill Giant");
        var carols = Put(Carol, "Hill Giant");
        Attack((fear, Carol));
        _game.Script(Alice).QueueTargets([carols]);

        await _game.RunTurnAsync(Alice);

        carols.GetEffectivePower().Should().Be(1);
        bobs.GetEffectivePower().Should().Be(3);
    }

    [Fact]
    [ThreeSeatProof("Fear of the Dark", 1, Defending)]
    public async Task FearOfTheDark_AsksOnlyAboutTheAttackedPlayersGlimmers()
    {
        var fear = Put(Alice, "Fear of the Dark");
        Put(Bob, "Enduring Innocence");
        Attack((fear, Carol));
        var keywords = new List<string>();
        AtBlocks(() => keywords.AddRange(_game.Services.Effects.Compute(fear).Keywords));

        await _game.RunTurnAsync(Alice);

        keywords.Should().Contain("Menace").And.Contain("Deathtouch");
    }

    [Fact]
    [ThreeSeatProof("Goblin Guide", 2, Defending)]
    public async Task GoblinGuide_RevealsTheTopCardOfTheAttackedPlayer()
    {
        var guide = Put(Alice, "Goblin Guide");
        var bobs = _game.Place(Bob, "Mountain", ZoneType.Library);
        var carols = _game.Place(Carol, "Mountain", ZoneType.Library);
        Attack((guide, Carol));

        await _game.RunTurnAsync(Alice);

        carols.Zone.Should().Be(ZoneType.Hand);
        bobs.Zone.Should().Be(ZoneType.Library);
    }

    [Fact]
    public async Task GoblinGuide_AttackingAPlaneswalker_MeansItsController()
    {
        // CR 508.5 — attacking Carol's planeswalker, the defending player is Carol.
        var guide = Put(Alice, "Goblin Guide");
        var walker = (Permanent)_game.Enter(Carol, "Jace Beleren");
        var bobs = _game.Place(Bob, "Mountain", ZoneType.Library);
        var carols = _game.Place(Carol, "Mountain", ZoneType.Library);
        Attack((guide, walker));

        await _game.RunTurnAsync(Alice);

        carols.Zone.Should().Be(ZoneType.Hand);
        bobs.Zone.Should().Be(ZoneType.Library);
        walker.GetEffectiveLoyalty().Should().Be(1);
    }

    [Fact]
    [ThreeSeatProof("Hive of the Eye Tyrant", 3, Defending)]
    public async Task HiveOfTheEyeTyrant_ExilesFromTheAttackedPlayersGraveyard()
    {
        var bobs = _game.Place(Bob, "Grizzly Bears", ZoneType.Graveyard);
        var carols = _game.Place(Carol, "Grizzly Bears", ZoneType.Graveyard);
        var hive = await Animate("Hive of the Eye Tyrant");
        Attack((hive, Carol));
        _game.Script(Alice).QueueTargets([carols]);

        await _game.RunTurnAsync(Alice);

        carols.Zone.Should().Be(ZoneType.Exile);
        bobs.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    [ThreeSeatProof("Restless Fortress", 4, Defending)]
    public async Task RestlessFortress_DrainsTheAttackedPlayer()
    {
        var fortress = await Animate("Restless Fortress");
        Attack((fortress, Carol));

        await _game.RunTurnAsync(Alice);

        Carol.LifeTotal.Should().Be(17, "2 from the trigger and 1 combat damage");
        Alice.LifeTotal.Should().Be(22);
        Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    [ThreeSeatProof("Robber of the Rich", 2, Defending)]
    public async Task RobberOfTheRich_ComparesHandsWithTheAttackedPlayer()
    {
        var robber = Put(Alice, "Robber of the Rich");
        for (var i = 0; i < 3; i++) _game.Place(Carol, "Island", ZoneType.Hand);
        var bobs = _game.Place(Bob, "Mountain", ZoneType.Library);
        var carols = _game.Place(Carol, "Mountain", ZoneType.Library);
        Attack((robber, Carol));

        await _game.RunTurnAsync(Alice);

        carols.Zone.Should().Be(ZoneType.Exile);
        bobs.Zone.Should().Be(ZoneType.Library);
    }

    [Fact]
    [ThreeSeatProof("Septic Rats", 2, Defending)]
    public async Task SepticRats_GrowAgainstAPoisonedDefender()
    {
        var rats = Put(Alice, "Septic Rats");
        Carol.AddPoisonCounters(1);
        Attack((rats, Carol));

        await _game.RunTurnAsync(Alice);

        Carol.PoisonCounters.Should().Be(4, "one before, and 3 infect damage from a 3/3");
        Bob.PoisonCounters.Should().Be(0);
    }

    [Fact]
    [ThreeSeatProof("Ulamog, the Ceaseless Hunger", 3, Defending)]
    public async Task Ulamog_ExilesTwentyOfTheAttackedPlayersCards()
    {
        var ulamog = Put(Alice, "Ulamog, the Ceaseless Hunger");
        for (var i = 0; i < 22; i++)
        {
            _game.Place(Bob, "Island", ZoneType.Library);
            _game.Place(Carol, "Island", ZoneType.Library);
        }
        Attack((ulamog, Carol));

        await _game.RunTurnAsync(Alice);

        Carol.Zones.Exile.GetCards().Should().HaveCount(20);
        Bob.Zones.Exile.GetCards().Should().BeEmpty();
    }

    [Fact]
    public async Task Annihilator_MakesTheAttackedPlayerSacrifice()
    {
        // CR 702.86a.
        var crusher = Put(Alice, "Ulamog's Crusher");
        var bobs = new[] { Put(Bob, "Grizzly Bears"), Put(Bob, "Grizzly Bears") };
        var kept = Put(Carol, "Mountain");
        var carols = new[] { Put(Carol, "Mountain"), Put(Carol, "Mountain") };
        Attack((crusher, Carol));
        foreach (var chosen in carols)
            _game.Script(Carol).QueueChoice(options => options.Where(o => ReferenceEquals(o, chosen)).ToList());

        await _game.RunTurnAsync(Alice);

        carols.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard);
        kept.Zone.Should().Be(ZoneType.Battlefield, "Carol chose what to sacrifice");
        bobs.Should().OnlyContain(c => c.Zone == ZoneType.Battlefield);
    }

    [Fact]
    public async Task Hellrider_DamagesWhatEachAttackerIsAttacking()
    {
        // CR 802.2a — one trigger for each attacker, each about its own attack.
        var rider = Put(Alice, "Hellrider");
        var bears = Put(Alice, "Grizzly Bears");
        var walker = (Permanent)_game.Enter(Carol, "Jace Beleren");
        Attack((rider, Bob), (bears, walker));

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(16, "3 combat damage and 1 from Hellrider for itself");
        walker.Zone.Should().Be(ZoneType.Graveyard, "2 combat damage and 1 from Hellrider for the Bears");
        Carol.LifeTotal.Should().Be(20);
    }
}
