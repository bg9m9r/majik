using Majik.Core.Cards;

namespace Majik.Core.Mana;

/// <summary>
/// CR 106.6 — what happens when a unit of mana is spent: "that spell can't be
/// countered" (Cavern of Souls, Delighted Halfling, Boseiju, Who Shelters All),
/// "it gains haste until end of turn" (Arena of Glory). It is a field of the
/// unit (<see cref="ManaUnit.Rider"/>), set once by the ability that makes the
/// mana, and it happens exactly when that unit pays a cost
/// (<see cref="Players.Player.PayManaUnderSpendContext"/>), for nothing else.
/// <para>A rider is to the spell's advantage: a payment spends mana whose
/// rider applies ahead of other mana (<see cref="ManaUnitSelection"/>).</para>
/// </summary>
public sealed class ManaRider : IEquatable<ManaRider>
{
    private readonly Action<ICard?> _whenSpent;
    private readonly Func<ICard, bool>? _appliesTo;

    /// <param name="description">The rider as printed, for logs and the debugger.</param>
    /// <param name="whenSpent">Runs when the unit is spent, with the card of
    /// the spell it was spent on (null: an ability or another cost).</param>
    /// <param name="appliesTo">The spells the rider does something for, when
    /// the mana has no restriction that already says so (Arena of Glory: a
    /// creature spell). Null: every spell the mana may be spent on.</param>
    public ManaRider(string description, Action<ICard?> whenSpent, Func<ICard, bool>? appliesTo = null)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Description must be non-empty.", nameof(description));
        Description = description;
        _whenSpent = whenSpent ?? throw new ArgumentNullException(nameof(whenSpent));
        _appliesTo = appliesTo;
    }

    /// <summary>The rider as printed.</summary>
    public string Description { get; }

    /// <summary>Whether the rider itself says which spells it does something
    /// for. One that does not must ride restricted mana, whose restriction
    /// says it.</summary>
    public bool HasScope => _appliesTo is not null;

    /// <summary>Whether the rider does something for <paramref name="spell"/>
    /// (null: the mana is not being spent on a spell, so it does nothing).</summary>
    public bool AppliesTo(ICard? spell) => spell is not null && (_appliesTo?.Invoke(spell) ?? true);

    /// <summary>The unit carrying this rider was spent on
    /// <paramref name="spentOn"/> (null: not a spell).</summary>
    internal void Spent(ICard? spentOn) => _whenSpent(spentOn);

    /// <summary>CR 701.5b — "that spell can't be countered": the spell this
    /// mana paid for is marked as it is cast. The mana's restriction says which
    /// spells it pays for.</summary>
    public static ManaRider SpellCantBeCountered { get; } =
        new("that spell can't be countered", static spentOn =>
        {
            if (spentOn is Card card) card.MarkPendingCastUncounterable();
        });

    public bool Equals(ManaRider? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (Description == other.Description && _whenSpent == other._whenSpent && _appliesTo == other._appliesTo));

    public override bool Equals(object? obj) => Equals(obj as ManaRider);

    public override int GetHashCode() => HashCode.Combine(Description, _whenSpent, _appliesTo);

    public override string ToString() => $"ManaRider(\"{Description}\")";
}
