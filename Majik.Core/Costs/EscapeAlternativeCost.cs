using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 702.138 — Escape. "Escape—[cost], Exile N other cards from your
/// graveyard." A two-part alternative cost on cards that have the Escape
/// keyword while in the graveyard:
///   1. a mana cost (the printed "Escape—" mana payment) that REPLACES
///      the printed mana cost, and
///   2. an additional rider that exiles N <em>other</em> cards from the
///      caster's graveyard (the spell itself is the "this card" the
///      "other" carves out).
///
/// CR 702.138a routes the cost-payment shape through the alternative-cost
/// rules (CR 601.2b + CR 601.2f–h). CR 702.138b stamps a runtime
/// "escaped" flag on the spell + resulting permanent, consumed by
/// downstream gates (Uro's "sacrifice it unless it escaped" trigger
/// being the canonical case; future <em>escapes with [counters]</em>
/// riders per CR 702.138c are reserved for later wiring).
///
/// ## Shape vs. other graveyard-cast alt costs
///
/// Mirrors <see cref="FlashbackAlternativeCost"/>'s cast-from-graveyard
/// zone gate but does NOT exile the card after resolution — an escaped
/// creature goes to the battlefield like any normal cast (CR 608.2,
/// permanents → battlefield, instants/sorceries → graveyard). The
/// post-resolution exile rider is Flashback-specific (CR 702.34b);
/// Escape has no analogous rider in CR 702.138.
///
/// The "exile N other cards from your graveyard" portion is the player's
/// choice (CR 601.2h): the cast asks which cards through the one card choice
/// every such cost uses (<see cref="IChooseCardsCost"/>) and exiles them as
/// the spell's costs are paid (<see cref="PayAtCast"/>), never before the
/// cast is known to be legal. Mana payment is owned by the cast flow's
/// normal mana resolver against <see cref="AlternativeManaCost"/>.
///
/// ## Atomicity
///
/// <see cref="Pay"/> is "all-or-nothing": if the caster's graveyard
/// can't field N other cards, or the player has not chosen among more than
/// N, the call returns false and no zones are mutated (CR 601.2g).
/// </summary>
public sealed class EscapeAlternativeCost : IAlternativeCost, IChooseCardsCost
{
    private readonly List<ICard> _exiled = new();
    private ICard? _escaping;

    public int CardCount => ExileFromGraveyardCount;

    public Majik.Core.Cards.BotIntent ChoiceIntent => Majik.Core.Cards.BotIntent.GraveyardExileCost;

    /// <summary>The cards the player chose to exile (CR 601.2h).</summary>
    public IReadOnlyList<ICard>? ChosenCards { get; private set; }

    public void ChooseCards(IReadOnlyList<ICard>? chosen) => ChosenCards = chosen;

    /// <summary>CR 702.138a — the other cards of the graveyard, in the order a
    /// bot gives them up. The card being cast is the one the legality check
    /// (<see cref="CanCastFor"/>) or the constructor named.</summary>
    public IReadOnlyList<ICard> EligibleCards(Player player) =>
        player == null
            ? Array.Empty<ICard>()
            : Majik.Core.Players.Agents.GraveyardExileCostPolicy.LeastValuableFirst(
                player.Zones.Graveyard.GetCards().Where(c => !ReferenceEquals(c, _escaping)));

    /// <summary>Number of OTHER graveyard cards to exile.</summary>
    public int ExileFromGraveyardCount { get; }

    /// <summary>
    /// Cards actually exiled by <see cref="Pay"/>. Empty before payment;
    /// stable thereafter. Exposed for diagnostics + escape-count consumers
    /// (e.g. future <em>escapes with [counters]</em> hooks).
    /// </summary>
    public IReadOnlyList<ICard> ExiledCards => _exiled.AsReadOnly();

    /// <summary>
    /// True after <see cref="Pay"/> succeeded. Read by tests + downstream
    /// gates that want to confirm the additional-cost rider actually fired
    /// (independent of mana payment, which is the cast flow's
    /// responsibility).
    /// </summary>
    public bool Paid { get; private set; }

    public string Description =>
        $"Escape — {AlternativeManaCost}, exile {ExileFromGraveyardCount} other card(s) from your graveyard";

    /// <inheritdoc/>
    public ManaCost AlternativeManaCost { get; }

    /// <param name="escaping">The card this cost casts, when known as the
    /// cost is built (a cast option).</param>
    public EscapeAlternativeCost(ManaCost alternativeManaCost, int exileFromGraveyardCount, ICard? escaping = null)
    {
        _escaping = escaping;
        if (exileFromGraveyardCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(exileFromGraveyardCount));
        AlternativeManaCost = alternativeManaCost ?? throw new ArgumentNullException(nameof(alternativeManaCost));
        ExileFromGraveyardCount = exileFromGraveyardCount;
    }

    /// <summary>
    /// CR 702.138a — Escape only functions while the card is in a
    /// graveyard, AND the caster must own the card (the printed text says
    /// "<em>your</em> graveyard"). Additionally, there must be enough
    /// OTHER cards in the same graveyard to cover the
    /// <see cref="ExileFromGraveyardCount"/> rider (CR 601.2g — illegal
    /// to announce a cost you can't pay).
    /// </summary>
    public bool CanCastFor(ICard card, Player caster)
    {
        if (card == null || caster == null) return false;
        if (card.Zone != ZoneType.Graveyard) return false;
        if (!ReferenceEquals(card.Owner, caster)) return false;
        _escaping = card;
        return IsLegalInContext(caster, card);
    }

    /// <summary>CR 601.2h — the other cards can still be exiled.</summary>
    public bool CanPayAtCast(ICard card, Player caster) => Paid || IsLegalInContext(caster, card);

    /// <summary>CR 601.2h / 702.138a — exile the chosen other cards as the
    /// spell is cast. A spell that is countered has still paid it.</summary>
    public void PayAtCast(ICard card, Player caster)
    {
        if (!Pay(caster, card))
            throw new InvalidOperationException(
                $"Cannot pay Escape for {card.Name}: {ExileFromGraveyardCount} other cards of your graveyard must be chosen to exile (CR 702.138a).");
    }

    /// <summary>
    /// Standalone legality probe — checks the additional-cost rider can be
    /// covered without already committing to a cast. Used by
    /// <see cref="Majik.Core.Players.Agents.EscapeAltCostProbe"/> /
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> as a fast pre-filter
    /// and exposed for unit tests that want to assert legality without
    /// driving the full cast.
    /// </summary>
    public bool IsLegalInContext(Player caster, ICard card)
    {
        if (caster == null || card == null) return false;
        // "Other" — the card being cast is not counted (CR 702.138a:
        // "exile [N] other cards"). Treat the spell's own graveyard
        // presence as the excluded entry.
        var otherCount = caster.Zones.Graveyard.GetCards()
            .Count(c => !ReferenceEquals(c, card));
        return otherCount >= ExileFromGraveyardCount;
    }

    /// <summary>
    /// Pay the exile rider: move the N other graveyard cards the player
    /// chose (<see cref="ChosenCards"/>) Graveyard → Exile. The mana portion is paid
    /// by the cast flow's mana resolver against
    /// <see cref="AlternativeManaCost"/>; this method is the
    /// non-mana side of CR 702.138a.
    ///
    /// Returns false (and mutates no zones) when the graveyard can't
    /// field N OTHER cards — matches the
    /// <see cref="ExileCardsFromGraveyardAdditionalCost"/> pre-flight
    /// posture and lets <see cref="Majik.Core.Game.SpellCastFlow"/>'s
    /// "fail before mutating" guard short-circuit cleanly.
    /// </summary>
    public bool Pay(Player caster, ICard card)
    {
        if (Paid) return true;
        if (!IsLegalInContext(caster, card)) return false;
        _escaping = card;

        // CR 601.2h — exactly the cards the player chose; when the other
        // cards are exactly the number needed there is nothing to choose.
        // Never a pick made for the player.
        List<ICard> picks;
        try { picks = Majik.Core.Costs.ChosenCards.Resolve(this, caster).ToList(); }
        catch (Majik.Core.Domain.Exceptions.InvalidPlayerActionException) { return false; }
        if (picks.Count != ExileFromGraveyardCount) return false;

        foreach (var pick in picks)
        {
            caster.Zones.Graveyard.RemoveCard(pick);
            caster.Zones.Exile.AddCard(pick);
            pick.SetZone(ZoneType.Exile);
            _exiled.Add(pick);
        }

        Paid = true;
        return true;
    }

    /// <summary>
    /// CR 702.138 — no post-resolution rider. An escaped creature lands
    /// on the battlefield, an escaped instant / sorcery lands in the
    /// graveyard, both per the default destination (CR 608.2). The
    /// "escaped" runtime stamp on the spell (consumed by Uro's
    /// sac-unless-escaped trigger) is set at cast time by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> via
    /// <see cref="Majik.Core.Spells.Spell.WasCastForEscape"/>.
    /// </summary>
    public void OnResolved(ICard card, Player caster) { /* default destination */ }
}
