using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.Layers;

/// <summary>
/// CR 611 — what a continuous effect does, as data: which objects it affects
/// and one <see cref="LayerPart"/> for each layer or sublayer it applies in
/// (CR 613.6). "Becomes a 3/3 Elemental creature with haste" is one definition
/// with three parts (layers 4, 6 and 7b); the sublayer of a part is its type,
/// so nothing can put a part in the wrong one.
/// </summary>
public sealed record ContinuousEffectDef
{
    /// <param name="affects">The objects the effect applies to, evaluated in
    /// the view under construction when the effect's first part applies
    /// (CR 613.6). It must be a selector that reads that view
    /// (<see cref="Selector.ReadsCharacteristicsView"/>).</param>
    /// <param name="parts">At least one.</param>
    /// <param name="duration">How long the effect lasts.</param>
    public ContinuousEffectDef(Selector affects, ImmutableArray<LayerPart> parts, DurationDef duration)
    {
        Affects = affects ?? throw new ArgumentNullException(nameof(affects));
        Duration = duration ?? throw new ArgumentNullException(nameof(duration));
        if (!affects.ReadsCharacteristicsView)
            throw new ArgumentException(
                "A continuous effect's affected set is read from the view under construction (CR 613.6): "
                + "use Selector.Source, AttachedTo, Permanents, CardsIn or the static Custom, not a selector that reads the live game.",
                nameof(affects));
        if (parts.IsDefaultOrEmpty)
            throw new ArgumentException("A continuous effect has at least one part.", nameof(parts));
        Parts = parts;
        ManaRead = ManaPoolRead.Of(this);
    }

    /// <summary>A definition with <paramref name="parts"/>, as a static ability
    /// has it: for as long as the ability exists (CR 611.3a).</summary>
    public static ContinuousEffectDef Of(Selector affects, params LayerPart[] parts) =>
        new(affects, parts.ToImmutableArray(), DurationDef.WhileAbilityExists);

    internal ManaPoolRead ManaRead { get; }

    public Selector Affects { get; }

    public ImmutableArray<LayerPart> Parts { get; }

    public DurationDef Duration { get; }

    public bool Equals(ContinuousEffectDef? other) =>
        other is not null && Affects.Equals(other.Affects) && Duration.Equals(other.Duration)
        && Parts.SequenceEqual(other.Parts);

    public override int GetHashCode() => HashCode.Combine(Affects, Duration, Parts.Length);
}

/// <summary>
/// CR 611.2a, 611.3a — how long a continuous effect lasts, as the card states
/// it. <see cref="LayerEngine.Compute"/> does not read it: it is given the
/// effects in force. The service binds a conditional duration when the
/// effect is created. Time-based expiries use <see cref="ExpiresAt"/>.
/// </summary>
public abstract record DurationDef
{
    private protected DurationDef() { }

    /// <summary>CR 611.3a — a static ability's effect: for as long as the
    /// object has the ability, where the ability functions.</summary>
    public static DurationDef WhileAbilityExists { get; } = new WhileAbilityExistsDuration();

    /// <summary>CR 514.2 — "until end of turn".</summary>
    public static DurationDef UntilEndOfTurn { get; } = new UntilEndOfTurnDuration();

    /// <summary>CR 611.2b — "until your next turn".</summary>
    public static DurationDef UntilYourNextTurn { get; } = new UntilYourNextTurnDuration();

    /// <summary>CR 611.2a — no duration stated: until the game ends, or the
    /// objects it applies to are gone (CR 400.7).</summary>
    public static DurationDef Indefinite { get; } = new IndefiniteDuration();

    /// <summary>"… until you lose control of it" (CR 611.2b, 702.62a): once
    /// another player controls the object the effect has ended for good.</summary>
    public static DurationDef UntilYouLoseControl { get; } = new UntilYouLoseControlDuration();

    /// <summary>CR 611.2b: all terms must hold continuously from resolution.</summary>
    public sealed record Conditional : DurationDef
    {
        public Conditional(IEnumerable<DurationCondition> conditions, string? sourceWords = null)
        {
            Conditions = conditions.ToImmutableArray();
            if (Conditions.IsEmpty) throw new ArgumentException("A duration needs a condition.", nameof(conditions));
            SourceWords = sourceWords;
        }

        public ImmutableArray<DurationCondition> Conditions { get; }

        // Self-reference as printed by the reader. The engine binds by DurationObject.
        public string? SourceWords { get; }

        public bool Equals(Conditional? other) =>
            other is not null && SourceWords == other.SourceWords && Conditions.SequenceEqual(other.Conditions);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(SourceWords);
            foreach (var condition in Conditions) hash.Add(condition);
            return hash.ToHashCode();
        }
    }

    private sealed record WhileAbilityExistsDuration : DurationDef;
    private sealed record UntilEndOfTurnDuration : DurationDef;
    private sealed record UntilYourNextTurnDuration : DurationDef;
    private sealed record IndefiniteDuration : DurationDef;
    private sealed record UntilYouLoseControlDuration : DurationDef;
}

/// <summary>
/// When an effect in a game ends: its <see cref="DurationDef"/> made concrete
/// as the effect was created.
/// </summary>
public abstract record ExpiresAt
{
    private protected ExpiresAt() { }

    /// <summary>It does not end by time.</summary>
    public static ExpiresAt Never { get; } = new NeverExpires();

    /// <summary>CR 514.2 — in the cleanup step of turn <paramref name="turnNumber"/>.</summary>
    public static ExpiresAt EndOfTurn(int turnNumber) => new AtEndOfTurn(turnNumber);

    /// <summary>CR 611.2b — as <paramref name="player"/>'s next turn begins.</summary>
    public static ExpiresAt NextTurnOf(PlayerRef player) => new AtNextTurnOf(player);

    private sealed record NeverExpires : ExpiresAt;

    public sealed record AtEndOfTurn(int TurnNumber) : ExpiresAt;

    public sealed record AtNextTurnOf(PlayerRef Player) : ExpiresAt;
}

/// <summary>
/// A continuous effect in a game that a resolving spell or ability created
/// (CR 611.2): its definition, where it came from, who controls it and when it
/// was created. The effect of a static ability is not one of these: it exists
/// while an object has the ability, so <see cref="LayerEngine"/> finds it in
/// the object's abilities (<see cref="AbilityDef.Static"/>).
/// </summary>
public sealed record ActiveEffect
{
    /// <param name="Def">What it does.</param>
    /// <param name="Source">The spell or permanent whose spell or ability created it.</param>
    /// <param name="Controller">The controller of that spell or ability: "you" in the definition.</param>
    /// <param name="Timestamp">CR 613.7b — when it was created.</param>
    /// <param name="Locked">CR 611.2c — the objects it affects, fixed as it was
    /// created, when it changes characteristics; null for an effect whose set is
    /// not locked in, which is read from <see cref="ContinuousEffectDef.Affects"/>.
    /// An object that has changed zones since is a new object and is not affected
    /// (CR 400.7).</param>
    /// <param name="Expiry">When it ends.</param>
    public ActiveEffect(
        ContinuousEffectDef Def,
        ObjectRef Source,
        PlayerRef Controller,
        Timestamp Timestamp,
        ImmutableArray<ObjectRef>? Locked,
        ExpiresAt Expiry)
    {
        this.Def = Def ?? throw new ArgumentNullException(nameof(Def));
        if (Def.Parts.Any(p => p is LayerPart.PtCda))
            throw new ArgumentException(
                "Layer 7a holds characteristic-defining abilities only (CR 613.4a); an effect a spell or ability created sets power and toughness in 7b.",
                nameof(Def));
        this.Source = Source;
        this.Controller = Controller;
        this.Timestamp = Timestamp;
        this.Locked = Locked;
        this.Expiry = Expiry ?? throw new ArgumentNullException(nameof(Expiry));
    }

    public ContinuousEffectDef Def { get; }
    public ObjectRef Source { get; }
    public PlayerRef Controller { get; }
    public Timestamp Timestamp { get; }
    public ImmutableArray<ObjectRef>? Locked { get; }
    public ExpiresAt Expiry { get; }
}
