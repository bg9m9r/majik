using System.Text.Json;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 701.20 / CR 400.2 — a card in a hand is shown to a player only while the
/// rules say so, in the per-viewer state a client receives
/// (<see cref="GameFacade.GetStateFor"/>) and in the per-viewer events. Real
/// games through <see cref="GameFacade"/> with two remote seats.
/// </summary>
public partial class FactorySpellsInAGameTests
{
    private sealed record HandView(IReadOnlyList<CardSnapshotDto> Opponent, IReadOnlyList<CardSnapshotDto> Own);

    /// <summary>Bob's hand as Alice sees it, and as Bob sees it.</summary>
    private static (HandView Alice, HandView Bob) Views(GameFacade f)
    {
        HandView Of(Guid viewer, Guid other)
        {
            var s = f.GetStateFor(viewer)!;
            return new HandView(
                s.Players.Single(p => p.Id == other).Hand.Cards,
                s.Players.Single(p => p.Id == viewer).Hand.Cards);
        }
        return (Of(f.Alice.Id, f.Bob.Id), Of(f.Bob.Id, f.Alice.Id));
    }

    private static string? Prop(JsonElement e, string name) =>
        e.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: not JsonValueKind.Undefined } p
            ? p.Value.ToString()
            : null;

    /// <summary>Every CardRevealedEvent as each recipient received it.</summary>
    private sealed class RevealLog
    {
        public List<(string Recipient, JsonElement Payload)> Items { get; } = new();

        public IDisposable Attach(GameFacade f) => f.SubscribeEnvelopes(env =>
        {
            if (env.Public.Type != "CardRevealedEvent") return;
            lock (Items)
            {
                if (env.PerPlayer is { } per)
                {
                    Items.Add(("Alice", per[f.Alice.Id].Payload));
                    Items.Add(("Bob", per[f.Bob.Id].Payload));
                    if (env.Spectator is { } spec) Items.Add(("Spectator", spec.Payload));
                }
                else
                {
                    Items.Add(("Everyone", env.Public.Payload));
                }
            }
        });
    }

    private static void AssertMasked(IReadOnlyList<CardSnapshotDto> hand)
    {
        hand.Should().NotBeEmpty();
        hand.Should().OnlyContain(c => c.InstanceId == Guid.Empty && c.Name == "(hidden)" && !c.IsRevealed,
            "with no reveal running, the opponent's hand is placeholders only (CR 400.2)");
    }

    [Fact]
    public async Task Thoughtseize_TheTargetsHandIsRevealedToTheCasterDuringTheChoice_AndMaskedAgainAfter()
    {
        var alice = new Seat { Hand = ["Thoughtseize"], Lands = Lands(CardSubtype.Swamp, 1), Picks = ["Lightning Bolt"] };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var log = new RevealLog();
        using var _ = log.Attach(t.Facade);
        (HandView Alice, HandView Bob)? during = null;
        List<Guid>? bobHand = null;
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || during is not null) return;
            if (p.Candidates?.Any(c => c.Name == "Lightning Bolt") != true) return;
            during = Views(t.Facade);
            bobHand = t.Bob.Zones.Hand.GetCards().Select(c => c.InstanceId).ToList();
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Thoughtseize", () => true) { Targets = ["Bob"] });

        during.Should().NotBeNull("Alice was asked to choose a card from Bob's revealed hand");
        var (aliceView, bobView) = during!.Value;
        // CR 701.20 — every card of the revealed hand, in its hand position.
        aliceView.Opponent.Select(c => c.InstanceId).Should().Equal(bobHand!);
        aliceView.Opponent.Should().OnlyContain(c => c.IsRevealed && c.Name != "(hidden)");
        aliceView.Opponent.Select(c => c.Name).Should().Contain(new[] { "Lightning Bolt", "Grizzly Bears" });
        // The owner is told which of their cards the opponent can see.
        bobView.Own.Should().OnlyContain(c => c.IsRevealed);
        aliceView.Own.Should().OnlyContain(c => !c.IsRevealed);

        // Afterwards: the discarded Bolt is gone and the rest is masked again.
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Graveyard).Should().NotBeNull();
        var (aliceAfter, bobAfter) = Views(t.Facade);
        AssertMasked(aliceAfter.Opponent);
        bobAfter.Own.Should().OnlyContain(c => !c.IsRevealed);

        // The events agree with the state: one public reveal per card, real ids.
        var reveals = log.Items.Where(i => Prop(i.Payload, "reason") == "Thoughtseize").ToList();
        reveals.Should().OnlyContain(i => i.Recipient == "Everyone");
        reveals.Select(i => Guid.Parse(Prop(i.Payload, "cardId")!)).Should().BeEquivalentTo(bobHand!);
    }

    [Fact]
    public async Task InquisitionOfKozilek_RevealsTheHandWhileTheCasterChooses_ThenMasksIt()
    {
        var alice = new Seat { Hand = ["Inquisition of Kozilek"], Lands = Lands(CardSubtype.Swamp, 1), Picks = ["Grizzly Bears"] };
        var bob = new Seat { Hand = ["Grizzly Bears", "Lightning Bolt"] };
        var t = Build(alice, bob);
        HandView? during = null;
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || during is not null) return;
            if (p.Candidates?.Any(c => c.Name == "Grizzly Bears") != true) return;
            during = Views(t.Facade).Alice;
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Inquisition of Kozilek", () => true) { Targets = ["Bob"] });

        during.Should().NotBeNull();
        during!.Opponent.Should().OnlyContain(c => c.IsRevealed && c.InstanceId != Guid.Empty);
        AssertMasked(Views(t.Facade).Alice.Opponent);
    }

    [Fact]
    public async Task VendilionClique_LooksAtTheHand_ForItsControllerOnly()
    {
        var alice = new Seat { Hand = ["Vendilion Clique"], Lands = Lands(CardSubtype.Island, 3), Picks = ["Lightning Bolt"] };
        var bob = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"] };
        var t = Build(alice, bob);
        var log = new RevealLog();
        using var _ = log.Attach(t.Facade);
        (HandView Alice, HandView Bob)? during = null;

        Guid boltId = Guid.Empty;
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || during is not null) return;
            if (p.Candidates?.Any(c => c.Name == "Lightning Bolt") != true) return;
            during = Views(t.Facade);

            boltId = t.Find(t.Bob, "Lightning Bolt", ZoneType.Hand)!.InstanceId;
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Vendilion Clique", () => true));

        during.Should().NotBeNull("Alice chooses from the hand she is looking at");
        var (aliceView, bobView) = during!.Value;
        aliceView.Opponent.Should().OnlyContain(c => c.IsRevealed && c.InstanceId != Guid.Empty);
        bobView.Own.Should().OnlyContain(c => c.IsRevealed, "Bob is told Alice can see his hand");


        // The chosen card is revealed and bottomed; Bob draws; the look is over.
        t.Find(t.Bob, "Lightning Bolt", ZoneType.Library).Should().NotBeNull();
        AssertMasked(Views(t.Facade).Alice.Opponent);

        // A look is private: per-player events, and anyone who is not Alice or
        // Bob (the spectator channel) gets the looked-at cards masked.
        var looks = log.Items.Where(i => Prop(i.Payload, "reason") == "Vendilion Clique" && Prop(i.Payload, "viewerIds") is not null).ToList();
        looks.Should().NotBeEmpty();
        looks.Where(i => i.Recipient == "Alice").Should().OnlyContain(i => Prop(i.Payload, "cardId") != Guid.Empty.ToString());
        looks.Where(i => i.Recipient == "Spectator").Should().NotBeEmpty()
            .And.OnlyContain(i => Prop(i.Payload, "cardId") == Guid.Empty.ToString() && Prop(i.Payload, "cardName") == "(hidden)");
        // "That player reveals the chosen card": public.
        log.Items.Should().Contain(i => i.Recipient == "Everyone" && Prop(i.Payload, "cardId") == boltId.ToString());
    }

    [Fact]
    public async Task TempleOfTheDragonQueen_RevealingADragon_IsAnnouncedToBoth_AndTheCardIsNotLeftVisible()
    {
        var alice = new Seat { Hand = ["Temple of the Dragon Queen", "Glorybringer"], Picks = ["Glorybringer"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var log = new RevealLog();
        using var _ = log.Attach(t.Facade);

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Temple of the Dragon Queen", () => true) { PlayLand = true });

        var temple = t.Find(t.Alice, "Temple of the Dragon Queen", ZoneType.Battlefield);
        temple.Should().NotBeNull();
        ((Permanent)temple!).IsTapped.Should().BeFalse("Alice revealed a Dragon card");
        // (The opening hand is over seven, so the cleanup discard may have
        // taken the Dragon by the end of the turn.)
        var dragon = t.All(t.Alice, "Glorybringer").Single();
        log.Items.Should().Contain(i => i.Recipient == "Everyone" && Prop(i.Payload, "cardId") == dragon.InstanceId.ToString(),
            "CR 701.20 — the revealed card is shown to every player");
        // The reveal lasted only while the land entered.
        var s = t.Facade.GetStateFor(t.Bob.Id)!;
        AssertMasked(s.Players.Single(p => p.Id == t.Alice.Id).Hand.Cards);
        t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id).Hand.Cards
            .Should().OnlyContain(c => !c.IsRevealed);
    }

    [Fact]
    public async Task ACardThatStaysRevealed_IsVisibleUntilItLeavesTheHand()
    {
        // No implemented card keeps a hand card revealed yet: the engine's
        // "stays revealed" grant is applied directly to a card in a real game.
        var alice = new Seat { Hand = ["Lightning Bolt", "Grizzly Bears"], Lands = Lands(CardSubtype.Mountain, 1) };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = t.Find(t.Alice, "Lightning Bolt", ZoneType.Hand)!;
        HandReveals.KeepRevealed(bolt);
        List<CardSnapshotDto>? before = null;
        t.Observe = p =>
        {
            if (before is null && p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
                before = t.Facade.GetStateFor(t.Bob.Id)!.Players.Single(x => x.Id == t.Alice.Id).Hand.Cards.ToList();
        };

        await Play(t, alice, bob, maxTurns: 1, firstSlot: 0,
            new Step(true, "Lightning Bolt", () => true) { Targets = ["Bob"] });

        before.Should().NotBeNull();
        before!.Should().ContainSingle(c => c.IsRevealed).Which.InstanceId.Should().Be(bolt.InstanceId);
        before.Where(c => !c.IsRevealed).Should().OnlyContain(c => c.InstanceId == Guid.Empty);
        // CR 400.7 — once cast, it is a new object; a card returning to the
        // hand would not be revealed. Bob's view of Alice's hand is masked.
        AssertMasked(t.Facade.GetStateFor(t.Bob.Id)!.Players.Single(x => x.Id == t.Alice.Id).Hand.Cards);
    }
}
