using System.Collections.Immutable;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Layers;

/// <summary>
/// CR 613.1, 613.4 — the order the parts of continuous effects apply in. The
/// engine's own; a part's place in it is fixed by the part's type and no API
/// takes one.
/// </summary>
internal enum Sublayer
{
    /// <summary>613.2a (layer 1a). Face-down status (613.2b) is in an object's
    /// starting values (<see cref="BoardObject.Printed"/>).</summary>
    Copy,
    /// <summary>613.1b (layer 2).</summary>
    Control,
    /// <summary>613.1c (layer 3).</summary>
    Text,
    /// <summary>613.1d (layer 4).</summary>
    Type,
    /// <summary>613.1e (layer 5).</summary>
    Color,
    /// <summary>613.1f (layer 6).</summary>
    Abilities,
    /// <summary>613.4a (layer 7a).</summary>
    PtCda,
    /// <summary>613.4b (layer 7b).</summary>
    PtSet,
    /// <summary>613.4c (layer 7c).</summary>
    PtModify,
    /// <summary>613.4d (layer 7d).</summary>
    PtSwitch,
    /// <summary>Not a layer: an effect on the rules (CR 613.11), which the
    /// engine never applies to an object's characteristics.</summary>
    Rules,
}

/// <summary>What a part is applied with.</summary>
/// <param name="Scope">The view under construction, the effect's source and "you".</param>
/// <param name="Affected">The object being changed.</param>
/// <param name="EffectTimestamp">The effect's stamp (CR 613.7), which an ability it grants takes (CR 613.7a).</param>
internal readonly record struct PartContext(EffectScope Scope, BoardObject Affected, Timestamp EffectTimestamp);

/// <summary>
/// CR 613.6 — the part of a continuous effect that applies in one layer or
/// sublayer. A closed set, one type per sublayer: the type is the sublayer.
/// </summary>
public abstract record LayerPart
{
    private protected LayerPart() { }

    internal abstract Sublayer Sublayer { get; }

    /// <summary>The affected object's characteristics with this part applied.</summary>
    internal abstract ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context);

    /// <summary>The characteristics the part's layer lets it change (CR 613.1, 613.4):
    /// <see cref="Apply"/> leaves every other one as it was. The engine uses it to know that a
    /// part of the same sublayer which reads none of them does not depend on this one
    /// (CR 613.8a) without trying.</summary>
    internal abstract CharacteristicSet Changes { get; }

    /// <summary>The characteristics <see cref="Apply"/> reads from the rows of the view
    /// (<see cref="PartContext.Scope"/>), the row it changes aside: what a formula counts.
    /// None for a part that is the same whatever the board. A kind that does not say reads
    /// everything (CR 613.8a): saying too little would hide a dependency, saying too much
    /// only costs a trial.</summary>
    internal virtual CharacteristicSet Reads => CharacteristicSet.All;

    /// <summary>Layer 1a (CR 613.2a) — the object becomes a copy.</summary>
    public sealed record Copy(CopySpec Spec) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Copy;

        internal override CharacteristicSet Changes => CharacteristicSet.All & ~CharacteristicSet.Controller;

        /// <summary>The copiable values are the spec's.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context)
        {
            // CR 613.2b: face-down status applies after copy effects, so a
            // face-down object keeps its face-down values until turned face up.
            if (context.Affected.FaceDown) return row;
            var stamp = context.EffectTimestamp;
            var values = Spec.Values;
            return values with
            {
                // Control is not a copiable value (CR 707.2).
                Controller = row.Controller,
                Abilities = values.Abilities.Select(a => AbilityInstance.Copied(a.Def, stamp)).ToImmutableArray(),
            };
        }
    }

    /// <summary>Layer 2 (CR 613.1b) — the object's controller changes.</summary>
    public sealed record Control(PlayerSelector NewController) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Control;

        internal override CharacteristicSet Changes => CharacteristicSet.Controller;

        /// <summary>"You" or a fixed player: no row of the view.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            row with { Controller = NewController.Resolve(context.Scope) };
    }

    /// <summary>Layer 3 (CR 613.1c, 612) — the object's text changes.</summary>
    public sealed record Text(TextChange Change) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Text;

        internal override CharacteristicSet Changes => Change.Changes;

        internal override CharacteristicSet Reads => Change.Reads;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Change.Apply(row, context);
    }

    /// <summary>Layer 4 (CR 613.1d) — card types, subtypes and supertypes change.</summary>
    public sealed record Type(TypeChange Change) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Type;

        internal override CharacteristicSet Changes => Change.Changes;

        /// <summary>Reads only the row it changes.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Change.Apply(row);
    }

    /// <summary>Layer 5 (CR 613.1e) — colours change.</summary>
    public sealed record Color(ColorChange Change) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Color;

        internal override CharacteristicSet Changes => CharacteristicSet.Colors;

        /// <summary>Reads only the row it changes.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Change.Apply(row);
    }

    /// <summary>Layer 6 (CR 613.1f) — abilities are added or removed.</summary>
    public sealed record Abilities(AbilityChange Change) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Abilities;

        internal override CharacteristicSet Changes => CharacteristicSet.Abilities;

        /// <summary>Reads only the row it changes.</summary>
        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Change.Apply(row, context);
    }

    /// <summary>Layer 7a (CR 613.4a) — a characteristic-defining ability sets
    /// power, toughness or both.</summary>
    public sealed record PtCda(PtFormula Formula) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.PtCda;

        internal override CharacteristicSet Changes => CharacteristicSet.Power | CharacteristicSet.Toughness;

        internal override CharacteristicSet Reads => Formula.Reads;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Formula.Set(row, context);
    }

    /// <summary>Layer 7b (CR 613.4b) — power, toughness or both are set to a value.</summary>
    public sealed record PtSet(PtFormula Formula) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.PtSet;

        internal override CharacteristicSet Changes => CharacteristicSet.Power | CharacteristicSet.Toughness;

        internal override CharacteristicSet Reads => Formula.Reads;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Formula.Set(row, context);
    }

    /// <summary>Layer 7c (CR 613.4c) — power, toughness or both are modified.
    /// Counters apply here too; the engine supplies them.</summary>
    public sealed record PtModify(PtFormula Delta) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.PtModify;

        internal override CharacteristicSet Changes => CharacteristicSet.Power | CharacteristicSet.Toughness;

        internal override CharacteristicSet Reads => Delta.Reads;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Delta.Add(row, context);
    }

    /// <summary>Layer 7d (CR 613.4d) — power and toughness are switched.</summary>
    public sealed record PtSwitch : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.PtSwitch;

        internal override CharacteristicSet Changes => CharacteristicSet.Power | CharacteristicSet.Toughness;

        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            row with { Power = row.Toughness ?? 0, Toughness = row.Power ?? 0 };
    }

    /// <summary>CR 613.11 — an effect on the rules of the game, not on an
    /// object's characteristics: no layer applies it, and the code that asks the
    /// rules question reads it.</summary>
    public sealed record Rule(RuleChange Change) : LayerPart
    {
        internal override Sublayer Sublayer => Sublayer.Rules;

        internal override CharacteristicSet Changes => CharacteristicSet.None;

        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) => row;
    }

    /// <summary>
    /// A legacy <c>ContinuousEffect</c> class not yet ported to data, at the
    /// sublayer of the layer it declares: its <c>Apply</c> may rewrite any
    /// characteristic, as it does in the legacy pipeline. Made only by the
    /// legacy adapter (<see cref="Legacy.LegacyBoard"/>); each port (structural
    /// steps 6.6 to 6.9) removes one, and step 6.15 removes the type.
    /// </summary>
    public sealed record Opaque : LayerPart
    {
        private readonly Sublayer _sublayer;
        private readonly Func<ObjectCharacteristics, BoardObject, ObjectCharacteristics> _rewrite;

        internal Opaque(Sublayer sublayer, string effectClass, Func<ObjectCharacteristics, BoardObject, ObjectCharacteristics> rewrite)
        {
            _sublayer = sublayer;
            EffectClass = effectClass;
            _rewrite = rewrite;
        }

        /// <summary>The legacy effect class this part stands for.</summary>
        public string EffectClass { get; }

        internal override Sublayer Sublayer => _sublayer;

        /// <summary>A legacy class may rewrite anything. It reads the live game, not the view.</summary>
        internal override CharacteristicSet Changes => CharacteristicSet.All;

        internal override CharacteristicSet Reads => CharacteristicSet.None;

        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            _rewrite(row, context.Affected);
    }
}

/// <summary>
/// CR 707.2 — what a copy effect makes the object: the copiable values of the
/// object it copied, taken when the effect was created (later changes to the
/// original do not change the copy), with the effect's own exceptions already
/// in them (CR 707.9b).
/// </summary>
/// <param name="Values">The copiable values. Their controller is not read.</param>
public sealed record CopySpec(ObjectCharacteristics Values)
{
    public string? Enchant { get; init; }
    /// <summary>The immutable supplying face selection at copy time (CR 707.2, 707.8).</summary>
    internal Definitions.SelectedFaces? Faces { get; init; }
    /// <summary>Rule 712.4: the starting loyalty of a visible planeswalker back face.</summary>
    internal int? BackFaceLoyalty { get; init; }

    /// <summary>CR 310.4b, 707.2. A copy carries the printed number, independently of counters.</summary>
    internal int? PrintedDefense { get; init; }

    /// <summary>The numbers of copied keywords ("toxic 2"), which only the legacy working set holds.</summary>
    internal ImmutableArray<(string Keyword, int Value)> KeywordValues { get; init; } =
        ImmutableArray<(string, int)>.Empty;

    /// <summary>The keywords the copy effect's own exceptions add (CR 707.9a), which are in
    /// <see cref="Values"/> too because the result is copiable in turn (CR 707.9b). The legacy
    /// working set says they are added, not copied; a keyword the copied object has is not one.</summary>
    internal ImmutableArray<string> ExceptionKeywords { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>The copied characteristic-defining power and toughness ability as the legacy
    /// working set holds it; <see cref="Values"/> has it as a static ability.</summary>
    internal Cards.CharacteristicPowerToughness? DefinedPowerToughness { get; init; }

    /// <summary>The copied "gets +N/+N" ability, held the same two ways.</summary>
    internal Cards.PowerToughnessModifier? PowerToughnessModifier { get; init; }

    /// <summary>The copiable values <paramref name="original"/> with <paramref name="except"/> applied
    /// (CR 707.9b). Pass the original's copiable values, not its characteristics after the other
    /// layers: a copy does not copy what other effects did to the original (CR 707.2).</summary>
    public static CopySpec Of(ObjectCharacteristics original, Func<ObjectCharacteristics, ObjectCharacteristics>? except = null) =>
        new(except is null ? original : except(original));
}

/// <summary>Layer 2 — who gets control.</summary>
public abstract record PlayerSelector
{
    private protected PlayerSelector() { }

    internal abstract PlayerRef Resolve(EffectScope scope);

    /// <summary>"You": the effect's controller (Control Magic: the Aura's controller).</summary>
    public static PlayerSelector You { get; } = new YouSelector();

    /// <summary>A player named when the effect was created.</summary>
    public static PlayerSelector Player(PlayerRef player) => new FixedPlayer(player);

    private sealed record YouSelector : PlayerSelector
    {
        internal override PlayerRef Resolve(EffectScope scope) => scope.You;
    }

    private sealed record FixedPlayer(PlayerRef Who) : PlayerSelector
    {
        internal override PlayerRef Resolve(EffectScope scope) => Who;
    }
}

/// <summary>
/// Layer 3 (CR 612) — a change to an object's text. No effect of the engine
/// changes text yet, so the one kind is the escape hatch; the first card that
/// needs it adds its data kind here.
/// </summary>
public abstract record TextChange
{
    private protected TextChange() { }

    internal abstract ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context);

    /// <summary>What the change can alter (<see cref="LayerPart.Changes"/>).</summary>
    internal abstract CharacteristicSet Changes { get; }

    /// <summary>What the change reads from the rest of the view (<see cref="LayerPart.Reads"/>).</summary>
    internal abstract CharacteristicSet Reads { get; }

    /// <summary>The escape hatch: a static function of the characteristics. Counted; it only falls.</summary>
    public static TextChange Custom(Func<ObjectCharacteristics, EffectScope, ObjectCharacteristics> rewrite) =>
        new CustomText(StaticFunction.Require(rewrite, nameof(rewrite)));

    private sealed record CustomText(Func<ObjectCharacteristics, EffectScope, ObjectCharacteristics> Rewrite) : TextChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            Rewrite(row, context.Scope);

        /// <summary>A function may read and change anything.</summary>
        internal override CharacteristicSet Changes => CharacteristicSet.All;

        internal override CharacteristicSet Reads => CharacteristicSet.All;
    }
}

/// <summary>Layer 4 (CR 613.1d, 205) — a change to the type line.</summary>
public abstract record TypeChange
{
    private protected TypeChange() { }

    internal abstract ObjectCharacteristics Apply(ObjectCharacteristics row);

    /// <summary>What the change can alter (<see cref="LayerPart.Changes"/>).</summary>
    internal abstract CharacteristicSet Changes { get; }

    /// <summary>The parts of the type line a change names: "is also an Elf" changes no card type.</summary>
    private static CharacteristicSet Named(
        ImmutableArray<CardType> types, ImmutableArray<CardSubtype> subtypes, ImmutableArray<CardSupertype> supertypes) =>
        (types.IsEmpty ? CharacteristicSet.None : CharacteristicSet.Types)
        | (subtypes.IsEmpty ? CharacteristicSet.None : CharacteristicSet.Subtypes)
        | (supertypes.IsEmpty ? CharacteristicSet.None : CharacteristicSet.Supertypes);

    /// <summary>"… in addition to its other types" (CR 205.1b): the object gains
    /// these and keeps what it has.</summary>
    public static TypeChange Add(
        IEnumerable<CardType>? types = null,
        IEnumerable<CardSubtype>? subtypes = null,
        IEnumerable<CardSupertype>? supertypes = null) =>
        new AddTypes(Array(types), Array(subtypes), Array(supertypes));

    /// <summary>The object loses these.</summary>
    public static TypeChange Remove(
        IEnumerable<CardType>? types = null,
        IEnumerable<CardSubtype>? subtypes = null,
        IEnumerable<CardSupertype>? supertypes = null) =>
        new RemoveTypes(Array(types), Array(subtypes), Array(supertypes));

    /// <summary>
    /// CR 305.7 — the land's subtypes are set to these basic land types
    /// ("nonbasic lands are Mountains"). It loses its old land types and every
    /// ability generated from its rules text or copied onto it, keeps its card
    /// types, supertypes and other subtypes, and keeps abilities other effects
    /// gave it. The mana ability of each new type is the engine's (CR 305.6).
    /// </summary>
    public static TypeChange SetLandTypes(params CardSubtype[] landTypes) =>
        new SetLandSubtypes(landTypes.ToImmutableArray());

    private static ImmutableArray<T> Array<T>(IEnumerable<T>? items) =>
        items is null ? ImmutableArray<T>.Empty : items.ToImmutableArray();

    internal sealed record AddTypes(
        ImmutableArray<CardType> Types, ImmutableArray<CardSubtype> Subtypes, ImmutableArray<CardSupertype> Supertypes) : TypeChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row) => row with
        {
            Types = row.Types.Union(Types),
            Subtypes = row.Subtypes.Union(Subtypes),
            Supertypes = row.Supertypes.Union(Supertypes),
        };

        internal override CharacteristicSet Changes => Named(Types, Subtypes, Supertypes);
    }

    internal sealed record RemoveTypes(
        ImmutableArray<CardType> Types, ImmutableArray<CardSubtype> Subtypes, ImmutableArray<CardSupertype> Supertypes) : TypeChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row) => row with
        {
            Types = row.Types.Except(Types),
            Subtypes = row.Subtypes.Except(Subtypes),
            Supertypes = row.Supertypes.Except(Supertypes),
        };

        internal override CharacteristicSet Changes => Named(Types, Subtypes, Supertypes);
    }

    internal sealed record SetLandSubtypes(ImmutableArray<CardSubtype> LandTypes) : TypeChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row) => row with
        {
            Subtypes = row.Subtypes.Except(LandSubtypes.All).Union(LandTypes),
            Abilities = row.Abilities.RemoveAll(static a => !a.IsGranted),
        };

        /// <summary>CR 305.7: the old land types go, and the abilities with them.</summary>
        internal override CharacteristicSet Changes => CharacteristicSet.Subtypes | CharacteristicSet.Abilities;
    }

}

/// <summary>Layer 5 (CR 613.1e, 105.3) — a change to an object's colours.</summary>
public abstract record ColorChange
{
    private protected ColorChange() { }

    internal abstract ObjectCharacteristics Apply(ObjectCharacteristics row);

    /// <summary>"Becomes [these colours]": its colours are exactly these; none makes it colourless.</summary>
    public static ColorChange Set(params ManaColor[] colors) => new SetColors(colors.ToImmutableHashSet());

    /// <summary>"Is [these colours] in addition to its other colours".</summary>
    public static ColorChange Add(params ManaColor[] colors) => new AddColors(colors.ToImmutableHashSet());

    internal sealed record SetColors(ImmutableHashSet<ManaColor> Colors) : ColorChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row) => row with { Colors = Colors };
    }

    internal sealed record AddColors(ImmutableHashSet<ManaColor> Colors) : ColorChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row) => row with { Colors = row.Colors.Union(Colors) };
    }
}

/// <summary>Layer 6 (CR 613.1f) — abilities added or removed.</summary>
public abstract record AbilityChange
{
    private protected AbilityChange() { }

    internal abstract ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context);

    /// <summary>The object has these abilities. Each is an ability like a
    /// printed one (CR 113.6): a static ability among them generates its effect
    /// in the same pass, stamped with this effect's stamp (CR 613.7a).</summary>
    public static AbilityChange Add(params AbilityDef[] abilities) => new AddAbilities(abilities.ToImmutableArray());

    /// <summary>The object has these keyword abilities.</summary>
    public static AbilityChange AddKeywords(params string[] keywords) =>
        new AddAbilities(keywords.Select(k => (AbilityDef)new AbilityDef.Keyword(k)).ToImmutableArray());

    /// <summary>"Loses all abilities": every ability it has when this applies. An
    /// ability a later effect gives it stays (CR 613.7), and an effect of one of
    /// its abilities that already started to apply goes on (CR 613.6).</summary>
    public static AbilityChange RemoveAll { get; } = new RemoveAllAbilities();

    /// <summary>"Loses [keyword]".</summary>
    public static AbilityChange RemoveKeyword(string keyword) => new RemoveKeywordAbility(keyword);

    internal sealed record AddAbilities(ImmutableArray<AbilityDef> Added) : AbilityChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context)
        {
            var stamp = context.EffectTimestamp;
            return row with { Abilities = row.Abilities.AddRange(Added.Select(a => AbilityInstance.Granted(a, stamp))) };
        }
    }

    internal sealed record RemoveAllAbilities : AbilityChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context) =>
            row.Abilities.IsEmpty ? row : row with { Abilities = ImmutableArray<AbilityInstance>.Empty };
    }

    internal sealed record RemoveKeywordAbility(string Keyword) : AbilityChange
    {
        internal override ObjectCharacteristics Apply(ObjectCharacteristics row, in PartContext context)
        {
            var keyword = Keyword;
            var kept = row.Abilities.RemoveAll(a =>
                a.Def is AbilityDef.Keyword k && BandingKeywords.RemovalMatches(keyword, k.Name));
            return kept.Length == row.Abilities.Length ? row : row with { Abilities = kept };
        }
    }
}

internal static class BandingKeywords
{
    internal const string Ordinary = "Banding";
    private const string Qualified = "Bands with other";
    internal const string QualifiedPrefix = Qualified + " ";

    internal static bool IsQualified(string keyword) =>
        keyword.StartsWith(QualifiedPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>CR 702.22b � losing banding also takes away every "bands with other" ability.</summary>
    internal static bool RemovalMatches(string removed, string ability) =>
        string.Equals(removed, ability, StringComparison.OrdinalIgnoreCase)
        || (string.Equals(removed, Ordinary, StringComparison.OrdinalIgnoreCase)
            || string.Equals(removed, Qualified, StringComparison.OrdinalIgnoreCase)) && IsQualified(ability);
}

/// <summary>What an effect of CR 613.11 changes about the rules. Which objects it
/// reaches, and the functions it asks, are the live effect's
/// (<see cref="LayerPart.Rule"/>).</summary>
public abstract record RuleChange
{
    private protected RuleChange() { }

    /// <summary>CR 508.1c.</summary>
    internal sealed record CantAttack : RuleChange;

    internal sealed record CantBeEnchanted(bool KeepsExisting) : RuleChange;

    /// <summary>CR 509.1b.</summary>
    internal sealed record CantBlock : RuleChange;

    /// <summary>CR 509.1b.</summary>
    internal sealed record CantBeBlocked : RuleChange;

    /// <summary>CR 509.1b — "can't be blocked except by ...".</summary>
    internal sealed record BlockableOnlyBy : RuleChange;

    /// <summary>CR 602.5, 605.1a — activated abilities can't be activated.</summary>
    internal sealed record CantActivate(bool ExcludesManaAbilities) : RuleChange;

    /// <summary>CR 702.171b — the permanent is saddled.</summary>
    internal sealed record Saddled : RuleChange;

    /// <summary>CR 701.19 — a player pays to search a library.</summary>
    internal sealed record SearchNeedsPayment : RuleChange;

    /// <summary>The duration of something another registry holds (a player's
    /// hexproof, a casting restriction), which is removed as it ends.</summary>
    internal sealed record Lasting : RuleChange;
}

/// <summary>
/// The escape hatches take a function with no captured state (a
/// <c>static</c> lambda or a static method): the definition stays data that a
/// copy of the game can share.
/// </summary>
internal static class StaticFunction
{
    public static T Require<T>(T function, string parameter) where T : Delegate
    {
        ArgumentNullException.ThrowIfNull(function, parameter);
        // A static lambda compiles to a method on a compiler-made singleton with
        // no fields; anything that captures has a target with fields.
        var target = function.Target;
        if (target is not null
            && target.GetType().GetFields(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic).Length > 0)
            throw new ArgumentException(
                "The function captures state. Write a static lambda that reads only its arguments.", parameter);
        return function;
    }
}
