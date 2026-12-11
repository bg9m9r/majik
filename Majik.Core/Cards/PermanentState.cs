using Majik.Core.Counters;

namespace Majik.Core.Cards;

/// <summary>
/// CR 110.5 / 400.7 — everything that belongs to one object on the battlefield
/// and not to the card: the permanent part of the card's
/// <see cref="ObjectState"/>, replaced with it on every zone change, so a member
/// added here is reset without being listed anywhere. The one that left the
/// battlefield is kept in that object's <see cref="ObjectSnapshot"/> (CR 603.10a,
/// 608.2h): "dies" and "leaves the battlefield" abilities, and effects that ask
/// about the object that left, read it there.
/// </summary>
public sealed class PermanentState
{
    /// <param name="owner">The permanent whose state this is; null for the empty
    /// state of an object that was never one.</param>
    internal PermanentState(Permanent? owner)
    {
        BelongsTo(owner);
    }

    // CR 613 — counter mutations gate layered effects; invalidate the
    // memoization cache whenever the bag changes.
    private void BelongsTo(Permanent? owner)
    {
        Counters.OnMutated = () => owner?.ActiveEffects?.BumpGeneration();
        // CR 613.7c — its counters are stamped by its game's authority.
        Counters.Stamps = () => Majik.Core.Game.TimestampAuthority.For(owner);
    }

    /// <summary>CR 708.8 — this state was <paramref name="from"/>'s and is
    /// <paramref name="to"/>'s now, one permanent: what is attached to it and
    /// what it is attached to name the new object.</summary>
    internal void MoveLinks(Permanent from, Permanent to)
    {
        BelongsTo(to);
        foreach (var attached in Attachments) attached.LiveState.Host = TrackedObject.Of(to);
        if (AttachedTo?.LiveState.AttachmentList is { } onHost)
        {
            var index = onHost.FindIndex(a => ReferenceEquals(a.Card, from));
            if (index >= 0) onHost[index] = TrackedObject.Of(to)!;
        }
    }

    /// <summary>CR 610.3 - second one-shot effects created when a card was exiled
    /// until this object leaves the battlefield.</summary>
    internal List<Primitives.DepartureHold>? ReturnsOnDeparture { get; set; }

    /// <summary>CR 122 — the counters on it.</summary>
    public CounterCollection Counters { get; private set; } = new();

    /// <summary>CR 110.5 — tapped or untapped.</summary>
    public bool IsTapped { get; internal set; }

    /// <summary>CR 708 — face down.</summary>
    public bool IsFaceDown { get; internal set; }

    internal bool IsFlipped { get; set; }
    internal int UnlockedDoorBits { get; set; }
    internal Guid? BattleProtectorId { get; set; }

    /// <summary>CR 719.3b — the solved designation: not an ability and no copiable value.</summary>
    internal bool IsSolved { get; set; }

    /// <summary>See <see cref="Card.FaceDownId"/>. Set exactly while
    /// <see cref="IsFaceDown"/> is.</summary>
    internal Guid? FaceDownId { get; set; }

    /// <summary>CR 301.5 / 303.4 — the object it is attached to: that object,
    /// never a later one of the same card (CR 400.7).</summary>
    internal TrackedObject? Host { get; set; }
    internal TrackedObject? EnchantOnly { get; set; }
    internal Players.Player? PlayerHost { get; set; }

    /// <summary>Rule 303.4. An Aura can enchant a player or a card outside the battlefield.</summary>
    public object? Enchanted => _asItEnded is { } ended ? ended.Host : (object?)PlayerHost ?? Host?.Current;

    /// <summary>
    /// CR 301.5 / 303.4 — what it is attached to. Null once that object has
    /// left the battlefield: nothing takes the link off by hand, it names an
    /// object that is gone, and state-based actions deal with the Aura,
    /// Equipment or Fortification (CR 704.5m, 704.5n). For an object that has
    /// ended, what it was attached to as it last existed (CR 608.2h).
    /// </summary>
    public Permanent? AttachedTo => Enchanted as Permanent;

    // Each names the attached object, so one that has left is not attached.
    internal List<TrackedObject> AttachmentList { get; private set; } = new();

    /// <summary>The permanents attached to it; for an object that has ended,
    /// the ones attached as it last existed (CR 608.2h).</summary>
    public IReadOnlyList<Permanent> Attachments
    {
        get
        {
            if (_asItEnded is { } ended) return ended.Attachments;
            if (AttachmentList.Count == 0) return Array.Empty<Permanent>();
            var attached = new List<Permanent>(AttachmentList.Count);
            foreach (var each in AttachmentList)
            {
                if (each.Current is Permanent still) attached.Add(still);
            }

            return attached;
        }
    }

    // CR 603.10a — the links of an object that has ended, as they were when it
    // ended: its last known information does not change with what happens to
    // the other objects afterwards.
    private (object? Host, ObjectRef? HostRef, IReadOnlyList<Permanent> Attachments)? _asItEnded;

    // CR 400.7: the returned card is a new object, even if this link remembers the old host.
    internal Permanent? CurrentHost => _asItEnded is { } ended
        ? ended.Host is Permanent host && host.Ref == ended.HostRef ? host : null
        : Host?.Current as Permanent;

    internal void EndLinks() => _asItEnded = (Enchanted, AttachedTo?.Ref, Attachments);

    /// <summary>What it names as attached to it no longer is one (the object
    /// left, or was attached elsewhere).</summary>
    internal void ForgetAttachment(Permanent attached) =>
        AttachmentList.RemoveAll(a => ReferenceEquals(a.Card, attached));

    /// <summary>CR 120.6 — damage marked on it.</summary>
    public int MarkedDamage { get; internal set; }

    /// <summary>CR 704.5h — it was dealt damage by a source with deathtouch.</summary>
    public bool DealtDeathtouchDamage { get; internal set; }

    /// <summary>CR 120.3 — it was dealt damage this turn.</summary>
    public bool WasDealtDamageThisTurn { get; internal set; }

    internal bool HasSummoningSickness { get; set; } = true;

    internal int RegenerationShields { get; set; }

    internal bool LoyaltyAbilityActivatedThisTurn { get; set; }

    /// <summary>See <see cref="Permanent.ExertedThisTurn"/>.</summary>
    internal bool ExertedThisTurn { get; set; }

    /// <summary>CR 711 — the printed loyalty of the planeswalker face or copied
    /// card a non-planeswalker permanent has.</summary>
    internal int? LoyaltyBody { get; set; }

    /// <summary>CR 702.74a — its evoke cost was paid.</summary>
    public bool EvokeWasPaid { get; internal set; }

    /// <summary>CR 702.152a — its blitz cost was paid.</summary>
    public bool BlitzWasPaid { get; internal set; }

    internal bool CanAttackAsThoughItDidntHaveDefenderThisTurn { get; set; }

    /// <summary>CR 701.31 — it is monstrous.</summary>
    public bool IsMonstrous { get; internal set; }

    /// <summary>Its power as it last existed on the battlefield (CR 608.2h).
    /// Set as it leaves; null while it is there, and for a noncreature.</summary>
    public int? Power { get; internal set; }

    /// <summary>Toughness companion to <see cref="Power"/>.</summary>
    public int? Toughness { get; internal set; }

    /// <summary>CR 201.2a, 608.2h — the names it had as it last existed on the battlefield. Set as it leaves.</summary>
    internal IReadOnlyList<string>? LeftWithNames { get; set; }

    /// <summary>CR 603.10a — the triggered abilities that layer 6 effects had given
    /// it as it last existed on the battlefield. Set as it leaves, before any
    /// grant is taken off it: the leaves-the-battlefield abilities among them
    /// look back at this move, which is announced after its grants have ended
    /// (CR 400.7).</summary>
    internal IReadOnlyList<Majik.Core.Effects.GrantedTrigger> GrantedTriggers { get; set; } = [];

    /// <summary>CR 603.10a, 613.1f — the abilities on the card that it did not have as it left the
    /// battlefield; null for none. Set as it leaves.</summary>
    internal IReadOnlySet<Majik.Core.Abilities.IAbility>? LostAbilities { get; set; }

    /// <summary>CR 603.10a / 712.8a — a transforming permanent left the
    /// battlefield back face up. Set as it leaves.</summary>
    internal bool LeftWithBackFaceUp { get; set; }

    /// <summary>CR 603.10a, 716.2b — the level of a Class as it left the battlefield; 1 for a permanent with
    /// none (716.2d). Set as it leaves.</summary>
    internal int LeftAtClassLevel { get; set; } = 1;

    /// <summary>A copy for a simulated game. The attachment links are re-made
    /// against the copied cards (<see cref="Permanent.RelinkReferences"/>).</summary>
    internal PermanentState CopyFor(Permanent? owner)
    {
        var copy = (PermanentState)MemberwiseClone();
        copy.Counters = Counters.Copy();
        copy.BelongsTo(owner);
        copy.Host = null;
        copy.AttachmentList = new();
        // Ability objects of the live game's triggers: a copy of the game keeps none.
        copy.GrantedTriggers = [];
        copy.LostAbilities = null;
        copy.LeftWithNames = LeftWithNames is null ? null : [.. LeftWithNames];
        return copy;
    }

    /// <summary>A copy for the same permanent in the same game: every link stays.</summary>
    internal PermanentState CopyInPlace(Permanent owner)
    {
        var copy = (PermanentState)MemberwiseClone();
        copy.Counters = Counters.Copy();
        copy.BelongsTo(owner);
        copy.AttachmentList = [.. AttachmentList];
        return copy;
    }

    /// <summary>Point this copy's links at the copied cards for what
    /// <paramref name="source"/> was linked to.</summary>
    internal void RelinkFrom(PermanentState source, Func<Card, Card> copyOf, IReadOnlyDictionary<Players.Player, Players.Player> players)
    {
        Host = source.Host?.CopyFor(copyOf);
        EnchantOnly = source.EnchantOnly?.CopyFor(copyOf);
        PlayerHost = source.PlayerHost is { } seat ? players[seat] : null;
        foreach (var attached in source.AttachmentList) AttachmentList.Add(attached.CopyFor(copyOf));
        if (source._asItEnded is { } ended)
        {
            _asItEnded = (
                ended.Host switch { Card host => copyOf(host), Players.Player player => players[player], _ => null },
                ended.HostRef,
                ended.Attachments.Select(a => (Permanent)copyOf(a)).ToList());
        }
    }
}
