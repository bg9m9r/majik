using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Zones;

namespace Majik.Core.Api;

/// <summary>
/// #4156 — whether a card can be cast or played, as a client shows it
/// (<see cref="Dtos.CardSnapshotDto.IsPlayable"/> and
/// <see cref="Dtos.CardSnapshotDto.NotPlayableReason"/>). The game refuses
/// the same cards: <see cref="CardImplementation"/> at the cast and land
/// offers, and the game's spell resolver for an instant or sorcery it has no
/// rules for (CR 608.2).
/// </summary>
public static class CardPlayability
{
    /// <summary>A card's playability: playable, or refused with a reason.</summary>
    /// <param name="Reason">The full reason, naming the card and the item that fixes it; null when playable.</param>
    /// <param name="Summary">What is missing, in plain words for a player
    /// (<see cref="CardRefusal.Summary"/>); null when playable.</param>
    public readonly record struct Verdict(bool IsPlayable, string? Reason, string? Summary = null);

    /// <summary>A card of a deck that a game would refuse (<see cref="RefusedIn"/>).</summary>
    /// <param name="Name">The name as it was asked for, so a caller finds its own deck line: a
    /// reprint's name (<see cref="CardNameAliases"/>) or a two-faced card's front face name is
    /// kept, not replaced by the card's name in the card data.</param>
    /// <param name="Reason">The full reason (<see cref="Verdict.Reason"/>).</param>
    /// <param name="Summary">What is missing, in plain words for a player (<see cref="Verdict.Summary"/>).</param>
    public sealed record Refused(string Name, string Reason, string Summary);

    /// <summary>The verdict for <paramref name="card"/>.</summary>
    public static Verdict Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (CardImplementation.RefusalBeforeProof(card) is { } refusal) return new(false, refusal.Reason, refusal.Summary);
        // CR 709.3 — a split card is cast as one of its halves (or both,
        // fused): it is not playable when no half has rules (issue 3640).
        if (SplitCards.For(card) is { } split
            && UnsupportedSpells.SplitHalves.Contains(split.Left.Name)
            && UnsupportedSpells.SplitHalves.Contains(split.Right.Name))
        {
            return new(false, $"{card.Name} is not supported yet: the engine has no rules for either half, so it can't be cast.",
                "Neither half of this card is supported yet.");
        }
        // A modal double-faced or split card's definition depends on the face
        // chosen as it is cast (CR 712.3, 709.3): judged per face by the offer.
        if (card is not Card { MdfcState: not null }
            && !card.Name.Contains(" // ", StringComparison.Ordinal)
            && (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
            && !SpellSupport.HasADefinitionInAGame(card))
        {
            return new(false, SpellSupport.NotSupportedMessage(card), CardRefusal.SpellNotSupported);
        }
        // #4884 — the last rule: a card is refused until every printed line is
        // proved in a real game.
        // #4817 — and, in a game of three or more seats, until its lines that
        // name opponents are proved at three seats.
        if (CardImplementation.NotProvedRefusalInItsGame(card) is { } notProved) return new(false, notProved.Reason, notProved.Summary);
        return new(true, null);
    }

    /// <summary>
    /// Deck validation (#4156): every distinct card of <paramref name="cardNames"/>
    /// that the engine would not let its owner cast or play, with the reason.
    /// The cards are built exactly as a game builds them (<see cref="GameFacade.Create"/>),
    /// so the verdict is the one a game gives. A name with no card data is
    /// reported as not playable.
    /// </summary>
    public static IReadOnlyList<(string Name, string Reason)> NotPlayableIn(
        IEnumerable<string> cardNames, ICardRepository repo) =>
        NotPlayableIn(cardNames, repo, seats: 2);

    /// <summary>
    /// <see cref="NotPlayableIn(IEnumerable{string}, ICardRepository)"/> for a
    /// game of <paramref name="seats"/> seats: at three or more, a card with a
    /// line that names opponents and has no three-seat proof is refused too
    /// (#4817, <see cref="ThreeSeatProofs"/>).
    /// </summary>
    public static IReadOnlyList<(string Name, string Reason)> NotPlayableIn(
        IEnumerable<string> cardNames, ICardRepository repo, int seats) =>
        Judge(cardNames, repo, seats)
            .Select(r => (Name: r.CardName ?? r.Asked, r.Reason))
            .DistinctBy(r => r.Name, StringComparer.Ordinal)
            .OrderBy(r => r.Name, StringComparer.Ordinal).ToList();

    /// <summary>
    /// <see cref="NotPlayableIn"/> with what each card is missing in plain
    /// words (<see cref="Refused.Summary"/>), for a client's deck screen
    /// (majik.client#52). One entry for each distinct name asked for that a
    /// game would refuse, under that name (<see cref="Refused.Name"/>): any
    /// name list a player types or imports gets its verdicts back by the
    /// names it holds.
    /// </summary>
    public static IReadOnlyList<Refused> RefusedIn(IEnumerable<string> cardNames, ICardRepository repo) =>
        RefusedIn(cardNames, repo, seats: 2);

    /// <summary><see cref="RefusedIn(IEnumerable{string}, ICardRepository)"/>
    /// for a game of <paramref name="seats"/> seats (#4817).</summary>
    public static IReadOnlyList<Refused> RefusedIn(IEnumerable<string> cardNames, ICardRepository repo, int seats) =>
        Judge(cardNames, repo, seats)
            .Select(r => new Refused(r.Asked, r.Reason, r.Summary))
            .OrderBy(r => r.Name, StringComparer.Ordinal).ToList();

    // The one deck check: each distinct name asked for that a game would
    // refuse, with the name of the card it built (null when the name is not
    // in the card data).
    private static List<(string Asked, string? CardName, string Reason, string Summary)> Judge(
        IEnumerable<string> cardNames, ICardRepository repo, int seats)
    {
        ArgumentNullException.ThrowIfNull(cardNames);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentOutOfRangeException.ThrowIfLessThan(seats, 2);
        var result = new List<(string Asked, string? CardName, string Reason, string Summary)>();
        var asked = new List<(string Name, ICard Shell)>();
        foreach (var name in cardNames.Distinct(StringComparer.Ordinal))
        {
            var entity = repo.GetByName(name);
            if (entity is null)
            {
                result.Add((name, null, $"{name} is not in the card data.", "This card is not in the card data."));
                continue;
            }
            asked.Add((name, DeckCardShellBuilder.Build(entity)));
        }
        // The cards as a game builds them: a game not begun holds one card
        // for each shell in its library, in deck order (GameBuilder.AddDeck).
        // The game has the number of seats asked about: a rule that depends on
        // it (#4817) is the game's own, asked of the card like the others.
        var table = new List<SeatSetup> { new("deck check", asked.Select(a => a.Shell).ToList()) };
        for (var seat = 1; seat < seats; seat++) table.Add(new SeatSetup($"opponent {seat}", Array.Empty<ICard>()));
        using var facade = GameFacade.Create(new GameSetup(
            table,
            // A player's game: a card that is not proved is refused (#4884).
            repo, new GameOptions { UnprovedCardsArePlayable = false }));
        var built = facade.Seats[0].Zones.GetZone(ZoneType.Library).GetCards().ToList();
        if (built.Count != asked.Count)
            throw new InvalidOperationException($"The deck check built {built.Count} cards for {asked.Count} names.");
        for (var i = 0; i < asked.Count; i++)
        {
            var (name, card) = (asked[i].Name, built[i]);
            var verdict = Of(card);
            if (!verdict.IsPlayable)
            {
                result.Add((name, card.Name, verdict.Reason ?? card.Name + " is not playable.",
                    verdict.Summary ?? "This card is not supported yet."));
            }
        }
        return result;
    }
}
