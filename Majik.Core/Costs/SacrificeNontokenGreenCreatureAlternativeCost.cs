using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 118.9 — "You may sacrifice a nontoken green creature rather than pay this
/// spell's mana cost." (Flare of Cultivation). The player chooses the creature as the
/// spell is cast (<see cref="SacrificeRatherThanPayAlternativeCost"/>,
/// <see cref="ISacrificeChoiceCost"/>); no timing restriction applies.
/// </summary>
public sealed class SacrificeNontokenGreenCreatureAlternativeCost : SacrificeRatherThanPayAlternativeCost
{
    /// <summary>The creature is chosen while the spell is cast.</summary>
    public SacrificeNontokenGreenCreatureAlternativeCost()
        : base(1, "a nontoken green creature", null)
    {
    }

    /// <summary>With the creature already chosen (a bot's probe).</summary>
    public SacrificeNontokenGreenCreatureAlternativeCost(Permanent sacrificedCreature)
        : base(1, "a nontoken green creature", new[] { sacrificedCreature ?? throw new ArgumentNullException(nameof(sacrificedCreature)) })
    {
    }

    /// <summary>The creature chosen to sacrifice (null until chosen).</summary>
    public Permanent? SacrificedCreature => Chosen is { Count: > 0 } c ? c[0] : null;

    /// <inheritdoc/>
    protected override bool IsOfKind(Permanent permanent) => IsNontokenCreatureOf(permanent, ManaColor.Green);
}
