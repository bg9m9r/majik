using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Game.Activating;

/// <summary>
/// What activating on the stages of casting changes or must keep, in real games
/// (#4605): the order of the announcements (CR 601.2b-c), loyalty abilities
/// targeting like any ability (CR 606.1, 702.21a), and mana abilities not being
/// proposals at all (CR 605.3).
/// </summary>
public sealed class ActivationRulesInAGameTests : IDisposable
{
    private readonly TestGame _game = new();
    public ActivationRulesInAGameTests() => _game.SetTurn(Alice);
    public void Dispose() => _game.Dispose();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;
    private Majik.Core.Stack.Stack Stack => _game.Services.Stack;

    public class PromptLog : DispatchProxy
    {
        internal IPlayerAgent Inner = null!;
        internal readonly List<string> Asked = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name.StartsWith("Choose", StringComparison.Ordinal)) Asked.Add(method.Name);
            return method.Invoke(Inner, args);
        }
    }

    private List<string> LogPrompts()
    {
        var agent = DispatchProxy.Create<IPlayerAgent, PromptLog>();
        var log = (PromptLog)(object)agent;
        log.Inner = _game.Script(Alice);
        _game.SetAgent(Alice, agent);
        return log.Asked;
    }

    [Fact]
    public async Task XIsAnnouncedBeforeTargets_AndThePaymentComesLast()
    {
        var source = _game.Place(Alice, new Artifact("Test Rod", ""));
        var ability = new ActivatedAbility(source, Alice, costs: [new ManaCostCost("X")],
            targetRequests: [new TargetRequest("target player", 1, 1, new object[] { Bob })]);
        var mountain = _game.Place(Alice, "Mountain");
        _game.Script(Alice).QueueX(1);
        _game.Script(Alice).QueueTargets([Bob]);
        _game.Script(Alice).QueueManaFrom(mountain);
        var asked = LogPrompts();

        (await _game.ActivateAsync(Alice, ability)).Should().BeTrue();

        asked.Should().Equal(
            nameof(IPlayerAgent.ChooseXAsync),
            nameof(IPlayerAgent.ChooseTargetsAsync),
            nameof(IPlayerAgent.ChoosePaymentAsync));
    }

    [Fact]
    public async Task ALoyaltyAbilityThatTargetsAWardedCreature_TriggersWard()
    {
        // Tolarian Terror: ward {2}. Alice has no mana for it.
        var teferi = _game.Place(Alice, "Teferi, Hero of Dominaria");
        var terror = _game.Place(Bob, "Tolarian Terror");
        var minusThree = teferi.Abilities.OfType<LoyaltyAbility>().Single(a => a.LoyaltyChange == -3);
        var targeted = _game.Record<TargetsChosenEvent>();
        _game.Script(Alice).QueueTargets([terror]);

        (await _game.ActAsync(Alice, new PriorityAction.ActivateLoyaltyAbility(minusThree, []))).Should().BeTrue();
        targeted.Should().ContainSingle();
        await _game.ResolveAsync();

        terror.Zone.Should().Be(ZoneType.Battlefield, "ward countered the ability (CR 702.21a)");
        Stack.Count.Should().Be(0);
    }

    [Fact]
    public async Task AManaAbility_DoesNotUseTheStack()
    {
        // CR 605.3a-b.
        var mountain = (Permanent)_game.Place(Alice, "Mountain");
        var activated = _game.Record<AbilityActivatedEvent>();
        var produced = _game.Record<ManaAbilityActivatedEvent>();
        var mana = mountain.Abilities.OfType<ManaAbility>().Single();

        (await _game.ActAsync(Alice, new PriorityAction.ActivateManaAbility(mountain, mana))).Should().BeTrue();

        Stack.Count.Should().Be(0);
        activated.Should().BeEmpty();
        produced.Should().ContainSingle();
        Alice.ManaPool.Red.Should().Be(1);
    }

    [Fact]
    public async Task ManaAbilitiesActivatedToPayAnActivation_ResolveAtOnce()
    {
        var source = _game.Place(Alice, new Artifact("Test Rod", ""));
        var ability = new ActivatedAbility(source, Alice, costs: [new ManaCostCost("1")]);
        var mountain = (Permanent)_game.Place(Alice, "Mountain");
        _game.Script(Alice).QueueManaFrom(mountain);

        (await _game.ActivateAsync(Alice, ability)).Should().BeTrue();

        mountain.IsTapped.Should().BeTrue();
        Alice.ManaPool.IsEmpty.Should().BeTrue();
        Stack.Count.Should().Be(1, "only the ability: the mana ability never was there");
    }
}
