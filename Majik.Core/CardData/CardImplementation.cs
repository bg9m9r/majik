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
/// <item><see cref="UnimplementedCards.CastWays"/>: a printed way to cast that is never offered
/// (owner decision, 2026-12-07, #4825);</item>
/// <item>a printed flashback cost the engine cannot pay (CR 702.34a; same decision);</item>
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
    /// <summary>Whether <paramref name="card"/> may be cast or played; when not, why.</summary>
    public static bool IsPlayable(ICard card, out string? reason)
    {
        var refusal = RefusalOf(card);
        reason = refusal?.Reason;
        return refusal is null;
    }

    /// <summary>
    /// Why <paramref name="card"/> may not be cast or played; null when it may.
    /// The one place a refusal is decided: <see cref="IsPlayable(ICard, out string?)"/>
    /// reads its <see cref="CardRefusal.Reason"/>.
    /// </summary>
    public static CardRefusal? RefusalOf(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (RefusalOf(card.Name) is { } byName) return byName;
        // #4191 — the Aura rule is this one line; #4214 (Auras attach when cast) deletes it.
        if (card.HasType(Majik.Core.Cards.Types.CardType.Enchantment) && card.HasSubtype(Majik.Core.Cards.Types.CardSubtype.Aura))
        {
            return new(
                $"{card.Name} is not implemented in full: an Aura cast is not attached to its target (#{UnimplementedCards.AurasAreNotAttached}).",
                "Auras are not supported yet.");
        }
        if (card.IsVanillaShell && !ImplementedCardNames.Contains(card.Name))
        {
            return new(
                $"{card.Name} is not implemented: the engine does not run its rules text.",
                "Its rules text is not supported yet.");
        }
        // CR 702.34a — a printed flashback cost with a part the engine cannot
        // pay: the cast from the graveyard is never offered (#4825).
        if (card is Card { PrintedFlashback.UnsupportedCost: { } part })
        {
            return new(
                $"{card.Name} is not implemented in full: flashback is never offered, because the engine cannot pay \"{part}\" (#{FlashbackCostNotPayable}).",
                $"Its flashback cost is not supported yet: \"{part}\".");
        }
        return null;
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
        var backLand = card is Card { MdfcState: not null } && !card.HasType(Majik.Core.Cards.Types.CardType.Land);
        return IsFacePlayable(card, backLand, out reason);
    }

    /// <summary>
    /// The name-only part of <see cref="IsPlayable(ICard, out string?)"/>:
    /// the rules keyed by card name. Used where no built card exists (the
    /// card pool's implemented flag).
    /// </summary>
    public static bool IsPlayable(string? name, out string? reason)
    {
        var refusal = RefusalOf(name);
        reason = refusal?.Reason;
        return refusal is null;
    }

    /// <summary>The name-only part of <see cref="RefusalOf(ICard)"/>.</summary>
    public static CardRefusal? RefusalOf(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (UnsupportedSpells.Contains(name))
        {
            return new(
                $"{name} is not supported yet: the engine has no rules for this spell, so it can't be cast.",
                CardRefusal.SpellNotSupported);
        }
        if (PartialTemplateBinds.Reason(name) is { } partial && !OnlyAnOfferedWayToCastIsDropped(name))
        {
            return new($"{name} is not implemented in full: {partial}.", PartialTemplateBinds.Summary(name));
        }
        // #4147 — a printed additional cost the engine does not charge.
        if (UnchargedAdditionalCosts.Summary(name) is { } uncharged)
        {
            return new($"{name} is not implemented in full: {UnchargedAdditionalCosts.Reason(name)}.", uncharged);
        }
        if (UnimplementedCards.TryGetLine(name, out var gap))
        {
            return new(
                $"{name} is not implemented in full: \"{gap.Text}\" is not run (#{gap.Issue}).",
                CardRefusal.TextNotSupported(gap.Text));
        }
        // #4825 — a printed way to cast that is never offered.
        if (UnimplementedCards.CastWays.TryGetValue(name, out var way))
        {
            return new(
                $"{name} is not implemented in full: a way to cast it is never offered ({way.Text}, #{way.Issue}).",
                $"{way.Text} is not supported yet.");
        }
        if (NewCards.AwaitsDefinition(name))
        {
            return new(
                $"{name} is not implemented yet: it is a new card with no card definition.",
                "This card is new and not supported yet.");
        }
        return null;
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

    /// <summary>#4170 — a flashback cost part the engine cannot pay.</summary>
    public const int FlashbackCostNotPayable = 4170;

    /// <summary>
    /// Every item a refusal can cite, with one place that cites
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
