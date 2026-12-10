using Majik.Core.Zones;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Simulation;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #4148 — the rebinder that gives a simulated copy its own behaviour. A
/// closure captures, as factories' closures do, the card it was built for,
/// its controller, a service and a mutable local; in the copy every one is
/// the copy's: the copy's card, the copy's player, the copy's service, and a
/// counter of its own that starts where the live one was.
/// </summary>
[Trait("Category", "Guard")]
public sealed class SimRebinderTests
{
    private readonly TestGame _game = new();

    private sealed record Seen(ICard Card, Player Player, IEventBus Bus, int Count);

    private (Land Live, Land Copy, Player LivePlayer, Player CopyPlayer, SimServices Services, SimRebinder Rebinder) World()
    {
        var livePlayer = _game.Alice;
        var copyPlayer = _game.Bob;
        var live = new Land("Sunbaked Canyon");
        var copy = (Land)live.CloneForSim();
        var services = new SimServices(GameBuilder.BuildDetached().Services);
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
        var liveBus = _game.Services.EventBus;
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

    [Theory]
    [InlineData("leaves the library")]
    [InlineData("abilities read")]
    [InlineData("copied again")]
    public void ALibraryCardsCopy_IsBoundBeforeAnythingCanReachItsBehaviour(string when)
    {
        var alice = _game.Alice;
        var land = new Land("Sunbaked Canyon");
        land.AddAbility(new ManaAbility(land, alice, Majik.Core.ValueObjects.ManaCost.Parse("{R}"),
            canActivateCheck: () => !land.IsTapped, additionalCostPayer: p => p.LoseLife(1)));
        _game.Place(alice, land, ZoneType.Library);

        var copy = GameStateCloner.Clone([alice]);
        var copyAlice = copy.Players.Single();
        var copyLand = (Land)copyAlice.Zones.Library.GetCards().Single();

        ManaAbility ability;
        switch (when)
        {
            case "leaves the library":
                // CR 110.5d — onto the battlefield, where its {T} ability can
                // be activated (a land in hand can't be tapped, #4616).
                copyAlice.Zones.Library.RemoveCard(copyLand);
                copyAlice.Zones.Battlefield.AddCard(copyLand);
                ability = (ManaAbility)copyLand.Abilities.Single();
                break;
            case "abilities read":
                ability = (ManaAbility)copyLand.Abilities.Single();
                break;
            default:
                var again = GameStateCloner.Clone(copy.Players);
                copyAlice = again.Players.Single();
                copyLand = (Land)copyAlice.Zones.Library.GetCards().Single();
                ability = (ManaAbility)copyLand.Abilities.Single();
                break;
        }

        ability.Source.Should().BeSameAs(copyLand);
        ability.Controller.Should().BeSameAs(copyAlice);
        ability.Activate();
        copyAlice.LifeTotal.Should().Be(19);
        alice.LifeTotal.Should().Be(20);
        land.IsTapped.Should().BeFalse();
    }

    [Fact]
    public void ASideTableEntryKeyedByACopiedObject_IsCarriedToTheCopy()
    {
        var (live, copy, livePlayer, copyPlayer, services, rebinder) = World();
        Action<Player> pay = ManaAbilityCosts.Declared(ManaAbilityCosts.DeclaredFor(ManaAbilityCosts.PayLife(2))!,
            p => { if (live.IsTapped) p.LoseLife(2); });
        var copiedPay = (Action<Player>)rebinder.Rebind(pay)!;
        copiedPay.Should().NotBeSameAs(pay);
        ManaAbilityCosts.DeclaredFor(copiedPay).Should().NotBeNull("the copy's payer declares the life it costs");
        ManaAbilityCosts.DeclaredFor(copiedPay)!.Life.Should().Be(2);

        var liveEffects = _game.Services.Effects;
        var creature = new Creature("Monastery Swiftspear", "{R}", 1, 2) { Controller = livePlayer, Owner = livePlayer };
        var prowess = Majik.Core.Keywords.ProwessFactory.Build(creature, liveEffects);
        var copyServices = new SimServices(GameBuilder.BuildDetached().Services);
        var rebinder2 = new SimRebinder(new Dictionary<Guid, ICard>(), new Dictionary<Player, Player> { [livePlayer] = copyPlayer },
            copyServices);
        var copiedProwess = (TriggeredAbility)rebinder2.Rebind(prowess)!;
        copiedProwess.Should().NotBeSameAs(prowess);
        Majik.Core.Keywords.ProwessFactory.PumpsOn(copiedProwess, liveEffects).Should().BeFalse();
        Majik.Core.Keywords.ProwessFactory.PumpsOn(copiedProwess, copyServices.Services.Effects).Should().BeTrue(
            "the copy's prowess pumps on the copy's layers service");
    }

    [Fact]
    public void AZone_IsTheCopyPlayersZone_NeverADuplicate()
    {
        var alice = _game.Alice;
        var land = new Land("Sunbaked Canyon");
        _game.Place(alice, land);
        var liveHand = alice.Zones.Hand;
        land.AddAbility(new ManaAbility(land, alice, Majik.Core.ValueObjects.ManaCost.Parse("{R}"),
            canActivateCheck: () => liveHand.GetCards().Count() >= 0));

        var copy = GameStateCloner.Clone([alice]);
        var copyAlice = copy.Players.Single();
        var copyLand = (Land)copyAlice.Zones.Battlefield.GetCards().Single();

        copyLand.HeldBy.Should().BeSameAs(copyAlice.Zones.Battlefield, "a copied card is held by the copy's zone it is in");
        var rebinder = new SimRebinder(copy.CardMap, copy.PlayerMap);
        rebinder.Rebind(liveHand).Should().BeSameAs(copyAlice.Zones.Hand, "a captured live zone is the copy player's zone of that type");
        rebinder.Rebind(alice.Zones).Should().BeSameAs(copyAlice.Zones);
        rebinder.Rebind(copyAlice.Zones.Exile).Should().BeSameAs(copyAlice.Zones.Exile, "the copy's own zone stays itself");
    }

    /// <summary>
    /// Every engine type the rebinder shares as immutable is immutable: it has
    /// no instance field, or it passes the deep-immutability rule (every field
    /// readonly, of a sealed or struct immutable type), or it is one of the
    /// listed value types whose every field, at every level, is readonly. The
    /// card repository is one listed exception (read-only after load). A
    /// <c>[GeneratedRegex]</c> type is the other: it is a <c>Regex</c>, which
    /// the rebinder already shares, emitted into this assembly.
    /// Marking a mutable type (an effect) immutable fails here.
    /// </summary>
    [Fact]
    public void EveryTypeSharedAsImmutable_IsImmutable()
    {
        var wrong = new List<string>();
        foreach (var t in typeof(SimRebinder).Assembly.GetTypes())
        {
            if (t.ContainsGenericParameters || t.IsInterface || t.IsAbstract && t.IsSealed) continue;
            if (SimRebinder.Classify(t) != SimRebinder.Kind.Leaf) continue;
            if (SimRebinder.Fields(t).Length == 0) continue;
            if (typeof(ICardRepository).IsAssignableFrom(t)) continue;
            // A card definition is checked by DefinitionDataTests: init-only, and no game object in it.
            if (typeof(Majik.Core.Definitions.IDefinitionData).IsAssignableFrom(t)) continue;
            // A Regex is immutable and thread-safe by contract (the Regex class
            // documentation): its fields are not readonly only because the
            // constructor of a derived class assigns them, which is what the
            // [GeneratedRegex] source generator emits. Matching state lives in
            // a RegexRunner rented per call, never in the Regex. A generated
            // Regex is the same object as `new Regex(...)`, which the sweep
            // never sees because that type is not in this assembly.
            if (typeof(System.Text.RegularExpressions.Regex).IsAssignableFrom(t)) continue;
            if (SimRebinder.IsDeeplyImmutable(t)) continue;
            if ((t == typeof(Majik.Core.ValueObjects.ManaCost) || t == typeof(Majik.Core.ValueObjects.ManaPool)) && AllReadonly(t)) continue; // values; ManaCost also memoises its hybrid resolutions (derived, the same for every reader)
            wrong.Add(t.FullName!);
        }
        wrong.Should().BeEmpty("a type shared by every copy as immutable must be immutable (#4148)");
    }

    /// <summary>Writable fields that only memoise a value derived from the readonly ones.</summary>
    private static readonly HashSet<string> DerivedCaches = ["_hybridResolutions"];

    private static bool AllReadonly(Type t)
    {
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            foreach (var f in c.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                         | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                if (!f.IsInitOnly && !DerivedCaches.Contains(f.Name)) return false;
        return true;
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
