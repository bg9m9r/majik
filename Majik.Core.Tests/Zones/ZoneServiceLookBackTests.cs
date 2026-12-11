using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #5344, #5315 — the abilities of cards that moved in one simultaneous event
/// read the game state named by their condition (CR 603.6a, 603.10a).
/// A sacrifice announces itself whoever makes it (CR 701.21a).
/// </summary>
public sealed class ZoneServiceLookBackTests
{
    private readonly TestGame _game = new();

    private Player Alice => _game.Alice;

    /// <summary>A watcher (on the battlefield unless told): it triggers on a move that matches
    /// <paramref name="watches"/>.</summary>
    private TriggeredAbility Watcher(Card source, ITriggerCondition watches, ZoneType activeIn = ZoneType.Battlefield)
    {
        var ability = new TriggeredAbility(
            source: source,
            controller: Alice,
            condition: watches,
            effects: new IEffect[] { new Effect("watch", () => { }) },
            activeZones: new[] { activeIn });
        source.AddAbility(ability);
        _game.Services.Triggers.RegisterTriggeredAbility(ability);
        return ability;
    }

    private int Pending => _game.Services.Triggers.PendingCount;

    [Fact]
    public void AMoveThatDoesNotLookBack_IsStillJudgedAfterTheEvent()
    {
        // A card put into the graveyard from exile is none of the kinds: a watcher that
        // left the battlefield with it did not see it (CR 603.6a).
        var watcher = _game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var exiled = _game.Place(Alice, "Memnite", ZoneType.Exile);
        Watcher(watcher, Triggers.OnPutIntoGraveyardFromAnywhere((e, _) => e.FromZone == ZoneType.Exile));

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(watcher, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(exiled, ZoneType.Graveyard);
        }

        Pending.Should().Be(0);
    }

    [Fact]
    public void ACardEnteringFromAGraveyard_IsNotSeenByAnAbilityOfACardThatLeftTheGraveyardInTheSameEvent()
    {
        // Prized Amalgam in a mass reanimation (#5364): a graveyard card's "whenever a creature
        // enters from a graveyard" is judged after the event (CR 603.6a). The card that left the
        // graveyard in it sees no entry; one that stayed there sees it.
        var leaver = _game.Place(Alice, "Memnite", ZoneType.Graveyard);
        var stayer = _game.Place(Alice, "Ornithopter", ZoneType.Graveyard);
        var entering = _game.Place(Alice, "Grizzly Bears", ZoneType.Graveyard);
        var entersFromAGraveyard = new EventTriggerCondition<CardMovedEvent>((e, _) =>
            e.FromZone == ZoneType.Graveyard && e.ToZone == ZoneType.Battlefield && ReferenceEquals(e.Card, entering));
        var leaverSees = Watcher(leaver, entersFromAGraveyard, ZoneType.Graveyard);
        var stayerSees = Watcher(stayer, entersFromAGraveyard, ZoneType.Graveyard);
        var fired = new List<ITriggeredAbility>();
        _game.Services.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e => fired.Add(e.Ability));

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(leaver, ZoneType.Exile);
            _game.Services.Zones.MoveCardTo(entering, ZoneType.Battlefield);
        }

        Pending.Should().Be(1, "only the card still in the graveyard sees the entry");
        fired.Should().ContainSingle().Which.Should().BeSameAs(stayerSees);
        fired.Should().NotContain(leaverSees);
    }

    [Fact]
    public async Task InsidiousRootsSeesACardLeaveTheGraveyardInTheSameEventAndAnEntersWatcherDoesNot()
    {
        var leaving = (Permanent)_game.Place(Alice, "Insidious Roots", ZoneType.Battlefield);
        leaving.ChangeController(_game.Bob);
        var entering = _game.Place(_game.Bob, "Memnite", ZoneType.Graveyard);
        Watcher(leaving, Triggers.OnAnyCreatureEntersBattlefield());
        var firings = _game.Record<TriggeredAbilityTriggeredEvent>();

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(leaving, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(entering, ZoneType.Battlefield);
        }

        var fired = (TriggeredAbility)firings.Should().ContainSingle().Subject.Ability;
        fired.Source.Should().BeSameAs(leaving);
        fired.Condition.ZoneTiming.Should().Be(ZoneTriggerTiming.LookBack);
        fired.Controller.Should().BeSameAs(_game.Bob);
        await fired.ResolveAsync(null, _game.Context(_game.Bob));
        _game.Bob.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Plant");
        Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Plant");
    }

    [Theory]
    [InlineData(ZoneType.Command, ZoneType.Hand, 1)]
    [InlineData(ZoneType.Command, ZoneType.Library, 1)]
    [InlineData(ZoneType.Hand, ZoneType.Library, 0)]
    public void AVisibleObjectEnteringAHiddenZone_IsSeenByTheWatcherThatLeft(
        ZoneType from, ZoneType to, int expected)
    {
        var watcher = _game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var moving = _game.Place(Alice, "Memnite", from);
        Watcher(watcher, Triggers.OnVisibleObjectPutIntoHandOrLibrary((e, _) => ReferenceEquals(e.Card, moving)));

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(watcher, ZoneType.Exile);
            _game.Services.Zones.MoveCardTo(moving, to);
        }

        Pending.Should().Be(expected);
        moving.Zone.Should().Be(to);
    }

    [Theory]
    [InlineData(ZoneType.Battlefield)]
    [InlineData(ZoneType.Library)]
    [InlineData(ZoneType.Hand)]
    public async Task PlanarVoidExilesAnotherCardThatArrivedInAGraveyard(ZoneType from)
    {
        // Planar Void is used here as a fixture for the shared watcher wording.
        var planarVoid = _game.Place(Alice, "Planar Void", ZoneType.Battlefield);
        var other = _game.Place(_game.Bob, "Memnite", from);
        var ability = new TriggeredAbility(
            source: planarVoid,
            controller: Alice,
            condition: Triggers.OnPutIntoGraveyardFromAnywhere((e, a) =>
            {
                if (ReferenceEquals(e.ArrivedCard, a.Source) || e.ArrivedCard is not Card arrived
                    || arrived is Permanent { IsToken: true }) return false;
                ((TriggeredAbility)a).SetTriggeringObject(arrived, arrived.Ref);
                return true;
            }),
            effects: [Effect.WithContext("Exile that card", ctx =>
            {
                if (ctx.TriggeringCardIsStillThatCard(other, ZoneType.Graveyard))
                    _game.Services.Zones.MoveCardTo(other, ZoneType.Exile);
            })]);
        planarVoid.AddAbility(ability);
        _game.Services.Triggers.RegisterTriggeredAbility(ability);
        var firings = _game.Record<TriggeredAbilityTriggeredEvent>();

        _game.Services.Zones.MoveCardTo(other, ZoneType.Graveyard);

        firings.Should().ContainSingle().Which.Ability.Should().BeSameAs(ability);
        await ability.ResolveAsync(null, _game.Context());
        other.Zone.Should().Be(ZoneType.Exile);
    }

    // -----------------------------------------------------------------------
    // #5315 — a sacrifice announces itself, however it is made.
    // -----------------------------------------------------------------------

    private static readonly (string Name, Action<TestGame, Permanent> Sacrifice)[] Ways =
    [
        ("Fx.Sacrifice(card)", (_, p) => Fx.Sacrifice(p)),
        ("Fx.MoveToGraveyard(card, Sacrifice)", (_, p) => Fx.MoveToGraveyard(p, ZoneMoveReason.Sacrifice)),
        ("SacrificeSelfCost", (g, p) => new SacrificeSelfCost(p).Pay(g.Alice, g.Services.EventBus)),
        ("AdditionalCost.Sacrifice", (g, p) => AdditionalCost.Sacrifice(p).Pay(g.Alice, g.Services.EventBus)),
        ("SacrificeCostHelper (the Sacrifice*Cost family)", (g, p) => SacrificeCostHelper.Sacrifice(g.Alice, p)),
    ];

    public static IEnumerable<object[]> EverySacrifice() => Ways.Select((w, i) => new object[] { i, w.Name });

    [Theory]
    [MemberData(nameof(EverySacrifice))]
    public void EverySacrifice_IsAnnouncedOnce_ByTheGame(int way, string name)
    {
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var sacrificed = _game.Record<PermanentSacrificedEvent>();

        Ways[way].Sacrifice(_game, bears);

        bears.Zone.Should().Be(ZoneType.Graveyard, name);
        var announced = sacrificed.Should().ContainSingle(name).Subject;
        announced.SacrificedCard.Should().BeSameAs(bears);
        announced.SacrificingPlayer.Should().BeSameAs(Alice);
        announced.WasToken.Should().BeFalse();
    }

    [Fact]
    public void ASacrificedFaceDownPermanent_IsAnnouncedOnce_AsTheCreatureThatLeft()
    {
        // CR 708.9, 701.21a — the sacrifice is of the face-down creature, which is revealed as it
        // leaves (the path that builds the event for a stand-in).
        var land = new Land("Forest");
        land.SetOwner(Alice);
        var wrapper = ManifestEffect.ManifestCard(Alice, land, _game.Services.Zones);
        var sacrificed = _game.Record<PermanentSacrificedEvent>();

        Fx.Sacrifice(wrapper);

        wrapper.Zone.Should().NotBe(ZoneType.Battlefield);
        land.Zone.Should().Be(ZoneType.Graveyard, "it is the card it represented, face up (CR 400.7)");
        var announced = sacrificed.Should().ContainSingle().Subject;
        announced.SacrificedCard.Should().BeSameAs(wrapper);
        announced.SacrificingPlayer.Should().BeSameAs(Alice);
        announced.WasToken.Should().BeFalse();
        announced.Move.Should().NotBeNull();
        announced.Move!.RevealedCard.Should().BeSameAs(land);
    }

    [Fact]
    public void ASacrificedFaceDownPermanent_IsSeenByASacrificeTriggerThatLeftWithIt()
    {
        var land = new Land("Forest");
        land.SetOwner(Alice);
        var wrapper = ManifestEffect.ManifestCard(Alice, land, _game.Services.Zones);
        var watcher = _game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var ability = new TriggeredAbility(
            source: watcher,
            controller: Alice,
            condition: Triggers.OnSacrifice((e, _) => ReferenceEquals(e.SacrificedCard, wrapper)),
            effects: new IEffect[] { new Effect("watch", () => { }) },
            activeZones: new[] { ZoneType.Battlefield });
        watcher.AddAbility(ability);
        _game.Services.Triggers.RegisterTriggeredAbility(ability);

        using (_game.Services.Zones.Simultaneously())
        {
            Fx.Sacrifice(wrapper);
            Fx.Sacrifice((Permanent)watcher);
        }

        Pending.Should().Be(1, "the watcher left with the face-down creature and looks back at its sacrifice (CR 603.10a)");
    }

    [Fact]
    public void ASacrificedPermanentsControllerIsTheSacrificingPlayer_AndATokenIsOne()
    {
        var token = (Permanent)_game.Place(_game.Bob, "Grizzly Bears", ZoneType.Battlefield);
        token.MarkAsToken();
        var sacrificed = _game.Record<PermanentSacrificedEvent>();

        Fx.Sacrifice(token);

        var announced = sacrificed.Should().ContainSingle().Subject;
        announced.SacrificingPlayer.Should().BeSameAs(_game.Bob);
        announced.WasToken.Should().BeTrue("the token is gone from the graveyard by the time anyone looks (CR 111.7)");
    }

    [Fact]
    public void ASacrificeThatIsReplaced_IsStillASacrifice()
    {
        // CR 701.21a: "exile it instead" does not make it unsacrificed (Mayhem Devil's rulings).
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        _game.Services.Replacements.Register<Majik.Core.Effects.ZoneMoveIntent>(new Majik.Core.Effects.LambdaReplacement<Majik.Core.Effects.ZoneMoveIntent>(
            (i, _) => ReferenceEquals(i.Card, bears) && i.ToZone == ZoneType.Graveyard,
            (i, _) => i with { ToZone = ZoneType.Exile }));
        var sacrificed = _game.Record<PermanentSacrificedEvent>();

        Fx.Sacrifice(bears);

        bears.Zone.Should().Be(ZoneType.Exile);
        sacrificed.Should().ContainSingle();
    }

    [Fact]
    public void NothingIsAnnounced_WhenNothingIsSacrificed()
    {
        var bears = (Permanent)_game.Place(Alice, "Grizzly Bears", ZoneType.Graveyard);
        var sacrificed = _game.Record<PermanentSacrificedEvent>();

        Fx.Sacrifice(bears);

        sacrificed.Should().BeEmpty("CR 701.21a: only a permanent is sacrificed");
    }
}
