using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1f — the engine's effects that add and remove abilities, each a
/// <see cref="ContinuousEffectDef"/> with a layer 6 part (structural step 6.8,
/// #4590). Nothing here is code that runs in the layers: a method names the
/// objects (a selector), the abilities (an <see cref="AbilityChange"/>) and the
/// duration. The legacy service applies the same data until the reads switch
/// (step 6.10, #4592).
/// </summary>
public static class AbilityEffects
{
    // ---- effects a spell or ability creates, on one object (CR 611.2) ----

    /// <summary>"Gains [keyword] until end of turn".</summary>
    public static DefinedEffect GrantUntilEndOfTurn(
        Permanent target, string keyword, ObjectTracking tracking = ObjectTracking.ThisObject) =>
        new(OnOne(Add(keyword), DurationDef.UntilEndOfTurn), Layer.Abilities, Required(target), tracking: tracking);

    /// <summary>"Loses [keyword] until end of turn".</summary>
    public static DefinedEffect RemoveUntilEndOfTurn(Permanent target, string keyword) =>
        new(OnOne(Remove(keyword), DurationDef.UntilEndOfTurn), Layer.Abilities, Required(target));

    /// <summary>"Gains [keyword]", with no duration (unearth's haste, CR 702.84a).</summary>
    public static DefinedEffect Grant(Permanent target, string keyword) =>
        new(OnOne(Add(keyword), DurationDef.Indefinite), Layer.Abilities, Required(target));

    /// <summary>"Gains [keywords] until <paramref name="controller"/>'s next turn".</summary>
    public static DefinedEffect GrantUntilNextTurnOf(Permanent target, Player controller, params string[] keywords)
    {
        if (keywords is not { Length: > 0 })
            throw new ArgumentException("At least one keyword required", nameof(keywords));
        return UntilNextTurn(new LayerPart.Abilities(AbilityChange.AddKeywords(keywords)), target, controller);
    }

    /// <summary>"Loses [keyword] until <paramref name="controller"/>'s next turn".</summary>
    public static DefinedEffect RemoveUntilNextTurnOf(Permanent target, string keyword, Player controller) =>
        UntilNextTurn(Remove(keyword), target, controller);

    /// <summary>"Gains [keyword] until you lose control of it" (suspend's haste,
    /// CR 702.62a). Created while the object is still a spell, so it applies to
    /// the permanent the spell becomes.</summary>
    public static DefinedEffect GrantUntilYouLoseControl(Permanent target, string keyword, Player you)
    {
        ArgumentNullException.ThrowIfNull(you);
        return new(OnOne(Add(keyword), DurationDef.UntilYouLoseControl), Layer.Abilities, Required(target), you,
            tracking: ObjectTracking.NextBattlefieldObject);
    }

    /// <summary>"Loses all abilities until end of turn".</summary>
    public static DefinedEffect LoseAllUntilEndOfTurn(Permanent target) =>
        new(OnOne(new LayerPart.Abilities(AbilityChange.RemoveAll), DurationDef.UntilEndOfTurn),
            Layer.Abilities, Required(target));

    /// <summary>"Loses all abilities", with no duration.</summary>
    public static DefinedEffect LoseAll(Permanent target) =>
        new(OnOne(new LayerPart.Abilities(AbilityChange.RemoveAll), DurationDef.Indefinite),
            Layer.Abilities, Required(target));

    /// <summary>"Loses all abilities for as long as [source] remains on the battlefield"
    /// (CR 611.2b). The caller checks that <paramref name="source"/> is still there as the
    /// effect is made: if it is not, there is no effect.</summary>
    public static DefinedEffect LoseAllWhileRemains(Permanent target, Permanent source) =>
        new(OnOne(new LayerPart.Abilities(AbilityChange.RemoveAll), new DurationDef.Conditional(
                Seq.Of(new DurationCondition(DurationObject.Source, DurationState.OnBattlefield)))),
            Layer.Abilities, Required(target), durationSource: Required(source));

    internal static DefinedEffect GrantWhile(Permanent target, string keyword, ICard? source, Player you,
        DurationDef.Conditional duration)
    {
        const string protection = "protection from ";
        var grant = keyword.StartsWith(protection, StringComparison.OrdinalIgnoreCase)
            ? new AbilityGrant(GrantedAbility.Protection(keyword[protection.Length..]))
            : null;
        return new DefinedEffect(OnOne(grant is null ? Add(keyword) : Added(grant), duration),
            Layer.Abilities, target, you, grant: grant, durationSource: source);
    }

    // ---- what an animated permanent's own ability gives (a manland) ----

    /// <summary>The keyword of an animation.</summary>
    public static DefinedEffect AnimatedKeyword(Permanent target, string keyword, bool untilEndOfTurn) =>
        new(OnOne(Add(keyword), untilEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite),
            Layer.Abilities, Required(target), fromItself: true, whileOnBattlefield: true);

    // ---- static abilities of a permanent (CR 611.3) ----

    /// <summary>"Equipped/enchanted creature loses [keyword]".</summary>
    public static DefinedStaticEffect AttachedLoses(Permanent source, string keyword) =>
        Static(source, Selector.AttachedTo, Remove(keyword));

    /// <summary>"Attacking creatures you control have [keyword]".</summary>
    public static DefinedStaticEffect AttackingCreaturesYouControlHave(Permanent source, string keyword) =>
        Static(source,
            Selector.Permanents(
                ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl & ObjectFilter.Attacking),
            Add(keyword));

    /// <summary>"During your turn, this has [keyword]".</summary>
    public static DefinedStaticEffect HasDuringYourTurn(Permanent source, string keyword) =>
        Static(source, Selector.SourceMatching(ObjectFilter.DuringYourTurn), Add(keyword));

    /// <summary>"This has [keyword] as long as it's untapped".</summary>
    public static DefinedStaticEffect HasWhileUntapped(Permanent source, string keyword) =>
        Static(source, Selector.SourceMatching(!ObjectFilter.Tapped), Add(keyword));

    /// <summary>"This has [keyword] as long as you haven't cast a spell this turn".</summary>
    public static DefinedStaticEffect HasWhileYouHaveCastNoSpell(Permanent source, string keyword) =>
        Static(source, Selector.SourceMatching(ObjectFilter.YouHaveCastNoSpellThisTurn), Add(keyword));

    /// <summary>"Enchanted/equipped permanent loses all abilities", and with
    /// <paramref name="andHas"/> "… and has [ability]" ("loses all other abilities"):
    /// one effect, so the ability it gives is not one it takes (CR 613.7).</summary>
    public static DefinedStaticEffect AttachedLosesAll(Permanent source, GrantedAbility? andHas = null) =>
        TakesAll(source, Selector.AttachedTo, andHas);

    /// <summary>"[Permanents] lose all abilities" (Humility), and with <paramref name="andHas"/>
    /// "… and have [ability]".</summary>
    public static DefinedStaticEffect PermanentsLoseAll(
        Permanent source, ObjectFilter affected, GrantedAbility? andHas = null) =>
        TakesAll(source, Selector.Permanents(affected), andHas);

    private static DefinedStaticEffect TakesAll(Permanent source, Selector affects, GrantedAbility? andHas)
    {
        var removes = new LayerPart.Abilities(AbilityChange.RemoveAll);
        if (andHas is null) return Static(source, affects, removes);
        var grant = new AbilityGrant(andHas);
        return new(ContinuousEffectDef.Of(affects, removes, Added(grant)),
            Layer.Abilities, Required(source), grant: grant);
    }

    // ---- grants of any ability (CR 613.1f): keywords, and activated, triggered
    //      and other abilities, whose objects are on the bearer until step 9.1 ----

    /// <summary>"[target] gains [ability]", until end of turn or with no duration. It
    /// ends for the object when that leaves its zone (CR 400.7).</summary>
    public static DefinedEffect Gains(Permanent target, GrantedAbility ability, bool untilEndOfTurn = true) =>
        Gains(target, new AbilityGrant(ability), untilEndOfTurn);

    /// <summary>An ability a copy effect gives the permanent that is the copy
    /// (CR 707.2): "loses all abilities" removes it whenever that began.</summary>
    public static DefinedEffect Copied(
        Permanent target, GrantedAbility ability, bool untilEndOfTurn, ObjectTracking tracking) =>
        Gains(target, new AbilityGrant(ability) { IsCopiedValue = true }, untilEndOfTurn, tracking);

    /// <summary>"Equipped/enchanted permanent has [ability]".</summary>
    public static DefinedStaticEffect AttachedHas(Permanent source, GrantedAbility ability) =>
        Granting(source, Selector.AttachedTo, new AbilityGrant(ability));

    /// <summary>"As long as [condition], this has [ability]".</summary>
    public static DefinedStaticEffect HasWhile(Permanent source, ObjectFilter condition, GrantedAbility ability) =>
        HasWhile(source, condition, new AbilityGrant(ability));

    internal static DefinedStaticEffect HasWhile(
        Permanent source, ObjectFilter condition, AbilityGrant grant, ConditionalSelfGrant? ability = null) =>
        new(ContinuousEffectDef.Of(Selector.SourceMatching(condition), Added(grant)),
            Layer.Abilities, Required(source), grant: grant) { SelfGrant = ability };

    /// <summary>"[Permanents] have [ability]" (CR 611.3a: the set is not locked).</summary>
    public static DefinedStaticEffect PermanentsHave(
        Permanent source,
        ObjectFilter affected,
        GrantedAbility ability,
        Func<IEnumerable<Permanent>>? candidates = null,
        TriggerManager? triggers = null,
        Func<IReadOnlyList<object>>? builtFrom = null,
        Func<Permanent, bool>? onlyWhile = null) =>
        Granting(source, Selector.Permanents(affected), new AbilityGrant(ability)
        {
            Candidates = candidates,
            Triggers = triggers,
            BuiltFrom = builtFrom,
            While = onlyWhile,
        });

    private static DefinedEffect Gains(
        Permanent target, AbilityGrant grant, bool untilEndOfTurn, ObjectTracking tracking = ObjectTracking.ThisObject) =>
        new(OnOne(Added(grant), untilEndOfTurn ? DurationDef.UntilEndOfTurn : DurationDef.Indefinite),
            Layer.Abilities, Required(target), tracking: tracking, grant: grant);

    private static DefinedStaticEffect Granting(Permanent source, Selector affects, AbilityGrant grant) =>
        new(ContinuousEffectDef.Of(affects, Added(grant)), Layer.Abilities, Required(source), grant: grant);

    private static LayerPart Added(AbilityGrant grant) =>
        new LayerPart.Abilities(AbilityChange.Add(grant.Ability.Def));

    // ---- the parts ----

    private static Permanent Required(Permanent permanent) =>
        permanent ?? throw new ArgumentNullException(nameof(permanent));

    private static LayerPart Add(string keyword) =>
        new LayerPart.Abilities(AbilityChange.AddKeywords(Named(keyword)));

    private static LayerPart Remove(string keyword) =>
        new LayerPart.Abilities(AbilityChange.RemoveKeyword(Named(keyword)));

    private static string Named(string keyword) =>
        string.IsNullOrWhiteSpace(keyword) ? throw new ArgumentException("Keyword required", nameof(keyword)) : keyword;

    private static ContinuousEffectDef OnOne(LayerPart part, DurationDef duration) =>
        new(Selector.Source, [part], duration);

    private static DefinedEffect UntilNextTurn(LayerPart part, Permanent target, Player controller)
    {
        var effect = new DefinedEffect(OnOne(part, DurationDef.UntilYourNextTurn), Layer.Abilities, Required(target));
        effect.UntilNextTurnOf(controller);
        return effect;
    }

    private static DefinedStaticEffect Static(Permanent source, Selector affects, LayerPart part) =>
        new(ContinuousEffectDef.Of(affects, part), Layer.Abilities, Required(source));
}
