using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4574 (structural step 5.1) — CR 400.7: an object that moves from one zone
/// to another becomes a new object with no memory of, or relationship to, its
/// previous existence. An <see cref="ObjectRef"/> names one incarnation;
/// <see cref="Majik.Core.Game.Game.TryGet"/> gives the card while it is still that object
/// and null after any zone change, never the new object.
/// </summary>
public sealed class ObjectRefTests : IDisposable
{
    private static readonly ZoneType[] AllZones =
        Enum.GetValues<ZoneType>().Where(z => z != ZoneType.None).ToArray();

    private readonly IDisposable _scope = ZoneServiceRegistry.PushScope();
    private readonly Majik.Core.Game.Game _game = GameBuilder.BuildDetached("Alice", "Bob");
    private Player Alice => _game.Players[0];
    private Player Bob => _game.Players[1];

    public ObjectRefTests()
    {
        // A live game: every move goes through the game's zone service.
        foreach (var player in _game.Players) ZoneServiceRegistry.Set(player, _game.Services.Zones);
    }

    public void Dispose() => _scope.Dispose();

    public static TheoryData<ZoneType, ZoneType> ZonePairs()
    {
        var data = new TheoryData<ZoneType, ZoneType>();
        foreach (var from in AllZones)
            foreach (var to in AllZones.Where(z => z != from))
                data.Add(from, to);
        return data;
    }

    [Theory]
    [MemberData(nameof(ZonePairs))]
    public void ARefTakenBeforeAZoneChange_ResolvesToNullAfterIt(ZoneType from, ZoneType to)
    {
        var bears = In(Alice, from);
        var before = bears.Ref;
        _game.TryGet(before).Should().BeSameAs(bears, "it is still the object the reference names");

        _game.Services.Zones.MoveCard(bears, from, to);

        bears.Zone.Should().Be(to);
        _game.TryGet(before).Should().BeNull($"CR 400.7: once it moved from {from} to {to} it is a new object");
        _game.TryGet(bears.Ref).Should().BeSameAs(bears, "a reference taken now names the new object");
        bears.Ref.Should().NotBe(before);
        bears.Ref.CardId.Should().Be(before.CardId, "it is the same card");
    }

    [Fact]
    public void ARefTakenBeforeTheCardLeftAndCameBack_ResolvesToNull()
    {
        var bears = In(Alice, ZoneType.Battlefield);
        var before = bears.Ref;

        _game.Services.Zones.MoveCard(bears, ZoneType.Battlefield, ZoneType.Exile);
        _game.Services.Zones.MoveCard(bears, ZoneType.Exile, ZoneType.Battlefield);

        bears.Zone.Should().Be(ZoneType.Battlefield);
        _game.TryGet(before).Should().BeNull("CR 400.7: a flickered permanent is a new object, never the old one");
    }

    [Fact]
    public void AFaceDownPermanentTurnedFaceUp_KeepsItsRef()
    {
        var bears = In(Alice, ZoneType.Library);
        var faceDown = Majik.Core.Effects.ManifestEffect.Resolve(Alice, _game.Services.Zones)!;
        var before = faceDown.Ref;
        _game.TryGet(before).Should().BeSameAs(faceDown);

        faceDown.TryTurnFaceUp(_game.Services.Zones).Should().BeSameAs(bears);

        _game.TryGet(before).Should().BeSameAs(bears, "CR 708.8: it is the same permanent, now face up");
        bears.Ref.Should().Be(before);
    }

    [Fact]
    public void AControlChange_IsNotAZoneChange_TheRefStillResolves()
    {
        var bears = In(Alice, ZoneType.Battlefield);
        var before = bears.Ref;

        bears.SetController(Bob);

        _game.TryGet(before).Should().BeSameAs(bears, "CR 400.7 is about zone changes; a new controller is the same object");
    }

    [Fact]
    public void ARefToACardInNoZoneOfTheGame_ResolvesToNull()
    {
        var bears = In(Alice, ZoneType.Graveyard);
        var reference = bears.Ref;

        Alice.Zones.Graveyard.RemoveCard(bears);

        _game.TryGet(reference).Should().BeNull("a card in none of the game's zones is in no game (CR 111.7, 400.1)");
        _game.TryGet(new ObjectRef(Guid.NewGuid(), 0)).Should().BeNull();
    }

    [Fact]
    public void ObjectRef_IsAValue_EqualByCardAndIncarnation()
    {
        var id = Guid.NewGuid();

        new ObjectRef(id, 3).Should().Be(new ObjectRef(id, 3));
        new ObjectRef(id, 3).Should().NotBe(new ObjectRef(id, 4));
        new ObjectRef(id, 3).Should().NotBe(new ObjectRef(Guid.NewGuid(), 3));
        typeof(ObjectRef).IsValueType.Should().BeTrue();
    }

    [Fact]
    public void ARef_SurvivesASimulatedCopy_AndResolvesToTheCopysCard()
    {
        var bears = In(Alice, ZoneType.Battlefield);
        var reference = bears.Ref;

        var (copy, state) = GameBuilder.BuildCopy(_game.Players);

        var copied = copy.TryGet(reference);
        copied.Should().NotBeNull("the copy has the same object, under the same id and incarnation");
        copied.Should().NotBeSameAs(bears, "it is the copy's card, not the live one");
        copied.Should().BeSameAs(state.CardMap[bears.InstanceId]);
        _game.TryGet(reference).Should().BeSameAs(bears, "the live game is untouched");
    }

    [Fact]
    public void AZoneChangeInTheCopy_EndsTheRefThereOnly()
    {
        var bears = In(Alice, ZoneType.Battlefield);
        var reference = bears.Ref;
        var (copy, _) = GameBuilder.BuildCopy(_game.Players);
        var copied = copy.TryGet(reference)!;

        copy.Services.Zones.MoveCard(copied, ZoneType.Battlefield, ZoneType.Graveyard);

        copied.Zone.Should().Be(ZoneType.Graveyard);
        copy.TryGet(reference).Should().BeNull("CR 400.7 in the copy: it died there");
        _game.TryGet(reference).Should().BeSameAs(bears, "the live object did not move");
    }

    /// <summary>A card put into <paramref name="zone"/> as a game is set up,
    /// outside any move.</summary>
    private static Creature In(Player owner, ZoneType zone)
    {
        var bears = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        bears.SetOwner(owner);
        bears.SetController(owner);
        using (ZoneServiceRegistry.PushScope())
        {
            owner.Zones.GetZone(zone).AddCard(bears);
        }

        bears.Zone.Should().Be(zone);
        return bears;
    }
}
