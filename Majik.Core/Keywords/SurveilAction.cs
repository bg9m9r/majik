using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Keywords;

/// <summary>CR 701.25. Resolve the look-size choice before the partition.</summary>
public static class SurveilAction
{
    public sealed record SurveilDecision(IReadOnlyList<ICard> ToGraveyard, IReadOnlyList<ICard> TopOrder);

    public static ValueTask RunAsync(Player player, int n, ResolutionContext ctx, bool keepUnasked = false, IEventBus? eventBus = null) =>
        LibraryKeywordAction.RunAsync([player], LibraryOperation.Surveil, n, ctx, keepUnasked, eventBus);
}
