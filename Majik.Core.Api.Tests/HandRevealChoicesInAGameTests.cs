using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 701.20 / CR 608.2d — "target opponent reveals their hand. You [may]
/// choose a [filter] card from it": the caster chooses among the cards that
/// match the filter while the hand is revealed, a "may" lets them decline, and
/// a discard is a real discard (CR 701.9). Real games through
/// <see cref="GameFacade"/>, cards built from decks, two remote seats (issue
/// 3649).
/// </summary>
public partial class FactorySpellsInAGameTests
{
    /// <summary>The first card choice Alice is asked while Bob's hand holds a
    /// card she could pick: the candidate names, and whether Bob's hand was
    /// revealed to her at that moment.</summary>
    private sealed class ChoiceWatch
    {
        public List<string>? Candidates { get; private set; }
        public bool? HandRevealedToAlice { get; private set; }

        public void Attach(Table t, string anyOf)
        {
            t.Observe = p =>
            {
                if (p.PlayerId != t.Alice.Id || Candidates is not null) return;
                // #3795 — the choice is a reveal prompt: the whole hand, with
                // the cards she may choose marked eligible.
                var offered = Offered(p);
                if (!offered.Any(c => c.Name == anyOf)) return;
                Candidates = offered.Select(c => c.Name).ToList();
                var bobHand = t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(x => x.Id == t.Bob.Id).Hand.Cards;
                HandRevealedToAlice = bobHand.Count > 0 && bobHand.All(c => c.IsRevealed && c.InstanceId != Guid.Empty);
            };
        }
    }

    /// <summary>#3795 — the cards a choice prompt offers: the eligible cards of
    /// a reveal prompt (the whole hand is shown, these may be chosen), or a
    /// pick prompt's candidates.</summary>
    internal static IReadOnlyList<CardSnapshotDto> Offered(PromptDto p) =>
        p.RevealView is { } view
            ? view.Revealed.Where(c => view.EligibleInstanceIds.Contains(c.InstanceId)).ToList()
            : p.ChoiceView is not null ? p.Candidates ?? (IReadOnlyList<CardSnapshotDto>)Array.Empty<CardSnapshotDto>() : Array.Empty<CardSnapshotDto>();

    private static List<string> HandDiscards(Table t)
    {
        var list = new List<string>();
        t.Facade.EventBus.Subscribe<DiscardedEvent>(e => { lock (list) list.Add(e.Card.Name); });
        return list;
    }

    [Fact]
    public async Task Duress_TheCasterChoosesAmongNoncreatureNonlandCards_AndThatCardIsDiscarded()
    {
        var alice = new Seat { Hand = ["Duress"], Lands = Lands(CardSubtype.Swamp, 1), Picks = ["Counterspell"] };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears", "Counterspell"] };
        var t = Build(alice, bob);
        var watch = new ChoiceWatch();
        watch.Attach(t, "Counterspell");
        var discards = HandDiscards(t);

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Duress", () => true) { Targets = ["Bob"] });

        watch.Candidates.Should().NotBeNull("Alice chooses the card");
        watch.Candidates.Should().BeEquivalentTo(new[] { "Lightning Bolt", "Counterspell" },
            "Duress offers noncreature, nonland cards only");
        watch.HandRevealedToAlice.Should().BeTrue("the hand is revealed while she chooses (CR 701.20)");
        t.Find(t.Bob, "Counterspell", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Hand).Should().NotBeNull();
        discards.Should().Contain("Counterspell", "CR 701.9 — a real discard");
    }

    // Nightsnare and Psychic Intrusion are bound by a template that drops part
    // of their text (#4229), so a game does not let them be cast (#4156).
    private const string RefusedUntil4229 = "Not playable until #4229: its template drops part of its text (#4156)";

    [Fact(Skip = RefusedUntil4229)]
    public async Task Nightsnare_TheCasterMayChooseACard_AndThatCardIsDiscarded()
    {
        var alice = new Seat { Hand = ["Nightsnare"], Lands = Lands(CardSubtype.Swamp, 4), Picks = ["Grizzly Bears"] };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var watch = new ChoiceWatch();
        watch.Attach(t, "Grizzly Bears");
        var discards = HandDiscards(t);

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Nightsnare", () => true) { Targets = ["Bob"] });

        watch.Candidates.Should().BeEquivalentTo(new[] { "Lightning Bolt", "Grizzly Bears" });
        watch.HandRevealedToAlice.Should().BeTrue();
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Graveyard).Should().NotBeNull();
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
        discards.Should().Contain("Grizzly Bears");
    }

    [Fact(Skip = RefusedUntil4229)]
    public async Task Nightsnare_TheCasterMayDecline_AndNoCardIsChosen()
    {
        var alice = new Seat { Hand = ["Nightsnare"], Lands = Lands(CardSubtype.Swamp, 4), DeclineChoices = true };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var watch = new ChoiceWatch();
        watch.Attach(t, "Grizzly Bears");

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Nightsnare", () => true) { Targets = ["Bob"] });

        t.Cast.Should().Contain("Nightsnare");
        watch.Candidates.Should().NotBeNull("Alice is asked, and declines");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Hand).Should().NotBeNull("CR 608.2d — she chose no card");
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact]
    public async Task Castigate_TheCasterChoosesANonlandCard_AndThatCardIsExiled()
    {
        var alice = new Seat
        {
            Hand = ["Castigate"],
            Lands = [CardSubtype.Plains, CardSubtype.Swamp],
            Picks = ["Grizzly Bears"],
        };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var watch = new ChoiceWatch();
        watch.Attach(t, "Grizzly Bears");

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Castigate", () => true) { Targets = ["Bob"] });

        watch.Candidates.Should().BeEquivalentTo(new[] { "Lightning Bolt", "Grizzly Bears" });
        watch.HandRevealedToAlice.Should().BeTrue();
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull();
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact(Skip = RefusedUntil4229)]
    public async Task PsychicIntrusion_TheCasterChoosesFromTheGraveyardOrTheHand()
    {
        var alice = new Seat
        {
            Hand = ["Psychic Intrusion"],
            Lands = [CardSubtype.Island, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp, CardSubtype.Swamp],
            Picks = ["Counterspell"],
        };
        var bob = new Seat { Hand = ["Lightning Bolt"], Graveyard = ["Counterspell"] };
        var t = Build(alice, bob);
        var watch = new ChoiceWatch();
        watch.Attach(t, "Lightning Bolt");

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Psychic Intrusion", () => true) { Targets = ["Bob"] });

        watch.Candidates.Should().BeEquivalentTo(new[] { "Lightning Bolt", "Counterspell" },
            "a nonland card from that player's graveyard or hand");
        watch.HandRevealedToAlice.Should().BeTrue();
        t.Find(t.Bob, "Counterspell", ZoneType.Exile).Should().NotBeNull();
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
    }

    [Fact]
    public async Task VendilionClique_TheControllerMayDecline_AndNothingIsBottomedOrDrawn()
    {
        var alice = new Seat { Hand = ["Vendilion Clique"], Lands = Lands(CardSubtype.Island, 3), DeclineChoices = true };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var watch = new ChoiceWatch();
        watch.Attach(t, "Lightning Bolt");
        int? bobHandBefore = null;
        var observe = t.Observe!;
        t.Observe = p =>
        {
            if (bobHandBefore is null && p.PlayerId == t.Alice.Id && Offered(p).Any(c => c.Name == "Lightning Bolt"))
                bobHandBefore = t.Bob.Zones.Hand.GetCards().Count();
            observe(p);
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Vendilion Clique", () => true));

        watch.Candidates.Should().NotBeNull("Alice is asked, and declines");
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand).Should().NotBeNull();
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Hand).Should().NotBeNull();
        t.Bob.Zones.Hand.GetCards().Count().Should().Be(bobHandBefore!.Value, "no card was bottomed, so Bob draws none");
    }

    [Fact]
    public async Task DeepCavernBat_LooksAtTheHandForItsControllerOnly_AndExilesTheChosenCard()
    {
        var alice = new Seat { Hand = ["Deep-Cavern Bat"], Lands = Lands(CardSubtype.Swamp, 2), Picks = ["Grizzly Bears"] };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var log = new RevealLog();
        using var _ = log.Attach(t.Facade);
        (HandView Alice, HandView Bob)? during = null;
        List<string>? candidates = null;
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || during is not null) return;
            if (!Offered(p).Any(c => c.Name == "Grizzly Bears")) return;
            during = Views(t.Facade);
            candidates = Offered(p).Select(c => c.Name).ToList();
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Deep-Cavern Bat", () => true) { Targets = ["Bob"] });

        during.Should().NotBeNull("Alice chooses while looking at Bob's hand");
        candidates.Should().BeEquivalentTo(new[] { "Lightning Bolt", "Grizzly Bears" });
        var (aliceView, bobView) = during!.Value;
        aliceView.Opponent.Should().OnlyContain(c => c.IsRevealed && c.InstanceId != Guid.Empty);
        bobView.Own.Should().OnlyContain(c => c.IsRevealed, "Bob is told Alice can see his hand");
        t.Find(t.Bob, "Grizzly Bears", ZoneType.Exile).Should().NotBeNull();
        AssertMasked(Views(t.Facade).Alice.Opponent);

        // A look is private: per-player events; the spectator channel gets
        // the looked-at cards masked.
        var looks = log.Items.Where(i => Prop(i.Payload, "reason") == "Deep-Cavern Bat").ToList();
        looks.Should().NotBeEmpty();
        looks.Should().NotContain(i => i.Recipient == "Everyone");
        looks.Where(i => i.Recipient == "Spectator").Should().NotBeEmpty()
            .And.OnlyContain(i => Prop(i.Payload, "cardId") == Guid.Empty.ToString());
    }
}
