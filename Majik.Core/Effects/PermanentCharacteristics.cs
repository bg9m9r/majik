namespace Majik.Core.Effects;

/// <summary>
/// CR 613 working-set common to every permanent. Seeded from printed
/// values, then mutated layer-by-layer. <see cref="CreatureCharacteristics"/>
/// extends this with P/T for creatures.
/// </summary>
public class PermanentCharacteristics
{
    public HashSet<Majik.Core.Cards.Types.CardType> Types { get; } = new();
    public HashSet<Majik.Core.Cards.Types.CardSubtype> Subtypes { get; } = new();

    /// <summary>
    /// CR 707.2 / CR 613.2 (Layer 1) — the permanent's effective NAME after the
    /// copy-effect (Layer 1) pass. Seeded by
    /// <see cref="ContinuousEffectsService.Compute(Majik.Core.Cards.Permanent)"/>
    /// from the printed <see cref="Majik.Core.Cards.ICard.Name"/>, then
    /// OVERWRITTEN by an active <see cref="CopyEffects"/> (CR
    /// 707.2 — name is a copiable value). The runtime
    /// <see cref="Majik.Core.Cards.Card.Name"/> stays immutable; this slot is
    /// the layer-system surface read back via
    /// <see cref="Majik.Core.Cards.Permanent.GetEffectiveName"/> so "another
    /// permanent named X" / same-name matching counts a clone of X. Mirrors the
    /// <see cref="Colors"/> / <see cref="Supertypes"/> seed-then-mutate shape.
    /// </summary>
    internal Cards.ObjectNames Names { get; set; }
    public string Name { get => Names.Display; set => Names = new(value); }

    /// <summary>
    /// CR 707.2 / CR 613.2 (Layer 1) — the permanent's effective MANA COST
    /// string after the copy-effect (Layer 1) pass. Seeded from the printed
    /// <see cref="Majik.Core.Cards.ICard.ManaCost"/>, then overwritten by an
    /// active <see cref="CopyEffects"/> (CR 707.2 — mana cost is a
    /// copiable value, and mana value is derived from it per CR 202.3). Read
    /// back via <see cref="Majik.Core.Cards.Permanent.GetEffectiveManaCost"/>.
    /// </summary>
    public string ManaCost { get; set; } = string.Empty;

    /// <summary>
    /// CR 205.4 / CR 613.1d — the permanent's effective supertype set after
    /// the Layer-4 (type-changing) pass. Seeded by
    /// <see cref="ContinuousEffectsService.Compute(Majik.Core.Cards.Permanent)"/>
    /// from the printed supertypes, then mutated by any active
    /// <see cref="TypeEffects.GrantSupertype"/> (the supertype analogue of the
    /// Layer-5 colour slot — "is legendary", "becomes basic", etc.). Mirrors
    /// the <see cref="Colors"/> slot's seed-then-mutate shape.
    /// </summary>
    public HashSet<Majik.Core.Cards.Types.CardSupertype> Supertypes { get; } = new();

    /// <summary>The keyword abilities, each with where it came from
    /// (<see cref="KeywordSet.Added"/>) once an effect has added it.</summary>
    public KeywordSet Keywords { get; } = new();

    /// <summary>
    /// The numbers of the numbered keyword abilities ("toxic 2"), one entry per
    /// instance, because instances add up (CR 702.164b). They are abilities as
    /// <see cref="Keywords"/> is: what removes or replaces every keyword uses
    /// <see cref="ClearKeywords"/>. Read through <see cref="ValuesOf"/>.
    /// </summary>
    public List<(string Keyword, int Value)> KeywordValues { get; } = new();

    /// <summary>CR 613.1a, 613.1f — no keyword ability, numbered or not.</summary>
    public void ClearKeywords()
    {
        Keywords.Clear();
        KeywordValues.Clear();
    }

    /// <summary>The number of each instance of <paramref name="keyword"/> the
    /// permanent has now; none once it has lost the keyword.</summary>
    public IEnumerable<int> ValuesOf(string keyword) => Keywords.Contains(keyword)
        ? KeywordValues.Where(v => string.Equals(v.Keyword, keyword, StringComparison.OrdinalIgnoreCase)).Select(v => v.Value)
        : [];

    /// <summary>
    /// CR 105 / CR 613.1e — the permanent's effective colour set after the
    /// Layer-5 colour-changing pass. Seeded by
    /// <see cref="ContinuousEffectsService.Compute(Majik.Core.Cards.Permanent)"/>
    /// from the printed/static colour (mana-cost pips + colour indicator +
    /// token override + Devoid), then mutated by any active Layer-5 SET /
    /// ADD colour effects. Only ever holds the five real colours — never
    /// <see cref="Majik.Core.ValueObjects.ManaColor.Generic"/> or
    /// <see cref="Majik.Core.ValueObjects.ManaColor.Colorless"/>; an empty
    /// set is colourless.
    /// </summary>
    public HashSet<Majik.Core.ValueObjects.ManaColor> Colors { get; } = new();
}
