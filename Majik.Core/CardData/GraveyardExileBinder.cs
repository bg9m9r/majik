using System.Runtime.CompilerServices;
using Majik.Core.Cards;
using Majik.Core.Effects;

namespace Majik.Core.CardData;

/// <summary>
/// Binds "If a(n) [object] would be put into [a / your / an opponent's]
/// graveyard [from anywhere], exile it instead." (CR 614.1a, 614.6) from a
/// permanent's printed text: while the permanent is on the battlefield, the
/// game's replacement bus carries one <see cref="GraveyardExileReplacement"/>
/// for it. Every card with the wording gets it at deck build, whether or not
/// its factory knows about it; a factory's own call is the same binding, and
/// a card is bound once.
/// </summary>
public static class GraveyardExileBinder
{
    private static readonly ConditionalWeakTable<ICard, GraveyardExileClause> Bound = new();

    /// <summary>The clause bound to <paramref name="card"/>, if any (guard tests).</summary>
    public static GraveyardExileClause? BoundClause(ICard card) =>
        Bound.TryGetValue(card, out var clause) ? clause : null;

    /// <summary>Bind from <paramref name="oracleText"/>. Returns whether the card
    /// carries the replacement (now or from an earlier call).</summary>
    public static bool Bind(ICard card, string? oracleText, ReplacementBus? replacements)
    {
        if (Bound.TryGetValue(card, out _)) return true;
        if (replacements is null || card is not Permanent permanent) return false;
        if (GraveyardExileClause.Parse(oracleText) is not { } clause) return false;
        Bound.Add(card, clause);
        permanent.AddBattlefieldRegistration(() =>
        {
            var replacement = new GraveyardExileReplacement(permanent, clause);
            replacements.Register<ZoneMoveIntent>(replacement);
            return () => replacements.Unregister<ZoneMoveIntent>(replacement);
        });
        return true;
    }
}
