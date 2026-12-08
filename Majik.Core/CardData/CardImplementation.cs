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
/// <item><see cref="UnimplementedCards.CastWayKeywords"/> and <see cref="UnimplementedCards.CastWays"/>:
/// a printed way to cast that is never offered, by its keyword read from the card data, or by
/// name when it has none (owner decision, 2026-12-07, #4825 and #4847);</item>
/// <item><see cref="UnimplementedCards.AbilityKeywords"/>: a printed keyword ability of the card
/// in hand or graveyard that is never offered (unearth, embalm; same decision, #4863);</item>
/// <item>a printed flashback cost the engine cannot pay (CR 702.34a; same decision);</item>
/// <item>a printed alternative cost the engine does not read whole (CR 118.9, #4877; same decision);</item>
/// <item><see cref="UncalledOverloadLosses"/>: a card a game builds with less than its factory
/// gives (owner decision, 2026-12-07, #4885 and #4887);</item>
/// <item>an Aura that is not on <see cref="UnimplementedCards.ProvedAuras"/>: an Aura spell
/// targets and attaches (#4191), and each Aura's own text is proved one by one (#4895);</item>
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
        // #4895 — an Aura is playable once every printed line is proved in a
        // real game (owner decision, 2026-12-07); the others are refused.
        if (card.HasType(Majik.Core.Cards.Types.CardType.Enchantment) && card.HasSubtype(Majik.Core.Cards.Types.CardSubtype.Aura)
            && !UnimplementedCards.ProvedAuras.Contains(card.Name))
        {
            return new(
                $"{card.Name} is not implemented in full: its text as an Aura is not proved in a real game (#{UnimplementedCards.AurasNotProved}).",
                "This Aura is not supported yet.");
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
        // CR 118.9 — a printed "You may [cost] rather than pay this spell's
        // mana cost" the engine does not read whole: it is never offered (#4877).
        if (card is Card { UnreadAlternativeCost: { } unread })
        {
            return new(
                $"{card.Name} is not implemented in full: its alternative cost is never offered ('{unread}', #{AlternativeCostNotRead}).",
                $"Its alternative cost is not supported yet: \"{unread}\".");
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
    public static bool IsPlayable(string? name, out string? reason) => IsPlayable(name, row: null, out reason);

    /// <summary>
    /// The same rules for a row of the card pool as it loads: what the rules
    /// read from the card data is read from <paramref name="row"/>, since the
    /// pool cannot be asked yet.
    /// </summary>
    internal static bool IsPlayable(CardEntity row, out string? reason) => IsPlayable(row.Name, row, out reason);

    private static bool IsPlayable(string? name, CardEntity? row, out string? reason)
    {
        var refusal = RefusalOf(name, row);
        reason = refusal?.Reason;
        return refusal is null;
    }

    /// <summary>The name-only part of <see cref="RefusalOf(ICard)"/>.</summary>
    public static CardRefusal? RefusalOf(string? name) => RefusalOf(name, row: null);

    private static CardRefusal? RefusalOf(string? name, CardEntity? row)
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
        // #4825, #4847 — a printed way to cast that is never offered: by the
        // keyword the card prints, or by name when the way has no keyword.
        var way = row is null
            ? UnimplementedCards.TryGetCastWay(name, out var found) ? found : null
            : PrintedCastWays.Of(row) ?? UnimplementedCards.CastWays.GetValueOrDefault(name);
        if (way is not null)
        {
            // An ability of the card in hand or graveyard (unearth, embalm)
            // is not a way to cast it: the reason says which is missing.
            return new(
                UnimplementedCards.AbilityKeywords.ContainsKey(way.Text)
                    ? $"{name} is not implemented in full: an ability it prints is never offered ({way.Text}, #{way.Issue})."
                    : $"{name} is not implemented in full: a way to cast it is never offered ({way.Text}, #{way.Issue}).",
                $"{way.Text} is not supported yet.");
        }
        // #4887 — a card a game builds with less than its factory gives
        // (owner decision, 2026-12-07, #4885): the rows of the guard's file.
        if (UncalledOverloadLosses.Reason(name) is { } lost)
        {
            return new(lost, UncalledOverloadLosses.Summary(name)!);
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

    /// <summary>#4877 — a printed alternative cost (CR 118.9) with a part or
    /// a condition <see cref="Majik.Core.Costs.PrintedAlternativeCostParser"/> does not read.</summary>
    public const int AlternativeCostNotRead = 4877;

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
        foreach (var (keyword, issue) in UnimplementedCards.CastWayKeywords) Add(issue, $"UnimplementedCards.CastWayKeywords: {keyword}");
        foreach (var (keyword, issue) in UnimplementedCards.AbilityKeywords) Add(issue, $"UnimplementedCards.AbilityKeywords: {keyword}");
        Add(UnimplementedCards.AurasNotProved, "the Aura rule");
        Add(UnchargedAdditionalCosts.DecisionIssue, "UnchargedAdditionalCosts");
        Add(FlashbackCostNotPayable, "flashback cost not payable");
        Add(AlternativeCostNotRead, "alternative cost not read");
        foreach (var (name, loss) in UncalledOverloadLosses.Cards) Add(loss.Issue, $"UncalledOverloadLosses: {name}");
        return cited;
    }
}
