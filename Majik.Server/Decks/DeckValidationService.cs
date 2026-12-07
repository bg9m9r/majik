using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Server.Decks;

/// <summary>Server-authoritative deck check: <see cref="DeckCheck"/> over a
/// stored deck. Aggregates every violation in a single
/// <see cref="DeckValidationResult"/> so callers can surface them all to the
/// UI at once.</summary>
public sealed class DeckValidationService
{
    private readonly ICardRepository _cards;

    public DeckValidationService(ICardRepository cards) { _cards = cards; }

    public DeckValidationResult Validate(Deck deck, GameFormat format = GameFormat.Modern)
    {
        var errors = DeckCheck.Problems(Entries(deck.Mainboard), Entries(deck.Sideboard), format, _cards)
            .Select(p => p.Message)
            .ToList();
        return new DeckValidationResult(errors.Count == 0, errors);
    }

    private static List<DeckListEntry> Entries(IReadOnlyList<DeckCardEntry> zone) =>
        zone.Select(e => new DeckListEntry(e.Name, e.Count)).ToList();
}

public sealed record DeckValidationResult(bool IsValid, IReadOnlyList<string> Errors);
