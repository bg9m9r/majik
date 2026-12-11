using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;

namespace Majik.Core.Zones;

/// <summary>
/// "… search their library for a … land card, put it onto the battlefield
/// [tapped], then shuffle" (CR 701.23, 701.24), and its use after a removal:
/// "Destroy (or exile) target X. Its controller / that player may search …".
/// Every card with that rider resolves through here (#4705):
/// <list type="bullet">
/// <item>the searcher is the target's controller as the effect starts to remove
/// it, whatever the target's card type (CR 608.2h);</item>
/// <item>the search follows the removal even when the permanent was not
/// destroyed (indestructible, regeneration): the text does not say "destroyed
/// this way" (CR 608.2c);</item>
/// <item>the caller checks that the target is still legal; with its only target
/// illegal the spell or ability does nothing (CR 608.2b).</item>
/// </list>
/// </summary>
/// <param name="Finds">Which library cards the search can find.</param>
/// <param name="Description">What is searched for, without the article.</param>
public sealed record LandSearchRider(Func<ICard, bool> Finds, string Description)
{
    /// <summary>The land enters tapped.</summary>
    public bool EntersTapped { get; init; }

    /// <summary>"May search": the searcher chooses whether to. Without a
    /// search there is no shuffle.</summary>
    public bool Optional { get; init; } = true;

    /// <summary>Something more done to the found land once it is on the battlefield.</summary>
    public Action<Permanent>? OnEntered { get; init; }

    /// <summary>"A basic land card" (CR 205.4c).</summary>
    public static LandSearchRider BasicLandCard { get; } = new(BasicLand.Is, "basic land card");

    /// <summary>"A land card with a basic land type" (CR 305.6): nonbasic
    /// Plains, Islands, Swamps, Mountains and Forests too.</summary>
    public static LandSearchRider LandCardWithABasicLandType { get; } = new(
        c => CurrentTypes.HasType(c, CardType.Land)
            && Enum.GetValues<CardSubtype>().Any(s => BasicLandManaColors.IsBasicLandSubtype(s) && CurrentTypes.HasSubtype(c, s)),
        "land card with a basic land type");

    /// <summary>"Destroy target X. Its controller may search …" (CR 701.8).</summary>
    public ValueTask DestroyThenSearchAsync(ResolutionContext ctx, Permanent target, string sourceName) =>
        RemoveThenSearchAsync(ctx, target, sourceName,
            () => Fx.MoveToGraveyardAsync(target, ZoneMoveReason.Destroy, ctx));

    /// <summary>"Exile target X. Its controller may search …" (CR 701.13).</summary>
    public ValueTask ExileThenSearchAsync(ResolutionContext ctx, Permanent target, string sourceName) =>
        RemoveThenSearchAsync(ctx, target, sourceName, () => Fx.MoveToExileAsync(target, ctx));

    private async ValueTask RemoveThenSearchAsync(
        ResolutionContext ctx, Permanent target, string sourceName, Func<ValueTask> remove)
    {
        // Read before the move: off the battlefield it has no controller (CR 109.4).
        var controller = target.Controller ?? target.Owner;
        await remove().ConfigureAwait(false);
        if (controller != null) await SearchAsync(ctx, controller, sourceName).ConfigureAwait(false);
    }

    /// <summary><paramref name="searcher"/> searches their own library, answered
    /// by their own seat (CR 701.23a).</summary>
    public async ValueTask SearchAsync(ResolutionContext ctx, Player searcher, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(searcher);

        var decisions = ctx.DecisionsOf(searcher);
        var searchCtx = ctx.AsYou(searcher);
        if (Optional && decisions != null)
        {
            var tapped = EntersTapped ? " tapped" : string.Empty;
            var yes = await Majik.Core.Decisions.EffectQuestions.MayAsync(
                    decisions, searcher, ctx.Game,
                    $"Search your library for a {Description} and put it onto the battlefield{tapped}?",
                    BotIntent.Ramp, sourceName, ctx.Ct)
                .ConfigureAwait(false);
            if (!yes) return;
        }

        var candidates = searcher.Zones.Library.GetCards().Where(Finds).ToList();
        var pick = await LibrarySearch.PromptOnlyAsync(searchCtx, searcher, candidates, Description)
            .ConfigureAwait(false);

        if (pick != null)
        {
            // The async move: a shock land's "you may pay 2 life" asks the searcher.
            var zones = ZoneServiceRegistry.Get(searcher);
            if (zones != null)
            {
                await zones.MoveCardToAsync(pick, ZoneType.Battlefield, searchCtx, searcher, EntersTapped)
                    .ConfigureAwait(false);
            }
            else
            {
                ZoneService.PutOntoBattlefieldTapped(pick, searcher, zones: null, EntersTapped);
            }

            if (pick is Permanent entered && entered.Zone == ZoneType.Battlefield) OnEntered?.Invoke(entered);
        }

        // CR 701.23b / 701.24a — shuffle whether or not a card was found.
        LibraryShuffle.ShuffleLibrary(searcher, $"search:{sourceName}");
    }
}
