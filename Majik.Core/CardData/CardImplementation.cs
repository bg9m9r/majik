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
/// <item><see cref="UnimplementedCards.AbilityKeywords"/> and <see cref="UnimplementedCards.ZoneKeywordCostNotBuilt"/>:
/// a printed keyword ability of the card in hand or graveyard that is never offered (same decision,
/// #4863): none by its keyword since they are built, a card by its line when the cost is not (#4986);</item>
/// <item>a printed flashback cost the engine cannot pay (CR 702.34a; same decision);</item>
/// <item>a printed alternative cost the engine does not read whole (CR 118.9, #4877; same decision);</item>
/// <item><see cref="UncalledOverloadLosses"/>: a card a game builds with less than its factory
/// gives (owner decision, 2026-12-07, #4885 and #4887);</item>
/// <item>an Aura that is not among the <see cref="UnimplementedCards.ProvedAuras"/>: an Aura spell
/// targets and attaches (#4191), and each Aura's own text is proved one by one (#4895);</item>
/// <item><see cref="NewCards"/>: a card new to the pool with no card definition (#4633);</item>
/// <item>a vanilla shell with no factory: rules text and no engine object at all;</item>
/// <item><see cref="CardRecords"/>: a card whose printed lines are not each proved in a real
/// game, with a card definition or without one (owner decision, 2026-12-07, #4884; #4937). So a
/// card the other rules let through is playable only with a complete done record.</item>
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
    /// reads its <see cref="CardRefusal.Reason"/>. The last rule asked is the
    /// card's done record (#4884): a card is refused until every printed line
    /// is proved in a real game.
    /// </summary>
    public static CardRefusal? RefusalOf(ICard card) =>
        RefusalBeforeProof(card) ?? NotProvedRefusalInItsGame(card);

    /// <summary>
    /// Every rule but the last (#4884): whether the engine runs the built
    /// card's printed text, proved in a real game or not.
    /// </summary>
    public static bool IsImplementedInFull(ICard card, out string? reason)
    {
        var refusal = RefusalBeforeProof(card);
        reason = refusal?.Reason;
        return refusal is null;
    }

    /// <summary>
    /// <see cref="RefusalOf(ICard)"/> without its last rule (#4884). A caller
    /// with rules of its own to add (<c>CardPlayability</c>) asks this, then
    /// its rules, then <see cref="NotProvedRefusalInItsGame"/>, so that a card
    /// another rule refuses gives that rule's reason.
    /// </summary>
    public static CardRefusal? RefusalBeforeProof(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (RefusalOf(card.Name, row: null) is { } byName) return byName;
        if (card is Card { PrintedDefinition.Faces.Count: > 1 } physical && physical.PrintedDefinition.Name != card.Name
            && RefusalOf(physical.PrintedDefinition.Name, row: null) is { } byPrint) return byPrint;
        // #4895 — an Aura is playable once every printed line is proved in a
        // real game (owner decision, 2026-12-07); the others are refused, in
        // every game and with or without a definition. The proof is the
        // Aura's done record (#4886).
        if (CurrentTypes.HasType(card, Majik.Core.Cards.Types.CardType.Enchantment) && CurrentTypes.HasSubtype(card, Majik.Core.Cards.Types.CardSubtype.Aura)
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
        // A sorcery with a Saga back is no Permanent object, and its chapters are refused too.
        if (card is Card saga
            && (saga is Permanent { SagaState: not null } || saga.PrintedDefinition?.Faces.Any(f =>
                f.Printed.Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Saga)) == true)
            && saga.AbilitiesOfEveryFace.OfType<Sagas.UnreadSagaChapter>().FirstOrDefault() is { } chapter)
        {
            return new($"{card.Name} has an unread Saga chapter: {chapter.Text} (#3845).",
                "Its Saga chapters are not supported yet.");
        }
        if (card is Card sectioned
            && sectioned.AbilitiesOfEveryFace.OfType<Majik.Core.Definitions.UnreadSectionLine>().FirstOrDefault() is { } line)
        {
            return new($"{card.Name} has a line that is not read: {line.Text} (#3845).",
                "Some of its rules text is not supported yet.");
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
    /// #4884 — <see cref="NotProved"/> for a card of a game: null as well in
    /// a game built to develop and prove cards
    /// (<see cref="Majik.Core.Game.GameOptions.UnprovedCardsArePlayable"/>).
    /// </summary>
    public static UnprovedCard? NotProvedInItsGame(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Owner?.Game?.Options.UnprovedCardsArePlayable == true ? null : NotProved(ProofName(card));
    }

    /// <summary>
    /// #4817 — a card of a game of three or more seats is refused while a line
    /// of it that names opponents has no three-seat proof
    /// (<see cref="ThreeSeatProofs"/>). The seats are the ones the game began
    /// with (CR 800.1), so a player who leaves releases no card. Null in a game of two seats, in a game
    /// built to develop and prove cards, and for a card of no game.
    /// </summary>
    public static CardRefusal? NotProvedAtItsTable(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Owner?.Game is not { } game) return null;
        if (game.Players.Count < ThreeSeatProofs.Seats || game.Options.UnprovedCardsArePlayable) return null;
        return ThreeSeatProofs.RefusalOf(ProofName(card));
    }

    /// <summary>
    /// The last rules asked of a card of a game, in order: proved in a real
    /// game (#4884), then proved at its number of seats (#4817). A card
    /// another rule refuses gives that rule's reason.
    /// </summary>
    public static CardRefusal? NotProvedRefusalInItsGame(ICard card) =>
        NotProvedInItsGame(card)?.Refusal ?? NotProvedAtItsTable(card);

    private static string ProofName(ICard card) => card is Card { PrintedDefinition.Faces.Count: > 1 } physical
        ? physical.PrintedDefinition.Name : card.Name;

    /// <summary>
    /// #4884 — why a card is refused as not proved in a real game: the lines
    /// its record leaves open, as data (<see cref="UnprovedCard.Lines"/>),
    /// none when it has no record. Null when it is proved, or when the name is
    /// no card of the pool. The last rule asked: a card another rule refuses
    /// gives that rule's reason.
    /// </summary>
    public static UnprovedCard? NotProved(string? name) => CardRecords.UnprovedOf(name);

    /// <summary>
    /// CR 712.3 — a modal double-faced card is cast as the face chosen as the
    /// cast begins: the front face is the built card; the back face is judged
    /// by its name. Any other card is judged whole.
    /// </summary>
    public static bool IsFacePlayable(ICard card, bool backFace, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!backFace || card is not Card { MdfcState: { } mdfc }) return IsPlayable(card, out reason);
        // The back face is no card of its own: the record is the card's (#4884).
        if (!IsPlayable(mdfc.BackFaceName, row: null, out reason)) return false;
        if (NotProvedRefusalInItsGame(card) is not { } notProved) return true;
        reason = notProved.Reason;
        return false;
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
    /// card pool's implemented flag). With no game to ask, a card that is not
    /// proved in a real game is refused (#4884).
    /// </summary>
    public static bool IsPlayable(string? name, out string? reason)
    {
        var refusal = RefusalOf(name);
        reason = refusal?.Reason;
        return refusal is null;
    }

    /// <summary>
    /// Every rule but the last (#4884): whether the engine runs the card's
    /// printed text as far as its lists know, proved in a real game or not.
    /// For a marker on a test of a card another rule refuses
    /// (<c>RefusedCard</c>): such a test runs in a game that plays unproved cards.
    /// </summary>
    public static bool IsImplementedInFull(string? name, out string? reason) => IsPlayable(name, row: null, out reason);

    /// <summary>
    /// The same rules for a row of the card pool as it loads: what the rules
    /// read from the card data is read from <paramref name="row"/>, since the
    /// pool cannot be asked yet. The pool's implemented flag says the engine
    /// has the card's rules; whether they are proved (#4884) is not asked
    /// here, so the sweeps over implemented cards still cover unproved ones.
    /// </summary>
    internal static bool IsPlayable(CardEntity row, out string? reason) => IsPlayable(row.Name, row, out reason);

    private static bool IsPlayable(string? name, CardEntity? row, out string? reason)
    {
        var refusal = RefusalOf(name, row);
        reason = refusal?.Reason;
        return refusal is null;
    }

    /// <summary>The name-only part of <see cref="RefusalOf(ICard)"/>. With no
    /// game to ask, a card that is not proved in a real game is refused (#4884).</summary>
    public static CardRefusal? RefusalOf(string? name) => RefusalOf(name, row: null) ?? NotProved(name)?.Refusal;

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
                UnimplementedCards.AbilityKeywords.ContainsKey(way.Text) || way.Issue == UnimplementedCards.ZoneKeywordCostNotBuilt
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
        Add(UnimplementedCards.ZoneKeywordCostNotBuilt, "ZoneKeywords.UnbuiltLine");
        Add(UnimplementedCards.AurasNotProved, "the Aura rule");
        Add(UnchargedAdditionalCosts.DecisionIssue, "UnchargedAdditionalCosts");
        Add(FlashbackCostNotPayable, "flashback cost not payable");
        Add(AlternativeCostNotRead, "alternative cost not read");
        foreach (var (name, loss) in UncalledOverloadLosses.Cards) Add(loss.Issue, $"UncalledOverloadLosses: {name}");
        return cited;
    }
}
