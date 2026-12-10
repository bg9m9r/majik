using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Players;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 707.12 — "copy it. You may cast the copy": the copy of an instant or
/// sorcery card is made in exile and cast from there while the effect
/// resolves, paid for as any spell (<see cref="Game.GameContext.CastWhileResolving"/>).
/// It is a card, not a copy of a spell: it is cast, and it ceases to exist
/// once it is neither a spell nor a permanent (CR 704.5e).
/// </summary>
internal static class CardCopies
{
    public static async Task MayCastCopyAsync(ResolutionContext ctx, Player player, ICard original)
    {
        // Only instant and sorcery cards: a permanent spell copied this way
        // resolves as a token (CR 707.10f), which nothing here makes.
        if (!CurrentTypes.HasType(original, CardType.Instant) && !CurrentTypes.HasType(original, CardType.Sorcery)) return;
        if (ctx.Game is not { CastWhileResolving: { } cast, WhyNotCastWhileResolving: { } whyNot }) return;
        if (player.Game is not { } game || game.Services.Cards?.GetByName(original.Name) is null) return;

        // CR 707.2 — a card's copiable values are its printed ones.
        var copy = (Card)game.CreateCard(player, original.Name);
        copy.IsCardCopy = true;
        player.Zones.Exile.AddCard(copy);

        // The player is not asked about a cast the game would refuse.
        var paying = Game.EffectCast.PayingItsCosts;
        if (whyNot(player, copy, paying) is not null) return;
        if (!await ctx.Decisions.MayAsync(
                player, ctx.Game, $"Cast the copy of {original.Name}?", BotIntent.CardAdvantage,
                original.Name, ctx.Ct).ConfigureAwait(false))
        {
            return;
        }
        await cast(player, copy, paying, ctx.Ct).ConfigureAwait(false);
    }
}
