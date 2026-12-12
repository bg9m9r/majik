using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Abilities;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Simulation;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Formats.Commander;

/// <summary>
/// #4768 — a commander's owner may put it into the command zone (CR 903.9):
/// from a graveyard or exile it was just put into, as a state-based action
/// (CR 903.9a, 704.6d), and instead of their hand or library, as a replacement
/// effect (CR 903.9b). Real games: every move is made by a card that is cast,
/// and the owner's seat answers the question. A scripted seat throws on a
/// yes/no it has no answer queued for, so a test that queues none proves that
/// nobody was asked, and one that queues one proves the owner was asked once.
/// </summary>
public class CommanderReturnToCommandZoneTests
{
    private const string Isamaru = "Isamaru, Hound of Konda";
    private const string Ragavan = "Ragavan, Nimble Pilferer";
    private const string Thalia = "Thalia, Guardian of Thraben";
    private const string Yawgmoth = "Yawgmoth, Thran Physician";

    private static TestGame Table(string[]? alice = null, string[]? bob = null, string[]? carol = null) =>
        new(format: GameFormat.Commander,
            alice: new TestSeat(Commanders: alice ?? [Isamaru]),
            bob: new TestSeat(Commanders: bob ?? [Ragavan]),
            carol: carol is null ? null : new TestSeat(Commanders: carol));

    /// <summary>The commander on the battlefield, entered through the game.</summary>
    private static Card OnTheBattlefield(TestGame game, Player owner, int index = 0) =>
        game.Enter(owner, game.CommandersOf(owner)[index]);

    private static async Task CastAndResolveAsync(TestGame game, Player caster, string spell, string mana, params object[] targets)
    {
        var card = game.Place(caster, spell, ZoneType.Hand);
        game.AddMana(caster, mana);
        (await game.CastAsync(caster, card, targets)).Should().BeTrue(
            $"{spell} is cast ({string.Join("; ", game.Script(caster).ActionsReversed)})");
        await game.ResolveAsync();
    }

    private static string From(string name, ZoneType zone) => CommandZoneReturn.QuestionFrom(name, zone);
    private static string InsteadOf(string name, ZoneType zone) => CommandZoneReturn.QuestionInsteadOf(name, zone);

    private static IEnumerable<(ZoneType From, ZoneType To)> MovesOf(IEnumerable<CardMovedEvent> moves, ICard card) =>
        moves.Where(m => ReferenceEquals(m.Card, card) || ReferenceEquals(m.RevealedCard, card))
            .Select(m => (m.FromZone, m.ToZone));

    // ── The state-based action: graveyard and exile (CR 903.9a, 704.6d) ──

    [Fact]
    public async Task ACommanderThatDies_GoesToTheGraveyardFirst_ThenItsOwnerPutsItIntoTheCommandZone()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        var moves = game.Record<CardMovedEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Command.GetCards().Should().Contain(isamaru);
        game.Alice.Zones.Graveyard.GetCards().Should().NotContain(isamaru);
        // CR 903.9a: it is a state-based action, not a replacement. It died.
        MovesOf(moves, isamaru).Should().Equal(
            (ZoneType.Battlefield, ZoneType.Graveyard), (ZoneType.Graveyard, ZoneType.Command));
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Graveyard));
        game.Script(game.Bob).YesNoAsked.Should().BeEmpty();
        game.Game.Commanders.IsCommander(isamaru).Should().BeTrue("CR 903.3: the card's, in every zone");
    }

    [Fact]
    public void TheQuestionNamesTheCardAndBothZones()
    {
        From(Isamaru, ZoneType.Graveyard).Should().Be("Put Isamaru, Hound of Konda into the command zone from your graveyard?");
        From(Isamaru, ZoneType.Exile).Should().Be("Put Isamaru, Hound of Konda into the command zone from exile?");
        InsteadOf(Isamaru, ZoneType.Hand).Should().Be("Put Isamaru, Hound of Konda into the command zone instead of your hand?");
        InsteadOf(Isamaru, ZoneType.Library).Should().Be("Put Isamaru, Hound of Konda into the command zone instead of your library?");
    }

    [Fact]
    public async Task ACommanderWithADiesAbility_Dies_TheAbilityTriggers_AndItStillGoesToTheCommandZone()
    {
        // Kitchen Finks: persist (CR 702.79a) triggers on dying. The commander
        // has left the graveyard by the time it resolves, so it does not come
        // back to the battlefield (CR 400.7).
        using var game = Table(alice: ["Kitchen Finks"]);
        var finks = OnTheBattlefield(game, game.Alice);
        var triggers = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", finks);

        triggers.Should().Contain(t => ReferenceEquals(t.Ability.Source, finks), "it died, so persist triggered");
        finks.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty("persist finds no card in the graveyard");
    }

    [Fact]
    public async Task ACommanderLeftInTheGraveyard_IsReturnedByItsDiesAbility()
    {
        using var game = Table(alice: ["Kitchen Finks"]);
        var finks = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(false);

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", finks);

        finks.Zone.Should().Be(ZoneType.Battlefield, "persist returned it");
    }

    [Fact]
    public async Task ACommanderThatIsExiled_IsItsOwnersToPutIntoTheCommandZone()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        var moves = game.Record<CardMovedEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Bob, "Swords to Plowshares", "W", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Command);
        MovesOf(moves, isamaru).Should().Equal(
            (ZoneType.Battlefield, ZoneType.Exile), (ZoneType.Exile, ZoneType.Command));
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Exile));
    }

    [Fact]
    public async Task AnOwnerWhoSaysNo_LeavesItThere_AndIsNotAskedAgainAboutThatArrival()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(false); // one answer: a second question would throw

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Graveyard);
        game.Game.Commanders.OwnerLeftItThere(isamaru).Should().BeTrue();

        // Later checks, a later spell and a later turn: the same object, no new question.
        game.CheckStateBasedActions().Should().BeFalse();
        game.Script(game.Bob).QueueYesNo(true); // his own commander, his own question
        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", OnTheBattlefield(game, game.Bob));
        game.Script(game.Alice).YesNoAsked.Should().ContainSingle();
        isamaru.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ANewArrival_IsANewQuestion()
    {
        // Left in the graveyard, then exiled from it: a new object (CR 400.7)
        // that was put into exile since the last check.
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(false);
        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", isamaru);
        isamaru.Zone.Should().Be(ZoneType.Graveyard);

        game.Script(game.Alice).QueueYesNo(true);
        game.Services.Zones.MoveCard(isamaru, ZoneType.Graveyard, ZoneType.Exile);
        game.Game.Commanders.OwnerLeftItThere(isamaru).Should().BeFalse("it is a new object in exile");
        game.CheckStateBasedActions().Should().BeTrue();

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Script(game.Alice).YesNoAsked.Should().Equal(
            From(Isamaru, ZoneType.Graveyard), From(Isamaru, ZoneType.Exile));
    }

    [Fact]
    public async Task ACommanderSpellThatIsCountered_GoesToTheGraveyard_ThenToTheCommandZone()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, isamaru, ZoneType.Hand);
        game.AddMana(game.Alice, "W");
        var moves = game.Record<CardMovedEvent>();
        (await game.CastAsync(game.Alice, isamaru)).Should().BeTrue();
        game.Script(game.Alice).QueueYesNo(true);

        var counterspell = game.Place(game.Bob, "Counterspell", ZoneType.Hand);
        game.AddMana(game.Bob, "UU");
        (await game.CastAsync(game.Bob, counterspell, game.Services.Stack.Top!)).Should().BeTrue();
        await game.ResolveAsync();

        isamaru.Zone.Should().Be(ZoneType.Command);
        MovesOf(moves, isamaru).Should().Equal(
            (ZoneType.Hand, ZoneType.Stack), (ZoneType.Stack, ZoneType.Graveyard), (ZoneType.Graveyard, ZoneType.Command));
    }

    [Fact]
    public async Task ACommanderThatIsMilled_IsItsOwnersToPutIntoTheCommandZone()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, "Mountain", ZoneType.Library);
        game.Place(game.Alice, "Mountain", ZoneType.Library);
        game.Place(game.Alice, isamaru, ZoneType.Library); // third from the top
        game.Place(game.Bob, "Mountain", ZoneType.Library);
        game.Script(game.Alice).QueueYesNo(true);

        // Thought Scour: target player mills two cards; Bob draws a card.
        game.Services.Zones.MoveCard(game.Alice.Zones.Library.GetCards().First(), ZoneType.Library, ZoneType.Graveyard);
        await CastAndResolveAsync(game, game.Bob, "Thought Scour", "U", game.Alice);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Graveyard));
    }

    [Fact]
    public async Task ACommanderThatIsDiscarded_IsItsOwnersToPutIntoTheCommandZone()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, isamaru, ZoneType.Hand);
        game.Script(game.Alice).QueueYesNo(true);

        // Thoughtseize: Bob chooses a nonland card from Alice's hand; she discards it.
        game.SetTurn(game.Bob);
        game.Script(game.Bob).QueueFromHand(isamaru);
        await CastAndResolveAsync(game, game.Bob, "Thoughtseize", "B", game.Alice);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Graveyard));
    }

    [Fact]
    public async Task ACommanderExiledUntilSomethingLeaves_AndPutIntoTheCommandZone_DoesNotComeBack()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(true);

        // Oblivion Ring: exile another target nonland permanent until this leaves.
        var ring = game.Place(game.Bob, "Oblivion Ring", ZoneType.Hand);
        // CR 303.1 — an enchantment is cast on its controller's own turn.
        game.SetTurn(game.Bob);
        game.AddMana(game.Bob, "2W");
        game.Script(game.Bob).QueueTargets([isamaru]);
        (await game.CastAsync(game.Bob, ring)).Should().BeTrue();
        await game.ResolveAsync();
        isamaru.Zone.Should().Be(ZoneType.Command, "exiled, then put into the command zone by its owner");

        game.Services.Zones.MoveCard(ring, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();

        // CR 400.7: the exiled object is gone; the ring returns nothing.
        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    // ── The replacement effect: hand and library (CR 903.9b) ─────────────

    [Fact]
    public async Task ACommanderReturnedToItsOwnersHand_GoesToTheCommandZoneInstead_AndNeverToTheHand()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        var moves = game.Record<CardMovedEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Hand.GetCards().Should().NotContain(isamaru);
        // CR 903.9b, 614.6: one move, and the hand is not part of it.
        MovesOf(moves, isamaru).Should().Equal((ZoneType.Battlefield, ZoneType.Command));
        game.Script(game.Alice).YesNoAsked.Should().Equal(InsteadOf(Isamaru, ZoneType.Hand));
        game.Script(game.Bob).YesNoAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task ALookBackWatcherSeesTheReplacedCommandZoneMove()
    {
        using var game = Table(carol: [Thalia]);
        var commander = OnTheBattlefield(game, game.Alice);
        var source = game.Place(game.Carol, "Forest");
        var hand = new TriggeredAbility(source, game.Carol,
            Triggers.OnVisibleObjectPutIntoHandOrLibrary((e, _) => ReferenceEquals(e.DepartedCard, commander)));
        var leave = new TriggeredAbility(source, game.Carol, Triggers.OnLeavesBattlefield((e, _) =>
            ReferenceEquals(e.DepartedCard, commander) && e.ToZone == ZoneType.Command && commander.Zone == ZoneType.Battlefield));
        game.Services.Triggers.RegisterTriggeredAbility(hand);
        game.Services.Triggers.RegisterTriggeredAbility(leave);
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Script(game.Alice).QueueYesNo(true);
        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", commander);

        commander.Zone.Should().Be(ZoneType.Command);
        fired.Where(e => ReferenceEquals(e.Ability.Source, source)).Select(e => e.Ability).Should().Equal(leave);
    }

    [Fact]
    public async Task AnOwnerWhoSaysNo_TakesTheCommanderIntoTheirHand()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(false);

        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Hand);
        game.Alice.Zones.Hand.GetCards().Should().Contain(isamaru);
        game.Script(game.Alice).YesNoAsked.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACommanderPutIntoItsOwnersLibrary_GoesToTheCommandZoneInstead_IfItsOwnerSaysSo(bool commandZone)
    {
        // Aether Gust: choose target spell or permanent that's red or green.
        // Its owner puts it on their choice of the top or bottom of their library.
        using var game = Table();
        var ragavan = OnTheBattlefield(game, game.Bob);
        game.Place(game.Bob, "Mountain", ZoneType.Library);
        var moves = game.Record<CardMovedEvent>();
        game.Script(game.Bob).QueueYesNo(commandZone);

        await CastAndResolveAsync(game, game.Alice, "Aether Gust", "1U", ragavan);

        ragavan.Zone.Should().Be(commandZone ? ZoneType.Command : ZoneType.Library);
        MovesOf(moves, ragavan).Should().Equal(
            (ZoneType.Battlefield, commandZone ? ZoneType.Command : ZoneType.Library));
        game.Bob.Zones.Library.GetCards().Contains(ragavan).Should().Be(!commandZone);
        game.Script(game.Bob).YesNoAsked.Should().Equal(InsteadOf(Ragavan, ZoneType.Library));
        game.Script(game.Alice).YesNoAsked.Should().BeEmpty();
    }

    /// <summary>CR 732.1 — a cast that can't be completed is reversed: the
    /// card is back in the hand as if the cast had not begun. That is no event,
    /// so no replacement effect applies to it (CR 614.1) and its owner is not
    /// asked (CR 903.9b).</summary>
    [Fact]
    public async Task ACommanderCastFromTheHand_ThatIsReversed_IsBackInTheHand_AndNobodyIsAsked()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, isamaru, ZoneType.Hand);

        (await game.CastAsync(game.Alice, isamaru)).Should().BeFalse("there is no mana to pay {W} with");

        isamaru.Zone.Should().Be(ZoneType.Hand);
        game.Alice.Zones.Hand.GetCards().Should().Contain(isamaru);
        game.Script(game.Alice).YesNoAsked.Should().BeEmpty("a reversed cast is not a move to the hand");
    }

    [Fact]
    public async Task ACommanderDrawnFromTheLibrary_MayGoToTheCommandZoneInstead_AndIsThenNotDrawn()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, "Mountain", ZoneType.Library);
        game.Place(game.Alice, isamaru, ZoneType.Library);
        game.Services.Zones.MoveCard(game.Alice.Zones.Library.GetCards().First(), ZoneType.Library, ZoneType.Graveyard);
        game.Alice.Zones.Library.GetCards().First().Should().BeSameAs(isamaru);
        var drawn = game.Record<CardDrawnEvent>();
        game.Script(game.Alice).QueueYesNo(true);

        Majik.Core.Primitives.Fx.DrawCards(game.Alice, 1);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Hand.Count.Should().Be(0);
        drawn.Should().BeEmpty("CR 614.6: the card was not put into a hand");
        game.Script(game.Alice).YesNoAsked.Should().Equal(InsteadOf(Isamaru, ZoneType.Hand));
    }

    // ── Whose commander, and what is a commander (CR 903.3) ──────────────

    [Fact]
    public async Task AStolenCommanderThatDies_IsItsOwnersQuestion_NotItsControllers()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.SetTurn(game.Bob);
        // Malevolent Whispers: gain control of target creature until end of turn.
        await CastAndResolveAsync(game, game.Bob, "Malevolent Whispers", "3R", isamaru);
        isamaru.Controller.Should().BeSameAs(game.Bob);
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Alice, "Doom Blade", "1B", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Command.GetCards().Should().Contain(isamaru);
        isamaru.Controller.Should().BeSameAs(game.Alice);
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Graveyard));
        game.Script(game.Bob).YesNoAsked.Should().BeEmpty("the owner decides (CR 903.9a)");
    }

    [Fact]
    public async Task AStolenCommanderReturnedToHand_IsItsOwnersQuestion_AndGoesToItsOwnersCommandZone()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.SetTurn(game.Bob);
        await CastAndResolveAsync(game, game.Bob, "Malevolent Whispers", "3R", isamaru);
        isamaru.Controller.Should().BeSameAs(game.Bob);
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Alice, "Unsummon", "U", isamaru);

        game.Alice.Zones.Command.GetCards().Should().Contain(isamaru);
        game.Bob.Zones.Battlefield.GetCards().Should().NotContain(isamaru);
        isamaru.Controller.Should().BeSameAs(game.Alice);
        game.Script(game.Bob).YesNoAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task ATokenCopyOfACommander_IsNotACommander_NobodyIsAsked()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        var entered = game.Record<CardMovedEvent>();
        // Cackling Counterpart: create a token that's a copy of target creature you control.
        await CastAndResolveAsync(game, game.Alice, "Cackling Counterpart", "1UU", isamaru);
        var token = entered.Where(m => m.ToZone == ZoneType.Battlefield).Select(m => m.Card).OfType<Permanent>().Single(p => p.IsToken);
        token.Name.Should().Be(Isamaru);
        game.Game.Commanders.IsCommander(token).Should().BeFalse("CR 903.3: a copy is not the card");

        // The copy is legendary too (CR 707.2) and the legend rule puts one of the two into a graveyard
        // (CR 704.5j): the copy, which ceases to exist there (CR 704.5d). Nobody is asked: no yes/no is
        // queued, so a question would have thrown.
        token.Zone.Should().NotBe(ZoneType.Battlefield);
        isamaru.Zone.Should().Be(ZoneType.Battlefield);
        game.Script(game.Alice).YesNoAsked.Should().BeEmpty();
        game.Alice.Zones.Command.GetCards().Should().BeEmpty();
    }

    [Fact]
    public async Task ATokenCopyOfACommander_ReturnedToHand_IsNotAsked()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        // Rite of Replication: Bob creates a token that's a copy of target
        // creature. No legend rule between two players.
        game.SetTurn(game.Bob);
        await CastAndResolveAsync(game, game.Bob, "Rite of Replication", "2UU", isamaru);
        var token = game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Single(p => p.IsToken);
        game.Game.Commanders.IsCommander(token).Should().BeFalse();

        await CastAndResolveAsync(game, game.Alice, "Unsummon", "U", token);

        game.Script(game.Alice).YesNoAsked.Should().BeEmpty();
        game.Script(game.Bob).YesNoAsked.Should().BeEmpty();
        game.Alice.Zones.Command.GetCards().Should().BeEmpty();
        isamaru.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task AFaceDownCommanderThatDies_IsStillTheCommander()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, isamaru, ZoneType.Library);
        var bears = game.Place(game.Alice, "Grizzly Bears");
        // Reality Shift: exile target creature; its controller manifests the top card of their library.
        await CastAndResolveAsync(game, game.Bob, "Reality Shift", "1U", bears);
        var faceDown = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single();
        faceDown.IsFaceDown.Should().BeTrue();
        game.Game.Commanders.IsCommander(faceDown).Should().BeTrue("CR 903.3, 708.2");
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", faceDown);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Graveyard));
    }

    [Fact]
    public async Task AFaceDownCommanderReturnedToHand_MayGoToTheCommandZoneInstead()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];
        game.Place(game.Alice, isamaru, ZoneType.Library);
        var bears = game.Place(game.Alice, "Grizzly Bears");
        await CastAndResolveAsync(game, game.Bob, "Reality Shift", "1U", bears);
        var faceDown = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Single();
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", faceDown);

        isamaru.Zone.Should().Be(ZoneType.Command);
        game.Alice.Zones.Command.GetCards().Should().Equal(isamaru);
        game.Alice.Zones.Hand.Count.Should().Be(0);
        game.Script(game.Alice).YesNoAsked.Should().Equal(InsteadOf(Isamaru, ZoneType.Hand));
    }

    [Fact]
    public void ACommanderExiledFaceDown_IsItsOwnersToPutIntoTheCommandZone_FaceUp()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(true);

        // CR 406.3: exiled face down, and only Bob may look at it.
        game.Services.Zones.ExileFaceDown(isamaru, ZoneType.Battlefield, [game.Bob]);
        isamaru.IsExiledFaceDown.Should().BeTrue();
        game.CheckStateBasedActions().Should().BeTrue();

        isamaru.Zone.Should().Be(ZoneType.Command);
        isamaru.IsExiledFaceDown.Should().BeFalse();
        game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Exile));
    }

    // ── Two commanders, several owners (CR 702.124d, 101.4, 704.3) ───────

    [Fact]
    public async Task EachOfTwoCommanders_IsItsOwnQuestion()
    {
        using var game = Table(alice: [Isamaru, Yawgmoth]);
        var isamaru = OnTheBattlefield(game, game.Alice, 0);
        var yawgmoth = OnTheBattlefield(game, game.Alice, 1);
        game.Script(game.Alice).QueueYesNo(true);  // Isamaru
        game.Script(game.Alice).QueueYesNo(false); // Yawgmoth

        await CastAndResolveAsync(game, game.Alice, "Day of Judgment", "2WW");

        isamaru.Zone.Should().Be(ZoneType.Command);
        yawgmoth.Zone.Should().Be(ZoneType.Graveyard);
        game.Script(game.Alice).YesNoAsked.Should().Equal(
            From(Isamaru, ZoneType.Graveyard), From(Yawgmoth, ZoneType.Graveyard));
        game.Game.Commanders.OwnerLeftItThere(yawgmoth).Should().BeTrue();
        game.Game.Commanders.OwnerLeftItThere(isamaru).Should().BeFalse();
    }

    [Fact]
    public async Task AtThreeSeats_EachOwnerAnswersForTheirOwn_InApnapOrder_ThenTheyMoveTogether()
    {
        using var game = Table(carol: [Thalia]);
        var isamaru = OnTheBattlefield(game, game.Alice);
        var ragavan = OnTheBattlefield(game, game.Bob);
        var thalia = OnTheBattlefield(game, game.Carol);
        game.SetTurn(game.Bob);
        var asked = new List<string>();
        foreach (var player in game.Players)
            game.SetAgent(player, AskedProxy.Around(game.Script(player), player.Name, asked));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Bob).QueueYesNo(true);
        game.Script(game.Carol).QueueYesNo(false);
        var actions = game.Record<StateBasedActionExecutedEvent>();

        // Thalia makes it cost {1} more.
        await CastAndResolveAsync(game, game.Bob, "Day of Judgment", "3WW");

        // CR 101.4: the active player first, then in turn order.
        asked.Should().Equal("Bob", "Carol", "Alice");
        isamaru.Zone.Should().Be(ZoneType.Command);
        ragavan.Zone.Should().Be(ZoneType.Command);
        thalia.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.Zones.Command.GetCards().Should().Equal(ragavan);
        game.Alice.Zones.Command.GetCards().Should().Equal(isamaru);
        actions.Select(a => a.ActionDescription).Where(d => d.Contains("command zone")).Should().HaveCount(2);
    }

    // ── With another replacement effect (CR 616.1, 903.9b, 614.5) ────────

    /// <summary>"If [card] would be put into a graveyard from anywhere, shuffle
    /// it into its owner's library instead" (Blightsteel Colossus's own).</summary>
    private static LambdaReplacement<ZoneMoveIntent> ToTheLibraryInstead(ICard card) => new(
        (intent, _) => ReferenceEquals(intent.Card, card) && intent.ToZone == ZoneType.Graveyard,
        (intent, _) => intent with { ToZone = ZoneType.Library },
        tag: "Shuffle instead");

    [Theory]
    [InlineData(0, ZoneType.Exile)]   // Rest in Peace first: exiled, and then the state-based action
    [InlineData(1, ZoneType.Library)] // "shuffle instead" first: the commander's replacement then applies
    public async Task WithTwoOtherReplacements_TheControllerOrdersThem_ThenTheOwnerIsAsked(int order, ZoneType instead)
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Place(game.Bob, "Rest in Peace");
        game.Services.Replacements.Register(ToTheLibraryInstead(isamaru));
        game.Script(game.Alice).QueueReplacementOrder(order);
        game.Script(game.Alice).QueueYesNo(true);
        var moves = game.Record<CardMovedEvent>();

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", isamaru);

        // CR 616.1: the affected object's controller chooses among the orders.
        game.Script(game.Alice).ReplacementOrdersAsked.Should().ContainSingle().Which.Should().Equal(
            "Rest in Peace: Isamaru, Hound of Konda goes to exile",
            "Shuffle instead: Isamaru, Hound of Konda goes to library (its owner may put it into the command zone instead)");
        game.Script(game.Bob).ReplacementOrdersAsked.Should().BeEmpty();
        isamaru.Zone.Should().Be(ZoneType.Command);
        if (instead == ZoneType.Exile)
        {
            MovesOf(moves, isamaru).Should().Equal(
                (ZoneType.Battlefield, ZoneType.Exile), (ZoneType.Exile, ZoneType.Command));
            game.Script(game.Alice).YesNoAsked.Should().Equal(From(Isamaru, ZoneType.Exile));
        }
        else
        {
            // CR 903.9b: replaced again on the way; it is never in the library.
            MovesOf(moves, isamaru).Should().Equal((ZoneType.Battlefield, ZoneType.Command));
            game.Script(game.Alice).YesNoAsked.Should().Equal(InsteadOf(Isamaru, ZoneType.Library));
        }
    }

    [Fact]
    public async Task AStolenCommander_ItsControllerOrdersTheReplacements_AndItsOwnerAnswersTheQuestion()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.SetTurn(game.Bob);
        await CastAndResolveAsync(game, game.Bob, "Malevolent Whispers", "3R", isamaru);
        game.Place(game.Bob, "Rest in Peace");
        game.Services.Replacements.Register(ToTheLibraryInstead(isamaru));
        game.Script(game.Bob).QueueReplacementOrder(1);
        game.Script(game.Alice).QueueYesNo(true);

        await CastAndResolveAsync(game, game.Alice, "Doom Blade", "1B", isamaru);

        game.Script(game.Bob).ReplacementOrdersAsked.Should().ContainSingle("CR 616.1: the controller orders");
        game.Script(game.Alice).ReplacementOrdersAsked.Should().BeEmpty();
        game.Script(game.Alice).YesNoAsked.Should().Equal(InsteadOf(Isamaru, ZoneType.Library));
        game.Script(game.Bob).YesNoAsked.Should().BeEmpty();
        game.Alice.Zones.Command.GetCards().Should().Contain(isamaru);
    }

    [Fact]
    public async Task DeclinedForTheHand_ItIsOfferedAgain_WhenAnotherReplacementSendsItToTheLibrary()
    {
        // CR 903.9b: it may apply more than once to one event (the stated
        // exception to CR 614.5).
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Services.Replacements.Register(new LambdaReplacement<ZoneMoveIntent>(
            (intent, _) => ReferenceEquals(intent.Card, isamaru) && intent.ToZone == ZoneType.Hand,
            (intent, _) => intent with { ToZone = ZoneType.Library },
            tag: "Library instead of hand"));
        game.Script(game.Alice).QueueYesNo(false); // not instead of the hand
        game.Script(game.Alice).QueueYesNo(true);  // but instead of the library
        var moves = game.Record<CardMovedEvent>();

        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", isamaru);

        game.Script(game.Alice).YesNoAsked.Should().Equal(
            InsteadOf(Isamaru, ZoneType.Hand), InsteadOf(Isamaru, ZoneType.Library));
        MovesOf(moves, isamaru).Should().Equal((ZoneType.Battlefield, ZoneType.Command));
    }

    [Fact]
    public async Task DeclinedOnce_ItIsNotAskedTwiceAboutTheSameEvent()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(false); // one answer: asking again would throw

        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", isamaru);

        isamaru.Zone.Should().Be(ZoneType.Hand);
    }

    // ── The game's own ───────────────────────────────────────────────────

    [Fact]
    public void EveryCommanderHasItsReplacementOnTheGamesBus_AndAGameWithoutCommandersHasNone()
    {
        using var commander = Table(alice: [Isamaru, Yawgmoth]);
        commander.Services.Replacements.Registered<ZoneMoveIntent>().OfType<CommanderReturnReplacement>()
            .Select(r => r.Commander)
            .Should().BeEquivalentTo(commander.Game.Commanders.Commanders.Select(c => c.Card));

        using var modern = new TestGame();
        modern.Services.Replacements.Registered<ZoneMoveIntent>().OfType<CommanderReturnReplacement>()
            .Should().BeEmpty();
        modern.Services.StateBasedActions.Checks.Should().Contain(c => c.Name == "CommanderReturn");
        modern.CheckStateBasedActions().Should().BeFalse();
    }

    [Fact]
    public async Task ASimulatedCopy_HasItsOwnReplacements_AndRemembersWhatTheOwnerLeft()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.Script(game.Alice).QueueYesNo(false);
        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", isamaru);
        game.Game.Commanders.OwnerLeftItThere(isamaru).Should().BeTrue();

        var state = GameStateCloner.Clone(game.Players);
        var copy = state.Players[0].Game!;
        var copied = (Card)state.CardMap[isamaru.InstanceId];

        copy.Commanders.OwnerLeftItThere(copied).Should().BeTrue("the copy's owner answered too");
        var live = game.Services.Replacements.Registered<ZoneMoveIntent>().OfType<CommanderReturnReplacement>().ToList();
        var theirs = copy.Services.Replacements.Registered<ZoneMoveIntent>().OfType<CommanderReturnReplacement>().ToList();
        theirs.Select(r => r.Commander).Should().BeEquivalentTo(live.Select(r => r.Commander));
        theirs.Should().NotIntersectWith(live);
    }

    [Fact]
    public void ACommanderThatStartsAPositionInTheGraveyard_GotThereEarlier_NobodyIsAsked()
    {
        using var game = Table();
        var isamaru = game.CommandersOf(game.Alice)[0];

        game.Place(game.Alice, isamaru, ZoneType.Graveyard);

        game.CheckStateBasedActions().Should().BeFalse();
        isamaru.Zone.Should().Be(ZoneType.Graveyard);
        game.Script(game.Alice).YesNoAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task ABotSeat_PutsItsCommanderIntoTheCommandZone()
    {
        using var game = Table();
        var isamaru = OnTheBattlefield(game, game.Alice);
        game.SetAgent(game.Alice, new Majik.Core.Players.Agents.HeuristicBotAgent());

        await CastAndResolveAsync(game, game.Bob, "Doom Blade", "1B", isamaru);
        isamaru.Zone.Should().Be(ZoneType.Command);

        game.Enter(game.Alice, isamaru);
        await CastAndResolveAsync(game, game.Bob, "Unsummon", "U", isamaru);
        isamaru.Zone.Should().Be(ZoneType.Command);
    }

    /// <summary>A seat that notes, in one list for the table, who was asked an
    /// optional yes/no, and answers as the seat it wraps.</summary>
    public class AskedProxy : System.Reflection.DispatchProxy
    {
        private Majik.Core.Players.Agents.IPlayerAgent _inner = null!;
        private string _name = "";
        private List<string> _asked = null!;

        public static Majik.Core.Players.Agents.IPlayerAgent Around(
            Majik.Core.Players.Agents.IPlayerAgent inner, string name, List<string> asked)
        {
            var proxy = Create<Majik.Core.Players.Agents.IPlayerAgent, AskedProxy>();
            var self = (AskedProxy)(object)proxy;
            (self._inner, self._name, self._asked) = (inner, name, asked);
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(Majik.Core.Players.Agents.IPlayerAgent.ChooseOptionalAsync)) _asked.Add(_name);
            return method.Invoke(_inner, args);
        }
    }
}
