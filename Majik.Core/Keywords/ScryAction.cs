using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Keywords;

/// <summary>CR 701.22. Resolve replacements before looking or asking for a partition.</summary>
public static class ScryAction
{
    public sealed record ScryDecision(IReadOnlyList<ICard> ToBottom, IReadOnlyList<ICard> TopOrder);

    public static ValueTask RunAsync(Player player, int n, ResolutionContext ctx, bool keepUnasked = false) =>
        LibraryKeywordAction.RunAsync([player], LibraryOperation.Scry, n, ctx, keepUnasked);

    internal static async ValueTask EachMayAsync(int n, ResolutionContext ctx)
    {
        if (ctx.Game is not { } game || n <= 0) return;
        var choices = await ctx.Decisions.AskInApnapOrder<bool>(game.AllPlayers, game.ActivePlayer,
            (p, _) => new YesNo(p, new DecisionContext(DecisionReason.May, $"Scry {n}?") { View = game }),
            ctx.Ct).ConfigureAwait(false);
        var players = choices.Where(c => c.Answer).Select(c => c.Player).ToList();
        await LibraryKeywordAction.RunAsync(players, LibraryOperation.Scry, n, ctx).ConfigureAwait(false);
    }

    /// <summary>Plain library look (CR 401.7).</summary>
    public static IReadOnlyList<ICard> Peek(Player player, int n) => Fx.LookAtTopN(player, n);

    /// <summary>Put cards back after an ordinary look.</summary>
    public static void PutBack(Player player, int n, ScryDecision decision)
    {
        var seen = Peek(player, n);
        var chosen = decision.TopOrder.Concat(decision.ToBottom).ToList();
        if (chosen.Count != seen.Count || !seen.ToHashSet().SetEquals(chosen))
            throw new InvalidOperationException("The decision must cover all looked-at cards exactly once.");
        Arrange(player, decision.TopOrder, decision.ToBottom);
    }

    internal static void Arrange(Player player, IReadOnlyList<ICard> top, IReadOnlyList<ICard> bottom)
    {
        var library = player.Zones.Library;
        foreach (var card in top.Reverse())
        {
            library.RemoveCard(card);
            library.InsertCardAt(0, card);
        }
        foreach (var card in bottom)
        {
            library.RemoveCard(card);
            library.AddCard(card);
        }
    }
}
