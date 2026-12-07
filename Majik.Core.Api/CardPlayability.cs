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
    /// <param name="Reason">The full reason (<see cref="Verdict.Reason"/>).</param>
    /// <param name="Summary">What is missing, in plain words for a player (<see cref="Verdict.Summary"/>).</param>
    public sealed record Refused(string Name, string Reason, string Summary);

    /// <summary>The verdict for <paramref name="card"/>.</summary>
    public static Verdict Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (CardImplementation.RefusalOf(card) is { } refusal) return new(false, refusal.Reason, refusal.Summary);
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
        RefusedIn(cardNames, repo).Select(r => (r.Name, r.Reason)).ToList();

    /// <summary>
    /// <see cref="NotPlayableIn"/> with what each card is missing in plain
    /// words (<see cref="Refused.Summary"/>), for a client's deck screen
    /// (majik.client#52).
    /// </summary>
    public static IReadOnlyList<Refused> RefusedIn(IEnumerable<string> cardNames, ICardRepository repo)
    {
        ArgumentNullException.ThrowIfNull(cardNames);
        ArgumentNullException.ThrowIfNull(repo);
        var result = new List<Refused>();
        var shells = new List<ICard>();
        foreach (var name in cardNames.Distinct(StringComparer.Ordinal))
        {
            var entity = repo.GetByName(name);
            if (entity is null)
            {
                result.Add(new(name, $"{name} is not in the card data.", "This card is not in the card data."));
                continue;
            }
            shells.Add(DeckCardShellBuilder.Build(entity));
        }
        using var facade = GameFacade.Create(new GameSetup(
            [new SeatSetup("deck check", shells), new SeatSetup("opponent", Array.Empty<ICard>())],
            repo, new GameOptions()));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in facade.Seats[0].Zones.GetZone(ZoneType.Library).GetCards())
        {
            if (!seen.Add(card.Name)) continue;
            var verdict = Of(card);
            if (!verdict.IsPlayable)
            {
                result.Add(new(card.Name, verdict.Reason ?? card.Name + " is not playable.",
                    verdict.Summary ?? "This card is not supported yet."));
            }
        }
        return result.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    }
}
