using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Layers;

/// <summary>
/// The members of <see cref="ObjectCharacteristics"/>, as a set. A selector,
/// a filter and a formula say which of them they read from the rows of the
/// view (<see cref="Targeting.Selector.Reads"/>), and a layer part says which
/// its layer lets it change (<see cref="LayerPart.Changes"/>; CR 613.1,
/// 613.4). <see cref="LayerEngine"/> tries one part before another
/// (CR 613.8a) only where the two meet: a part that changes power and
/// toughness cannot change which permanents are "creatures you control".
/// <para>This is not a declared dependency: nothing here names another
/// effect. What is read and what is changed are facts about one selector or
/// one layer; whether an effect depends on another is still found by trying.</para>
/// </summary>
[Flags]
internal enum CharacteristicSet
{
    None = 0,
    Name = 1 << 0,
    ManaCost = 1 << 1,
    Colors = 1 << 2,
    Types = 1 << 3,
    Subtypes = 1 << 4,
    Supertypes = 1 << 5,
    Abilities = 1 << 6,
    Power = 1 << 7,
    Toughness = 1 << 8,
    Controller = 1 << 9,
    All = Name | ManaCost | Colors | Types | Subtypes | Supertypes | Abilities | Power | Toughness | Controller,
}

/// <summary>
/// CR 109.3, 613 — the characteristics of one object, and its controller: what
/// a <see cref="BoardObject"/> starts from (its copiable values, CR 707.2) and
/// what a <see cref="CharacteristicsView"/> answers after every layer.
/// Immutable; a layer part gives back a changed copy.
/// <para>Loyalty and defense are not carried yet: no continuous effect of the
/// engine changes them.</para>
/// </summary>
public sealed record ObjectCharacteristics
{
    /// <summary>The characteristics of an object with none: no name, no types,
    /// colourless, no abilities, no power or toughness.</summary>
    public static ObjectCharacteristics Blank { get; } = new();

    internal ObjectNames Names { get; init; }
    public string Name { get => Names.Display; init => Names = new(value); }

    /// <summary>The mana cost as printed ("{1}{G}"); mana value is derived from
    /// it (CR 202.3).</summary>
    public string ManaCost { get; init; } = string.Empty;

    /// <summary>Only the five colours; empty is colourless (CR 105.2).</summary>
    public ImmutableHashSet<ManaColor> Colors { get; init; } = ImmutableHashSet<ManaColor>.Empty;

    public ImmutableHashSet<CardType> Types { get; init; } = ImmutableHashSet<CardType>.Empty;

    public ImmutableHashSet<CardSubtype> Subtypes { get; init; } = ImmutableHashSet<CardSubtype>.Empty;

    public ImmutableHashSet<CardSupertype> Supertypes { get; init; } = ImmutableHashSet<CardSupertype>.Empty;

    /// <summary>The object's abilities, in the order it got them. Layer 6
    /// (CR 613.1f) adds to and removes from this list; the static abilities in
    /// it are where <see cref="LayerEngine"/> finds the effects to apply.</summary>
    public ImmutableArray<AbilityInstance> Abilities { get; init; } = ImmutableArray<AbilityInstance>.Empty;

    /// <summary>Null for an object with no power (CR 208.3): a permanent that is
    /// not a creature, or a card with none printed.</summary>
    public int? Power { get; init; }

    /// <summary>Toughness companion to <see cref="Power"/>.</summary>
    public int? Toughness { get; init; }

    /// <summary>CR 108.4 — the object's controller: of a permanent or a spell,
    /// the player who controls it (layer 2 may change it, CR 613.1b); of a card
    /// anywhere else, its owner (CR 108.4a).</summary>
    public PlayerRef Controller { get; init; }

    public bool Is(CardType type) => Types.Contains(type);

    /// <summary>The keyword abilities the object has, by name.</summary>
    public IEnumerable<string> Keywords
    {
        get
        {
            foreach (var ability in Abilities)
                if (ability.Def is AbilityDef.Keyword keyword) yield return keyword.Name;
        }
    }

    internal bool HasEntryAbility(int registration)
    {
        foreach (var ability in Abilities)
            if (ability.Def is AbilityDef.EntryReplacement own && own.Registration == registration) return true;
        return false;
    }

    public bool HasKeyword(string name)
    {
        foreach (var ability in Abilities)
            if (ability.Def is AbilityDef.Keyword keyword
                && string.Equals(keyword.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// Whether these are the same characteristics as <paramref name="other"/>,
    /// member by member: sets by their elements, abilities by what they are,
    /// when they were gained and how. (The record's own equality compares the
    /// collections by reference, so two results of the same change differ.)
    /// <see cref="LayerEngine"/> asks it when it tries a part (CR 613.8a).
    /// </summary>
    internal bool SameAs(ObjectCharacteristics other)
    {
        if (ReferenceEquals(this, other)) return true;
        return Power == other.Power && Toughness == other.Toughness && Controller == other.Controller
            && Names.SameAs(other.Names)
            && string.Equals(ManaCost, other.ManaCost, StringComparison.Ordinal)
            && SameSet(Types, other.Types) && SameSet(Subtypes, other.Subtypes)
            && SameSet(Supertypes, other.Supertypes) && SameSet(Colors, other.Colors)
            && SameAbilities(Abilities, other.Abilities);

        static bool SameSet<T>(ImmutableHashSet<T> a, ImmutableHashSet<T> b) =>
            ReferenceEquals(a, b) || (a.Count == b.Count && a.SetEquals(b));

        static bool SameAbilities(ImmutableArray<AbilityInstance> a, ImmutableArray<AbilityInstance> b)
        {
            if (a == b) return true;
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (ReferenceEquals(a[i], b[i])) continue;
                if (a[i].IsGranted != b[i].IsGranted || a[i].Since != b[i].Since || !a[i].Def.Equals(b[i].Def)) return false;
            }
            return true;
        }
    }

    /// <summary>These characteristics with <paramref name="abilities"/> added as
    /// the object's own (printed) abilities.</summary>
    public ObjectCharacteristics WithAbilities(params AbilityDef[] abilities) =>
        this with { Abilities = Abilities.AddRange(abilities.Select(AbilityInstance.Printed)) };
}

/// <summary>
/// One ability an object has. An object: two of the same ability on one
/// permanent are two instances, and the engine tells an ability's effect from
/// another's by the instance (CR 613.6).
/// </summary>
public sealed class AbilityInstance
{
    private AbilityInstance(AbilityDef def, Timestamp since, bool granted)
    {
        Def = def ?? throw new ArgumentNullException(nameof(def));
        Since = since;
        IsGranted = granted;
    }

    public AbilityDef Def { get; }

    /// <summary>CR 613.7a — the stamp of the effect that gave the object the
    /// ability; the default for an ability the object has had since it became
    /// that object, whose effects take the object's stamp.</summary>
    public Timestamp Since { get; }

    /// <summary>True for an ability another effect gave the object (layer 6);
    /// false for one of its copiable values (printed, or copied in layer 1).
    /// CR 305.7 removes only the second kind.</summary>
    public bool IsGranted { get; }

    /// <summary>An ability the object has as one of its copiable values.</summary>
    public static AbilityInstance Printed(AbilityDef def) => new(def, default, granted: false);

    /// <summary>An ability the object has as one of its copiable values since <paramref name="since"/>
    /// (a copy effect's stamp, CR 613.7a).</summary>
    internal static AbilityInstance Copied(AbilityDef def, Timestamp since) => new(def, since, granted: false);

    /// <summary>An ability an effect stamped <paramref name="since"/> gave the object.</summary>
    internal static AbilityInstance Granted(AbilityDef def, Timestamp since) => new(def, since, granted: true);

    public override string ToString() => Def.ToString() ?? nameof(AbilityInstance);
}

/// <summary>
/// An ability, as data. The layer engine reads two kinds: a keyword, and a
/// static ability that generates a continuous effect. Every other ability is
/// carried so that copying, granting and removing treat it like any other
/// (CR 707.2, 613.1f); making triggers and activation read the view's list is
/// structural step 9.1.
/// </summary>
public abstract record AbilityDef
{
    private protected AbilityDef() { }

    /// <summary>A keyword ability, by name ("Flying").</summary>
    public sealed record Keyword(string Name) : AbilityDef
    {
        /// <summary>The number the keyword is printed with ("ward {1}"), if any.</summary>
        public int? Value { get; init; }
    }

    /// <summary>An activated ability, a mana ability included (CR 602, 605),
    /// named by its text. The layer engine carries it and does not interpret it.</summary>
    public sealed record Activated(string Text) : AbilityDef;

    /// <summary>A triggered ability (CR 603), named by its text; carried like
    /// <see cref="Activated"/>.</summary>
    public sealed record Triggered(string Text) : AbilityDef;

    /// <summary>CR 305.6 — the intrinsic mana ability of a basic land type. The
    /// engine gives it to every land with that type after layer 4.</summary>
    public sealed record BasicLandMana(CardSubtype LandType) : AbilityDef;

    /// <summary>CR 614.12. A registered entry ability in the prospective object's rules text.</summary>
    internal sealed record EntryReplacement(int Registration) : AbilityDef;

    /// <summary>Any other ability the layer engine does not interpret, named by
    /// its text.</summary>
    public sealed record Other(string Text) : AbilityDef;

    /// <summary>
    /// CR 604 — a static ability that generates a continuous effect. It
    /// functions on the battlefield (CR 113.6); a characteristic-defining one
    /// functions in every zone (CR 604.3) and applies first in its layer
    /// (CR 613.3).
    /// </summary>
    public sealed record Static : AbilityDef
    {
        /// <param name="characteristicDefining">CR 604.3 — the ability defines a
        /// characteristic of the object it is on, and of nothing else.</param>
        public Static(ContinuousEffectDef effect, bool characteristicDefining = false)
        {
            Effect = effect ?? throw new ArgumentNullException(nameof(effect));
            CharacteristicDefining = characteristicDefining;
            var definesPowerToughness = effect.Parts.Any(p => p is LayerPart.PtCda);
            if (definesPowerToughness && !characteristicDefining)
                throw new ArgumentException(
                    "A layer 7a part belongs to a characteristic-defining ability (CR 613.4a): pass characteristicDefining.",
                    nameof(effect));
            if (characteristicDefining && !ReferenceEquals(effect.Affects, Targeting.Selector.Source))
                throw new ArgumentException(
                    "A characteristic-defining ability affects only the object it is on (CR 604.3a): its selector is Selector.Source.",
                    nameof(effect));
        }

        public ContinuousEffectDef Effect { get; }

        public bool CharacteristicDefining { get; }

        /// <summary>CR 113.6b — the zones the ability functions in when it says
        /// so itself ("as long as this card isn't on the battlefield"); null for
        /// the rule: the battlefield, or every zone for a characteristic-defining
        /// ability.</summary>
        public ImmutableHashSet<Zones.ZoneType>? FunctionsIn { get; init; }

        /// <summary>Whether the ability functions while its object is in <paramref name="zone"/>.</summary>
        public bool FunctionsWhileIn(Zones.ZoneType zone) =>
            FunctionsIn?.Contains(zone) ?? (CharacteristicDefining || zone == Zones.ZoneType.Battlefield);
    }
}
