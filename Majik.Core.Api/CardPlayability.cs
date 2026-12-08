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
    public readonly record struct Verdict(bool IsPlayable, string? Reason);

    /// <summary>The verdict for <paramref name="card"/>.</summary>
    public static Verdict Of(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!CardImplementation.IsImplementedInFull(card, out var reason)) return new(false, reason);
        // CR 709.3 — a split card is cast as one of its halves (or both,
        // fused): it is not playable when no half has rules (issue 3640).
        if (SplitCards.For(card) is { } split
            && UnsupportedSpells.SplitHalves.Contains(split.Left.Name)
            && UnsupportedSpells.SplitHalves.Contains(split.Right.Name))
        {
            return new(false, $"{card.Name} is not supported yet: the engine has no rules for either half, so it can't be cast.");
        }
        // A modal double-faced or split card's definition depends on the face
        // chosen as it is cast (CR 712.3, 709.3): judged per face by the offer.
        if (card is not Card { MdfcState: not null }
            && !card.Name.Contains(" // ", StringComparison.Ordinal)
            && (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery))
            && !SpellSupport.HasADefinitionInAGame(card))
        {
            return new(false, SpellSupport.NotSupportedMessage(card));
        }
        // #4884 — the last rule: a card with a definition is refused until
        // every printed line is proved in a real game.
        if (CardImplementation.NotProvedInItsGame(card) is { } notProved) return new(false, notProved.Reason);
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
        IEnumerable<string> cardNames, ICardRepository repo)
    {
        ArgumentNullException.ThrowIfNull(cardNames);
        ArgumentNullException.ThrowIfNull(repo);
        var result = new List<(string Name, string Reason)>();
        var shells = new List<ICard>();
        foreach (var name in cardNames.Distinct(StringComparer.Ordinal))
        {
            var entity = repo.GetByName(name);
            if (entity is null)
            {
                result.Add((name, $"{name} is not in the card data."));
                continue;
            }
            shells.Add(DeckCardShellBuilder.Build(entity));
        }
        using var facade = GameFacade.Create(new GameSetup(
            [new SeatSetup("deck check", shells), new SeatSetup("opponent", Array.Empty<ICard>())],
            // A player's game: a card that is not proved is refused (#4884).
            repo, new GameOptions { UnprovedCardsArePlayable = false }));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in facade.Seats[0].Zones.GetZone(ZoneType.Library).GetCards())
        {
            if (!seen.Add(card.Name)) continue;
            var verdict = Of(card);
            if (!verdict.IsPlayable) result.Add((card.Name, verdict.Reason ?? card.Name + " is not playable."));
        }
        return result.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    }
}
