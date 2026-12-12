using Majik.Core.Definitions;
using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// A continuous effect that is data (structural step 6.6, #4588): a
/// <see cref="ContinuousEffectDef"/> and the object it is bound to. The layer
/// engine takes the definition as it is; the legacy service, which still
/// answers the game's reads, applies the same definition from the live game
/// (<see cref="DefinedEffects"/>, <see cref="LiveDefinition"/>) until step 6.10 (#4592).
/// </summary>
internal interface IDefinedEffect
{
    ContinuousEffectDef Def { get; }

    /// <summary>The definition's source: the permanent with the static ability,
    /// or the object a spell or ability's effect applies to. Null for an effect
    /// of a player ("you get an emblem").</summary>
    Permanent? Anchor { get; }

    /// <summary>"You" in the definition.</summary>
    Player? You { get; }
}

/// <summary>What a definition is read with in the live game.</summary>
/// <param name="BeforeTypeLayer">The effect applies in layer 4 or earlier, so its
/// filter reads the type line the layers start from: the computed one is what
/// is being worked out, and the legacy service has no half of it to give
/// (CR 613.8; the layer engine reads its view so far).</param>
internal readonly record struct LiveScope(
    Permanent? Source, Player? You, ContinuousEffectsService? Effects, bool BeforeTypeLayer = false, PermanentState? AttachmentState = null,
    bool SourceHasLeft = false)
{
    internal ICard? CostSource { get; init; }
    internal ObjectRef? TargetSource { get; init; }
    internal ObjectNames? LastNames { get; init; }

    /// <summary>The source's names (CR 201.2a): the ones it left with when the effect is of a source that has gone (CR 608.2h),
    /// else the ones it has now; none for an effect with no source.</summary>
    public ObjectNames NamesOfSource => LastNames ?? (Source is null ? default : CardNames.Current(Source));

    /// <summary>What the source is attached to: the host an effect of a source that has left was given (CR 608.2h), else what it is
    /// attached to now.</summary>
    public Permanent? HostOfSource => AttachmentState is { } state ? state.CurrentHost : Source?.AttachedTo;

    /// <summary>The players whose zones a count looks in.</summary>
    public IEnumerable<Player> Players =>
        Effects?.PlayersProvider?.Invoke()
        ?? You?.Game?.Players
        ?? (IEnumerable<Player>)(You is null ? [] : [You]);
}

/// <summary>The characteristics of a live object, as a layer after the one that
/// sets them sees them.</summary>
internal static class LiveRead
{
    public static bool HasType(Card card, CardType type) =>
        type == CardType.Creature && card is Permanent { Zone: ZoneType.Battlefield } permanent
            ? ContinuousEffect.IsCreatureForLaterLayer(permanent)
            : CurrentTypes.HasType(card, type);

    public static bool HasSupertype(Card card, CardSupertype supertype) =>
        card is Permanent { ActiveEffects: { } effects } permanent
            ? effects.EffectiveSupertypes(permanent).Contains(supertype)
            : card.Supertypes.Contains(supertype);

    public static IReadOnlyCollection<ManaColor> Colors(Card card) =>
        card is Permanent { ActiveEffects: { } effects } permanent
            ? effects.EffectiveColors(permanent)
            : CardColors.GetColors(card);
}

/// <summary>The legacy service's application of a definition.</summary>
internal static class DefinedEffects
{
    public static bool Picks(IDefinedEffect effect, ContinuousEffectsService effects, Permanent permanent) =>
        LiveDefinition.Picks(
            effect.Def.Affects,
            new LiveScope(effect.Anchor, effect.You, effects, ((ContinuousEffect)effect).Layer <= Layer.Type),
            permanent);

    /// <summary>CR 613.11 — what the effect changes about the rules; null for
    /// an effect on characteristics.</summary>
    public static RuleChange? RuleOf(ContinuousEffect effect) =>
        effect is IDefinedEffect { Def.Parts: [LayerPart.Rule rule, ..] } ? rule.Change : null;

    /// <summary>The ability objects of the effect's grant, if it grants any.</summary>
    public static AbilityGrant? GrantOf(ContinuousEffect effect) => effect switch
    {
        DefinedEffect created => created.Grant,
        DefinedStaticEffect worn => worn.Grant,
        _ => null,
    };

    /// <summary>CR 613.1f — whether the effect is a "loses all abilities".</summary>
    public static bool RemovesAllAbilities(ContinuousEffect effect)
    {
        if (effect is not IDefinedEffect data) return false;
        foreach (var part in data.Def.Parts)
            if (part is LayerPart.Abilities { Change: AbilityChange.RemoveAllAbilities }) return true;
        return false;
    }

    /// <summary>Whether the definition gives abilities (layer 6) and has parts
    /// the carrier applies in another layer.</summary>
    public static bool SpansLayer6(ContinuousEffectDef def, Layer layer) =>
        layer != Layer.Abilities && def.Parts.Any(static p => p is LayerPart.Abilities);

    /// <summary>The parts of <paramref name="layer"/>, or all of them: an ability
    /// part is in layer 6 and every other part in the carrier's own layer.</summary>
    public static void Apply(
        IDefinedEffect effect, ContinuousEffectsService effects, PermanentCharacteristics row, Layer? layer = null)
    {
        var scope = new LiveScope(effect.Anchor, effect.You, effects);
        var own = ((ContinuousEffect)effect).Layer;
        foreach (var part in effect.Def.Parts)
        {
            if (layer is { } now && now != (part is LayerPart.Abilities ? Layer.Abilities : own)) continue;
            // CR 613.1b: control is the permanent's real state (ControlGrant), not the working set's.
            if (part is LayerPart.Control) continue;
            if (part is LayerPart.Copy copy)
            {
                // CR 613.2b: face-down status applies after copy effects.
                if (effect.Anchor is not { IsFaceDown: true })
                    LiveDefinition.Apply(copy.Spec, row, copy.Spec.ExceptionKeywords.IsEmpty
                        ? null
                        : new AbilityOrigin(((ContinuousEffect)effect).OriginObject ?? effect.Anchor));
                continue;
            }
            if (part is LayerPart.Abilities abilities)
            {
                LiveDefinition.Apply(abilities.Change, row);
                continue;
            }
            if (part is LayerPart.Type type)
            {
                LiveDefinition.Apply(type.Change, row);
                continue;
            }
            if (part is LayerPart.Color color)
            {
                LiveDefinition.Apply(color.Change, row);
                continue;
            }
            if (row is not CreatureCharacteristics chars) continue;
            switch (part)
            {
                case LayerPart.PtSet set:
                    if (set.Formula.Power is { } power) chars.Power = LiveDefinition.Evaluate(power, scope);
                    if (set.Formula.Toughness is { } toughness) chars.Toughness = LiveDefinition.Evaluate(toughness, scope);
                    break;
                case LayerPart.PtModify modify:
                    if (modify.Delta.Power is { } up) chars.Power += LiveDefinition.Evaluate(up, scope);
                    if (modify.Delta.Toughness is { } down) chars.Toughness += LiveDefinition.Evaluate(down, scope);
                    break;
                case LayerPart.PtSwitch:
                    (chars.Power, chars.Toughness) = (chars.Toughness, chars.Power);
                    break;
                default:
                    throw new NotSupportedException($"The legacy service does not apply {part.GetType().Name}.");
            }
        }
    }
}

/// <summary>
/// CR 611.2 — an effect a resolving spell or ability (or an emblem) created,
/// as data. Its set is locked to <see cref="Anchor"/> when it has one
/// (CR 611.2c, 400.7).
/// </summary>
public sealed class DefinedEffect : ContinuousEffect, IDefinedEffect
{
    private readonly ContinuousEffectDef _def;
    private readonly Layer _layer;
    private readonly Permanent? _anchor;
    private readonly Player? _you;
    private readonly bool _fromItself;
    private readonly bool _whileOnBattlefield;
    private readonly ObjectTracking _tracking;
    private ContinuousEffectsService? _service;
    private bool _controlLost;
    internal BoundDuration? Condition { get; private set; }

    internal DefinedEffect(
        ContinuousEffectDef def,
        Layer layer,
        Permanent? anchor,
        Player? you = null,
        bool fromItself = false,
        bool whileOnBattlefield = false,
        ObjectTracking tracking = ObjectTracking.ThisObject,
        AbilityGrant? grant = null,
        ICard? durationSource = null)
    {
        Grant = grant;
        _def = def;
        _layer = layer;
        _anchor = anchor;
        _you = you;
        _fromItself = fromItself;
        _whileOnBattlefield = whileOnBattlefield;
        _tracking = tracking;
        if (anchor is not null) Tracks(anchor, tracking);
        if (def.Duration is DurationDef.Conditional condition)
            Condition = new BoundDuration(condition, durationSource, anchor, you);
    }

    /// <summary>Rule 613.2a: the behaviour owned by this layer 1 copy effect.</summary>
    internal CopyGifts? Copy { get; set; }

    /// <summary>What a control effect does to the game's real state; null for any other.</summary>
    internal ControlGrant? Control { get; init; }

    /// <summary>What an effect on the rules (CR 613.11) asks of the live game;
    /// null for any other.</summary>
    internal RuleBinding? Rule { get; init; }

    public override bool ChangesCharacteristics => _layer != Layer.Rules;

    /// <summary>What the effect does.</summary>
    public ContinuousEffectDef Def
    {
        get
        {
            var current = Copy?.OtherFaceDefinition ?? _def;
            if (_anchor is null || current.Parts[0] is not LayerPart.Copy { Spec.Faces: { } supplied } part) return current;
            if (supplied.IsFlip)
            {
                var active = supplied.ForReceiver(_anchor);
                if (active.Selection == supplied.Selection) return current;
                var oldKeywords = FlipKeywords(supplied).Select(k => k.Keyword).ToHashSet(StringComparer.Ordinal);
                var keywords = FlipKeywords(active).ToArray();
                var printed = active.Printed.Single().ToCharacteristics();
                var values = part.Spec.Values with
                {
                    Names = printed.Names,
                    Types = printed.Types,
                    Subtypes = printed.Subtypes,
                    Supertypes = printed.Supertypes,
                    Power = printed.Power,
                    Toughness = printed.Toughness,
                    Abilities = part.Spec.Values.Abilities
                        .RemoveAll(a => a.Def is AbilityDef.Keyword keyword && oldKeywords.Contains(keyword.Name))
                        .AddRange(keywords.Select(k => AbilityInstance.Printed(new AbilityDef.Keyword(k.Keyword)))),
                };
                var flipSpec = part.Spec with { Faces = active, Values = values,
                    KeywordValues = part.Spec.KeywordValues.Where(k => !oldKeywords.Contains(k.Keyword))
                        .Concat(keywords.Where(k => k.Argument.HasValue).Select(k => (k.Keyword, k.Argument!.Value)))
                        .ToImmutableArray() };
                return new ContinuousEffectDef(current.Affects, [new LayerPart.Copy(flipSpec)], current.Duration);
            }
            if (!supplied.IsRoom) return current;
            var faces = part.Spec.Faces!.ForReceiver(_anchor);
            var spec = part.Spec with { Faces = faces, Values = part.Spec.Values with
            {
                Names = faces.ActiveNames, ManaCost = faces.Cost,
                Colors = faces.Printed.SelectMany(p => p.ToCharacteristics().Colors).ToImmutableHashSet(),
            }};
            return new ContinuousEffectDef(current.Affects, [new LayerPart.Copy(spec)], current.Duration);
        }
    }

    private static IEnumerable<(string Keyword, int? Argument)> FlipKeywords(SelectedFaces faces) =>
        faces.Faces.SelectMany(face => face.Abilities).OfType<PrintedTransformCreatureFaces.PrintedMarker>()
            .Select(marker => (marker.Printed.Name, marker.Printed.Arg));

    /// <summary>The object it applies to; null for an effect with a set of its own.</summary>
    public Permanent? Anchor => _anchor;

    /// <summary>The ability objects of a grant (CR 613.1f), until step 9.1.</summary>
    internal AbilityGrant? Grant { get; }

    /// <summary>The permanents that have the ability objects of this grant now.</summary>
    public IReadOnlyCollection<Permanent> Bearers => Grant?.Bearers ?? [];

    /// <summary>The ability objects this grant has on <paramref name="bearer"/>.</summary>
    public IReadOnlyList<Majik.Core.Abilities.IAbility> GrantedTo(Permanent bearer) => Grant?.On(bearer) ?? [];

    /// <summary>Puts the grant's ability objects on the permanents that have the ability now.</summary>
    public void Sync() => _service?.SyncAbilityGrant(this);

    Player? IDefinedEffect.You => _you ?? _anchor?.Controller ?? _anchor?.Owner;

    public override Layer Layer => _layer;
    public override Permanent? Source => _fromItself ? _anchor : null;
    internal override Permanent? SimAnchorPermanent => _anchor;
    public override bool ExpiresAtEndOfTurn =>
        _def.Duration == DurationDef.UntilEndOfTurn && NextTurnDuration is null;

    public override bool IsActive() =>
        _def.Duration == DurationDef.UntilYouLoseControl
            ? StillUnderControl()
            : (!_whileOnBattlefield || _anchor!.Zone == ZoneType.Battlefield) && (Condition is not { } duration
                || (_service is null ? duration.Holds(_anchor?.ActiveEffects) : !duration.Ended));

    /// <summary>"Until you lose control of it": over once another player controls
    /// the object, even if control comes back. The effect is created while the
    /// object is a spell (CR 702.62a), so the stack counts too.</summary>
    private bool StillUnderControl()
    {
        if (_controlLost) return false;
        if (!ReferenceEquals(_anchor!.Controller ?? _anchor.Owner, _you))
        {
            _controlLost = true;
            return false;
        }
        return _anchor.Zone is ZoneType.Battlefield or ZoneType.Stack;
    }

    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);

    public override bool AppliesTo(Permanent permanent) =>
        Rule is not null ? Rule.Which?.Invoke(permanent) ?? (_anchor is null || ReferenceEquals(permanent, _anchor))
        : _anchor is not null ? ReferenceEquals(permanent, _anchor)
        : DefinedEffects.Picks(this, _service!, permanent);

    public override void Apply(CreatureCharacteristics chars) => DefinedEffects.Apply(this, _service!, chars);

    /// <summary>An object that is not a creature gains and loses abilities too (CR 613.1f).</summary>
    public override void Apply(PermanentCharacteristics chars) => DefinedEffects.Apply(this, _service!, chars);

    internal override bool GrantsAbilitiesBeforeItsLayer => DefinedEffects.SpansLayer6(_def, _layer);

    internal override void ApplyIn(Layer layer, PermanentCharacteristics chars) =>
        DefinedEffects.Apply(this, _service!, chars, layer);

    internal override void OnRegistered(ContinuousEffectsService service)
    {
        _service = service;
        Control?.Begin(this, service);
        Copy?.Begin(service);
    }

    public override void OnExpired()
    {
        Control?.End(this);
        Copy?.End(_service!);
        Grant?.RevokeAll();
        Rule?.OnEnd?.Invoke();
    }

    /// <summary>The same effect in a simulated copy of the game: the definition
    /// is data and shared; the objects it is bound to are the copy's.</summary>
    internal DefinedEffect ForCopy(Permanent? anchor, Player? you)
    {
        var copy = new DefinedEffect(_def, _layer, anchor, you, _fromItself, _whileOnBattlefield, _tracking, Grant)
        {
            Control = Control?.ForCopy(),
            Rule = Rule,
            Condition = Condition,
        };
        return copy;
    }

    /// <summary>A player named by the effect itself (an emblem's "you").</summary>
    internal Player? NamedPlayer => _you;

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource, Func<IReadOnlyList<Player>>? clonedPlayers) =>
        // Copy data-only rules. Other bindings may close over the live game.
        DefinedEffects.RuleOf(this) switch
        {
            null or RuleChange.Saddled or RuleChange.CantUntapDuringStep => ForCopy(clonedSource, _you),
            RuleChange.BlockCapacity or RuleChange.MustBlockEachAttacker when IsLive() => ForCopy(clonedSource, _you),
            _ => null,
        };
}

/// <summary>CR 611.3 — the effect of a static ability of a permanent, as data.</summary>
public sealed class DefinedStaticEffect : StaticAbilityEffect, IDefinedEffect
{
    private readonly ContinuousEffectDef _def;
    private readonly Layer _layer;
    private readonly Permanent _bearer;
    private readonly bool _namesSource;
    private ContinuousEffectsService? _service;
    internal ConditionalSelfGrant? SelfGrant { get; init; }

    internal DefinedStaticEffect(
        ContinuousEffectDef def, Layer layer, Permanent bearer, bool namesSource = true, AbilityGrant? grant = null)
    {
        Grant = grant;
        _def = def;
        _layer = layer;
        _bearer = bearer ?? throw new ArgumentNullException(nameof(bearer));
        _namesSource = namesSource;
    }

    /// <summary>What the effect does.</summary>
    public ContinuousEffectDef Def => _def;

    /// <summary>The permanent with the ability.</summary>
    public Permanent Anchor => _bearer;

    Permanent? IDefinedEffect.Anchor => _bearer;

    /// <summary>What an effect on the rules (CR 613.11) asks of the live game;
    /// null for any other.</summary>
    internal RuleBinding? Rule { get; init; }

    public override bool ChangesCharacteristics => _layer != Layer.Rules;

    /// <summary>The ability objects of a grant (CR 613.1f), until step 9.1.</summary>
    internal AbilityGrant? Grant { get; }

    /// <summary>The permanents that have the ability objects of this grant now.</summary>
    public IReadOnlyCollection<Permanent> Bearers => Grant?.Bearers ?? [];

    /// <summary>The ability objects this grant has on <paramref name="permanent"/>.</summary>
    public IReadOnlyList<Majik.Core.Abilities.IAbility> GrantedTo(Permanent permanent) => Grant?.On(permanent) ?? [];

    /// <summary>Puts the grant's ability objects on the permanents that have the ability now.</summary>
    public void Sync() => _service?.SyncAbilityGrant(this);

    /// <summary>Makes every ability object again, for a grant whose abilities changed.</summary>
    public void Refresh()
    {
        Grant?.RequestRefresh();
        Sync();
    }

    public override void OnExpired() => Grant?.RevokeAll();
    Player? IDefinedEffect.You => _bearer.Controller ?? _bearer.Owner;

    public override Layer Layer => _layer;

    /// <summary>Null for an attached boost and for an effect on the rules,
    /// which are logged without a card's name.</summary>
    public override Permanent? Source => _namesSource ? _bearer : null;

    protected internal override Permanent? StaticSource => _bearer;

    internal override Permanent? SimAnchorPermanent => _bearer;

    public override bool IsActive() =>
        (SelfGrant is { } own
            ? own.WorksFrom(_bearer.Zone) && _bearer.HasStaticSelfGrant(own)
            : _bearer.Zone == ZoneType.Battlefield)
        && (_def.Affects is not AttachedToSelector || _bearer.AttachedTo is { Zone: ZoneType.Battlefield })
        && Grant?.While?.Invoke(_bearer) is not false;

    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);

    public override bool AppliesTo(Permanent permanent) =>
        Rule is { UsesSelector: false } legacy ? legacy.Which?.Invoke(permanent) ?? ReferenceEquals(permanent, _bearer)
            : DefinedEffects.Picks(this, _service!, permanent);

    public override void Apply(CreatureCharacteristics chars) => DefinedEffects.Apply(this, _service!, chars);

    /// <summary>An object that is not a creature gains and loses abilities too (CR 613.1f).</summary>
    public override void Apply(PermanentCharacteristics chars) => DefinedEffects.Apply(this, _service!, chars);

    internal override bool GrantsAbilitiesBeforeItsLayer => DefinedEffects.SpansLayer6(_def, _layer);

    internal override void ApplyIn(Layer layer, PermanentCharacteristics chars) =>
        DefinedEffects.Apply(this, _service!, chars, layer);

    internal override void OnRegistered(ContinuousEffectsService service) => _service = service;

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource, Func<IReadOnlyList<Player>>? clonedPlayers) =>
        // The cloner rebinds the grant and a data-only rule's required ability. RuleBinding can hold live callbacks.
        Rule is null or { UsesSelector: true }
            ? new DefinedStaticEffect(_def, _layer, clonedSource, _namesSource, Grant)
            {
                SelfGrant = SelfGrant,
                Rule = Rule,
                RequiredAbility = _layer == Layer.Rules ? RequiredAbility : null,
            }
            : null;
}
