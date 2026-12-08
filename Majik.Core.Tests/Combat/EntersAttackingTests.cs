using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Tests.Helpers;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Combat;

/// <summary>#4431 — <see cref="EntersAttacking"/> at the rules' edges
/// (CR 506.3, 508.4, 509.4).</summary>
public sealed class EntersAttackingTests
{
    private readonly TestGame _game = new(carol: new());
    private Player _alice => _game.Alice;
    private Player _bob => _game.Bob;
    private Player _carol => _game.Carol;

    private static readonly TokenFactory.TokenSpec Soldier = new(Name: "Soldier", Power: 1, Toughness: 1);

    private sealed class Chooses(Func<IReadOnlyList<object>, object> pick) : DelegatingAgent
    {
        public List<IReadOnlyList<object>> Offered { get; } = new();

        public override Task<IReadOnlyList<object>> ChooseAsync(
            GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        {
            Offered.Add(req.Candidates!);
            return Task.FromResult<IReadOnlyList<object>>(new[] { pick(req.Candidates!) });
        }
    }

    private ResolutionContext Resolving(IPlayerAgent? agent = null) =>
        ResolutionContext.For(
            _alice, agent, ContextResolve.Game(_alice, _alice, _bob, _carol), chosenTargets: null);

    /// <summary>Alice attacks Bob in a three-player game.</summary>
    private void AliceAttacks()
    {
        var declared = new Creature("Declared", "{1}", 1, 1) { Owner = _alice, Controller = _alice };
        _game.Place(_alice, declared);
        LiveAttack.Declare(_alice, _bob, declared);
    }

    private CombatState? Combat => _game.Game.Combat;

    /// <summary>The creatures put onto the battlefield attacking (CR 508.4).</summary>
    private IEnumerable<Permanent> PutAttacking() =>
        Combat?.AttackingCreatures().Where(a => Combat.AttackOf(a) is { Declared: false }) ?? [];

    private Planeswalker Walker(Player owner)
    {
        var walker = new Planeswalker("Walker", "{3}", 4) { Owner = owner, Controller = owner };
        _game.Place(owner, walker);
        return walker;
    }

    [Fact]
    public async Task TheControllerChoosesAnyOpponentOrTheirPlaneswalker()
    {
        var walker = Walker(_carol);
        AliceAttacks();
        var agent = new Chooses(_ => walker);

        var tokens = await EntersAttacking.CreateTokensAsync(Resolving(agent), _alice, Soldier, 2);

        agent.Offered.Should().HaveCount(2, "each token's defender is chosen separately (CR 508.4)");
        agent.Offered[0].Should().BeEquivalentTo(new object[] { _bob, _carol, walker });
        agent.Offered[0][0].Should().BeSameAs(_bob, "the first defending player in turn order is the default");
        tokens.Should().OnlyContain(t => t.IsTapped);
        tokens.Select(LiveAttack.DefenderOf).Should().OnlyContain(d => ReferenceEquals(d, walker));
    }

    [Fact]
    public async Task AttackingThatPlayer_OffersOnlyThatPlayerAndTheirPlaneswalkers()
    {
        var walker = Walker(_carol);
        Walker(_bob);
        AliceAttacks();
        var agent = new Chooses(offered => offered[0]);

        var tokens = await EntersAttacking.CreateTokensAsync(
            Resolving(agent), _alice, Soldier, against: _carol);

        agent.Offered.Single().Should().BeEquivalentTo(new object[] { _carol, walker });
        LiveAttack.DefenderOf(tokens.Single()).Should().BeSameAs(_carol);
    }

    [Fact]
    public async Task WithNoCombat_ItEntersTappedAndNotAttacking()
    {
        var tokens = await EntersAttacking.CreateTokensAsync(Resolving(), _alice, Soldier);

        tokens.Single().Zone.Should().Be(ZoneType.Battlefield);
        tokens.Single().IsTapped.Should().BeTrue("it still enters tapped (CR 110.5b)");
        Combat.Should().BeNull("no creature is attacking");
        tokens.Single().IsAttacking().Should().BeFalse();
    }

    [Fact]
    public async Task UnderAPlayerWhoIsNotAttacking_ItIsNotAttacking()
    {
        AliceAttacks();

        var tokens = await EntersAttacking.CreateTokensAsync(Resolving(), _bob, Soldier);

        LiveAttack.DefenderOf(tokens.Single()).Should().BeNull("CR 506.3b");
        tokens.Single().IsAttacking().Should().BeFalse();
        PutAttacking().Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheNamedDefenderIsGone_ItIsNotAttacking()
    {
        var walker = Walker(_bob);
        AliceAttacks();
        _game.Services.Zones.MoveCard(walker, ZoneType.Battlefield, ZoneType.Graveyard);
        var ninja = new Creature("Ninja", "{1}", 1, 1) { Owner = _alice, Controller = _alice };

        await EntersAttacking.PutAsync(Resolving(), ninja, () =>
        {
            _game.Place(_alice, ninja);
        }, defender: walker);

        ninja.IsTapped.Should().BeTrue();
        LiveAttack.DefenderOf(ninja).Should().BeNull("CR 508.4b");
    }

    [Fact]
    public void Block_NeedsACreatureThatIsStillAttacking()
    {
        var attacker = new Creature("Ogre", "{3}", 3, 3) { Owner = _alice, Controller = _alice };
        var blocker = new Creature("Cat", "{1}", 1, 1) { Owner = _bob, Controller = _bob };
        _game.Place(_alice, attacker);
        _game.Place(_bob, blocker);
        AliceAttacks();

        EntersAttacking.Block(blocker, attacker);
        Combat!.Blocks.Should().BeEmpty("it is not attacking (CR 506.3d)");

        LiveAttack.Declare(_alice, _bob, attacker);
        EntersAttacking.Block(blocker, attacker);
        Combat.Blocks.Should().ContainSingle().Which.Declared.Should().BeFalse("CR 509.4");
        blocker.IsBlocking().Should().BeTrue();
        attacker.IsBlocked().Should().BeTrue("CR 509.1h");
    }

    [Fact]
    public void Block_NeedsAnAttackerThatAttacksTheBlockersController()
    {
        // CR 506.3d — the creature it would block attacks another player: it
        // enters, and is never a blocking creature.
        var attacker = new Creature("Ogre", "{3}", 3, 3) { Owner = _alice, Controller = _alice };
        var carols = new Creature("Cat", "{1}", 1, 1) { Owner = _carol, Controller = _carol };
        var bobs = new Creature("Dog", "{1}", 1, 1) { Owner = _bob, Controller = _bob };
        _game.Place(_alice, attacker);
        _game.Place(_carol, carols);
        _game.Place(_bob, bobs);
        LiveAttack.Declare(_alice, _bob, attacker);

        EntersAttacking.Block(carols, attacker);
        carols.IsBlocking().Should().BeFalse("the Ogre is attacking Bob, not Carol");
        attacker.IsBlocked().Should().BeFalse();

        EntersAttacking.Block(bobs, attacker);
        bobs.IsBlocking().Should().BeTrue();
    }
}
