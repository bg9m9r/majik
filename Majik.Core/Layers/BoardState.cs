using System.Collections.Immutable;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Layers;

/// <summary>
/// What <see cref="LayerEngine.Compute"/> reads besides the effects: every
/// object of the game, in every zone, as it is before any continuous effect,
/// and the players. Data only: it holds no card, player or service of a game,
/// so the same value gives the same view wherever it is computed.
/// </summary>
public sealed class BoardState
{
    private readonly Dictionary<ObjectRef, int> _index;
    private int[][]? _byZone;

    public BoardState(IEnumerable<BoardObject> objects, IEnumerable<BoardPlayer> players)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(players);
        Objects = objects.ToImmutableArray();
        Players = players.ToImmutableArray();
        _index = new Dictionary<ObjectRef, int>(Objects.Length);
        for (var i = 0; i < Objects.Length; i++)
        {
            if (!_index.TryAdd(Objects[i].Ref, i))
                throw new ArgumentException($"Object {Objects[i].Ref} is on the board twice (CR 400.1).", nameof(objects));
        }
    }

    /// <summary>Every object, in a fixed order (equal timestamps keep it).</summary>
    public ImmutableArray<BoardObject> Objects { get; }

    public ImmutableArray<BoardPlayer> Players { get; }

    /// <summary>CR 102.1 — whose turn it is; null before the first turn.</summary>
    public PlayerRef? ActivePlayer { get; init; }

    /// <summary>CR 205.3m — the creature types, which an object that is no
    /// creature and not kindred cannot have (CR 205.3d).</summary>
    public required ImmutableHashSet<CardSubtype> CreatureTypes { get; init; }

    // Rule 608.2h. Copy the last known names into the view as data.
    internal IReadOnlyDictionary<ObjectRef, ObjectNames>? DepartedNames { get; init; }

    /// <summary>The object <paramref name="reference"/> names, or null: an
    /// object that changed zones is a new object (CR 400.7) and is not found
    /// under its old reference.</summary>
    public BoardObject? Find(ObjectRef reference) =>
        _index.TryGetValue(reference, out var i) ? Objects[i] : null;

    public BoardPlayer? Find(PlayerRef player)
    {
        foreach (var p in Players)
            if (p.Ref == player) return p;
        return null;
    }

    internal int IndexOf(ObjectRef reference) => _index.TryGetValue(reference, out var i) ? i : -1;

    /// <summary>The places in <see cref="Objects"/> of the objects in <paramref name="zone"/>,
    /// in board order. Worked out once, on first use.</summary>
    internal int[] IndexesIn(ZoneType zone)
    {
        var byZone = _byZone;
        if (byZone is null)
        {
            var lists = new Dictionary<ZoneType, List<int>>();
            for (var i = 0; i < Objects.Length; i++)
            {
                if (!lists.TryGetValue(Objects[i].Zone, out var list)) lists.Add(Objects[i].Zone, list = new List<int>());
                list.Add(i);
            }
            var last = lists.Count == 0 ? -1 : lists.Keys.Max(z => (int)z);
            byZone = new int[last + 1][];
            foreach (var (key, list) in lists) byZone[(int)key] = list.ToArray();
            // Two threads may both work it out; they get the same answer.
            _byZone = byZone;
        }
        var at = (int)zone;
        return at >= 0 && at < byZone.Length && byZone[at] is { } found ? found : [];
    }
}

/// <summary>A player, as far as characteristics depend on one.</summary>
public sealed record BoardPlayer(PlayerRef Ref, int Life = 20, int SpellsCastThisTurn = 0, ValueObjects.ManaCounts Unspent = default);

/// <summary>
/// One object before any continuous effect.
/// </summary>
/// <param name="Ref">The object (CR 400.7).</param>
/// <param name="Owner">CR 108.3.</param>
/// <param name="Zone">Where it is.</param>
/// <param name="Printed">Its copiable values before any effect (CR 707.2):
/// what is printed on the card, or what the token or copy was created with,
/// as its face-up or face-down status has it (CR 708.2, 712.8). Its
/// <see cref="ObjectCharacteristics.Controller"/> is the player the object is
/// controlled by before layer 2: who it entered under or who cast it; the
/// owner off the battlefield and the stack (CR 108.4a).</param>
/// <param name="Timestamp">CR 613.7d — when it entered its zone.</param>
public sealed record BoardObject(
    ObjectRef Ref,
    PlayerRef Owner,
    ZoneType Zone,
    ObjectCharacteristics Printed,
    Timestamp Timestamp)
{
    /// <summary>The counters on it (CR 122).</summary>
    public ImmutableArray<CounterOnObject> Counters { get; init; } = ImmutableArray<CounterOnObject>.Empty;

    /// <summary>The object this Aura, Equipment or Fortification is attached to (CR 301.5, 303.4).</summary>
    public ObjectRef? AttachedTo { get; init; }

    public CardSubtype? ChosenCreatureType { get; init; }

    [Flags]
    private enum Status : byte
    {
        Tapped = 1,
        Monstrous = 2,
    }

    private readonly Status _status;

    public bool Tapped
    {
        get => (_status & Status.Tapped) != 0;
        init => _status = value ? _status | Status.Tapped : _status & ~Status.Tapped;
    }

    public bool Monstrous
    {
        get => (_status & Status.Monstrous) != 0;
        init => _status = value ? _status | Status.Monstrous : _status & ~Status.Monstrous;
    }

    /// <summary>CR 111.1 — it is a token.</summary>
    public bool IsToken { get; init; }

    /// <summary>CR 508.1k — it is an attacking creature.</summary>
    public bool Attacking { get; init; }
    public bool Blocking { get; init; }
    /// <summary>CR 506.5 — this is the only attacking creature.</summary>
    public bool AttackingAlone { get; init; }
    /// <summary>CR 509.1g, 509.4 — the current attackers this creature is blocking.</summary>
    public ImmutableArray<ObjectRef> BlockedAttackers { get; init; } = [];
    /// <summary>CR 903.3 — the card this object represents was designated as a commander.</summary>
    public bool Commander { get; init; }

    /// <summary>CR 509.1h — it is a blocked creature.</summary>
    public bool Blocked { get; init; }

    /// <summary>CR 613.2b — face down on the battlefield: no copy effect shows through.</summary>
    public bool FaceDown { get; init; }

    /// <summary>How many counters of <paramref name="kind"/> it has.</summary>
    public int CountOf(CounterType kind)
    {
        foreach (var counter in Counters)
            if (counter.Kind == kind) return counter.Count;
        return 0;
    }
}

/// <summary>
/// Counters of one kind on an object, with the stamp they were put with
/// (CR 613.7c: each counter gets a timestamp as it is put on).
/// </summary>
public sealed record CounterOnObject(CounterType Kind, int Count, Timestamp Since = default);
