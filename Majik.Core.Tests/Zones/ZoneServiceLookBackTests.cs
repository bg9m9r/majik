using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardData;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #5344, #5315 — the abilities of cards that moved in one simultaneous event
/// look back at the game before it (CR 603.10a), for every kind of move that
/// looks back in time: a permanent leaving the battlefield, a card leaving a
/// graveyard, a visible object put into a hand or a library, and a sacrifice. And
/// a sacrifice announces itself whoever makes it (CR 701.21a).
/// </summary>
public sealed class ZoneServiceLookBackTests
{
    private readonly TestGame _game = new();

    private Player Alice => _game.Alice;

    /// <summary>A watcher on the battlefield: it triggers on a move that matches
    /// <paramref name="watches"/>.</summary>
    private TriggeredAbility Watcher(Card source, Func<CardMovedEvent, bool> watches)
    {
        var ability = new TriggeredAbility(
            source: source,
            controller: Alice,
            condition: new EventTriggerCondition<CardMovedEvent>((e, _) => watches(e)),
            effects: new IEffect[] { new Effect("watch", () => { }) },
            activeZones: new[] { ZoneType.Battlefield });
        source.AddAbility(ability);
        _game.Services.Triggers.RegisterTriggeredAbility(ability);
        return ability;
    }

    private int Pending => _game.Services.Triggers.PendingCount;

    [Fact]
    public void ACardLeavingAGraveyard_IsSeenByAWatcherThatLeftTheBattlefieldInTheSameEvent()
    {
        var watcher = _game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var inGraveyard = _game.Place(Alice, "Memnite", ZoneType.Graveyard);
        Watcher(watcher, e => e.FromZone == ZoneType.Graveyard && ReferenceEquals(e.Card, inGraveyard));

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(watcher, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(inGraveyard, ZoneType.Exile);
        }

        Pending.Should().Be(1, "it was on the battlefield when the card left the graveyard (CR 603.10a)");
    }

    [Fact]
    public void AVisibleObjectPutIntoAHand_IsSeenByAWatcherThatLeftTheBattlefieldInTheSameEvent()
    {
        var watcher = _game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var bounced = _game.Place(Alice, "Memnite", ZoneType.Exile);
        Watcher(watcher, e => e.ToZone == ZoneType.Hand && ReferenceEquals(e.Card, bounced));

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(watcher, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(bounced, ZoneType.Hand);
        }

        Pending.Should().Be(1, "an object everyone could see was put into a hand: the watcher looks back (CR 603.10a)");
    }

    [Fact]
    public void AMoveThatDoesNotLookBack_IsStillJudgedAfterTheEvent()
    {
        // A card put into the graveyard from exile is none of the kinds: a watcher that
        // left the battlefield with it did not see it (CR 603.6a).
        var watcher = _game.Place(Alice, "Grizzly Bears", ZoneType.Battlefield);
        var exiled = _game.Place(Alice, "Memnite", ZoneType.Exile);
        Watcher(watcher, e => e.FromZone == ZoneType.Exile && e.ToZone == ZoneType.Graveyard);

        using (_game.Services.Zones.Simultaneously())
        {
            _game.Services.Zones.MoveCardTo(watcher, ZoneType.Graveyard);
            _game.Services.Zones.MoveCardTo(exiled, ZoneType.Graveyard);
        }

        Pending.Should().Be(0);
    }

    // -----------------------------------------------------------------------
    // #5315 — a sacrifice announces itself, however it is made.
    // -----------------------------------------------------------------------

    private static readonly (string Name, Action<TestGame, Permanent> Sacrifice)[] Ways =
    [
        ("Fx.Sacrifice(card)", (_, p) => Fx.Sacrifice(p)),
        ("Fx.Sacrifice(card, player, bus)", (g, p) => Fx.Sacrifice(p, g.Alice, g.Services.EventBus)),
        ("Fx.MoveToGraveyard(card, Sacrifice)", (_, p) => Fx.MoveToGraveyard(p, ZoneMoveReason.Sacrifice)),
        ("SacrificeSelfCost", (g, p) => new SacrificeSelfCost(p).Pay(g.Alice, g.Services.EventBus)),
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
