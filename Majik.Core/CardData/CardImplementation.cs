using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;

namespace Majik.Core.CardData;

/// <summary>
/// #4156 — owner decision (2026-11-30, #4123 and #4147): a card the engine
/// does not implement is not playable. The one predicate every choke point
/// consults: the cast offer for every way to cast (CR 601.2), a cast sent
/// anyway and a cast an effect makes (cascade, "cast without paying", CR
/// 601.2), the land play (CR 305.1), deck validation and the card snapshot a
/// client shows.
/// <para>A card is not playable when it is on a list of cards whose printed
/// text the engine does not run:</para>
/// <list type="bullet">
/// <item><see cref="UnsupportedSpells"/>: no rules at all for the spell;</item>
/// <item><see cref="PartialTemplateBinds"/>: a spell bound with part of its text dropped;</item>
/// <item><see cref="UnchargedAdditionalCosts"/>: a printed additional cost not charged (#4147);</item>
/// <item><see cref="UnimplementedCards.Lines"/>: a printed line not run in a real game;</item>
/// <item>an Aura (#4191: not attached when cast);</item>
/// <item><see cref="NewCards"/>: a card new to the pool with no card definition (#4633);</item>
/// <item>a vanilla shell with no factory: rules text and no engine object at all.</item>
/// </list>
/// An instant or sorcery with no spell definition is refused by the game's
/// own resolver (<c>SpellSupport</c>), which this predicate does not repeat.
/// <para>Putting a card onto the battlefield by an effect (reanimation,
/// Through the Breach) is not a cast or a land play; it is not refused.</para>
/// </summary>
public static class CardImplementation
{
    /// <summary>
    /// Owner reading (#4156): a way to cast the engine never offers (warp,
    /// dash, a flashback cost it cannot pay) leaves the card playable for its
    /// mana cost, and the reason is shown as information. True refuses such
    /// cards outright.
    /// </summary>
    public const bool RefusesCardsWithMissingCastWays = false;

    /// <summary>Whether <paramref name="card"/> may be cast or played; when not, why.</summary>
    public static bool IsPlayable(ICard card, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!IsPlayable(card.Name, out reason)) return false;
        // #4191 — the Aura rule is this one line; #4214 (Auras attach when cast) deletes it.
        if (CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Enchantment) && CurrentTypes.HasSubtype(card, Majik.Core.Cards.Types.CardSubtype.Aura)) { reason = $"{card.Name} is not implemented in full: an Aura cast is not attached to its target (#{UnimplementedCards.AurasAreNotAttached})."; return false; }
        if (card.IsVanillaShell && !Factories.ImplementedCardNames.Contains(card.Name))
        {
            reason = $"{card.Name} is not implemented: the engine does not run its rules text.";
            return false;
        }
#pragma warning disable CS0162 // one line switches the owner's reading (#4156)
        if (RefusesCardsWithMissingCastWays && MissingCastWay(card) is { } way)
        {
            reason = way;
            return false;
        }
#pragma warning restore CS0162
        reason = null;
        return true;
    }

    /// <summary>
    /// CR 712.3 — a modal double-faced card is cast as the face chosen as the
    /// cast begins: the front face is the built card; the back face is judged
    /// by its name. Any other card is judged whole.
    /// </summary>
    public static bool IsFacePlayable(ICard card, bool backFace, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(card);
        return backFace && card is Card { MdfcState: { } mdfc }
            ? IsPlayable(mdfc.BackFaceName, out reason)
            : IsPlayable(card, out reason);
    }

    /// <summary>
    /// CR 305.1 — the land a land play puts onto the battlefield: a modal
    /// double-faced card whose front is not a land plays its back face
    /// (CR 712.3), judged by its name.
    /// </summary>
    public static bool IsLandPlayable(ICard card, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(card);
        var backLand = card is Card { MdfcState: not null } && !CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Land);
        return IsFacePlayable(card, backLand, out reason);
    }

    /// <summary>
    /// The name-only part of <see cref="IsPlayable(ICard, out string?)"/>:
    /// the rules keyed by card name. Used where no built card exists (the
    /// card pool's implemented flag).
    /// </summary>
    public static bool IsPlayable(string? name, out string? reason)
    {
        reason = null;
        if (string.IsNullOrEmpty(name)) return true;
        if (UnsupportedSpells.Contains(name))
        {
            reason = $"{name} is not supported yet: the engine has no rules for this spell, so it can't be cast.";
            return false;
        }
        if (PartialTemplateBinds.Reason(name) is { } partial && !OnlyAnOfferedWayToCastIsDropped(name))
        {
            reason = $"{name} is not implemented in full: {partial}.";
            return false;
        }
        // #4147 — a printed additional cost the engine does not charge.
        if (UnchargedAdditionalCosts.Cards.ContainsKey(name))
        {
            reason = $"{name} is not implemented in full: {UnchargedAdditionalCosts.Reason(name)}.";
            return false;
        }
        if (UnimplementedCards.TryGetLine(name, out var gap))
        {
            reason = $"{name} is not implemented in full: \"{gap.Text}\" is not run (#{gap.Issue}).";
            return false;
        }
        if (NewCards.AwaitsDefinition(name))
        {
            reason = $"{name} is not implemented yet: it is a new card with no card definition.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// True when the only text a spell's template drops is a keyword line for
    /// a way to cast that the game offers from the card data itself, not the
    /// template: flashback with a cost the engine charges (CR 702.34a, Lava
    /// Dart) or suspend (CR 702.62a, Rift Bolt). The card's whole text is
    /// then run in a game.
    /// </summary>
    private static bool OnlyAnOfferedWayToCastIsDropped(string name)
    {
        if (!PartialTemplateBinds.ImplementedCards.TryGetValue(name, out var bind)
            && !PartialTemplateBinds.BuiltInDeckCards.TryGetValue(name, out bind))
        {
            return false;
        }
        var dropped = bind.DroppedText.Trim();
        if (dropped.StartsWith("Flashback", StringComparison.Ordinal))
            return FlashbackOracleParser.TryParse(dropped) is { UnsupportedCost: null };
        if (dropped.StartsWith("Suspend", StringComparison.Ordinal))
            return SuspendOracleParser.TryParse(dropped) is not null;
        return false;
    }

    /// <summary>
    /// A way to cast <paramref name="card"/> the engine never offers, as
    /// information for a player ("Dash is not implemented"); null when there
    /// is none.
    /// </summary>
    public static string? MissingCastWay(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (UnimplementedCards.CastWays.TryGetValue(card.Name, out var gap))
            return $"{gap.Text} is not implemented (#{gap.Issue}); the card can be cast for its mana cost.";
        if (card is Card { PrintedFlashback.UnsupportedCost: { } part })
            return $"Flashback is not implemented: the engine cannot pay \"{part}\" (#{FlashbackCostNotPayable}); the card can be cast from your hand.";
        return null;
    }

    /// <summary>#4170 — a flashback cost part the engine cannot pay.</summary>
    public const int FlashbackCostNotPayable = 4170;

    /// <summary>
    /// Every item a refusal or play note can cite, with one place that cites
    /// it. A reason must point at an open item; a guard (in the full-game gate
    /// step, which can read item states) fails when one is closed.
    /// </summary>
    public static IReadOnlyDictionary<int, string> CitedItems()
    {
        var cited = new SortedDictionary<int, string>();
        void Add(int issue, string where) => cited.TryAdd(issue, where);
        foreach (var (name, bind) in PartialTemplateBinds.ImplementedCards.Concat(PartialTemplateBinds.BuiltInDeckCards))
            Add(bind.Issue, $"PartialTemplateBinds: {name}");
        Add(PartialTemplateBinds.TemplateOnlyBoundInPart, "PartialTemplateBinds group (a)");
        foreach (var (name, gap) in UnimplementedCards.Lines) Add(gap.Issue, $"UnimplementedCards.Lines: {name}");
        foreach (var (name, gap) in UnimplementedCards.CastWays) Add(gap.Issue, $"UnimplementedCards.CastWays: {name}");
        Add(UnimplementedCards.AurasAreNotAttached, "the Aura rule");
        Add(UnchargedAdditionalCosts.DecisionIssue, "UnchargedAdditionalCosts");
        Add(FlashbackCostNotPayable, "flashback cost not payable");
        return cited;
    }
}
