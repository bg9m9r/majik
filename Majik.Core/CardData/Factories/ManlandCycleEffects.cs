using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;

namespace Majik.Core.CardData.Factories;

// =========================================================================
// Shared continuous-effect primitives for the Worldwake / Battle for
// Zendikar / Oath of the Gatewatch "manland" cycle (Celestial Colonnade,
// Stirring Wildwood, Lumbering Falls, Shambling Vent, Needle Spires,
// Hissing Quagmire). Mirrors the per-card shape used by
// CreepingTarPitFactory + FaerieConclaveFactory + LavaclawReachesFactory
// (each of which keeps its own per-card effect classes for historical
// reasons), but consolidated here for the new cycle to avoid 18 nearly
// identical effect classes.
//
// Each factory in the cycle registers:
//   - ManlandCycleAnimateEffect  — Layer 4: add Creature type + Elemental
//                                  subtype + a fixed set of keyword grants.
//                                  Printed Land type stays
//                                  (CR 613.1c — "It's still a land").
//   - ManlandCycleBecomesPTEffect — Layer 7b: set base P/T to the printed
//                                  animated body.
// Both are flagged ExpiresAtEndOfTurn so ContinuousEffectsService.
// ExpireEndOfTurn (CR 514.2 cleanup step) lifts the animation.
//
// Same v1 caveats as the rest of the manland cycle:
//   - Colour identity layer (Layer 5) is not yet implemented, so the
//     "white and blue" / "black and green" / etc. text is recorded only
//     in the factory's effect-name string. Keyword grants and P/T still
//     apply via Compute().
//   - ContinuousEffectsService.Compute(Permanent) seeds a plain
//     PermanentCharacteristics row with no P/T fields for a Land runtime
//     instance, so the P/T is recorded for inspection but doesn't surface
//     through Compute() yet (matches the Mutavault / Creeping Tar Pit /
//     Faerie Conclave / Hive of the Eye Tyrant shim posture).
// =========================================================================

/// <summary>
/// Manland cycle — activated-ability resolution: Layer 4 type-adding
/// effect. Adds <see cref="CardType.Creature"/>,
/// <see cref="CardSubtype.Elemental"/>, and a fixed set of keyword grants
/// (e.g. "Flying", "Vigilance", "Reach", "Hexproof", "Lifelink",
/// "Double Strike", "Deathtouch") to the land's effective characteristics.
/// Expires at end of turn (CR 514.2).
///
/// CR 613.1c — types and subtypes are added on top of printed values;
/// the printed <see cref="CardType.Land"/> remains intact, matching the
/// oracle's "It's still a land" rider.
/// </summary>
public sealed class ManlandCycleAnimateEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly string[] _keywords;
    private readonly CardSubtype[] _subtypes;
    private readonly CardType[] _extraTypes;
    private readonly bool _expiresAtEndOfTurn;

    public ManlandCycleAnimateEffect(Permanent target, IEnumerable<string> keywords)
        : this(target, keywords, subtypes: null, extraTypes: null)
    {
    }

    /// <summary>
    /// Construct an animate effect with non-default subtype / extra type
    /// grants. Used by manlands that animate to a non-Elemental body (e.g.
    /// Crawling Barrens — Construct, Mishra's Factory — Assembly-Worker)
    /// or that also gain an extra type (e.g. Mishra's Factory's "artifact
    /// creature" requires Artifact in addition to Creature). When
    /// <paramref name="subtypes"/> is null the default
    /// <see cref="CardSubtype.Elemental"/> is granted (cycle default).
    /// When <paramref name="extraTypes"/> is null only Creature is added;
    /// both are additive on top of the printed Land (CR 613.1c — "It's
    /// still a land").
    /// </summary>
    public ManlandCycleAnimateEffect(
        Permanent target,
        IEnumerable<string> keywords,
        IEnumerable<CardSubtype>? subtypes,
        IEnumerable<CardType>? extraTypes,
        bool expiresAtEndOfTurn = true)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
        _keywords = (keywords ?? throw new ArgumentNullException(nameof(keywords))).ToArray();
        _subtypes = subtypes != null
            ? subtypes.ToArray()
            : new[] { CardSubtype.Elemental };
        _extraTypes = extraTypes != null
            ? extraTypes.ToArray()
            : Array.Empty<CardType>();
        _expiresAtEndOfTurn = expiresAtEndOfTurn;
    }

    /// <summary>The permanent being animated.</summary>
    public Permanent Target => _target;

    /// <summary>Keyword strings granted by the animation (e.g. "Flying").</summary>
    public IReadOnlyList<string> Keywords => _keywords;

    /// <summary>Subtypes granted by the animation (default: Elemental).</summary>
    public IReadOnlyList<CardSubtype> Subtypes => _subtypes;

    /// <summary>Extra card types granted on top of Creature (e.g. Artifact).</summary>
    public IReadOnlyList<CardType> ExtraTypes => _extraTypes;

    public override Layer Layer => Layer.Type;

    public override Permanent? Source => _target;

    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override bool ExpiresAtEndOfTurn => _expiresAtEndOfTurn;

    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);

    public override bool AppliesTo(Permanent permanent) =>
        ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars) =>
        Apply((PermanentCharacteristics)chars);

    public override void Apply(PermanentCharacteristics chars)
    {
        chars.Types.Add(CardType.Creature);
        foreach (var t in _extraTypes)
        {
            chars.Types.Add(t);
        }
        foreach (var st in _subtypes)
        {
            chars.Subtypes.Add(st);
        }
        foreach (var k in _keywords)
        {
            chars.Keywords.Add(k);
        }
    }
}

/// <summary>
/// Manland cycle — activated-ability resolution: Layer 7b set-base P/T
/// effect recording the body the manland turns into. Same "Land runtime
/// instance" shim posture as <see cref="CreepingTarPitBecomesPTEffect"/>
/// / <see cref="FaerieConclaveBecomesPTEffect"/> /
/// <see cref="HiveOfTheEyeTyrantBecomesPTEffect"/>:
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/> seeds a
/// plain <see cref="PermanentCharacteristics"/> with no P/T fields, so
/// the effect is registered for layer-system correctness and exposes
/// <see cref="NewPower"/> / <see cref="NewToughness"/> for inspection
/// until Compute() upgrades the chars row when Layer 4 grants Creature
/// type.
/// </summary>
public sealed class ManlandCycleBecomesPTEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly bool _expiresAtEndOfTurn;

    /// <summary>The base power the target becomes (CR 613.7b).</summary>
    public int NewPower { get; }

    /// <summary>The base toughness the target becomes (CR 613.7b).</summary>
    public int NewToughness { get; }

    public ManlandCycleBecomesPTEffect(
        Permanent target, int power, int toughness, bool expiresAtEndOfTurn = true)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
        NewPower = power;
        NewToughness = toughness;
        _expiresAtEndOfTurn = expiresAtEndOfTurn;
    }

    public override Layer Layer => Layer.PT_SetBase;

    public override Permanent? Source => _target;

    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override bool ExpiresAtEndOfTurn => _expiresAtEndOfTurn;

    public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, _target);

    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        chars.Power = NewPower;
        chars.Toughness = NewToughness;
    }

    // No Apply(PermanentCharacteristics) override: the base default dispatches
    // to Apply(CreatureCharacteristics) when the working set is a creature row.
    // ContinuousEffectsService.Compute now upgrades an animated Land to a
    // creature row (CR 613.1c) when the paired Layer-4 Creature grant applies,
    // so this set-base lands and the manland's body surfaces through combat
    // math. (A previous no-op override swallowed the P/T — removed.)

    /// <summary>
    /// Sim-only: reconstruct an identical <see cref="ManlandCycleBecomesPTEffect"/>
    /// bound to <paramref name="clonedSource"/> for the search-sandbox clone.
    /// preserves: NewPower, NewToughness, ExpiresAtEndOfTurn; target → clonedSource.
    /// </summary>
    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        // preserves: NewPower, NewToughness, ExpiresAtEndOfTurn; target → clonedSource.
        => new ManlandCycleBecomesPTEffect(
            clonedSource, NewPower, NewToughness, ExpiresAtEndOfTurn);
}

/// <summary>
/// Manland cycle — a <b>granted activated ability's</b> resolution: Layer 7c
/// <c>+P/+0</c> firebreathing pump keyed to the animated <see cref="Permanent"/>
/// (not a <see cref="Creature"/> instance). Lavaclaw Reaches animates with the
/// granted quoted ability <c>"{X}: This creature gets +X/+0 until end of turn."</c>;
/// resolving it registers this effect with <c>p = X</c> (CR 613.7c, EOT expiry
/// per CR 514.2).
///
/// <para><b>Why a Permanent-keyed pump (not <see cref="PumpUntilEndOfTurnEffect"/>).</b>
/// A manland stays a <see cref="Land"/> runtime instance while animated (the
/// engine never re-instances it as a <see cref="Creature"/>), so a pump keyed
/// by reference to a <see cref="Creature"/> would never match. This effect
/// overrides <see cref="AppliesTo(Permanent)"/> by reference to the land, and
/// writes to the <see cref="CreatureCharacteristics"/> the service produces once
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/> upgrades the
/// animated Land to a creature row (CR 613.1c) — the same shim posture as
/// <see cref="ManlandCycleBecomesPTEffect"/>.</para>
/// </summary>
public sealed class ManlandCyclePumpEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly int _power;
    private readonly int _toughness;

    public ManlandCyclePumpEffect(Permanent target, int power, int toughness)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
        _power = power;
        _toughness = toughness;
    }

    /// <summary>The +power granted (firebreathing X).</summary>
    public int Power => _power;

    /// <summary>The +toughness granted (0 for firebreathing).</summary>
    public int Toughness => _toughness;

    public override Layer Layer => Layer.PT_Modify;

    public override Permanent? Source => _target;

    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override bool ExpiresAtEndOfTurn => true;

    public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, _target);

    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        chars.Power += _power;
        chars.Toughness += _toughness;
    }

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        // preserves: Power, Toughness; target → clonedSource.
        => new ManlandCyclePumpEffect(clonedSource, _power, _toughness);
}

/// <summary>
/// Manland cycle — a <b>granted activated ability's</b> resolution: Layer 7d
/// P/T switch keyed to the animated <see cref="Permanent"/> (not a
/// <see cref="Creature"/> instance). Wandering Fumarole animates with the
/// granted quoted ability <c>"{0}: Switch this creature's power and toughness
/// until end of turn."</c>; resolving it registers this effect (CR 613.7d,
/// applies last within layer 7; EOT expiry per CR 514.2).
///
/// <para>Permanent-keyed for the same reason as
/// <see cref="ManlandCyclePumpEffect"/>: the animated manland is a
/// <see cref="Land"/> runtime instance, so a switch keyed by reference to a
/// <see cref="Creature"/> (the existing <see cref="SwitchPTEffect"/>) would
/// never match the land's creature row.</para>
/// </summary>
public sealed class ManlandCycleSwitchPTEffect : ContinuousEffect
{
    private readonly Permanent _target;

    public ManlandCycleSwitchPTEffect(Permanent target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
    }

    public override Layer Layer => Layer.PT_Switch;

    public override Permanent? Source => _target;

    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override bool ExpiresAtEndOfTurn => true;

    public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, _target);

    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        (chars.Power, chars.Toughness) = (chars.Toughness, chars.Power);
    }

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        // preserves: nothing beyond the target reference; target → clonedSource.
        => new ManlandCycleSwitchPTEffect(clonedSource);
}

/// <summary>
/// Svogthos, the Restless Tomb — the animation grants "This creature's power and
/// toughness are each equal to the number of creature cards in your graveyard."
/// An ability a resolving effect grants is not characteristic-defining
/// (CR 604.3a), so it sets power and toughness in layer 7b (CR 613.4b) with the
/// timestamp of the effect that granted it (CR 613.7a): a later set wins over
/// it, and it wins over an earlier one (#4476). The count is read live.
/// </summary>
public sealed class ManlandGraveyardCreaturesPTEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly bool _expiresAtEndOfTurn;

    public ManlandGraveyardCreaturesPTEffect(Permanent target, bool expiresAtEndOfTurn = true)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
        _expiresAtEndOfTurn = expiresAtEndOfTurn;
    }

    public override Layer Layer => Layer.PT_SetBase;

    public override Permanent? Source => _target;

    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override bool ExpiresAtEndOfTurn => _expiresAtEndOfTurn;

    public override bool AppliesTo(Creature creature) => ReferenceEquals(creature, _target);

    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        var you = _target.Controller ?? _target.Owner;
        var creatureCards = you?.Zones.Graveyard.GetCards().Count(c => CurrentTypes.HasType(c, CardType.Creature)) ?? 0;
        chars.Power = creatureCards;
        chars.Toughness = creatureCards;
    }

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        => new ManlandGraveyardCreaturesPTEffect(clonedSource, _expiresAtEndOfTurn);
}
