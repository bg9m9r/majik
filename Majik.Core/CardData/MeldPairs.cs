using Majik.Core.Definitions;

namespace Majik.Core.CardData;

/// <summary>
/// Reads the meld pairs out of the card data and ties each of a pair's three rows to it. One front of
/// each pair prints "... a creature named Partner ... meld them into Result": the other two names are
/// the meld rows that text names, so a name with a comma in it needs no parsing.
/// </summary>
internal static class MeldPairs
{
    internal static void Link(IReadOnlyList<CardEntity> rows)
    {
        var meld = rows.Where(row => row.Layout == "meld").ToList();
        foreach (var card in meld)
        {
            if (card.OracleText is not { } text || !text.Contains("meld them into ", StringComparison.Ordinal)) continue;
            // The longest name that matches: one row's name can begin another's.
            CardEntity? After(string words) => meld
                .Where(other => other != card && text.Contains(words + other.Name, StringComparison.Ordinal))
                .MaxBy(other => other.Name.Length);
            var result = After("meld them into ");
            var partner = After("named ");
            // A row the text does not settle stays untied; the pool's guard names it.
            if (result is null || partner is null) continue;
            card.Meld = partner.Meld = result.Meld = new MeldPair(card.Name, partner.Name, result.Name);
        }
    }
}
