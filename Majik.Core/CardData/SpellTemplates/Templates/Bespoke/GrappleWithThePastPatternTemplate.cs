using Majik.Core.Decisions;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.SpellTemplates.Templates.Bespoke;

/// <summary>
/// Bespoke spell template for Grapple with the Past (Eldritch Moon, {1}{G}).
///
/// Oracle text (reminder text stripped by <see cref="OracleTextNormalizer"/>):
///   "Mill three cards, then you may return a creature or land card from your
///    graveyard to your hand."
///
/// This pattern — <i>self-mill, then optionally recur a typed card from the
/// graveyard</i> — is not covered by the generic reveal-and-choose
/// (<c>ImpulseMayRevealFilterTemplate</c>) or the targeted reanimation
/// (<c>ReanimateFromGraveyardTemplate</c>) templates: Grapple mills first (so
/// the milled cards are themselves eligible) and the return is a "you may"
/// resolution-time choice from the whole graveyard, not a "target … card"
/// cast-time target. It is therefore a dedicated bespoke template, mirroring
/// <see cref="MalevolentRumblePatternTemplate"/>.
///
/// The resolution body delegates to
/// <see cref="GrappleWithThePastFactory.MillThreeThenMayReturnAsync"/> — the
/// same core the factory's unit tests exercise — so the live cast and the
/// tests share one source of truth (CR 701.13 mill + CR 117.x "you may").
/// </summary>
public sealed class GrappleWithThePastPatternTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"mill\s+three\s+cards.*then\s+you\s+may\s+return\s+a\s+creature\s+or\s+land\s+card\s+from\s+your\s+graveyard\s+to\s+your\s+hand",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    public int Priority => 100;
    public string Name => "GrappleWithThePastPattern";
    public BotIntent Intent => BotIntent.Reanimate;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        Pattern.IsMatch(oracleText) ? EmptyParams.Instance : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        GrappleSpell(ctx.Caster);

    private static SpellDefinition GrappleSpell(Player caster) => new(
        Modes: Array.Empty<string>(),
        HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[]
        {
            new Effect(
                "Grapple with the Past: mill three, then may return a creature " +
                "or land card from your graveyard to your hand.",
                // The registered agent drives the "you may" decision via
                // ChooseFromPileAsync (no test selector at the live cast).
                ctx => MillThenMayReturnAsync(ctx.YouOf(caster), MillCount, returnSelector: null, ctx)),
        });

    /// <summary>Cards the pattern mills (its printed "mill three").</summary>
    public const int MillCount = 3;

    /// <summary>
    /// Mill <paramref name="millCount"/> cards from <paramref name="controller"/>'s
    /// library, then the controller may return one creature card or land card
    /// from the whole graveyard (the milled cards included) to hand. A
    /// <paramref name="returnSelector"/> decides when given; otherwise the
    /// controller's seat is asked. Null is a legal decline.
    /// </summary>
    public static async ValueTask MillThenMayReturnAsync(
        Player controller,
        int millCount,
        Func<IReadOnlyList<ICard>, ICard?>? returnSelector,
        ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(controller);

        // CR 701.13 — mill (put the top cards of your library into your
        // graveyard). Fewer than that → mill whatever is there; no loss is
        // triggered directly (the empty-library loss is the CR 704.5b
        // draw-step SBA, not a mill).
        Majik.Core.Keywords.MillAction.Apply(controller, millCount);

        // CR 110.1 — "a creature or land card": only the Creature and Land card
        // types are eligible from the whole graveyard (a creature land
        // qualifies via either type). The just-milled cards are now in the
        // graveyard and are themselves eligible.
        var candidates = controller.Zones.Graveyard.GetCards()
            .Where(IsEligibleReturn)
            .ToList();
        if (candidates.Count == 0) return;

        // "you may" (CR 117.x) — selector override (tests) or the registered
        // agent. The upside Reanimate intent makes the default agent accept
        // and pick the first candidate; an agentless path mirrors that.
        ICard? pick;
        if (returnSelector != null)
        {
            pick = returnSelector(candidates);
        }
        else
        {
            pick = ctx.Decisions.IsSeated(controller)
                ? await ctx.Decisions
                    .MayFromPileAsync(
                        controller,
                        candidates,
                        "a creature or land card in your graveyard",
                        BotIntent.Reanimate)
                    .ConfigureAwait(false)
                : candidates[0];
        }

        // Decline (null) or an out-of-set pick → no-op (CR 117.x).
        if (pick == null) return;
        if (!candidates.Contains(pick)) return;

        // Graveyard → hand. Direct-zone mutation mirrors the Overlord of the
        // Balemurk graveyard→hand return idiom at this resolution path.
        controller.Zones.Graveyard.RemoveCard(pick);
        controller.Zones.Hand.AddCard(pick);
        pick.SetZone(ZoneType.Hand);
    }

    /// <summary>A creature card or a land card (CR 110.1): what the pattern may
    /// return.</summary>
    public static bool IsEligibleReturn(ICard card) =>
        card != null &&
        (card.HasType(CardType.Creature) || card.HasType(CardType.Land));
}
