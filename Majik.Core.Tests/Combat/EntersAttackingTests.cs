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

namespace Majik.Core.Tests.Combat;

/// <summary>#4431 — <see cref="EntersAttacking"/> at the rules' edges
/// (CR 506.3, 508.4, 509.4).</summary>
public sealed class EntersAttackingTests
{
    private readonly Player _alice = new("Alice", 20);
    private readonly Player _bob = new("Bob", 20);
    private readonly Player _carol = new("Carol", 20);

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
    private void AliceAttacks() =>
        CombatMembershipRegistryProvider.Current.BeginCombat(_alice, _bob, new[] { _alice, _bob, _carol });

    private Planeswalker Walker(Player owner)
    {
        var walker = new Planeswalker("Walker", "{3}", 4) { Owner = owner, Controller = owner };
        walker.SetZone(ZoneType.Battlefield);
        owner.Zones.Battlefield.AddCard(walker);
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
        agent.Offered[0][0].Should().BeSameAs(_bob, "the player the combat is against is the default");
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
        CombatMembershipRegistryProvider.Current.Attacking().Should().BeEmpty();
    }

    [Fact]
    public async Task UnderAPlayerWhoIsNotAttacking_ItIsNotAttacking()
    {
        AliceAttacks();

        var tokens = await EntersAttacking.CreateTokensAsync(Resolving(), _bob, Soldier);

        LiveAttack.DefenderOf(tokens.Single()).Should().BeNull("CR 506.3b");
        CombatMembershipRegistryProvider.Current.Attacking().Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheNamedDefenderIsGone_ItIsNotAttacking()
    {
        var walker = Walker(_bob);
        AliceAttacks();
        _bob.Zones.Battlefield.RemoveCard(walker);
        walker.SetZone(ZoneType.Graveyard);
        var ninja = new Creature("Ninja", "{1}", 1, 1) { Owner = _alice, Controller = _alice };

        await EntersAttacking.PutAsync(Resolving(), ninja, () =>
        {
            ninja.SetZone(ZoneType.Battlefield);
            _alice.Zones.Battlefield.AddCard(ninja);
        }, defender: walker);

        ninja.IsTapped.Should().BeTrue();
        LiveAttack.DefenderOf(ninja).Should().BeNull("CR 508.4b");
    }

    [Fact]
    public void Block_NeedsACreatureThatIsStillAttacking()
    {
        var attacker = new Creature("Ogre", "{3}", 3, 3) { Owner = _alice, Controller = _alice };
        var blocker = new Creature("Cat", "{1}", 1, 1) { Owner = _bob, Controller = _bob };
        attacker.SetZone(ZoneType.Battlefield);
        blocker.SetZone(ZoneType.Battlefield);
        AliceAttacks();

        EntersAttacking.Block(blocker, attacker);
        CombatMembershipRegistryProvider.Current.PutBlocking().Should().BeEmpty("it is not attacking (CR 506.3c)");

        CombatMembershipRegistryProvider.Current.RecordAttacker(attacker);
        EntersAttacking.Block(blocker, attacker);
        CombatMembershipRegistryProvider.Current.PutBlocking().Should().ContainSingle();
        CombatMembershipRegistryProvider.Current.IsBlocking(blocker).Should().BeTrue();
    }
}
