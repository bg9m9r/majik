using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>Whose permanents or cards a copy line names.</summary>
public enum CopyFrom
{
    /// <summary>"On the battlefield", "in a graveyard": anyone's.</summary>
    Anyone,
    /// <summary>"You control", "in your graveyard".</summary>
    You,
    /// <summary>"An opponent controls".</summary>
    Opponent,
}

/// <summary>
/// One kind of object a copy line names: "creature", "nonland permanent" (no
/// <paramref name="Type"/>), "Equipment" (a subtype), "Ally creature".
/// </summary>
public sealed record CopyKind(CardType? Type = null, CardSubtype? Subtype = null, bool Nonland = false)
{
    internal bool Matches(ICard card) =>
        (Type is not { } type || CurrentTypes.HasType(card, type))
        && (Subtype is not { } subtype || CurrentTypes.HasSubtype(card, subtype))
        && !(Nonland && CurrentTypes.HasType(card, CardType.Land));
}

/// <summary>What a copy line lets its permanent copy.</summary>
/// <param name="Zone">The battlefield, or a graveyard.</param>
/// <param name="From">Whose.</param>
/// <param name="AnyOf">The kinds named ("artifact or creature"): one is enough.</param>
public sealed record CopySources(ZoneType Zone, CopyFrom From, IReadOnlyList<CopyKind> AnyOf)
{
    /// <summary>
    /// What <paramref name="controller"/> may choose now (CR 614.12, 707.5): the
    /// controller's own first, then the other players' in seat order.
    /// </summary>
    internal IReadOnlyList<Permanent> CandidatesFor(Player controller, ICard entering)
    {
        var others = controller.Game?.Players.Where(p => !ReferenceEquals(p, controller) && !p.HasLost) ?? [];
        IEnumerable<Player> players = From switch
        {
            CopyFrom.You => [controller],
            CopyFrom.Opponent => others,
            _ => new[] { controller }.Concat(others),
        };

        return players
            .SelectMany(p => p.Zones.GetZone(Zone).GetCards())
            .OfType<Permanent>()
            .Where(p => !ReferenceEquals(p, entering) && AnyOf.Any(kind => kind.Matches(p)))
            .ToList();
    }
}

/// <summary>"You may have [this] enter [tapped] as a copy of …, except …" as data.</summary>
/// <param name="Sources">What may be copied.</param>
/// <param name="Except">The exceptions that are part of the copy (CR 707.9).</param>
/// <param name="EntersTapped">"Enter tapped as a copy".</param>
/// <param name="PlusOneCounterIfCreature">"It enters with an additional +1/+1
/// counter on it if it's a creature".</param>
/// <param name="LoyaltyCounterIfPlaneswalker">The same for a loyalty counter and
/// a planeswalker.</param>
public sealed record EntersAsCopy(
    CopySources Sources,
    CopyExceptions Except,
    bool EntersTapped = false,
    bool PlusOneCounterIfCreature = false,
    bool LoyaltyCounterIfPlaneswalker = false);
