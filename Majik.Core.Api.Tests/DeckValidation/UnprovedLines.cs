namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// Per-line exceptions for the deck validation tables (#4334): every printed
/// line that no test proves yet, each naming the OPEN issue that will prove it.
/// One entry per line, sorted ordinally by key, nothing else in the file:
/// two PRs that touch different lines then edit different rows and merge
/// without conflict. A deck is validated when this list holds none of its
/// lines. There is no count to keep in step; the guard derives the gap from the
/// generated table (see <see cref="DeckValidationTableTests"/>).
///
/// <para>Key: <c>Deck|Card|Line</c> (the deck as in the table file name, the
/// card's name, the line number). Value: the issue number. The guard fails on
/// an unproved line that is not listed, on a listed line that is now proved
/// (remove the entry in the PR that proves it; the list only shrinks), on a
/// key out of order or malformed, and on an issue number that is not positive.
/// Whether the issue is still open is checked online only, when
/// <c>MAJIK_CHECK_DECK_VALIDATION_ISSUES=1</c> (needs <c>gh</c>): there is no
/// cheap offline way to know.</para>
/// </summary>
public static class UnprovedLines
{
    public static readonly IReadOnlyDictionary<string, int> Entries = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["EldraziTron|All Is Dust|0"] = 4368,
        ["EldraziTron|Ceremonious Rejection|0"] = 4374,
        ["EldraziTron|Urza's Mine|0"] = 4373,
        ["EldraziTron|Urza's Power Plant|0"] = 4373,
        ["EldraziTron|Urza's Tower|0"] = 4373,
    };
}
