using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Xunit;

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
                await Submitted!.WaitAsync(TimeSpan.FromSeconds(5));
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

    // "Until the end of your next turn" with Hugs, Grisly Guardian ("When
    // Hugs enters, exile the top X cards of your library. Until the end of
    // your next turn, you may play those cards."). Reckless Impulse, the card
    // named in issue 3613, cannot be cast in a real game: its oracle text
    // binds to no spell template (deck coverage: "cannot be cast"), so its
    // factory's expiry code never runs there (issue 3617).
    [Fact]
    public async Task HugsGrislyGuardian_ExiledCard_IsPlayableUntilTheEndOfAlicesNextTurn_AndNotAfter()
    {
        var alice = new Seat
        {
            Hand = ["Hugs, Grisly Guardian"],
            Lands = [.. Lands(CardSubtype.Mountain, 4), .. Lands(CardSubtype.Forest, 2)],
            LibraryTop = ["Lightning Bolt"],
        };
        var bob = new Seat();
        var t = Build(alice, bob);
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt", ZoneType.Library)!;
        var watch = new ExileOfferWatch(t, bolt, submitOnTurn: 5);

        // Turn 1: Hugs is cast with X = 1 and exiles Lightning Bolt. Turn 3 is
        // Alice's next turn; turn 5 is after it.
        await PlayWatched(t, alice, bob, 5, watch, (w, rejection) =>
        {
            t.Cast.Should().Contain("Hugs, Grisly Guardian");
            t.Alice.Zones.Exile.GetCards().Select(c => c.Name).Should().Contain("Lightning Bolt", "Hugs exiles the top X = 1 card");
            bolt.Zone.Should().Be(ZoneType.Exile);
            w.OfferedOnTurns.Should().Contain(new[] { 1, 3 }, "the permission lasts until the end of Alice's next turn, turn 3");
            w.OfferedOnTurns.Should().NotContain(5, "it ended at turn 3's cleanup (CR 514.2)");
            rejection.Should().NotBeNull("a cast from exile without a permission is not legal (CR 118.9)");
        }, new Step(true, "Hugs, Grisly Guardian", () => t.Facade.CurrentTurn == 1) { Xs = [1] });

        bolt.RuntimeExileCastAllowedCaster.Should().BeNull("the grant was revoked");
        t.Cast.Should().NotContain("Lightning Bolt");
        t.Bob.LifeTotal.Should().Be(20);
    }
}