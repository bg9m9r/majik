using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4578 (structural step 5.5) â€” stand-ins and object identity in real games.
/// A face-down permanent turned face up is the same permanent (CR 708.8): it
/// keeps all of its status and the reference that names it. A face-down
/// permanent or a back-face object that has left is, where it arrives, the card
/// it stood for (CR 708.9, 712.8a; #4458).
/// </summary>
public class FaceDownStandInTests
{
    public static TheoryData<string> WaysToBeFaceDown() => new() { "manifest", "manifest dread", "cloak" };

    /// <summary>The face-down permanent Alice has, made the way
    /// <paramref name="how"/> says from the top of her library.</summary>
    private static async Task<ManifestedCreature> FaceDownAsync(TestGame game, string how)
    {
        var alice = game.Alice;
        switch (how)
        {
            case "manifest":
                var memnite = game.Place(alice, "Memnite");
                var shift = game.Place(alice, "Reality Shift", ZoneType.Hand);
                game.AddMana(alice, "1U");
                (await game.CastAsync(alice, shift, memnite)).Should().BeTrue();
                break;
            case "manifest dread":
                var rat = game.Place(alice, "Innocuous Rat");
                var murder = game.Place(alice, "Murder", ZoneType.Hand);
                game.AddMana(alice, "1BB");
                (await game.CastAsync(alice, murder, rat)).Should().BeTrue();
                break;
            default:
                game.Enter(alice, "Cryptic Coat");
                break;
        }

        await game.ResolveAsync();
        return alice.Zones.Battlefield.GetCards().OfType<ManifestedCreature>().Single();
    }

    private static TestGame WithOnTop(params string[] deck) => new(alice: new(Deck: deck));

    private static async Task CastAndResolveAsync(TestGame game, string name, string mana, params object[] targets)
    {
        var card = game.Place(game.Alice, name, ZoneType.Hand);
        game.AddMana(game.Alice, mana);
        var cast = await game.CastAsync(game.Alice, card, targets);
        cast.Should().BeTrue($"{name} is cast: {string.Join("; ", game.Script(game.Alice).ActionsReversed)}");
        await game.ResolveAsync();
    }

    private static async Task TurnFaceUpAsync(TestGame game, ManifestedCreature faceDown)
    {
        game.AddMana(game.Alice, "1G");
        (await game.ActivateAsync(game.Alice, faceDown.Abilities.OfType<FaceDownActivatedAbility>().Single()))
            .Should().BeTrue();
        await game.ResolveAsync();
    }

    private static Creature Bears(TestGame game) =>
        game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.Name == "Grizzly Bears");

    [Theory]
    [MemberData(nameof(WaysToBeFaceDown))]
    public async Task TurnedFaceUp_ItKeepsItsCountersItsAuraAndItsDamage(string how)
    {
        var game = WithOnTop("Grizzly Bears", "Mountain");
        var faceDown = await FaceDownAsync(game, how);
        var worn = faceDown.Attachments.ToList(); // the Cryptic Coat that cloaked it
        CountersService.Add(faceDown, CounterType.PlusOnePlusOne);
        // Attached by hand: casting an Aura is refused until #4214.
        var rancor = (Permanent)game.Place(game.Alice, "Rancor");
        rancor.AttachTo(faceDown);
        await CastAndResolveAsync(game, "Lava Dart", "R", faceDown);
        faceDown.MarkedDamage.Should().Be(1);

        await TurnFaceUpAsync(game, faceDown);

        var bears = Bears(game);
        bears.IsFaceDown.Should().BeFalse();
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        bears.MarkedDamage.Should().Be(1);
        bears.WasDealtDamageThisTurn.Should().BeTrue("it is the permanent that was dealt damage (CR 708.8)");
        bears.Attachments.Should().BeEquivalentTo(worn.Append(rancor));
        bears.Attachments.Should().OnlyContain(a => ReferenceEquals(a.AttachedTo, bears));
        faceDown.Attachments.Should().BeEmpty("the object that stood for it holds nothing");
        game.CheckStateBasedActions();
        bears.Attachments.Should().Contain(rancor, "the Aura stays attached");
    }

    [Fact]
    public async Task TurnedFaceUp_TheRefTakenWhileFaceDown_IsThatPermanent()
    {
        var game = WithOnTop("Grizzly Bears");
        var faceDown = await FaceDownAsync(game, "manifest");
        var taken = faceDown.Ref;
        game.Game.TryGet(taken).Should().BeSameAs(faceDown);

        await TurnFaceUpAsync(game, faceDown);

        game.Game.TryGet(taken).Should().BeSameAs(Bears(game), "CR 708.8: the same permanent");
        game.Game.LastKnown(taken).Should().BeNull("it has left nowhere");
    }

    [Fact]
    public async Task AFaceDownPermanentThatDies_EndsItsRef_AndIsRememberedUnderIt()
    {
        var game = WithOnTop("Grizzly Bears");
        var faceDown = await FaceDownAsync(game, "manifest");
        CountersService.Add(faceDown, CounterType.PlusOnePlusOne);
        var taken = faceDown.Ref;

        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        game.Game.TryGet(taken).Should().BeNull("CR 400.7: the card in the graveyard is a new object");
        game.Game.LastKnown(taken)!.Status.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    // CR 603.6c, 708.9 â€” "put into your graveyard from anywhere" looks at the
    // card that arrives (#4458).
    [Fact]
    public async Task ALandCardThatDiedFaceDown_IsALandCardPutIntoTheGraveyard()
    {
        var game = WithOnTop("Mountain");
        var faceDown = await FaceDownAsync(game, "manifest");
        var slogurk = (Creature)game.Place(game.Alice, "Slogurk, the Overslime");

        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        game.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Mountain");
        slogurk.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
    }

    // CR 712.8a â€” in the graveyard a modal double-faced card has only its front
    // face's characteristics (#4458).
    [Fact]
    public async Task ABackFaceLandThatIsDestroyed_PutsNoLandCardIntoTheGraveyard()
    {
        var game = new TestGame();
        var slogurk = (Creature)game.Place(game.Alice, "Slogurk, the Overslime");
        var land = await PlayAgadeemAsLandAsync(game);

        await CastAndResolveAsync(game, "Stone Rain", "2R", land);

        game.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Agadeem's Awakening");
        slogurk.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "the card there is a sorcery");
    }

    [Fact]
    public async Task FaithsReward_DoesNotReturnTheSorceryThatWasABackFaceLand()
    {
        var game = new TestGame();
        var land = await PlayAgadeemAsLandAsync(game);
        await CastAndResolveAsync(game, "Stone Rain", "2R", land);

        await CastAndResolveAsync(game, "Faith's Reward", "3W");

        game.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Agadeem's Awakening",
            "it is not a permanent card there (CR 110.4a, 712.8a)");
        game.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Agadeem's Awakening");
    }

    [Fact]
    public async Task FaithsReward_DoesNotReturnAnInstantThatDiedFaceDown()
    {
        var game = WithOnTop("Shock");
        var faceDown = await FaceDownAsync(game, "manifest");
        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        await CastAndResolveAsync(game, "Faith's Reward", "3W");

        game.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Shock");
        game.Alice.Zones.Battlefield.GetCards().Should().NotContain(c => c.Name == "Shock");
    }

    [Fact]
    public async Task FaithsReward_ReturnsACreatureCardThatDiedFaceDown()
    {
        var game = WithOnTop("Grizzly Bears");
        var faceDown = await FaceDownAsync(game, "manifest");
        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        await CastAndResolveAsync(game, "Faith's Reward", "3W");

        Bears(game).IsFaceDown.Should().BeFalse();
    }

    // CR 400.7e â€” "when this creature dies, return it" finds the card the
    // face-down permanent became in the graveyard (CR 708.9, #4458).
    [Fact]
    public async Task AGrantedReturn_ReturnsTheCardOfACreatureThatDiedFaceDown()
    {
        var game = WithOnTop("Grizzly Bears");
        var faceDown = await FaceDownAsync(game, "manifest");
        await CastAndResolveAsync(game, "Supernatural Stamina", "B", faceDown);

        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        var bears = Bears(game);
        bears.IsTapped.Should().BeTrue();
        bears.IsFaceDown.Should().BeFalse();
    }

    // "Exile that card": the one in the graveyard (#4458).
    [Fact]
    public async Task Kalitas_ExilesTheCardOfACreatureThatDiedFaceDown()
    {
        var game = WithOnTop("Grizzly Bears");
        var faceDown = await FaceDownAsync(game, "manifest");
        game.Place(game.Bob, "Kalitas, Traitor of Ghet");

        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        game.Alice.Zones.Exile.GetCards().Should().Contain(c => c.Name == "Grizzly Bears");
        game.Alice.Zones.Graveyard.GetCards().Should().NotContain(c => c.Name == "Grizzly Bears");
    }

    // CR 708.8 — summoning sickness is part of the permanent's status, so it
    // comes with it both ways (CR 302.6).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TurnedFaceUp_ItKeepsItsSummoningSickness(bool sick)
    {
        var game = WithOnTop("Grizzly Bears");
        var faceDown = await FaceDownAsync(game, "manifest");
        if (!sick) faceDown.ClearSummoningSickness();

        await TurnFaceUpAsync(game, faceDown);

        Bears(game).HasSummoningSickness.Should().Be(sick);
    }

    // CR 708.9, 603.10a — a face-down permanent that leaves is revealed; what
    // looks back at it sees a nameless 2/2, and the card is what arrives.
    [Fact]
    public async Task AFaceDownPermanentThatDies_IsRememberedFaceDown_AndArrivesAsTheCard()
    {
        var game = WithOnTop("Hill Giant");
        var faceDown = await FaceDownAsync(game, "manifest");
        var taken = faceDown.Ref;
        var moves = game.Record<Majik.Core.Events.CardMovedEvent>();

        await CastAndResolveAsync(game, "Murder", "1BB", faceDown);

        var known = game.Game.LastKnown(taken)!;
        known.Power.Should().Be(2);
        known.Toughness.Should().Be(2);
        var died = moves.Single(m => m.FromZone == ZoneType.Battlefield && m.ToZone == ZoneType.Graveyard);
        died.DepartedCard.Name.Should().Be(ManifestedCreature.FaceDownName);
        died.LkiHasType(Majik.Core.Cards.Types.CardType.Creature).Should().BeTrue();
        died.ArrivedCard.Name.Should().Be("Hill Giant");
        game.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Hill Giant");
    }

    // CR 400.7 — the face-down permanent is a new object, not the library card
    // it was: a reference to the card in the library does not name it.
    [Fact]
    public async Task ARefToTheCardInTheLibrary_DoesNotNameTheFaceDownPermanent()
    {
        var game = WithOnTop("Grizzly Bears");
        var inLibrary = ((Card)game.Alice.Zones.Library.GetCards().First()).Ref;

        var faceDown = await FaceDownAsync(game, "manifest");

        game.Game.TryGet(inLibrary).Should().BeNull();
        faceDown.Ref.Should().NotBe(inLibrary);
    }

    private static async Task<Card> PlayAgadeemAsLandAsync(TestGame game)
    {
        var awakening = game.Place(game.Alice, "Agadeem's Awakening", ZoneType.Hand);
        game.Script(game.Alice).QueueYesNo(false); // pay no life: it enters tapped
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(awakening, [], MdfcBackFace: true)))
            .Should().BeTrue();
        await game.ResolveAsync();
        return (Card)game.Alice.Zones.Battlefield.GetCards().Single(c => c.Name == "Agadeem, the Undercrypt");
    }
}
