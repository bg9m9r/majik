using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.85 — Cascade. "When you cast this spell, exile cards from the top
/// of your library until you exile a nonland card whose mana value is less
/// than this spell's mana value. You may cast that spell without paying its
/// mana cost if you cast it from exile this way. Put the exiled cards on the
/// bottom of your library in a random order." (CR 702.85a–b).
///
/// <para>This helper performs the deterministic mechanical side of cascade:
/// exile-from-top until a nonland-with-lower-MV is found (or the library is
/// empty), bottom every exiled card EXCEPT the eligible one (in random
/// order, CR 702.85b), and leave the eligible card sitting in exile so the
/// caller can drive a <see cref="Costs.CastFromExileAlternativeCost"/> cast
/// through <see cref="Game.SpellCastFlow"/> at trigger-resolution time.</para>
///
/// <para>The CR-mandated "you may" decision is surfaced as the
/// <c>willCast</c> predicate on <see cref="Cascade"/>. Default = always
/// cast. When the predicate returns <c>false</c> for the eligible card,
/// that card is bottomed alongside the rest — matching the "if you don't
/// cast it, put it on the bottom of your library in a random order along
/// with the other exiled cards" reading of CR 702.85a.</para>
/// </summary>
public static class CascadeAction
{
    /// <summary>
    /// Outcome of a cascade trigger. <see cref="Exiled"/> is every card the
    /// trigger moved to exile in order (top of library first). <see cref="Eligible"/>
    /// is the first nonland card with mana value &lt; <c>sourceManaValue</c>,
    /// or <c>null</c> if no such card was found (library exhausted or no
    /// match). <see cref="Bottomed"/> is the subset of <see cref="Exiled"/>
    /// that the action moved back to the bottom of the library — i.e.
    /// every exiled card minus the eligible one (when the controller chose
    /// to cast it).
    /// </summary>
    public sealed record CascadeResult(
        IReadOnlyList<ICard> Exiled,
        ICard? Eligible,
        IReadOnlyList<ICard> Bottomed)
    {
        /// <summary>True when the eligible card was cast without paying its
        /// mana cost (CR 702.85a) by <see cref="CascadeAsync"/>; it is then on
        /// the stack rather than in exile.</summary>
        public bool WasCast { get; init; }
    }

    /// <summary>
    /// The cascade trigger's effect, shared by every card with cascade. On
    /// resolution it runs <see cref="CascadeAsync"/> and hands the result to
    /// <paramref name="onCascadeResolved"/>.
    /// </summary>
    public static IEffect BuildTriggerEffect(
        string cardName,
        Player controller,
        int sourceManaValue,
        Func<ICard, bool>? willCast = null,
        Action<CascadeResult>? onCascadeResolved = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        return new Effect(
            $"{cardName} — Cascade (CR 702.85)",
            async rc =>
            {
                var you = rc.YouOf(controller);
                var result = await CascadeAsync(rc, you, sourceManaValue, willCast)
                    .ConfigureAwait(false);
                onCascadeResolved?.Invoke(result);
            });
    }

    /// <summary>
    /// CR 702.85a — cascade in a live game: exile from the top until a
    /// nonland card with lesser mana value, ask the controller whether to
    /// cast it without paying its mana cost, cast it through the game's
    /// cast path (<see cref="GameContext.CastWhileResolving"/>), then
    /// put every exiled card that was not cast on the bottom in a random
    /// order.
    ///
    /// <para>The decision is <paramref name="willCast"/> when given (tests),
    /// otherwise the controller's agent is asked. When the context has no
    /// cast path (a harness without a game), the card is left in exile for
    /// the caller to cast, as <see cref="Cascade"/> does.</para>
    /// </summary>
    public static async ValueTask<CascadeResult> CascadeAsync(
        ResolutionContext rc,
        Player controller,
        int sourceManaValue,
        Func<ICard, bool>? willCast = null,
        GameRandom? random = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(controller);

        var exiled = ExileUntilEligible(controller, sourceManaValue, out var eligible);
        var castPath = rc.Game?.CastWhileResolving;
        // CR 702.85a — the resulting spell's mana value is less too.
        var free = EffectCast.WithoutPaying(sourceManaValue);

        var keepInExile = false;
        var wasCast = false;
        if (eligible != null && castPath == null)
        {
            keepInExile = (willCast ?? (static _ => true))(eligible);
        }
        // A cast the game would refuse (no legal target, an unpayable cost
        // increase, "only at sorcery speed") is not offered.
        else if (eligible != null && rc.Game!.WhyNotCastWhileResolving?.Invoke(controller, eligible, free) is null)
        {
            // CR 702.85a — "you may cast that card without paying its mana
            // cost if the resulting spell's mana value is less than this
            // spell's mana value". The card was chosen for its lesser mana
            // value; the cast path offers only the faces whose mana value is
            // lesser too.
            var wants = willCast != null
                ? willCast(eligible)
                : rc.Agent == null
                    || await Majik.Core.Decisions.AgentDecisions.Of(rc.Agent).Ask(
                        new Majik.Core.Decisions.YesNo(
                            controller,
                            new Majik.Core.Decisions.DecisionContext(
                                Majik.Core.Decisions.DecisionReason.CastOffer,
                                $"Cascade: cast {eligible.Name} without paying its mana cost?")
                            {
                                View = rc.Game,
                                SourceName = eligible.Name,
                            }),
                        rc.Ct).ConfigureAwait(false);
            if (wants && ManaValueOf(eligible) < sourceManaValue)
            {
                wasCast = await castPath!(controller, eligible, free, rc.Ct).ConfigureAwait(false);
            }
        }

        // CR 702.85a — "Then put all cards exiled this way that weren't cast
        // on the bottom of your library in a random order."
        var bottomed = BottomInRandomOrder(
            controller, exiled, keep: keepInExile || wasCast ? eligible : null, random);

        return new CascadeResult(
            Exiled: exiled,
            Eligible: keepInExile || wasCast ? eligible : null,
            Bottomed: bottomed)
        {
            WasCast = wasCast,
        };
    }

    /// <summary>
    /// Run a cascade trigger.
    /// </summary>
    /// <param name="controller">The cascading spell's controller — owns the
    /// library being dug into. CR 702.85a — "exile cards from the top of
    /// your library".</param>
    /// <param name="sourceManaValue">Mana value of the spell that triggered
    /// cascade (CR 202.3). Cards exiled must have a strictly lower MV to
    /// be eligible.</param>
    /// <param name="willCast">Optional "you may cast" decision predicate.
    /// Receives the eligible card (the one we'd cast). Default = always
    /// true. When the predicate returns false, the eligible card is
    /// bottomed with the rest.</param>
    /// <param name="random">Optional RNG for the random-order bottom step
    /// (CR 702.85b). Defaults to the game's RNG for the controller
    /// (<see cref="GameRandomRegistry"/>) — tests can pin order by passing a
    /// seeded instance.</param>
    public static CascadeResult Cascade(
        Player controller,
        int sourceManaValue,
        Func<ICard, bool>? willCast = null,
        GameRandom? random = null)
    {
        if (controller == null) throw new ArgumentNullException(nameof(controller));

        willCast ??= static _ => true;

        var exiled = ExileUntilEligible(controller, sourceManaValue, out var eligible);

        // CR 702.85a — "You may cast that spell without paying its mana cost".
        // The cast itself is driven by the caller (via
        // CastFromExileAlternativeCost + SpellCastFlow); here we only honour
        // the "may" decision by deciding whether to keep the eligible card in
        // exile (caller will cast it) or bottom it alongside the rest.
        var keepInExile = eligible != null && willCast(eligible);

        var toBottom = BottomInRandomOrder(
            controller, exiled, keep: keepInExile ? eligible : null, random);

        return new CascadeResult(
            Exiled: exiled,
            Eligible: keepInExile ? eligible : null,
            Bottomed: toBottom);
    }

    private static List<ICard> ExileUntilEligible(
        Player controller, int sourceManaValue, out ICard? eligible)
    {
        var library = controller.Zones.Library;
        var exile = controller.Zones.Exile;

        var exiled = new List<ICard>();
        eligible = null;

        // CR 702.85a — exile from the top until we find a nonland card with
        // mana value < sourceManaValue (or the library runs out).
        while (true)
        {
            var top = library.GetCards().FirstOrDefault();
            if (top == null) break; // library empty; trigger fizzles for the eligibility step.

            library.RemoveCard(top);
            exile.AddCard(top);
            exiled.Add(top);

            if (IsEligible(top, sourceManaValue))
            {
                eligible = top;
                break;
            }
        }
        return exiled;
    }

    private static List<ICard> BottomInRandomOrder(
        Player controller, IReadOnlyList<ICard> exiled, ICard? keep, GameRandom? random)
    {
        // The game's seeded RNG (issue 3546): an unseeded one made same-seed
        // games diverge.
        random ??= GameRandomRegistry.Get(controller);
        var library = controller.Zones.Library;
        var exile = controller.Zones.Exile;

        // CR 702.85a — bottom the exiled cards that were not kept or cast,
        // in a random order. Only cards still in exile are moved.
        var toBottom = exiled
            .Where(c => !ReferenceEquals(c, keep) && c.Zone == ZoneType.Exile)
            .ToList();

        // CR 702.85b — random order. GameRandom.Shuffle is Fisher–Yates.
        random.Shuffle(toBottom);

        foreach (var card in toBottom)
        {
            exile.RemoveCard(card);
            library.AddCard(card); // AddCard appends — that's the bottom.
        }

        return toBottom;
    }

    /// <summary>
    /// CR 702.85a eligibility predicate — "nonland card whose mana value is
    /// less than this spell's mana value". Mana value is read off the card's
    /// printed cost (CR 202.3) via <see cref="Card.ManaCostValue"/> when the
    /// concrete <see cref="Card"/> subclass is available; falls back to
    /// parsing the <see cref="ICard.ManaCost"/> string for non-Card ICard
    /// implementers.
    /// </summary>
    private static bool IsEligible(ICard card, int sourceManaValue)
    {
        if (CurrentTypes.HasType(card, CardType.Land)) return false;
        return ManaValueOf(card) < sourceManaValue;
    }

    private static int ManaValueOf(ICard card) =>
        card is Card concrete
            ? concrete.ManaCostValue.TotalValue
            : Majik.Core.ValueObjects.ManaCost.Parse(card.ManaCost ?? string.Empty).TotalValue;
}
