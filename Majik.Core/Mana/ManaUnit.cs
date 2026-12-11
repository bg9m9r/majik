using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>
/// One mana (CR 106.1). A player's pool is a list of these
/// (<see cref="ManaPool"/>); nothing else records mana.
/// <para>CR 106.6: a restriction on how mana may be spent, an effect that
/// happens when it is spent, and how long it stays, belong to the mana an
/// ability or effect produced, so they are fields of the unit. Two units with
/// the same fields are interchangeable and compare equal.</para>
/// </summary>
/// <param name="Color">The mana's type (CR 106.1b): one of the five colours or
/// <see cref="ManaColor.Colorless"/>. Never <see cref="ManaColor.Generic"/>:
/// generic is a kind of cost, not a kind of mana.</param>
/// <param name="Source">The object that produced it (CR 106.3): the permanent
/// whose mana ability was activated, or the spell or permanent whose effect
/// added it. <c>default</c> for mana placed by a starting position.</param>
/// <param name="Restriction">"Spend this mana only …" (CR 106.6); null: none.</param>
/// <param name="Rider">What happens when this unit is spent (CR 106.6); null:
/// nothing.</param>
/// <param name="Lasts">When the unit empties if it is not spent (CR 500.4).</param>
public sealed record ManaUnit(
    ManaColor Color,
    ObjectRef Source,
    SpendRestriction? Restriction,
    ManaRider? Rider,
    ManaDuration Lasts)
{
    /// <summary>The mana's type (see the parameter).</summary>
    public ManaColor Color { get; } = Color == ManaColor.Generic
        ? throw new ArgumentException("Generic is a kind of cost, not a type of mana (CR 106.1b).", nameof(Color))
        : Color;

    /// <summary>CR 107.4h — a snow source produced it (CR 106.3), so it
    /// pays {S}. Recorded when the mana is produced.</summary>
    public bool Snow { get; init; }

    /// <summary>CR 106.6 — whether this unit may be spent on
    /// <paramref name="spend"/>.</summary>
    public bool CanSpendOn(ManaSpendContext spend) => spend.Permits(Restriction);

    /// <summary>Whether spending this unit on <paramref name="spell"/> (null:
    /// not a spell) does something for it.</summary>
    public bool RiderAppliesTo(ICard? spell) => Rider is not null && Rider.AppliesTo(spell);

    /// <summary>CR 106.3, 107.4h, 205.4g — whether mana <paramref name="producer"/>
    /// makes is snow mana: it is a snow permanent, or a snow card (a spell that
    /// adds mana), or an ability of one. Read as the mana is produced, before a
    /// cost can move the source (CR 400.7).</summary>
    public static bool IsSnowSource(object? producer) => producer switch
    {
        Permanent { Zone: Zones.ZoneType.Battlefield } permanent => permanent.HasEffectiveSupertype(CardSupertype.Snow),
        Card card => card.HasSupertype(CardSupertype.Snow),
        Abilities.IManaAbility ability => IsSnowSource(ability.Source),
        _ => false,
    };

    /// <summary>CR 106.1b, 106.3 — the units an amount of produced mana is:
    /// one per coloured or colorless mana, each with the same source,
    /// restriction, rider, duration and snow. A producer that writes its mana as a
    /// number (<c>{2}</c>) makes colorless mana: mana has no "generic" type.</summary>
    public static IReadOnlyList<ManaUnit> Of(
        ManaCost produced, ObjectRef source, ManaDuration lasts,
        SpendRestriction? restriction = null, ManaRider? rider = null, bool snow = false)
    {
        ArgumentNullException.ThrowIfNull(produced);
        var units = new List<ManaUnit>(produced.White + produced.Blue + produced.Black + produced.Red + produced.Green + produced.Generic);
        Add(ManaColor.White, produced.White);
        Add(ManaColor.Blue, produced.Blue);
        Add(ManaColor.Black, produced.Black);
        Add(ManaColor.Red, produced.Red);
        Add(ManaColor.Green, produced.Green);
        Add(ManaColor.Colorless, produced.Generic); // Generic includes the {C} symbols
        return units;

        void Add(ManaColor color, int count)
        {
            if (count <= 0) return;
            var unit = new ManaUnit(color, source, restriction, rider, lasts) { Snow = snow };
            for (var i = 0; i < count; i++) units.Add(unit);
        }
    }

    /// <summary>The source of mana made by <paramref name="producer"/>: the
    /// card itself, or the card a mana ability belongs to. <c>default</c> when
    /// it is no card (a player's own effect in a starting position).</summary>
    public static ObjectRef SourceOf(object? producer) => producer switch
    {
        Card card => card.Ref,
        Abilities.IManaAbility ability => SourceOf(ability.Source),
        _ => default,
    };
}
