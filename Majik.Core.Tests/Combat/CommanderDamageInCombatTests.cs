using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tests.Formats.Commander;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

/// <summary>
/// CR 903.10a / 704.6c — the game counts the combat damage each commander deals
/// to each player, as it is dealt (after prevention and replacement), and 21
/// from one commander loses the game. Three seats: the count is per player, not
/// "the opponent's".
/// </summary>
public class CommanderDamageInCombatTests
{
    private const string Isamaru = "Isamaru, Hound of Konda"; // 2/2

    /// <summary>Three seats; Bob has life to spare, so that only commander
    /// damage can end their game.</summary>
    private static TestGame Table(string[]? alice = null, int bobLife = 100, bool aliceLibrary = true)
    {
        var library = Enumerable.Repeat("Mountain", 10).ToArray();
        return new TestGame(format: GameFormat.Commander,
            alice: new(Deck: aliceLibrary ? library : [], Commanders: alice ?? [Isamaru]),
            bob: new(Deck: library, Life: bobLife, Commanders: ["Ragavan, Nimble Pilferer"]),
            carol: new(Deck: library, Commanders: [Isamaru]));
    }

    private static Permanent OnBattlefield(TestGame game, Player player, int commander = 0) =>
        (Permanent)game.Place(player, game.CommandersOf(player)[commander]);

    private static void Grow(TestGame game, Permanent creature, int power)
    {
        using var scope = game.Game.EnterScope();
        CountersService.Add(creature, CounterType.PlusOnePlusOne, power - ((Creature)creature).Power, byEffect: false);
    }

    private static async Task AttackAsync(
        TestGame game, Player attackingPlayer, object defender, int turn, params Permanent[] attackers)
    {
        game.Script(attackingPlayer).QueueAttackers(
            new CombatPlan(attackers.Select(a => new AttackerDeclaration(a, defender)).ToList()));
        await game.RunTurnAsync(attackingPlayer, turn);
    }

    private static int Dealt(TestGame game, ICard commander, Player to) =>
        game.Game.Commanders.CombatDamageDealt(commander.InstanceId, to.Id);

    // ── What is counted, and the loss ───────────────────────────────────

    [Fact]
    public async Task AnUnblockedCommander_HasItsCombatDamageCounted_ForThePlayerItHit()
    {
        using var game = Table(bobLife: 40);
        var commander = OnBattlefield(game, game.Alice);

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Bob.LifeTotal.Should().Be(38);
        Dealt(game, commander, game.Bob).Should().Be(2);
        Dealt(game, commander, game.Carol).Should().Be(0);
        game.Game.Commanders.CountedPairs.Should().Equal((commander.InstanceId, game.Bob.Id));
        game.Bob.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task TwentyOneFromOneCommander_OverTwoAttacks_LosesTheGame_Once()
    {
        using var game = Table(bobLife: 40);
        var commander = OnBattlefield(game, game.Alice);
        var lost = game.Record<PlayerLostEvent>();
        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);
        Grow(game, commander, 19);

        await AttackAsync(game, game.Alice, game.Bob, turn: 5, commander);
        game.CheckStateBasedActions();

        game.Bob.LifeTotal.Should().Be(19, "the loss is commander damage, not life");
        Dealt(game, commander, game.Bob).Should().Be(21);
        game.Bob.HasLost.Should().BeTrue("CR 704.6c");
        game.Carol.HasLost.Should().BeFalse();
        lost.Should().ContainSingle().Which.Player.Should().BeSameAs(game.Bob);
    }

    [Fact]
    public void TheLoss_IsAStateBasedAction_NotPartOfTheDamage()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);

        using (game.Game.EnterScope())
            DamageFunnel.Deal(game.Bob, 21, commander, combat: true);

        game.Bob.HasLost.Should().BeFalse("CR 704.3: not until state-based actions are checked");
        game.CheckStateBasedActions();
        game.Bob.HasLost.Should().BeTrue("CR 704.6c");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public async Task TwentyFromOneCommander_AndMoreFromAnother_DoesNotLose(int fromTheOther)
    {
        using var game = Table();
        var alices = OnBattlefield(game, game.Alice);
        var carols = OnBattlefield(game, game.Carol);
        Grow(game, alices, 20);
        // A 1/1 for the "20 and 1" case; the same name, but another card.
        if (fromTheOther == 1)
        {
            using var scope = game.Game.EnterScope();
            CountersService.Add(carols, CounterType.MinusOneMinusOne, 1, byEffect: false);
        }
        else
        {
            Grow(game, carols, fromTheOther);
        }

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, alices);
        await AttackAsync(game, game.Carol, game.Bob, turn: 3, carols);

        Dealt(game, alices, game.Bob).Should().Be(20);
        Dealt(game, carols, game.Bob).Should().Be(fromTheOther);
        game.Bob.HasLost.Should().BeFalse("CR 903.10a: 21 from the same commander");
    }

    [Fact]
    public async Task PartnerCommanders_AreCountedSeparately()
    {
        using var game = Table(alice: ["Evie Frye", "Jacob Frye"]);
        var evie = OnBattlefield(game, game.Alice, 0);
        var jacob = OnBattlefield(game, game.Alice, 1);
        Grow(game, evie, 11);
        Grow(game, jacob, 11);

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, evie, jacob);

        Dealt(game, evie, game.Bob).Should().Be(11);
        Dealt(game, jacob, game.Bob).Should().Be(11);
        game.Bob.HasLost.Should().BeFalse("CR 702.124d");
    }

    [Fact]
    public async Task ACommanderWithInfect_CountsItsCombatDamage()
    {
        using var game = Table(alice: ["Skithiryx, the Blight Dragon"]);
        var skithiryx = OnBattlefield(game, game.Alice);

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, skithiryx);

        game.Bob.LifeTotal.Should().Be(100);
        game.Bob.PoisonCounters.Should().Be(4);
        Dealt(game, skithiryx, game.Bob).Should().Be(4, "CR 120.3b: poison instead of life, and still damage dealt");
    }

    [Fact]
    public async Task GainingLife_UndoesNoCommanderDamage()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Bob.GainLife(50);

        Dealt(game, commander, game.Bob).Should().Be(2);
    }

    // ── What is not counted ─────────────────────────────────────────────

    [Fact]
    public async Task NoncombatDamageFromACommander_IsNotCounted()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        Grow(game, commander, 21);
        var ignition = game.Place(game.Alice, "Chandra's Ignition", ZoneType.Hand);
        game.AddMana(game.Alice, "3RR");

        (await game.CastAsync(game.Alice, ignition, commander)).Should().BeTrue();
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(79, "the commander dealt the damage");
        game.Game.Commanders.CountedPairs.Should().BeEmpty("CR 903.10a: combat damage");
        game.Bob.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task CombatDamageFromACreatureThatIsNotACommander_IsNotCounted()
    {
        using var game = Table(bobLife: 40);
        var bears = (Permanent)game.Place(game.Alice, "Grizzly Bears");

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, bears);

        game.Bob.LifeTotal.Should().Be(38);
        game.Game.Commanders.CountedPairs.Should().BeEmpty();
    }

    [Fact]
    public async Task ACopyOfACommander_DealsNoCommanderDamage()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        var counterpart = game.Place(game.Alice, "Cackling Counterpart", ZoneType.Hand);
        game.AddMana(game.Alice, "1UU");
        var moves = game.Record<CardMovedEvent>();
        // If the legend rule (CR 704.5j) asks, keep the token. It does not yet
        // ask: the token is not legendary (#4956).
        game.Script(game.Alice).QueueChoice(c => c.Where(o => o is Permanent { IsToken: true }).ToList());
        (await game.CastAsync(game.Alice, counterpart, commander)).Should().BeTrue();
        await game.ResolveAsync();
        game.CheckStateBasedActions();
        var token = moves.Select(m => m.Card).OfType<Permanent>().Single(p => p.IsToken);
        token.Zone.Should().Be(ZoneType.Battlefield);

        await AttackAsync(game, game.Alice, game.Bob, turn: 3, token);

        game.Bob.LifeTotal.Should().Be(98, "the copy attacked");
        game.Game.Commanders.CountedPairs.Should().BeEmpty("CR 903.3: a copy is not a commander");
    }

    [Fact]
    public async Task PreventedCombatDamage_IsNotCounted()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        game.Place(game.Bob, "Solitary Confinement");

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Bob.LifeTotal.Should().Be(100);
        game.Game.Commanders.CountedPairs.Should().BeEmpty("CR 615: prevented damage is not dealt");
    }

    [Fact]
    public async Task CombatDamageToAPlaneswalker_IsNotCounted()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        var jace = (Planeswalker)game.Place(game.Bob, "Jace Beleren");
        var loyalty = jace.Loyalty;

        await AttackAsync(game, game.Alice, jace, turn: 2, commander);

        jace.Loyalty.Should().Be(loyalty - 2);
        game.Game.Commanders.CountedPairs.Should().BeEmpty();
    }

    [Fact]
    public async Task AGameWithoutCommanders_CountsNothing()
    {
        using var game = new TestGame(alice: new(Deck: ["Mountain"]), bob: new(Life: 100));
        var isamaru = (Permanent)game.Place(game.Alice, Isamaru);
        Grow(game, isamaru, 21);

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, isamaru);
        game.CheckStateBasedActions();

        game.Bob.LifeTotal.Should().Be(79);
        game.Game.Commanders.CountedPairs.Should().BeEmpty();
        game.Bob.HasLost.Should().BeFalse("CR 704.6c applies in a Commander game");
    }

    // ── Replaced and redirected damage is counted as it was dealt ───────

    [Fact]
    public async Task DoubledCombatDamage_IsCountedAsDealt()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        game.Place(game.Alice, "Furnace of Rath");

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Bob.LifeTotal.Should().Be(96);
        Dealt(game, commander, game.Bob).Should().Be(4, "CR 614: the replaced amount");
    }

    [Fact]
    public async Task DamageRedirectedToAnotherPlayer_IsCountedForThatPlayer()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlayer == game.Bob,
            to: i => i with { TargetPlayer = game.Carol }));

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Bob.LifeTotal.Should().Be(100);
        game.Carol.LifeTotal.Should().Be(38);
        Dealt(game, commander, game.Carol).Should().Be(2, "CR 614.9: Carol was dealt the damage");
        Dealt(game, commander, game.Bob).Should().Be(0);
    }

    [Fact]
    public async Task TwentyOneRedirectedToAPlayerNotUnderAttack_LosesThatPlayerTheGame()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        Grow(game, commander, 21);
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlayer == game.Bob,
            to: i => i with { TargetPlayer = game.Carol }));

        // No state-based action check by hand: the turn's own must reach a
        // player who was neither attacking nor attacked.
        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Carol.LifeTotal.Should().Be(19, "the loss is commander damage, not life");
        game.Carol.HasLost.Should().BeTrue("CR 704.6c: Carol was dealt the 21");
        game.Bob.HasLost.Should().BeFalse();
    }

    [Fact]
    public async Task DamageRedirectedFromAPlayerToACreature_IsNotCounted()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        var giant = (Permanent)game.Place(game.Bob, "Hill Giant");
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlayer == game.Bob,
            to: i => i with { TargetPlayer = null, TargetCreature = giant }));

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        game.Bob.LifeTotal.Should().Be(100);
        game.Game.Commanders.CountedPairs.Should().BeEmpty("no player was dealt damage");
    }

    [Fact]
    public async Task DamageRedirectedFromAPlaneswalkerToAPlayer_IsCounted()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        var jace = (Planeswalker)game.Place(game.Bob, "Jace Beleren");
        game.Services.Replacements.Register(new Redirect(
            from: i => i.TargetPlaneswalker == jace,
            to: i => i with { TargetPlaneswalker = null, TargetPlayer = game.Bob }));

        await AttackAsync(game, game.Alice, jace, turn: 2, commander);

        game.Bob.LifeTotal.Should().Be(98);
        Dealt(game, commander, game.Bob).Should().Be(2, "CR 614.9: Bob was dealt combat damage");
    }

    // ── The total is the card's ─────────────────────────────────────────

    [Fact]
    public async Task ACommanderThatDiedAndCameBack_KeepsItsTotal()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        Grow(game, commander, 11);
        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);
        var before = commander.Ref;

        using (game.Game.EnterScope())
        {
            game.Services.Zones.MoveCard(commander, ZoneType.Battlefield, ZoneType.Graveyard, game.Alice);
            game.Services.Zones.MoveCard(commander, ZoneType.Graveyard, ZoneType.Battlefield, game.Alice);
        }
        commander.Ref.Should().NotBe(before, "it is a new object (CR 400.7)");
        Dealt(game, commander, game.Bob).Should().Be(11);
        Grow(game, commander, 10);
        await AttackAsync(game, game.Alice, game.Bob, turn: 5, commander);

        Dealt(game, commander, game.Bob).Should().Be(21, "CR 903.3: the card is the commander");
        game.Bob.HasLost.Should().BeTrue("CR 704.6c");
    }

    [Fact]
    public async Task ACommanderThatChangedController_KeepsItsTotal_AndDealsItToItsOwner()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        await AttackAsync(game, game.Alice, game.Bob, turn: 2, commander);

        // "When this creature enters, gain control of target permanent until
        // end of turn. Untap that permanent. It gains haste until end of turn."
        game.SetTurn(game.Bob, turn: 3);
        game.Script(game.Bob).QueueTargets([commander]);
        game.Enter(game.Bob, "Zealous Conscripts");
        await game.ResolveAsync();
        commander.Controller.Should().BeSameAs(game.Bob);
        Dealt(game, commander, game.Bob).Should().Be(2);

        // The combat damage is dealt through the damage funnel by hand: the
        // turn driver does not yet let a stolen creature attack (#4955).
        using (game.Game.EnterScope())
            DamageFunnel.Deal(game.Alice, 2, commander, combat: true);

        Dealt(game, commander, game.Alice).Should().Be(2, "CR 903.10a: its owner too");
        Dealt(game, commander, game.Bob).Should().Be(2);
    }

    [Fact]
    public async Task ACommanderUnderAnotherControl_AttacksItsOwner()
    {
        using var game = Table();
        var commander = OnBattlefield(game, game.Alice);
        var conscripts = game.Place(game.Bob, "Zealous Conscripts", ZoneType.Hand);
        game.Script(game.Bob).QueuePriorityAt(StepStateType.PreCombatMain, _ =>
        {
            game.AddMana(game.Bob, "4R");
            return new PriorityAction.CastSpell(conscripts, []);
        });
        game.Script(game.Bob).QueueTargets([commander]);
        Player? stolenBy = null;
        game.Script(game.Bob).QueuePriorityAt(StepStateType.BeginningOfCombat, _ =>
        {
            stolenBy = commander.Controller;
            return PriorityAction.Pass;
        });

        await AttackAsync(game, game.Bob, game.Alice, turn: 2, commander);

        // Outside the marker: only the attack may be what fails.
        stolenBy.Should().BeSameAs(game.Bob, "Bob had the commander as combat began");
        ExpectedFailure.Because(4955, () =>
        {
            game.Alice.LifeTotal.Should().Be(38);
            Dealt(game, commander, game.Alice).Should().Be(2, "CR 903.10a");
        });
    }

    [Fact]
    public async Task AFaceDownCommander_CountsItsCombatDamage()
    {
        using var game = Table(aliceLibrary: false);
        var commander = game.CommandersOf(game.Alice)[0];
        // The only card of the library, so the one manifested. A starting
        // position, not a move: no "command zone instead?" (CR 903.9b).
        game.Place(game.Alice, commander, ZoneType.Library);
        ManifestedCreature faceDown;
        using (game.Game.EnterScope())
            faceDown = ManifestEffect.Resolve(game.Alice, game.Services.Zones)!;
        faceDown.UnderlyingCard.Should().BeSameAs(commander);
        game.Place(game.Alice, "Mountain", ZoneType.Library); // for the turn's draw

        await AttackAsync(game, game.Alice, game.Bob, turn: 2, faceDown);

        Dealt(game, commander, game.Bob).Should().Be(2, "CR 903.3: face up or face down");
    }

    /// <summary>CR 614.9 — a redirection effect.</summary>
    private sealed class Redirect(Func<DamageIntent, bool> from, Func<DamageIntent, DamageIntent> to)
        : IReplacementEffect<DamageIntent>
    {
        public bool OneShot => false;
        public object? Tag => null;
        public bool Applies(DamageIntent intent, IReadOnlyList<object> history) => from(intent);
        public DamageIntent? Replace(DamageIntent intent, IReadOnlyList<object> history) => to(intent);
    }
}
