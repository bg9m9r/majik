using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.Rules;

/// <summary>
/// CR 100.2 / 100.4 / 903.5 — deck construction: sizes, copy limits, the
/// legality of each card in the game's <see cref="GameFormat"/> and, where the
/// format's <see cref="DeckRules"/> have one, the commander and its colour
/// identity. A client's deck check (<c>Majik.Core.Api.DeckCheck</c>) adds what
/// the engine cannot play yet.
/// </summary>
public static partial class DeckValidator
{
    /// <summary>CR 100.2a.</summary>
    public const int ConstructedMinimum = 60;

    /// <summary>CR 100.4a.</summary>
    public const int SideboardMaximum = 15;

    /// <summary>CR 100.2a — copies of a card with the same English name.</summary>
    public const int CopyLimit = 4;

    private static readonly string[] DeckCardTypes =
    [
        "Instant", "Sorcery", "Creature", "Artifact",
        "Enchantment", "Planeswalker", "Land", "Battle", "Kindred",
    ];

    /// <summary>Everything that makes the deck illegal in
    /// <paramref name="format"/>; empty when it is legal.</summary>
    public static IReadOnlyList<DeckProblem> Check(
        IReadOnlyList<DeckListEntry> mainboard,
        IReadOnlyList<DeckListEntry> sideboard,
        GameFormat format,
        ICardRepository cards)
    {
        ArgumentNullException.ThrowIfNull(mainboard);
        ArgumentNullException.ThrowIfNull(sideboard);
        ArgumentNullException.ThrowIfNull(cards);

        var problems = new List<DeckProblem>();
        void Add(DeckProblemKind kind, string? card, string message) =>
            problems.Add(new DeckProblem(kind, card, message));

        var rules = format.DeckRules();

        var mainCount = mainboard.Sum(e => e.Count);
        if (rules.ExactSize && mainCount != rules.MinimumCards)
        {
            Add(DeckProblemKind.DeckSize, null,
                $"deck has {mainCount} cards; a {format} deck has exactly {rules.MinimumCards}, "
                + "commanders included (CR 903.5a)");
        }
        else if (mainCount < rules.MinimumCards)
        {
            Add(DeckProblemKind.DeckSize, null, $"main deck has {mainCount} cards; minimum {rules.MinimumCards}");
        }

        var sideCount = sideboard.Sum(e => e.Count);
        if (!rules.HasCommander && sideCount > rules.SideboardMaximum)
        {
            Add(DeckProblemKind.DeckSize, null, $"sideboard has {sideCount} cards; maximum {rules.SideboardMaximum}");
        }

        foreach (var (zone, zoneName) in new[] { (mainboard, "mainboard"), (sideboard, "sideboard") })
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in zone)
            {
                if (!seen.Add(e.Name))
                    Add(DeckProblemKind.InvalidEntry, e.Name, $"{e.Name}: duplicate entry in {zoneName}");
                if (e.Count < 1)
                    Add(DeckProblemKind.InvalidEntry, e.Name, $"{e.Name}: count must be at least 1");
                if (e.IsCommander && !rules.HasCommander)
                    Add(DeckProblemKind.InvalidEntry, e.Name, $"{e.Name}: marked as commander, but {format} has no commander");
                else if (e.IsCommander && zone == sideboard)
                    Add(DeckProblemKind.InvalidEntry, e.Name, $"{e.Name}: a commander is one of the {rules.MinimumCards} cards, not outside the deck (CR 903.5a)");
            }
        }

        // Copies are counted per card, so a double-faced card listed by its
        // front face and by its full name is one card.
        var copies = new Dictionary<string, (CardEntity Card, int Count)>(StringComparer.OrdinalIgnoreCase);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in mainboard.Concat(sideboard))
        {
            if (cards.GetByName(e.Name) is not { } card)
            {
                if (unknown.Add(e.Name))
                    Add(DeckProblemKind.UnknownCard, e.Name, $"unknown card: {e.Name}");
                continue;
            }
            copies[card.Name] = (card, copies.GetValueOrDefault(card.Name).Count + e.Count);
        }

        foreach (var (name, (card, count)) in copies)
        {
            var typeLine = card.TypeLine ?? "";
            if (typeLine.Contains("Token", StringComparison.OrdinalIgnoreCase)
                || !DeckCardTypes.Any(t => typeLine.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                Add(DeckProblemKind.NotADeckCard, name, $"{name}: type not legal in Constructed");
            }
            else if (IsAttraction(typeLine))
            {
                // A game has no Attraction deck yet, so the card has no place.
                Add(DeckProblemKind.NotADeckCard, name,
                    $"{name}: an Attraction card is not part of a deck; it belongs to an Attraction deck (CR 717.2)");
            }

            switch (card.LegalityIn(format))
            {
                case CardLegality.Banned:
                    Add(DeckProblemKind.Banned, name, $"{name}: banned in {format}");
                    break;
                case CardLegality.NotLegal:
                    Add(DeckProblemKind.NotLegal, name, $"{name}: not legal in {format}");
                    break;
                case CardLegality.Restricted when count > 1:
                    Add(DeckProblemKind.Restricted, name,
                        $"{name}: {count} copies combined main+side, restricted in {format} (max 1)");
                    break;
                case CardLegality.Legal when count > CopiesAllowed(card, rules.CopyLimit):
                    Add(DeckProblemKind.TooManyCopies, name, rules.HasCommander
                        ? $"{name}: {count} copies (max {CopiesAllowed(card, rules.CopyLimit)}); a {format} deck has one card "
                          + "of each name, except basic lands and cards that say otherwise, and a companion "
                          + "shares no name with it (CR 903.5b, 903.11a)"
                        : $"{name}: {count} copies combined main+side (max {CopiesAllowed(card, rules.CopyLimit)})");
                    break;
            }
        }

        if (rules.HasCommander) CheckCommander(mainboard, sideboard, format, rules, cards, Add);

        return problems;
    }

    /// <summary>CR 717.1 — Attraction is an artifact subtype.</summary>
    private static bool IsAttraction(string typeLine) =>
        typeLine.Split('—') is [_, var subtypes]
        && subtypes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("Attraction", StringComparer.Ordinal);

    /// <summary>CR 100.2a, 903.5b — any number of a basic land; a card's own
    /// text may raise or lift the format's limit.</summary>
    private static int CopiesAllowed(CardEntity card, int copyLimit)
    {
        var supertypes = (card.TypeLine ?? "").Split('—')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (supertypes.Contains("Basic", StringComparer.OrdinalIgnoreCase)) return int.MaxValue;

        return OwnCopyLimit.Match(card.OracleText ?? "") is { Success: true } own
            ? own.Groups[1].Value switch
            {
                "any number of" => int.MaxValue,
                "up to seven" => 7,
                "up to nine" => 9,
                _ => copyLimit,
            }
            : copyLimit;
    }

    // A plain Regex. It predates the guard's exemption for [GeneratedRegex]
    // types (SimRebinderTests.EveryTypeSharedAsImmutable_IsImmutable), so
    // either form is allowed now.
    private static readonly Regex OwnCopyLimit = new(
        "A deck can have (any number of|up to seven|up to nine) cards named ", RegexOptions.Compiled);
}

/// <summary>One line of a deck list.</summary>
/// <param name="IsCommander">The card is the deck's commander, or one of its
/// two (CR 903.3, 702.124). It is a card of the main deck.</param>
public sealed record DeckListEntry(string Name, int Count, bool IsCommander = false);

public enum DeckProblemKind
{
    /// <summary>Main deck too small or sideboard too large.</summary>
    DeckSize,

    /// <summary>A line of the list is wrong in itself.</summary>
    InvalidEntry,

    UnknownCard,

    /// <summary>A token or another card that never starts in a deck.</summary>
    NotADeckCard,

    /// <summary>Banned in the format.</summary>
    Banned,

    /// <summary>Not part of the format.</summary>
    NotLegal,

    /// <summary>More than one copy of a card the format restricts.</summary>
    Restricted,

    TooManyCopies,

    /// <summary>The engine has no rules for the card.</summary>
    NotImplemented,

    /// <summary>A game would refuse to cast or play the card.</summary>
    NotPlayable,

    /// <summary>No commander, more than two, or a card that cannot be one
    /// (CR 903.3).</summary>
    Commander,

    /// <summary>Two commanders that no partner ability allows together
    /// (CR 702.124).</summary>
    PartnerPair,

    /// <summary>A card outside the commander's colour identity
    /// (CR 903.5c, 903.5d, 903.11a).</summary>
    ColorIdentity,

    /// <summary>Cards outside a deck whose format has no sideboard
    /// (CR 903.5e).</summary>
    Sideboard,

    /// <summary>The deck does not meet its companion's condition
    /// (CR 702.139b).</summary>
    Companion,
}

/// <summary>One reason a deck is refused.</summary>
/// <param name="CardName">The card at fault; null for a problem of the whole deck.</param>
/// <param name="Message">The reason, to show as it is.</param>
public sealed record DeckProblem(DeckProblemKind Kind, string? CardName, string Message);

public sealed record DeckValidationResult(bool IsValid, IReadOnlyList<string> Errors);
