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
    private void BelongsTo(Permanent? owner) =>
        Counters.OnMutated = () => owner?.ActiveEffects?.BumpGeneration();

    /// <summary>CR 708.8 — this state was <paramref name="from"/>'s and is
    /// <paramref name="to"/>'s now, one permanent: what is attached to it and
    /// what it is attached to name the new object.</summary>
    internal void MoveLinks(Permanent from, Permanent to)
    {
        BelongsTo(to);
        foreach (var attached in AttachmentList) attached.LiveState.AttachedTo = to;
        if (AttachedTo?.LiveState.AttachmentList is { } onHost)
        {
            var index = onHost.IndexOf(from);
            if (index >= 0) onHost[index] = to;
        }
    }

    /// <summary>CR 122 — the counters on it.</summary>
    public CounterCollection Counters { get; private set; } = new();

    /// <summary>CR 110.5 — tapped or untapped.</summary>
    public bool IsTapped { get; internal set; }

    /// <summary>CR 708 — face down.</summary>
    public bool IsFaceDown { get; internal set; }

    /// <summary>CR 301.5 / 303.4 — what it is attached to.</summary>
    public Permanent? AttachedTo { get; internal set; }

    internal List<Permanent> AttachmentList { get; private set; } = new();

    /// <summary>The permanents attached to it.</summary>
    public IReadOnlyList<Permanent> Attachments => AttachmentList.AsReadOnly();

    /// <summary>CR 120.6 — damage marked on it.</summary>
    public int MarkedDamage { get; internal set; }

    /// <summary>CR 704.5h — it was dealt damage by a source with deathtouch.</summary>
    public bool DealtDeathtouchDamage { get; internal set; }

    /// <summary>CR 120.3 — it was dealt damage this turn.</summary>
    public bool WasDealtDamageThisTurn { get; internal set; }

    internal bool HasSummoningSickness { get; set; } = true;

    internal DateTime? EnteredBattlefieldTimestamp { get; set; }

    internal int RegenerationShields { get; set; }

    internal bool LoyaltyAbilityActivatedThisTurn { get; set; }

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

    /// <summary>CR 603.10a / 712.8a — a transforming permanent left the
    /// battlefield back face up. Set as it leaves.</summary>
    internal bool LeftWithBackFaceUp { get; set; }

    /// <summary>A copy for a simulated game. The attachment links are re-made
    /// against the copied cards (<see cref="Permanent.RelinkReferences"/>).</summary>
    internal PermanentState CopyFor(Permanent? owner)
    {
        var copy = (PermanentState)MemberwiseClone();
        copy.Counters = Counters.Copy();
        copy.BelongsTo(owner);
        copy.AttachedTo = null;
        copy.AttachmentList = new();
        return copy;
    }

    /// <summary>Point this copy's links at the copied cards for what
    /// <paramref name="source"/> was linked to.</summary>
    internal void RelinkFrom(PermanentState source, IReadOnlyDictionary<Guid, ICard> cards)
    {
        AttachedTo = source.AttachedTo is { } host && cards.TryGetValue(host.InstanceId, out var copied)
            ? (Permanent)copied
            : null;
        foreach (var attached in source.AttachmentList)
        {
            if (cards.TryGetValue(attached.InstanceId, out var card)) AttachmentList.Add((Permanent)card);
        }
    }
}
