using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.CardData;

/// <summary>
/// #3840 / #3829 — a card's printed characteristics come from the card data.
/// A <c>[CardName]</c> factory builds its own card object, typing the name,
/// mana cost, types and power/toughness by hand; where it typed them wrong
/// (Bloodghast at {1}{B}, Vindicate at {W}{B}{B}, Phyrexian pips as plain
/// coloured mana) a game used the factory's values. This is applied once,
/// right after the factory returns, on every build path that uses a factory,
/// so the data wins for: mana cost (CR 202.1, hybrid and Phyrexian pips kept,
/// CR 107.4e-f), card types, supertypes and subtypes (CR 205), numeric base
/// power and toughness (CR 208) and starting loyalty (CR 306.5b). Colour
/// follows from the cost (CR 105.2) and the colour indicator the data
/// carries (CR 202.2c); a card the data says is colourless though its cost
/// has coloured pips (devoid, CR 702.114) is colourless.
/// <para>Skipped: a composite row ("Front // Back") whose faces the data does
/// not carry (#3869), and a "*" power or toughness (a characteristic-defining
/// ability, CR 604.3, which the factory models). The runtime type of the
/// object the factory built is kept, so a factory must not build a card as a
/// class whose type it does not print (a Vehicle is an Artifact, CR 301.7).</para>
/// </summary>
public static class PrintedCharacteristics
{
    /// <summary>Apply <paramref name="entity"/>'s printed characteristics to
    /// <paramref name="card"/>; returns what changed, as "what before -> after".</summary>
    public static IReadOnlyList<string> Apply(ICard card, CardEntity entity)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(entity);
        var changes = new List<string>();
        if (card is not Card concrete || IsComposite(entity)) return changes;

        // Mana cost (CR 202.1). Compared in mana-symbol form so "1B" and
        // "{1}{B}" are the same cost and a hybrid or Phyrexian pip is not.
        var printedCost = entity.ManaCost ?? "";
        var before = Brace(concrete.ManaCost);
        var after = Brace(printedCost);
        if (before != after)
        {
            concrete.SetPrintedManaCost(printedCost);
            changes.Add($"cost {before} -> {after}");
        }

        // Types (CR 205). The runtime class's own type stays.
        var parsed = TypeLineParser.Parse(entity.TypeLine ?? "");
        var runtimeType = BuiltCard.ClassType(card);
        foreach (var t in parsed.Types.Where(t => !concrete.PrintedCardTypes.Contains(t)).ToList())
        {
            concrete.AddCardType(t);
            changes.Add($"type +{t}");
        }
        foreach (var t in concrete.PrintedCardTypes.Where(t => !parsed.Types.Contains(t) && t != runtimeType).ToList())
        {
            concrete.RemoveCardType(t);
            changes.Add($"type -{t}");
        }
        if (!SameSet(concrete.Supertypes, parsed.Supertypes))
        {
            changes.Add($"supertypes {string.Join(" ", concrete.Supertypes)} -> {string.Join(" ", parsed.Supertypes)}");
            concrete.SetPrintedSupertypes(parsed.Supertypes);
        }
        if (!SameSet(concrete.PrintedSubtypes, parsed.Subtypes) && !KeepsFactorySubtypes(concrete, parsed.Subtypes))
        {
            changes.Add($"subtypes {string.Join(" ", concrete.PrintedSubtypes)} -> {string.Join(" ", parsed.Subtypes)}");
            concrete.SetPrintedSubtypes(parsed.Subtypes);
        }

        // Power and toughness (CR 208), when printed as numbers.
        if (card is Permanent body
            && int.TryParse(entity.Power, out var power) && int.TryParse(entity.Toughness, out var toughness)
            && body.PrintedPowerToughness != (power, toughness))
        {
            changes.Add($"P/T {body.PrintedPowerToughness?.Power}/{body.PrintedPowerToughness?.Toughness} -> {power}/{toughness}");
            body.SetPrintedPowerToughness(power, toughness);
        }

        // Starting loyalty (CR 306.5b).
        if (BuiltCard.AsPlaneswalker(card) is { } walker && entity.Loyalty is int loyalty && walker.StartingLoyalty != loyalty)
        {
            changes.Add($"loyalty {walker.StartingLoyalty} -> {loyalty}");
            walker.SetPrintedLoyalty(loyalty);
        }

        if (ApplyColours(concrete, entity)) changes.Add("colour -> colourless");
        return changes;
    }

    /// <summary>
    /// Colour (CR 105.2, 202.2c, 702.114): the data's colours over the cost's
    /// pips. The data's colours are stamped as the colour indicator, which is
    /// unioned with the pips; a card the data calls colourless despite coloured
    /// pips (a devoid card, Ghostfire) is made colourless. The one place every
    /// build route applies a card's printed colour: the deck shell
    /// (<see cref="DeckCardShellBuilder"/>) and a factory's card (<see cref="Apply"/>).
    /// </summary>
    /// <returns>True when the card was coloured and is now colourless.</returns>
    public static bool ApplyColours(Card card, CardEntity entity)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(entity);
        var dataColors = CardColors.ParseScryfallColors(entity.Colors);
        if (dataColors.Count > 0)
        {
            card.SetColorIndicator(dataColors);
            return false;
        }
        if (card.IsDevoid || CardColors.GetColors(card).Count == 0) return false;
        card.SetDevoid(true);
        return true;
    }

    /// <summary>A composite row ("Front // Back") whose faces' characteristics
    /// the card data does not carry (#3869).</summary>
    public static bool IsComposite(CardEntity entity) =>
        entity.Name.Contains(" // ", StringComparison.Ordinal)
        || (entity.TypeLine ?? "").Contains(" // ", StringComparison.Ordinal)
        || (entity.ManaCost ?? "").Contains(" // ", StringComparison.Ordinal);

    /// <summary>The mana cost in mana-symbol form (CR 107.4).</summary>
    public static string Brace(string? cost) =>
        string.IsNullOrEmpty(cost) ? "" : ValueObjects.ManaCost.Parse(cost).ToBraceString();

    /// <summary>CR 702.73a — Changeling: a factory that stamps every creature
    /// type as printed subtypes keeps them, as long as it has the data's.</summary>
    private static bool KeepsFactorySubtypes(Card card, IReadOnlyList<CardSubtype> printed) =>
        card.Abilities.OfType<Abilities.KeywordAbility>().Any(k =>
            string.Equals(k.Keyword, "Changeling", StringComparison.OrdinalIgnoreCase))
        && printed.All(card.PrintedSubtypes.Contains);

    private static bool SameSet<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) =>
        a.Distinct().Count() == b.Distinct().Count() && a.All(b.Contains);
}
