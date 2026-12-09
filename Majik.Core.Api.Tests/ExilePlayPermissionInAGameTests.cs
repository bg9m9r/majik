using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 118.9 / 514.2 — a permission to play an exiled card ends with its
/// duration in a real game, for deck-built cards (the card-name dispatcher
/// builds them with no captured event bus, issue 3613). The exiled card is
/// offered while the permission lasts, is not offered after it ends, and a
/// cast of it submitted then is rejected.
/// </summary>
public sealed partial class FactorySpellsInAGameTests
{
    /// <summary>Watches Alice's priority prompts: the turns on which
    /// <paramref name="exiled"/> is offered as a cast from exile, and on
    /// <paramref name="submitOnTurn"/> submits that cast once, whether or not
    /// it is offered.</summary>
    private sealed class ExileOfferWatch(Table t, Card exiled, int submitOnTurn)
    {
        public SortedSet<int> OfferedOnTurns { get; } = new();
        public Task? Submitted { get; private set; }

        public void Observe(PromptDto p)
        {
            if (p.PlayerId != t.Alice.Id || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return;
            if (exiled.Zone != ZoneType.Exile) return;
            var turn = t.Facade.CurrentTurn;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == exiled.InstanceId && o.Kind == "FromExile") == true)
                lock (OfferedOnTurns) OfferedOnTurns.Add(turn);
            if (turn == submitOnTurn && Submitted is null)
                Submitted = t.Facade.SubmitAsync(new CastSpellCommand(exiled.InstanceId, Array.Empty<Guid>(), null, null, "exile")
                    { PlayerId = t.Alice.Id });
        }

        /// <summary>The submitted cast's outcome: the rejection message, or
        /// null when it was accepted.</summary>
        public async Task<string?> RejectionAsync()
        {
            try
            {
                await Submitted!.WaitAsync(HangGuard.Bound);
                return null;
            }
            catch (Exception ex) when (ex is not TimeoutException)
            {
                return ex.Message;
            }
        }
    }

    /// <summary>Plays the game; the watch's own checks come first, so on a
    /// failure the reason is the permission, not a knock-on prompt.</summary>
    private static async Task PlayWatched(Table t, Seat alice, Seat bob, int turns, ExileOfferWatch watch, Action<ExileOfferWatch, string?> check, params Step[] steps)
    {
        t.Observe = watch.Observe;
        Exception? played = null;
        try { await Play(t, alice, bob, turns, 0, steps); }
        catch (Exception ex) { played = ex; }
        check(watch, await watch.RejectionAsync());
        if (played is not null) throw played;
    }

    [Fact]
    public async Task AbbotOfKeralKeep_ExiledCard_IsPlayableUntilEndOfTurn_AndNotOnAlicesNextTurn()
    {
        var alice = new Seat { Hand = ["Abbot of Keral Keep"], Lands = Lands(CardSubtype.Mountain, 3), LibraryTop = ["Lightning Bolt"] };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt", ZoneType.Library)!;
        var watch = new ExileOfferWatch(t, bolt, submitOnTurn: 3);

        // Turn 1: Abbot enters and exiles Lightning Bolt ("until end of turn,
        // you may play that card"); Alice keeps it there. Turn 3: her next turn.
        await PlayWatched(t, alice, bob, 3, watch, (w, rejection) =>
        {
            bolt.Zone.Should().Be(ZoneType.Exile);
            w.OfferedOnTurns.Should().Contain(1, "the permission lasts until the end of turn 1");
            w.OfferedOnTurns.Should().NotContain(3, "\"until end of turn\" ended at turn 1's cleanup (CR 514.2)");
            rejection.Should().NotBeNull("a cast from exile without a permission is not legal (CR 118.9)");
        }, new Step(true, "Abbot of Keral Keep", () => t.Facade.CurrentTurn == 1));

        bolt.RuntimeExileCastAllowedCaster.Should().BeNull("the grant was revoked");
        t.Cast.Should().NotContain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(20);
    }

    // "Until the end of your next turn" with Mishra's Research Desk ("{1},
    // {T}, Sacrifice: Exile the top two cards of your library. Choose one of
    // them. Until the end of your next turn, you may play that card."). Reckless
    // Impulse, the card named in issue 3613, cannot be cast in a real game
    // (#3789), and Hugs, Grisly Guardian exiles nothing there (#3786).
    [Fact]
    public async Task MishrasResearchDesk_ChosenCard_IsPlayableUntilTheEndOfAlicesNextTurn_AndNotAfter()
    {
        var alice = new Seat
        {
            Battlefield = ["Mishra's Research Desk"],
            Lands = Lands(CardSubtype.Mountain, 2),
            LibraryTop = ["Lightning Bolt", "Shock"],
            Picks = ["Lightning Bolt"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt", ZoneType.Library)!;
        var watch = new ExileOfferWatch(t, bolt, submitOnTurn: 5);

        // Turn 1: the Desk exiles Lightning Bolt and Shock; Alice chooses the
        // Bolt. Turn 3 is Alice's next turn; turn 5 is after it.
        await PlayWatched(t, alice, bob, 5, watch, (w, rejection) =>
        {
            bolt.Zone.Should().Be(ZoneType.Exile);
            w.OfferedOnTurns.Should().Contain(new[] { 1, 3 }, "the permission lasts until the end of Alice's next turn, turn 3");
            w.OfferedOnTurns.Should().NotContain(5, "it ended at turn 3's cleanup (CR 514.2)");
            rejection.Should().NotBeNull("a cast from exile without a permission is not legal (CR 118.9)");
        }, new Step(true, "Mishra's Research Desk", () => t.Facade.CurrentTurn == 1) { Activate = true, From = ZoneType.Battlefield });

        t.Find(t.Alice, "Mishra's Research Desk", ZoneType.Graveyard).Should().NotBeNull("it was sacrificed");
        bolt.RuntimeExileCastAllowedCaster.Should().BeNull("the grant was revoked");
        t.Cast.Should().NotContain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(20);
    }

    // CR 400.7 / 715.3d — Brazen Borrower's permission to be cast from exile
    // after Petty Theft belongs to that exiled object. Cast from exile and
    // countered, it goes to the graveyard; exiled from there by Bojuka Bog, it
    // is a new object with no permission (issue 3753). The adventure is cast as
    // Petty Theft (CR 715.3b), so the creature is named once on the stack.
    [Fact]
    public async Task BrazenBorrower_CastFromExileAndCountered_ThenExiledAgain_IsNotOffered()
    {
        var alice = new Seat { Hand = ["Brazen Borrower"], Lands = Lands(CardSubtype.Island, 5) };
        var bob = new Seat
        {
            Hand = ["Counterspell", "Bojuka Bog"],
            Battlefield = ["Memnite"],
            Lands = Lands(CardSubtype.Island, 2),
        };
        var t = Build(alice, bob);
        var borrower = (Card)t.Find(t.Alice, "Brazen Borrower", ZoneType.Hand)!;
        var countered = false;
        var offeredAfter = new SortedSet<int>();
        t.Observe = p =>
        {
            if (p.PlayerId != t.Alice.Id || !countered || borrower.Zone != ZoneType.Exile) return;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == borrower.InstanceId) == true)
                lock (offeredAfter) offeredAfter.Add(t.Facade.CurrentTurn);
        };

        await Play(t, alice, bob, 3, 0,
            new Step(true, "Brazen Borrower", () => t.Facade.CurrentTurn == 1) { OptionKind = "Adventure", Targets = ["Memnite"], CastName = "Petty Theft" },
            new Step(true, "Brazen Borrower", () => t.Facade.CurrentTurn == 1 && borrower.Zone == ZoneType.Exile) { From = ZoneType.Exile, OptionKind = "FromExile" },
            new Step(false, "Counterspell", () => borrower.Zone == ZoneType.Stack && t.Cast.Count(n => n == "Brazen Borrower") == 1) { Targets = ["Brazen Borrower"] },
            new Step(false, "Bojuka Bog", () => { if (borrower.Zone == ZoneType.Graveyard) countered = true; return countered && t.Facade.CurrentTurn == 2; }) { PlayLand = true, Targets = ["Alice"] });

        countered.Should().BeTrue("the Borrower cast from exile was countered");
        borrower.Zone.Should().Be(ZoneType.Exile, "Bojuka Bog exiled Alice's graveyard");
        borrower.RuntimeExileCastAllowedCaster.Should().BeNull("the permission ended when the card left exile (CR 400.7)");
        offeredAfter.Should().BeEmpty("the card exiled by Bojuka Bog is a new object with no permission to cast it");
    }
}