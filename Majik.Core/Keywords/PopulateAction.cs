using Majik.Core.Abilities;
using Majik.Core.Decisions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Tokens;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.36 — populate, the one entry point of the action.
/// <para>
/// CR 701.36a — "To populate means to choose a creature token you control and
/// create a token that's a copy of that creature token." CR 701.36b — "If you
/// control no creature tokens when instructed to populate, you won't create a
/// token."
/// </para>
/// <list type="bullet">
/// <item>A creature token is a token that is a creature right now (CR
/// 613.1d): an animated token counts, a token that stopped being a creature
/// does not.</item>
/// <item>The choice is the player's when they control more than one. It is
/// made as the instruction is followed and targets nothing (CR 115.10a).</item>
/// <item>The copy has the characteristics the token was created with, not its
/// counters, damage or the effects on it (CR 707.2;
/// <see cref="TokenFactory.CopiableValuesOf"/>), and is a new object that
/// enters untapped under the populating player's control.</item>
/// <item>Creating the copy is a token creation like any other (CR 111.1,
/// 614.1a): a token doubler makes two.</item>
/// <item>The event is published once the instruction is done, also when
/// there was no creature token to copy.</item>
/// </list>
/// </summary>
public static class PopulateAction
{
    /// <summary>
    /// <paramref name="player"/> populates. Returns the tokens created: none
    /// when the player controls no creature token.
    /// </summary>
    public static async ValueTask<IReadOnlyList<Permanent>> PopulateAsync(
        Player player, IDecisions? decisions = null, CancellationToken ct = default, ResolutionContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(player);

        var tokens = CreatureTokensOf(player).ToList();
        var chosen = tokens.Count switch
        {
            0 => null,
            1 => tokens[0],
            _ => await ChooseAsync(player, tokens, decisions, ct).ConfigureAwait(false),
        };

        IReadOnlyList<Permanent> made = chosen is null ? [] : await CopyOf(chosen, player, context ?? ResolutionContext.For(player, null, null, null, ct)).ConfigureAwait(false);
        player.Bus?.Publish(new KeywordActionEvent(KeywordActionFamilies.Populate, player, 1, made));
        return made;
    }

    /// <summary>The creature tokens <paramref name="player"/> controls (CR 701.36a).</summary>
    public static IEnumerable<Permanent> CreatureTokensOf(Player player) =>
        player.Zones.Battlefield.GetCards().Creatures().Where(p => p.IsToken);

    private static async ValueTask<IReadOnlyList<Permanent>> CopyOf(Permanent token, Player player, ResolutionContext ctx)
    {
        var zones = player.Game?.Services.Zones ?? ZoneServiceRegistry.Get(player);
        // A predefined token that became a creature (an animated Treasure):
        // its copy is that predefined token (CR 111.10, 707.2).
        if (PredefinedToken.All.FirstOrDefault(t => t.Name == token.Name) is { } predefined)
        {
            return TokenFactory.CreatePredefined(predefined, player, 1, zones);
        }
        return await TokenFactory.CreateCopiesAsync(token, player, ctx, zones: zones).ConfigureAwait(false);
    }

    private static async ValueTask<Permanent> ChooseAsync(
        Player player, List<Permanent> tokens, IDecisions? asking, CancellationToken ct)
    {
        var decisions = asking ?? PlayerDecisions.Of(player);
        if (!decisions.IsSeated(player)) return tokens[0];
        var picked = await decisions.Ask(new ChooseOne<ICard>(
            player, new DecisionContext(DecisionReason.FromBattlefield) { Intent = BotIntent.Token }, tokens), ct)
            .ConfigureAwait(false);
        return (Permanent)picked!;
    }
}
