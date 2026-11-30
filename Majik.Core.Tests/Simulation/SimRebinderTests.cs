using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Simulation;
using Xunit;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #4148 — the rebinder that gives a simulated copy its own behaviour. A
/// closure captures, as factories' closures do, the card it was built for,
/// its controller, a service and a mutable local; in the copy every one is
/// the copy's: the copy's card, the copy's player, the copy's service, and a
/// counter of its own that starts where the live one was.
/// </summary>
public sealed class SimRebinderTests
{
    private sealed record Seen(ICard Card, Player Player, IEventBus Bus, int Count);

    private static (Land Live, Land Copy, Player LivePlayer, Player CopyPlayer, SimServices Services, SimRebinder Rebinder) World()
    {
        var livePlayer = new Player("Alice");
        var copyPlayer = new Player("Alice");
        var live = new Land("Sunbaked Canyon");
        var copy = (Land)live.CloneForSim();
        var services = new SimServices(GameServices.Scratch(), null!);
        var rebinder = new SimRebinder(
            new Dictionary<Guid, ICard> { [live.InstanceId] = copy },
            new Dictionary<Player, Player> { [livePlayer] = copyPlayer },
            services);
        return (live, copy, livePlayer, copyPlayer, services, rebinder);
    }

    [Fact]
    public void AClosure_IsRebound_ToTheCopysCardPlayerAndService_AndItsLocalIsCopiedNotShared()
    {
        var (live, copy, livePlayer, copyPlayer, services, rebinder) = World();
        IEventBus liveBus = new EventBus();
        var counter = 0;
        Func<Seen> body = () => new Seen(live, livePlayer, liveBus, ++counter);
        body(); // the live game used it once: counter is 1

        var copied = (Func<Seen>)rebinder.Rebind(body)!;

        var inCopy = copied();
        inCopy.Card.Should().BeSameAs(copy);
        inCopy.Player.Should().BeSameAs(copyPlayer);
        inCopy.Bus.Should().BeSameAs(services.Services.EventBus);
        inCopy.Count.Should().Be(2, "the copy's counter starts where the live one was");
        counter.Should().Be(1, "the copy's counter is its own: the live local is untouched");

        body().Count.Should().Be(2, "the live closure goes on with the live counter");
        copied().Count.Should().Be(3);
        body().Card.Should().BeSameAs(live);
    }

    [Fact]
    public void TwoClosuresSharingALocal_StillShareOneCopyOfIt()
    {
        var (_, _, _, _, _, rebinder) = World();
        var activatedThisTurn = false;
        Action activate = () => activatedThisTurn = true;
        Func<bool> canActivate = () => !activatedThisTurn;

        var copyActivate = (Action)rebinder.Rebind(activate)!;
        var copyCanActivate = (Func<bool>)rebinder.Rebind(canActivate)!;
        copyActivate();

        copyCanActivate().Should().BeFalse("both closures of the copy share the copy's local");
        canActivate().Should().BeTrue("the live local is untouched");
    }

    [Fact]
    public void AnAbilityObject_IsCopied_WithItsSourceAndControllerRebound()
    {
        var (live, copy, livePlayer, copyPlayer, _, rebinder) = World();
        var ability = new ManaAbility(live, livePlayer, Majik.Core.ValueObjects.ManaCost.Parse("{R}"),
            canActivateCheck: () => !live.IsTapped, additionalCostPayer: p => p.LoseLife(1));

        var copied = (ManaAbility)rebinder.Rebind(ability)!;

        copied.Should().NotBeSameAs(ability);
        copied.Source.Should().BeSameAs(copy);
        copied.Controller.Should().BeSameAs(copyPlayer);
        copied.Activate();
        copy.IsTapped.Should().BeTrue();
        copyPlayer.LifeTotal.Should().Be(19);
        live.IsTapped.Should().BeFalse("paying the copy's cost leaves the live land alone");
        livePlayer.LifeTotal.Should().Be(20, "and the live player's life");
    }

    [Fact]
    public void ATypeNoOneClassified_IsUnknown_SoTheGuardFails()
    {
        SimRebinder.Classify(typeof(System.Net.Http.HttpClient)).Should().Be(SimRebinder.Kind.Unknown);
        SimRebinder.Classify(typeof(EventBus)).Should().Be(SimRebinder.Kind.Service);
        SimRebinder.Classify(typeof(StateBasedActions)).Should().Be(SimRebinder.Kind.Service);
        SimRebinder.Classify(typeof(string)).Should().Be(SimRebinder.Kind.Leaf);
        SimRebinder.Classify(typeof(Land)).Should().Be(SimRebinder.Kind.Card);
        SimRebinder.Classify(typeof(ManaAbility)).Should().Be(SimRebinder.Kind.Copy);
    }
}
