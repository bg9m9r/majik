using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Costs;

/// <summary>
/// CR 118.9 — "You may sacrifice two [land subtype]s rather than pay this
/// spell's mana cost." (Fireblast's two Mountains). The player chooses the two
/// lands as the spell is cast (<see cref="SacrificeRatherThanPayAlternativeCost"/>,
/// <see cref="ISacrificeChoiceCost"/>).
/// </summary>
public sealed class SacrificeTwoLandsAlternativeCost : SacrificeRatherThanPayAlternativeCost
{
    /// <summary>The fixed number of lands this alternative cost sacrifices.</summary>
    public const int RequiredCount = 2;

    /// <param name="requiredSubtype">The land subtype each sacrificed land has (CR 305.6).</param>
    /// <param name="sacrificedLands">The two lands already chosen, or null to
    /// ask while the spell is cast.</param>
    public SacrificeTwoLandsAlternativeCost(CardSubtype requiredSubtype, IReadOnlyList<ICard>? sacrificedLands = null)
        : base(RequiredCount, $"two {requiredSubtype}s", Lands(sacrificedLands))
    {
        RequiredSubtype = requiredSubtype;
    }

    /// <summary>The land subtype each sacrificed land must have.</summary>
    public CardSubtype RequiredSubtype { get; }

    /// <summary>The lands chosen to sacrifice (empty until chosen).</summary>
    public IReadOnlyList<ICard> SacrificedLands => Chosen?.Cast<ICard>().ToList() ?? new List<ICard>();

    private static IReadOnlyList<Permanent>? Lands(IReadOnlyList<ICard>? lands)
    {
        if (lands is null) return null;
        // A pre-chosen card that is not a permanent can never pay: keep the
        // choice (so it is refused) rather than drop it.
        return lands.Select(l => l as Permanent ?? throw new ArgumentException("a land to sacrifice is a permanent", nameof(lands))).ToList();
    }

    /// <inheritdoc/>
    protected override bool IsOfKind(Permanent permanent) =>
        CurrentTypes.HasType(permanent, CardType.Land) && CurrentTypes.HasSubtype(permanent, RequiredSubtype);
}
