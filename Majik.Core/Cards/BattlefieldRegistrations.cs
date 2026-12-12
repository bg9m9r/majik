using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// What a card puts into the game's services only while it is on the
/// battlefield: a static ability's continuous effect (CR 611.3a), a
/// replacement effect that applies while it is in play (CR 614), a rules
/// restriction (Teferi's sorcery-speed casting, CR 307.1 / 117.1a).
///
/// The card owns the lifetime. <see cref="Card.Zone"/> is the one place every
/// zone move goes through (ZoneService and every direct move set it), so the
/// registrations are made when the card enters the battlefield and undone
/// when it leaves for any zone (graveyard, exile, hand, library, stack),
/// whatever moved it. A card that comes back is a new object (CR 400.7) and
/// registers afresh. A control change (CR 108.4, 110.2) undoes and redoes
/// them, so a registration that reads the controller reads the new one. A
/// factory therefore cannot forget to remove what it registered.
/// </summary>
internal sealed class BattlefieldRegistrations
{
    private readonly List<Entry> _entries = new();

    /// <summary>How many registrations are made right now (guard tests).</summary>
    internal int ActiveCount => _entries.Count(e => e.IsActive);

    internal int Count => _entries.Count;

    /// <summary>What was registered, as it was handed in: a copy effect makes the same registrations for the permanent that is the copy (CR 707.2).</summary>
    internal IReadOnlyList<Entry> Made => _entries;

    internal void Remove(Entry entry) => _entries.Remove(entry);

    internal void Add(Entry entry, bool onBattlefield, int upFace)
    {
        _entries.Add(entry);
        if (onBattlefield && entry.IsOnFace(upFace)) entry.Activate();
    }

    /// <summary>Carry a registration as it stands. Its effect, if active, has already been restored.</summary>
    internal void Import(Entry entry) => _entries.Add(entry);

    /// <summary>
    /// #4441 — the registrations a simulated copy of the card keeps: its casting
    /// restrictions (CR 601.3), made or not as they are on this card; null when
    /// it has none. The caller rebinds them to the copy
    /// (<see cref="Card.CarryCastingRestrictionsFrom"/>).
    /// </summary>
    internal BattlefieldRegistrations? CastingRestrictionsOnly()
    {
        BattlefieldRegistrations? carried = null;
        foreach (var e in _entries)
            if (e.RestrictsCasting) (carried ??= new BattlefieldRegistrations())._entries.Add(e);
        return carried;
    }

    internal void OnZoneChanged(ZoneType from, ZoneType to, int upFace)
    {
        if (from == to) return;
        if (from == ZoneType.Battlefield) foreach (var e in _entries) e.Deactivate();
        if (to == ZoneType.Battlefield) SyncFace(upFace);
    }

    internal void SyncFace(int upFace)
    {
        foreach (var entry in _entries)
            if (!entry.IsOnFace(upFace)) entry.Deactivate();
        foreach (var entry in _entries)
            if (entry.IsOnFace(upFace)) entry.Activate();
    }

    internal void OnControllerChanged()
    {
        foreach (var e in _entries)
        {
            if (!e.IsActive) continue;
            e.Deactivate();
            e.Activate();
        }
    }

    internal sealed class Entry(Func<Action> register, bool restrictsCasting, int? faceOrdinal = null)
    {
        private Action? _undo;

        public Func<Action> Register { get; } = register;

        public bool RestrictsCasting { get; } = restrictsCasting;

        // The registration's undo must refer to the same effect the simulation cloned.
        internal bool RebindAfterEffects { get; init; }

        public bool IsActive => _undo is not null;
        internal Definitions.FrameDef? PrintedFrame { get; init; }
        internal int? FaceOrdinal { get; set; } = faceOrdinal;
        internal Permanent? CopiedFlipSource { get; init; }
        public bool IsOnFace(int ordinal) => FaceOrdinal is null || ordinal >= 0
            && FaceOrdinal == (CopiedFlipSource is { } source ? source.IsFlipped ? 1 : 0 : ordinal);

        internal Effects.CopyGifts? FromCopy { get; set; }

        public void Activate() => _undo ??= FromCopy is { } copy ? copy.RegisterOnBattlefield(Register) : Register();

        public void Deactivate()
        {
            var undo = _undo;
            _undo = null;
            undo?.Invoke();
        }
    }
}
