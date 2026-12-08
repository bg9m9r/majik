using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>
/// #4781 — combat with several defending players (CR 802), in games of four:
/// Alice attacks, Bob, Carol and Dave defend.
/// </summary>
public class MultiDefenderCombatTests
{
    private readonly TestGame _game = new(carol: new(), dave: new());

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Player Carol => _game.Carol;
    private Player Dave => _game.Players[3];

    public MultiDefenderCombatTests()
    {
        for (var i = 0; i < 3; i++) _game.Place(Alice, "Island", ZoneType.Library);
    }

    private Permanent Creature(Player player, string name = "Grizzly Bears") => (Permanent)_game.Place(player, name);

    private void Attack(params (Permanent Attacker, object Defender)[] attacks) =>
        _game.Script(Alice).QueueAttackers(new CombatPlan(
            attacks.Select(a => new AttackerDeclaration(a.Attacker, a.Defender)).ToList()));

    private void Block(Player defender, params (Permanent Blocker, Permanent Attacker)[] blocks) =>
        _game.Script(defender).QueueBlockers(new BlockPlan(
            blocks.Select(b => new BlockerDeclaration(b.Blocker, b.Attacker)).ToList()));

    private AttackRequest Request(params Permanent[] eligible) =>
        new(Alice, eligible, _game.Players, _game.Services.Effects, _game.Services.AttackRestrictions);

    [Fact]
    public async Task AttackersSplitOverThreePlayers_EachDealsItsDamageToItsOwn()
    {
        var atBob = Creature(Alice);
        var atCarol = Creature(Alice, "Hill Giant");
        var atDave = Creature(Alice, "Savannah Lions");
        Attack((atBob, Bob), (atCarol, Carol), (atDave, Dave));

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(17);
        Dave.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task AnAttackTaxOfOnePlayer_IsChargedOnlyForTheCreaturesAttackingThem()
    {
        // CR 802.3a, 508.1g — Carol's Ghostly Prison: {2} for the one creature
        // attacking Carol, nothing for the one attacking Bob.
        _game.Enter(Carol, "Ghostly Prison");
        await _game.ResolveAsync();
        var lands = new[] { Creature(Alice, "Mountain"), Creature(Alice, "Mountain"), Creature(Alice, "Mountain") };
        var atBob = Creature(Alice);
        var atCarol = Creature(Alice, "Hill Giant");
        var request = Request(atBob, atCarol);
        request.CostOf(new CombatPlan([new(atBob, Bob), new(atCarol, Bob)])).Should().BeNull();
        request.CostOf(new CombatPlan([new(atBob, Bob), new(atCarol, Carol)]))!.TotalValue.Should().Be(2);
        Attack((atBob, Bob), (atCarol, Carol));
        _game.Script(Alice).QueueYesNo(true);

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(18);
        Carol.LifeTotal.Should().Be(17, "the tax was paid");
        lands.Count(l => l.IsTapped).Should().Be(2);
    }

    [Fact]
    public async Task AMustAttackCreature_ThatCantAttackOnePlayer_AttacksAnother()
    {
        // CR 802.3a, 508.1c-d — the restriction narrows what Juggernaut may
        // attack; the requirement still has to be obeyed.
        var juggernaut = Creature(Alice, "Juggernaut");
        _game.Services.AttackRestrictions.Register(
            new CantAttackRestriction((c, d) => ReferenceEquals(c, juggernaut) && ReferenceEquals(d, Bob)));
        var request = Request(juggernaut);

        request.DefendersFor(juggernaut).Should().Equal(Carol, Dave);
        request.Check(new CombatPlan([new(juggernaut, Bob)])).Should().Contain("802.3a");
        request.Check(CombatPlan.None).Should().Contain("must attack");
        request.Check(new CombatPlan([new(juggernaut, Dave)])).Should().BeNull();
        request.Repair(new CombatPlan([new(juggernaut, Bob)])).Attackers.Should()
            .ContainSingle().Which.DefendingPlayerOrPlaneswalker.Should().BeSameAs(Carol);
        Attack((juggernaut, Dave));

        await _game.RunTurnAsync(Alice);

        Dave.LifeTotal.Should().Be(15);
        Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ARequirementAboutWhomToAttack_IsObeyedWhereTheRestrictionsAllow()
    {
        // CR 508.1d, 701.15b — the shape of goad: attacks each combat if able,
        // and a player other than Bob if able.
        var bears = Creature(Alice);
        _game.Services.AttackRestrictions.Register(new AttackRequirement((c, _) => ReferenceEquals(c, bears)));
        _game.Services.AttackRestrictions.Register(
            new AttackRequirement((c, d) => ReferenceEquals(c, bears) && !ReferenceEquals(d, Bob)));
        var request = Request(bears);

        request.RequirementsToObey.Should().Be(2);
        request.Check(new CombatPlan([new(bears, Bob)])).Should().Contain("508.1d");
        request.Check(new CombatPlan([new(bears, Carol)])).Should().BeNull();
        request.Repair(new CombatPlan([new(bears, Bob)])).Attackers.Single()
            .DefendingPlayerOrPlaneswalker.Should().BeSameAs(Carol);
        Attack((bears, Carol));

        await _game.RunTurnAsync(Alice);

        Carol.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task EachDefendingPlayer_BlocksTheirOwnAttackers_InApnapOrder()
    {
        // CR 802.4, 802.4a.
        var atBob = Creature(Alice);
        var atCarol = Creature(Alice);
        var bobs = Creature(Bob, "Hill Giant");
        var carols = Creature(Carol, "Hill Giant");
        Attack((atCarol, Carol), (atBob, Bob));
        Block(Bob, (bobs, atBob));
        Block(Carol, (carols, atCarol));
        var blocks = _game.Record<CreatureBlocksEvent>();

        await _game.RunTurnAsync(Alice);

        blocks.Select(b => b.Blocker).Should().Equal(bobs, carols);
        atBob.Zone.Should().Be(ZoneType.Graveyard);
        atCarol.Zone.Should().Be(ZoneType.Graveyard);
        Bob.LifeTotal.Should().Be(20);
        Carol.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task TrampleAndFirstStrike_AcrossTwoDefenders()
    {
        // CR 702.19b, 702.7b, 802.5 — the trampler's excess goes to the player
        // it attacks; the first striker kills its blocker before it deals damage.
        var dreadmaw = Creature(Alice, "Colossal Dreadmaw");
        var knight = Creature(Alice, "Youthful Knight");
        var bobs = Creature(Bob);
        var carols = Creature(Carol, "Savannah Lions");
        Attack((dreadmaw, Bob), (knight, Carol));
        Block(Bob, (bobs, dreadmaw));
        Block(Carol, (carols, knight));

        await _game.RunTurnAsync(Alice);

        Bob.LifeTotal.Should().Be(16, "6 power less 2 lethal on the Bears");
        Carol.LifeTotal.Should().Be(20);
        carols.Zone.Should().Be(ZoneType.Graveyard);
        knight.Zone.Should().Be(ZoneType.Battlefield, "the Lions died before dealing damage");
    }

    [Fact]
    public async Task APlaneswalkerAndItsController_AreAttackedSideBySide()
    {
        // CR 508.1b, 802.3.
        var walker = (Permanent)_game.Enter(Bob, "Jace Beleren");
        var atWalker = Creature(Alice);
        var atBob = Creature(Alice, "Hill Giant");
        var atCarol = Creature(Alice, "Savannah Lions");
        Request(atWalker).DefendersFor(atWalker).Should().Equal(Bob, walker, Carol, Dave);
        Attack((atWalker, walker), (atBob, Bob), (atCarol, Carol));

        await _game.RunTurnAsync(Alice);

        walker.GetEffectiveLoyalty().Should().Be(1, "3 loyalty less the Bears' 2");
        Bob.LifeTotal.Should().Be(17);
        Carol.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task ADefenderWhoLosesToFirstStrikeDamage_IsDealtNoMore()
    {
        // CR 510.4, 704.5a, 800.4e — Dave leaves between the two damage steps.
        Dave.LoseLife(18);
        var knight = Creature(Alice, "Youthful Knight");
        var giant = Creature(Alice, "Hill Giant");
        var atBob = Creature(Alice);
        Attack((knight, Dave), (giant, Dave), (atBob, Bob));
        var damage = _game.Record<CombatDamageDealtEvent>();

        await _game.RunTurnAsync(Alice);

        Dave.HasLost.Should().BeTrue();
        Dave.LifeTotal.Should().Be(0, "the Hill Giant assigned nothing to a player who had left");
        damage.Should().NotContain(d => ReferenceEquals(d.Source, giant));
        Bob.LifeTotal.Should().Be(18, "the rest of the combat goes on");
    }

    [Fact]
    public async Task BlockersAssignDamage_PlayerByPlayerInApnapOrder()
    {
        // CR 510.1d, 802.5 — whatever order their attackers are in, Bob's
        // blocker is assigned before Carol's.
        var atCarol = Creature(Alice);
        var atBob = Creature(Alice);
        var carols = Creature(Carol, "Hill Giant");
        var bobs = Creature(Bob, "Hill Giant");

        var assigned = await CombatDamageAssignment.AssignAsync(
            [
                new CombatDamageAssignment.AttackingCreature(atCarol, Carol, [carols], WasBlocked: true),
                new CombatDamageAssignment.AttackingCreature(atBob, Bob, [bobs], WasBlocked: true),
            ],
            _ => true, defendingPlayers: [Bob, Carol, Dave]);

        assigned.Select(a => a.Source).Should().Equal(atCarol, atBob, bobs, carols);
    }
}
