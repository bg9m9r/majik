using System.Collections.Concurrent;
using FluentAssertions;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4441 — the client's bot (the default <see cref="Majik.Bot.BotSeat"/>) under
/// each kind of casting restriction (CR 601.3): total, per-turn count, mana
/// value and cast zone. It never sends a cast the engine refuses, and with a
/// forbidden and a legal spell it casts the legal one. That includes the X it
/// announces (CR 601.2e): a mana-value restriction judges the spell with it.
/// Alice, scripted, casts the restriction; Bob is the bot. Each case has a
/// control without the restriction, so the forbidden spell is one the bot
/// would cast.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BotRespectsCastingRestrictionsInAGameTests(ITestOutputHelper output)
{
    private static readonly string[] AliceLands =
    [
        "Plains", "Plains", "Plains", "Forest", "Forest", "Mountain", "Mountain", "Island", "Island",
        "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes",
    ];

    private sealed record Result(
        IReadOnlyList<(string Name, int X)> Casts, IReadOnlyList<string> Refused, IReadOnlyList<string> Problems)
    {
        public IEnumerable<string> Names => Casts.Select(c => c.Name);
    }

    private static string[] Many(string name, int count) => Enumerable.Repeat(name, count).ToArray();

    /// <summary>Alice casts <paramref name="piece"/> (null: nothing), in her
    /// first main phase or, for an instant, in Bob's turn; Bob's bot then
    /// plays his turn. Bob's library is cards he cannot pay for and holds no
    /// land, so his mana is exactly <paramref name="lands"/>.</summary>
    private async Task<Result> BotTurn(
        string? piece, string[] lands, string[]? hand = null, string[]? graveyard = null,
        string[]? aliceBoard = null, string? number = null, bool castInBobsTurn = false)
    {
        var t = LiveTable.Create(
            new Seat(Hand: piece is null ? [] : [piece], Battlefield: [.. AliceLands, .. aliceBoard ?? []]),
            new Seat(Hand: hand ?? [], Graveyard: graveyard ?? [], Battlefield: lands,
                Library: Many("Enormous Baloth", 20), Wastes: 0));
        var card = piece is null ? null : t.In(t.Alice, ZoneType.Hand, piece);
        if (number is not null) t.PreferNames.Add(number);
        t.PreferTargets.Add(t.Bob.Id);

        var refused = new ConcurrentBag<string>();
        var casts = new ConcurrentQueue<(string, int)>();
        t.Facade.ReplaceBobAgent(KeepsItsHand.Wrap(BotCastsUnderCostModifiersTests.Reasons.Wrap(
            Majik.Bot.BotSeat.Create(t.Facade.Bob, "Burn", seed: 1), refused)));
        t.Facade.EventBus.Subscribe<SpellCastEvent>(e =>
        {
            if (ReferenceEquals(e.Spell.Controller, t.Bob))
                casts.Enqueue((e.Spell.Card.Name, (e.Spell.Card as Majik.Core.Cards.Card)?.PendingCastX ?? 0));
        });

        var cast = false;
        await t.RunAsync(_ =>
        {
            if (card is null || cast || t.StackCount > 0) return null;
            if (castInBobsTurn ? t.AliceTurn : !t.AliceTurn || !t.IsMain) return null;
            cast = true;
            return LiveTable.Cast(card);
        }, maxTurns: 2);

        var result = new Result(casts.ToList(), refused.ToList(), t.Problems.ToList());
        output.WriteLine($"{piece ?? "(control)"}: cast [{string.Join(", ", result.Casts)}] refused [{string.Join(" | ", result.Refused)}]");
        result.Problems.Should().BeEmpty();
        if (card is not null) card.Zone.Should().NotBe(ZoneType.Hand, "Alice cast it");
        return result;
    }

    /// <summary>The bot as it is, except that it keeps the hand the test placed
    /// (it would mulligan a hand with no land, and shuffle it away).</summary>
    public class KeepsItsHand : System.Reflection.DispatchProxy
    {
        private Majik.Core.Players.Agents.IPlayerAgent _inner = null!;

        public static Majik.Core.Players.Agents.IPlayerAgent Wrap(Majik.Core.Players.Agents.IPlayerAgent inner)
        {
            var proxy = Create<Majik.Core.Players.Agents.IPlayerAgent, KeepsItsHand>();
            ((KeepsItsHand)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args) =>
            m!.Name == nameof(Majik.Core.Players.Agents.IPlayerAgent.ChooseMulliganAsync)
                ? Task.FromResult(Majik.Core.Players.Agents.MulliganDecision.Keep)
                : m.Invoke(_inner, args);
    }

    // ── total ───────────────────────────────────────────────────────────

    [Fact]
    public async Task OrimsChant_TheBotSendsNoCast()
    {
        string[] lands = Many("Forest", 5);
        string[] hand = ["Grizzly Bears", "Centaur Courser"];
        (await BotTurn(null, lands, hand)).Names.Should().BeEquivalentTo(hand, "control");

        var r = await BotTurn("Orim's Chant", lands, hand, castInBobsTurn: true);

        r.Refused.Should().BeEmpty();
        r.Casts.Should().BeEmpty("Bob can't cast spells this turn");
    }

    // ── per-turn count ──────────────────────────────────────────────────

    [Fact]
    public async Task EidolonOfRhetoric_TheBotCastsOneSpell()
    {
        string[] lands = Many("Forest", 5);
        string[] hand = ["Grizzly Bears", "Centaur Courser"];
        (await BotTurn(null, lands, hand)).Names.Should().BeEquivalentTo(hand, "control");

        var r = await BotTurn("Eidolon of Rhetoric", lands, hand);

        r.Refused.Should().BeEmpty();
        r.Casts.Should().HaveCount(1);
    }

    [Fact]
    public async Task EtherswornCanonist_TheBotCastsOneNonartifactSpell_AndStillItsArtifact()
    {
        string[] lands = Many("Forest", 5);
        string[] hand = ["Grizzly Bears", "Centaur Courser", "Memnite"];
        (await BotTurn(null, lands, hand)).Names.Should().BeEquivalentTo(hand, "control");

        var r = await BotTurn("Ethersworn Canonist", lands, hand);

        r.Refused.Should().BeEmpty();
        r.Names.Should().HaveCount(2).And.Contain("Memnite");
    }

    // ── mana value ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("Void Winnower", null, "Rumbling Baloth", "Centaur Courser")]
    [InlineData("Gaddock Teeg", null, "Hedron Archive", "Centaur Courser")]
    [InlineData("Sanctum Prelate", "4", "Hedron Archive", "Centaur Courser")]
    public async Task ManaValueRestriction_TheBotCastsTheLegalSpell(
        string piece, string? number, string forbidden, string legal)
    {
        string[] lands = Many("Forest", 4);
        (await BotTurn(null, lands, [forbidden])).Names.Should().Equal([forbidden], "control");

        var r = await BotTurn(piece, lands, [forbidden, legal], number: number);

        r.Refused.Should().BeEmpty();
        r.Names.Should().Equal(legal);
    }

    /// <summary>{X}{G} with four Forests: X = 3 is mana value 4, which Void
    /// Winnower forbids, so the bot announces X = 2.</summary>
    [Fact]
    public async Task VoidWinnower_TheBotAnnouncesAnXItAllows()
    {
        string[] lands = Many("Forest", 4);
        (await BotTurn(null, lands, ["Goldvein Hydra"])).Casts.Should().Equal([("Goldvein Hydra", 3)], "control");

        var r = await BotTurn("Void Winnower", lands, ["Goldvein Hydra"]);

        r.Refused.Should().BeEmpty();
        r.Casts.Should().Equal(("Goldvein Hydra", 2));
    }

    /// <summary>The same for a lock's X (Chalice of the Void, {X}{X}): the
    /// opponent's two-drops make X = 2 best, and Sanctum Prelate on 4 forbids
    /// it.</summary>
    [Fact]
    public async Task SanctumPrelate_TheBotsLockTakesAnXItAllows()
    {
        string[] lands = Many("Forest", 4);
        string[] board = ["Grizzly Bears", "Grizzly Bears"];
        (await BotTurn(null, lands, ["Chalice of the Void"], aliceBoard: board))
            .Casts.Should().Equal([("Chalice of the Void", 2)], "control");

        var r = await BotTurn("Sanctum Prelate", lands, ["Chalice of the Void"], aliceBoard: board, number: "4");

        r.Refused.Should().BeEmpty();
        r.Casts.Should().Equal(("Chalice of the Void", 1));
    }

    // ── cast zone ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("Grafdigger's Cage")]
    [InlineData("Drannith Magistrate")]
    public async Task CastZoneRestriction_TheBotCastsFromHandOnly(string piece)
    {
        string[] lands = [.. Many("Swamp", 3), .. Many("Plains", 3)];
        string[] graveyard = ["Lingering Souls"];
        (await BotTurn(null, lands, graveyard: graveyard)).Names.Should().Contain("Lingering Souls", "control: flashback");

        var r = await BotTurn(piece, lands, ["Savannah Lions"], graveyard);

        r.Refused.Should().BeEmpty();
        r.Names.Should().Equal("Savannah Lions");
    }
}
