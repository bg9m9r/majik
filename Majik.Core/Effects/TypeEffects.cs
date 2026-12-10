using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1d — the engine's type-changing effects, each a
/// <see cref="ContinuousEffectDef"/> (structural step 6.7, #4589): a method
/// names the objects (a selector) and the change to the type line (data). What
/// is added is added "in addition to its other types" (CR 205.1b). The
/// <see cref="Layer"/> given to the carrier is where the legacy service applies
/// it until the reads switch (step 6.10, #4592).
/// </summary>
public static class TypeEffects
{
    // ---- effects a spell or ability creates, on one object (CR 611.2) ----

    /// <summary>"It's a(n) [card type] in addition to its other types".</summary>
    public static DefinedEffect AddType(
        Permanent target, CardType type, bool untilEndOfTurn = false,
        ObjectTracking tracking = ObjectTracking.ThisObject) =>
        OnItself(target, TypeChange.Add(types: [type]), untilEndOfTurn, tracking);

    /// <summary>"It's a(n) [subtype] in addition to its other types".</summary>
    public static DefinedEffect AddSubtype(
        Permanent target, CardSubtype subtype, bool untilEndOfTurn = false,
        ObjectTracking tracking = ObjectTracking.ThisObject) =>
        new(OnOne(untilEndOfTurn, new LayerPart.Type(TypeChange.Add(subtypes: [subtype]))), Layer.Type,
            Required(target), whileOnBattlefield: true, tracking: tracking);

    /// <summary>"Except it isn't [supertype]" (CR 707.9b).</summary>
    public static DefinedEffect RemoveSupertype(
        Permanent target, CardSupertype supertype, ObjectTracking tracking = ObjectTracking.ThisObject) =>
        OnItself(target, TypeChange.Remove(supertypes: [supertype]), untilEndOfTurn: false, tracking);

    /// <summary>"Loses all creature types until end of turn" (CR 205.1a).</summary>
    public static DefinedEffect LoseAllCreatureTypesUntilEndOfTurn(Permanent target) =>
        new(OnOne(untilEndOfTurn: true, new LayerPart.Type(TypeChange.Remove(subtypes: CreatureTypes.AllSubtypes))), Layer.Type,
            Required(target));

    /// <summary>"It's not a creature", with no duration: the object a returned
    /// card became stays so until it leaves (CR 611.2a, 400.7).</summary>
    public static DefinedEffect NotACreature(Permanent target) =>
        OnItself(target, TypeChange.Remove(types: [CardType.Creature]), untilEndOfTurn: false, ObjectTracking.ThisObject);

    /// <summary>
    /// "Becomes a [subtypes] [extra types] creature [with keywords]. It's still
    /// a land": the types in layer 4 and the keywords in layer 6 (CR 613.1d,
    /// 613.1f). Its power and toughness are another effect's (<see cref="PtEffects.AnimatedBasePt"/>).
    /// </summary>
    public static DefinedEffect Animation(
        Permanent target,
        IEnumerable<CardSubtype> subtypes,
        IReadOnlyList<string>? keywords = null,
        IEnumerable<CardType>? extraTypes = null,
        bool untilEndOfTurn = true)
    {
        ArgumentNullException.ThrowIfNull(subtypes);
        var change = TypeChange.Add(types: [CardType.Creature, .. extraTypes ?? []], subtypes: subtypes);
        LayerPart[] parts = keywords is { Count: > 0 }
            ? [new LayerPart.Type(change), new LayerPart.Abilities(AbilityChange.AddKeywords([.. keywords]))]
            : [new LayerPart.Type(change)];
        return new(OnOne(untilEndOfTurn, parts), Layer.Type, Required(target),
            fromItself: true, whileOnBattlefield: true);
    }

    /// <summary>
    /// Animates a land (earthbend, CR 701.59): it becomes a creature that's still
    /// a land (layer 4), with base power and toughness (7b) and optionally haste
    /// (6). Registers the effects on <paramref name="service"/>.
    /// </summary>
    public static void RegisterLandAnimation(
        ContinuousEffectsService service,
        Permanent target,
        CardSubtype? subtype,
        int basePower,
        int baseToughness,
        bool grantsHaste,
        bool expiresAtEndOfTurn = false)
    {
        ArgumentNullException.ThrowIfNull(service);
        service.Register(Animation(
            target, subtype is { } one ? [one] : [], untilEndOfTurn: expiresAtEndOfTurn));
        service.Register(PtEffects.AnimatedBasePt(target, basePower, baseToughness, expiresAtEndOfTurn));
        if (grantsHaste) service.Register(AbilityEffects.AnimatedKeyword(target, "Haste", expiresAtEndOfTurn));
    }

    // ---- static abilities of a permanent (CR 611.3) ----

    /// <summary>"[Permanents] are [subtype] in addition to their other types" (CR 305.7, 205.1b).</summary>
    public static DefinedStaticEffect AddSubtypeToPermanents(
        Permanent source, ObjectFilter filter, CardSubtype subtype) =>
        Static(source, Selector.Permanents(filter), TypeChange.Add(subtypes: [subtype]));

    /// <summary>"[Objects] are [supertype]" (CR 205.4b).</summary>
    public static DefinedStaticEffect GrantSupertype(Permanent source, Selector affects, CardSupertype supertype) =>
        Static(source, affects, TypeChange.Add(supertypes: [supertype]));

    /// <summary>The permanent itself is <paramref name="supertype"/> (the Ring-bearer).</summary>
    public static DefinedStaticEffect GrantSupertype(Permanent target, CardSupertype supertype) =>
        GrantSupertype(target, Selector.Source, supertype);

    /// <summary>"[Lands] are [basic land types]" (CR 305.7): the old land types go,
    /// and with them the abilities of the land's rules text.</summary>
    public static DefinedStaticEffect SetLandTypes(
        Permanent source, Selector affects, IEnumerable<CardSubtype> basicLandTypes)
    {
        ArgumentNullException.ThrowIfNull(basicLandTypes);
        var types = basicLandTypes.Order().ToArray();
        if (types.Length == 0 || !types.All(IsBasicLandType))
            throw new ArgumentException("CR 305.7: a land's types are set to basic land types.", nameof(basicLandTypes));
        return Static(source, affects, TypeChange.SetLandTypes(types));
    }

    /// <summary>"As long as [condition], this isn't a creature".</summary>
    public static DefinedStaticEffect NotACreatureWhile(Permanent source, ObjectFilter condition) =>
        Static(source, Selector.SourceMatching(condition), TypeChange.Remove(types: [CardType.Creature]));

    // ---- the parts ----

    private static bool IsBasicLandType(CardSubtype type) => type is CardSubtype.Plains or CardSubtype.Island
        or CardSubtype.Swamp or CardSubtype.Mountain or CardSubtype.Forest or CardSubtype.Wastes;

    private static Permanent Required(Permanent permanent) =>
        permanent ?? throw new ArgumentNullException(nameof(permanent));

    private static ContinuousEffectDef OnOne(bool untilEndOfTurn, params LayerPart[] parts) =>
        new(Selector.Source, [.. parts], untilEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite);

    private static DefinedEffect OnItself(
        Permanent target, TypeChange change, bool untilEndOfTurn, ObjectTracking tracking) =>
        new(OnOne(untilEndOfTurn, new LayerPart.Type(change)), Layer.Type, Required(target),
            fromItself: true, whileOnBattlefield: true, tracking: tracking);

    private static DefinedStaticEffect Static(Permanent source, Selector affects, TypeChange change) =>
        new(ContinuousEffectDef.Of(affects, new LayerPart.Type(change)), Layer.Type, Required(source));
}
