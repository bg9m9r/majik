using Majik.Core.CardData;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Leyline of the Void (Guildpact / Modern
/// Horizons / many reprints, {2}{B}{B}).
///
/// Enchantment. Oracle text:
///   "If this card is in your opening hand, you may begin the game
///    with it on the battlefield."
///   "If a card would be put into an opponent's graveyard from
///    anywhere, exile it instead."
///
/// ## Implementation
///
/// Two halves:
/// 1. <b>Opening-hand alt-cost</b> (CR 702.95 — Leyline keyword) via the
///    shared <see cref="OpeningHandLeylineAlternativeCost"/> subscriber:
///    the factory stamps a <see cref="KeywordAbility"/> with marker
///    <c>"OpeningHandLeyline"</c> (
///    <see cref="OpeningHandLeylineAlternativeCost.LeylineKeyword"/>),
///    which the subscriber scans for on the
///    <see cref="Majik.Core.Events.OpeningHandCheckEvent"/> fired by
///    <see cref="GameDriver"/> AFTER the mulligan loop resolves.
/// 2. <b>Static replacement</b> (CR 614) — opponent-graveyard rewrites
///    to exile while Leyline is on the battlefield.
///
/// The replacement is scoped to opponents of Leyline's controller:
/// any <see cref="ZoneMoveIntent"/> headed to
/// <see cref="ZoneType.Graveyard"/> whose owner-side graveyard belongs
/// to a non-controller player is rewritten to
/// <see cref="ZoneType.Exile"/>. Cards heading to Leyline's
/// controller's own graveyard pass through unchanged — distinct from
/// <see cref="RestInPeaceFactory"/>'s symmetric rewrite.
///
/// "Opponent's graveyard" is determined by the moving card's
/// <see cref="ICard.Owner"/> (CR 109.5 — a card always goes to its
/// owner's graveyard, never the controller's). The check happens on
/// the moving card's owner, not the intent's
/// <see cref="ZoneMoveIntent.Controller"/> field — that field tracks
/// the new battlefield controller for ETB moves and is null for
/// graveyard-bound intents.
///
/// ## Lifecycle
///
/// The replacement is registered up-front in <see cref="Create"/> and
/// gates internally on Leyline being on the battlefield via
/// <see cref="GraveyardExileReplacement"/>. Blink / bounce /
/// destroy stop the rewrite immediately. The static is NOT
/// EOT-expirable (CR 614.6).
///
/// ## Deferred (v1 gaps)
///
/// - <b>Replacement-ordering prompt</b> (CR 616.1): bus applies in
///   registration order — overlapping with Rest in Peace, Anafenza,
///   or another Leyline of the Void picks the registration order
///   today. Affected-player choice deferred.
/// </summary>
[CardName("Leyline of the Void")]
public static class LeylineOfTheVoidFactory
{
    /// <summary>CR 614.1a — the printed graveyard replacement, bound by
    /// <see cref="GraveyardExileBinder"/> (the same binding every card with this
    /// wording gets at deck build).</summary>
    public const string GraveyardExileLine = "If a card would be put into an opponent's graveyard from anywhere, exile it instead.";

    public const string CardName = "Leyline of the Void";
    public const string PrintedManaCost = "{2}{B}{B}";

    /// <summary>#3654 stage 1 — the deck-build entry point: wired against
    /// the game's live services.</summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var s = ctx.Services;
        var card = Create(ctx.Owner, replacements: null);
        // CR 614.1a — the graveyard rewrite applies while Leyline is in play.
        GraveyardExileBinder.Bind(card, GraveyardExileLine, s.Replacements);
        return card;
    }

    /// <summary>
    /// Constructs a Leyline of the Void with card identity only.
    /// Suitable for shape / dispatcher tests.
    /// </summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, replacements: null);

    /// <summary>
    /// Constructs a Leyline of the Void. When
    /// <paramref name="replacements"/> is supplied, the static
    /// opponent-graveyard rewrite is registered. The replacement
    /// internally gates on Leyline being on the battlefield, so
    /// registration is idempotent across the card's lifecycle.
    /// </summary>
    internal static Enchantment Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Enchantment(
            CardName,
            PrintedManaCost,
            supertypes: null,
            subtypes: null);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.95 — Leyline keyword marker. Scanned by
        // OpeningHandLeylineAlternativeCost on OpeningHandCheckEvent.
        card.AddAbility(new KeywordAbility(
            OpeningHandLeylineAlternativeCost.LeylineKeyword, card, owner));

        if (replacements != null)
        {
            GraveyardExileBinder.Bind(card, GraveyardExileLine, replacements);
        }

        return card;
    }
}
