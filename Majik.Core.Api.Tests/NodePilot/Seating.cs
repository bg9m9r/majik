using System.Runtime.CompilerServices;
using Majik.Core.Api.Tests.Families;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>Who is who under a generated scenario, for the node pilot's games and the whole-line families' alike
/// (line-shape proof design 4.6).</summary>
internal static class Seating
{
    internal static (Player You, Player Owner, Player Active) Roles(Variant variant, TestGame g) => variant switch
    {
        Variant.ThreeSeats => g.Players.Count < 3
            ? throw new InvalidOperationException("ThreeSeats needs a scene of three seats.")
            : (g.Carol, g.Carol, g.Alice),
        Variant.ControlChange => (g.Alice, g.Bob, g.Alice),
        // The copy is made by, and is controlled by, the other player; the original stays with its owner.
        Variant.Copy => (g.Bob, g.Alice, g.Bob),
        _ => (g.Alice, g.Alice, g.Alice),
    };
}

/// <summary>
/// One game of a card under a generated scenario: who "you" are, who opposes you and how the card comes to be on your
/// battlefield (owned, taken from its owner, or a token copy). A whole-line family plays its card here, so the same
/// per-card game runs plain and under the three generated scenarios with nothing written for a card.
/// </summary>
internal sealed class Table
{
    private static readonly ConditionalWeakTable<TestGame, Table> Tables = new();
    private static readonly AsyncLocal<StrongBox<int>?> Opened = new();

    private readonly TestGame _game;

    private Table(TestGame game, Variant variant)
    {
        _game = game;
        Variant = variant;
        (You, Owner, Active) = Seating.Roles(variant, game);
    }

    public Variant Variant { get; }
    public Player You { get; }
    public Player Owner { get; }
    public Player Active { get; }

    /// <summary>The first seat that is not you.</summary>
    public Player Foe => _game.Players.First(p => !ReferenceEquals(p, You));

    /// <summary>The seats a two-player game between you and your foe never touches (CR 102.3).</summary>
    public IEnumerable<Player> Bystanders => _game.Players.Where(p => !ReferenceEquals(p, You) && !ReferenceEquals(p, Foe));

    /// <summary>A game for the scenario. The caller disposes it.</summary>
    public static TestGame New(Variant variant = Variant.Plain, string[]? deck = null)
    {
        var game = new TestGame(new TestSeat(Deck: deck), new TestSeat(Deck: deck),
            variant == Variant.ThreeSeats ? new TestSeat(Deck: deck) : null);
        var table = new Table(game, variant);
        Tables.Add(game, table);
        if (!ReferenceEquals(table.Active, game.Alice)) game.SetTurn(table.Active);
        if (Opened.Value is { } count) count.Value++;
        return game;
    }

    public static Table Of(TestGame game) => Tables.GetValue(game, g => new Table(g, Variant.Plain));

    /// <summary>Counts the games opened from here on in this test.</summary>
    public static StrongBox<int> CountGames() => Opened.Value = new StrongBox<int>();

    /// <summary>The card on your battlefield since an earlier turn, untapped.</summary>
    public Permanent Put(string name)
    {
        var card = Arrive(name);
        card.ClearSummoningSickness();
        if (card.IsTapped) card.Untap();
        return card;
    }

    /// <summary>The card comes under your control now: a card of yours put there, another player's taken (CR 108.3,
    /// 110.2), or a token copy of theirs (CR 707.2).</summary>
    public Permanent Arrive(string name) =>
        Variant != Variant.Copy && ReferenceEquals(Owner, You) ? (Permanent)_game.Place(You, name) : TakeNow(Stage(name));

    /// <summary>The card on its owner's battlefield, before <see cref="TakeNow"/> makes it yours.</summary>
    public Permanent Stage(string name) => (Permanent)_game.Place(Owner, name);

    /// <summary>You gain control of the card, or get a token copy of it in its place, now.</summary>
    public Permanent TakeNow(Permanent staged)
    {
        if (Variant != Variant.Copy)
        {
            _game.Services.Effects.Register(ControlEffects.Gain(staged, You));
            return staged;
        }

        var triggers = _game.Services.Triggers;
        var mark = triggers.PendingCount;
        var copy = TokenFactory.CreateCopies(staged, You, 1, _game.Services.Zones).Single();
        // The copy keeps what it copied (CR 707.2); the original goes, so its other lines do not act on the opponent's side.
        ScenarioKit.Leave(_game, staged, ZoneType.Exile);
        // As with a card these games put straight onto the battlefield, abilities that trigger on getting there are not
        // this proof's: what they do (return a land, sacrifice unless paid) is their own line's.
        triggers.Withdraw(triggers.QueuedSince(mark));
        return copy;
    }
}
