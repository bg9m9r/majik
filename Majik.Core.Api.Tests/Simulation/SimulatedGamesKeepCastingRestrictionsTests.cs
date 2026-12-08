using FluentAssertions;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.Simulation;

/// <summary>
/// #4441 — the bot's search runs on a copy of the game (#3696), and the copy
/// holds the casting restrictions of the position it was made from (CR 601.3):
/// what permanents impose, "this turn" restrictions and the spells already
/// cast this turn. The engine offers a seat the same casts in the copy as in
/// the game, so the search chooses only casts the game will accept.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SimulatedGamesKeepCastingRestrictionsTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    private static readonly string[] AliceLands =
    [
        "Plains", "Plains", "Plains", "Forest", "Forest", "Mountain", "Mountain", "Island", "Island",
        "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes",
    ];

    private static readonly string[] BobLands =
    [
        "Swamp", "Swamp", "Mountain", "Mountain", "Plains", "Plains", "Forest", "Forest", "Island", "Island",
    ];

    private static readonly string[] BobHand =
        ["Grizzly Bears", "Centaur Courser", "Memnite", "Savannah Lions", "Doom Blade", "Day of Judgment"];

    private static readonly string[] BobGraveyard = ["Think Twice"];

    /// <summary>Alice casts <paramref name="piece"/> (in Bob's turn when
    /// <paramref name="inBobsTurn"/>); in Bob's main phase, after he casts
    /// <paramref name="first"/>, the casts offered to him in the game and in a
    /// copy of it.</summary>
    private static async Task<(HashSet<string> Live, HashSet<string> Copy)> Offers(
        string piece, string? first = null, bool inBobsTurn = false)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [piece], Battlefield: AliceLands),
            new Seat(Hand: BobHand, Graveyard: BobGraveyard, Battlefield: BobLands));
        var card = t.In(t.Alice, ZoneType.Hand, piece);
        var opener = first is null ? null : t.In(t.Bob, ZoneType.Hand, first);
        t.PreferNames.Add("2");
        t.PreferTargets.Add(t.Bob.Id);
        HashSet<string>? live = null, copy = null;
        bool cast = false, opened = false;

        await t.RunAsync(_ =>
        {
            if (cast || t.StackCount > 0 || (inBobsTurn ? t.AliceTurn : !t.AliceTurn || !t.IsMain)) return null;
            cast = true;
            return LiveTable.Cast(card);
        }, p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || live is not null) return null;
            if (opener is not null && !opened) { opened = true; return LiveTable.Cast(opener); }
            live = Names(t, p.LegalActions!.CastableCardIds);
            copy = Names(t, CastsInACopy(t));
            return null;
        }, maxTurns: 2);

        t.Problems.Should().BeEmpty();
        live.Should().NotBeNull("Bob got a main phase");
        return (live!, copy!);
    }

    private static HashSet<string> Names(LiveTable t, IEnumerable<Guid> ids)
    {
        var cards = t.Bob.Zones.Hand.GetCards().Concat(t.Bob.Zones.Graveyard.GetCards())
            .ToDictionary(c => c.InstanceId, c => c.Name);
        return ids.Select(id => cards[id]).ToHashSet();
    }

    private static IReadOnlyList<Guid> CastsInACopy(LiveTable t)
    {
        IReadOnlyList<Guid>? offered = null;
        var sandbox = SandboxGame.From([t.Alice, t.Bob], new GameRandom(1),
            p => AsksOnce.Make(p.Id == t.Bob.Id
                ? ctx =>
                {
                    offered ??= OfferedPriorityActions.For(ctx).OfType<PriorityAction.CastSpell>()
                        .Select(c => c.Card.InstanceId).Distinct().ToList();
                }
                : null),
            cardRepo: Repo);
        try
        {
            sandbox.ResumeAsync(PhaseStateType.PreCombatMain, sandbox.State.PlayerFor(t.Bob), 2, 3)
                .GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
        offered.Should().NotBeNull("Bob got priority in the copy");
        return offered!;
    }

    /// <summary>A seat that passes. With <c>onPriority</c>, it sees the first
    /// ask and then ends the copy's run.</summary>
    public class AsksOnce : System.Reflection.DispatchProxy
    {
        private Action<Majik.Core.Game.GameContext>? _onPriority;

        public static IPlayerAgent Make(Action<Majik.Core.Game.GameContext>? onPriority)
        {
            var proxy = Create<IPlayerAgent, AsksOnce>();
            ((AsksOnce)(object)proxy)._onPriority = onPriority;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args)
        {
            // What a seat says about itself is no question to its player.
            if (m!.Name == "get_" + nameof(IPlayerAgent.Kind)) return Majik.Core.Decisions.SeatKind.Bot;
            if (m.Name != nameof(IPlayerAgent.ChoosePriorityActionAsync))
                throw new InvalidOperationException($"the copy asked for {m.Name}");
            if (_onPriority is null) return Task.FromResult(PriorityAction.Pass);
            _onPriority((Majik.Core.Game.GameContext)args![0]!);
            throw new OperationCanceledException();
        }
    }

    [Theory]
    [InlineData("Void Winnower", null, false)]
    [InlineData("Gaddock Teeg", null, false)]
    [InlineData("Sanctum Prelate", null, false)]
    [InlineData("Grafdigger's Cage", null, false)]
    [InlineData("Drannith Magistrate", null, false)]
    [InlineData("Eidolon of Rhetoric", "Grizzly Bears", false)]
    [InlineData("Ethersworn Canonist", "Grizzly Bears", false)]
    [InlineData("Orim's Chant", null, true)]
    public async Task TheCopyOffersTheCastsTheGameOffers(string piece, string? first, bool inBobsTurn)
    {
        var (live, copy) = await Offers(piece, first, inBobsTurn);

        BobHand.Concat(BobGraveyard).Except(live).Except(first is null ? [] : [first])
            .Should().NotBeEmpty("the restriction stops something");
        copy.Should().BeEquivalentTo(live);
    }
}
