using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 400.7 — everything that belongs to one object and not to the card. A card
/// holds one of these, the Zone setter replaces it on every zone change, and
/// <see cref="CarryOver"/> is the whole list of what the new object has from the
/// old one. A new piece of per-object state goes in one of these records;
/// ObjectStateClassificationTests fails on a field of a card that is not
/// classified, and on a member of a record that a zone change keeps without
/// being listed there.
/// </summary>
internal sealed class ObjectState
{
    /// <summary>Its status as a permanent (CR 110.5).</summary>
    public PermanentState? Permanent;

    /// <summary>How the spell was cast (CR 400.7d).</summary>
    public CastStamps? Cast;

    /// <summary>What holds only of a spell being cast or on the stack.</summary>
    public SpellStamps? Spell;

    /// <summary>CR 701.20. Who may see this object in a hidden zone.</summary>
    public List<HiddenZoneReveals.Grant>? Reveals;

    /// <summary>Permissions to cast or play it from where it is.</summary>
    public CastPermissions? Permissions;

    /// <summary>What holds of it in exile.</summary>
    public ExileStatus? Exile;

    /// <summary>CR 614.12 — what was chosen as it entered the battlefield.</summary>
    public ChoiceSlots? Choices;

    /// <summary>CR 602.5b — for each "activate only once each turn" ability
    /// of the object, by the ability's printed line, the turn it was last
    /// activated and how often in that turn. A new object has activated
    /// nothing (CR 400.7).</summary>
    public Dictionary<string, (int Turn, int Times)>? Activations;

    /// <summary>CR 508.1k — the last turn the object was declared as an
    /// attacker.</summary>
    public int? AttackedOnTurn;

    /// <summary>
    /// CR 400.7 — the object a zone change from <paramref name="from"/> to
    /// <paramref name="to"/> makes has no memory of <paramref name="old"/>
    /// except these. <paramref name="owner"/> is the card when it is a
    /// permanent card.
    /// </summary>
    public static ObjectState CarryOver(ObjectState old, ZoneType from, ZoneType to, Permanent? owner)
    {
        var next = new ObjectState();
        if (to == ZoneType.Stack)
        {
            // CR 400.7g — a permission to cast the card holds for the spell it
            // becomes.
            next.Permissions = old.Permissions;
            // CR 601.2a-b — what the cast has already announced: a cast from a
            // graveyard, exile or a library names its X, targets and costs
            // before the card is moved.
            next.Cast = old.Cast;
            next.Spell = old.Spell;
        }

        // CR 400.7d / 107.3m / 702.33e — the permanent knows how the spell that
        // became it was cast: X, kicker and the other costs paid, the mana
        // spent, and where it was cast from.
        if (from == ZoneType.Stack && to == ZoneType.Battlefield) next.Cast = old.Cast;

        // CR 715.3d — an Adventure that resolves is exiled, and may be cast
        // from there.
        if (from == ZoneType.Stack && to == ZoneType.Exile) next.Permissions = old.Spell?.PermissionOnceExiled;

        // CR 614.12 — a choice made as the object enters is made before it
        // lands, and is the permanent's. It ends with the permanent.
        if (to == ZoneType.Battlefield) next.Choices = old.Choices;

        if (owner is not null && old.Permanent is { } was)
        {
            next.Permanent = PermanentCarryOver(was, from, to, owner);
        }

        return next;
    }

    // What is set on a permanent card before it lands: face down (CR 708.3-4),
    // tapped (CR 110.5b, 614.1c), the loyalty of the planeswalker it enters as a
    // copy of (CR 707.2) and, from the stack, the Aura's target (CR 303.4a,
    // 608.3c) and the evoke and blitz costs of that cast (CR 702.74a, 702.152a).
    private static PermanentState? PermanentCarryOver(PermanentState was, ZoneType from, ZoneType to, Permanent owner)
    {
        if (to == ZoneType.Stack)
        {
            return was.IsFaceDown
                ? new PermanentState(owner) { IsFaceDown = true, FaceDownId = was.FaceDownId }
                : null;
        }

        if (to != ZoneType.Battlefield) return null;

        var resolved = from == ZoneType.Stack;
        return new PermanentState(owner)
        {
            IsFaceDown = was.IsFaceDown,
            // CR 708.4 — the permanent a face-down spell becomes is known by
            // the id the spell had.
            FaceDownId = was.FaceDownId,
            IsTapped = was.IsTapped,
            LoyaltyBody = was.LoyaltyBody,
            Host = resolved ? was.Host : null,
            PlayerHost = resolved ? was.PlayerHost : null,
            EvokeWasPaid = resolved && was.EvokeWasPaid,
            BlitzWasPaid = resolved && was.BlitzWasPaid,
        };
    }

    /// <summary>A copy for the same card in the same game, with its links to other objects
    /// (CR 732.1: what it was before an action that may be undone).</summary>
    public ObjectState CopyInPlace(Permanent? owner)
    {
        var copy = CopyFor(owner);
        copy.Reveals = Reveals;
        copy.Permanent = owner is null ? null : Permanent?.CopyInPlace(owner);
        return copy;
    }

    /// <summary>A copy for a simulated game (<paramref name="owner"/> is the
    /// copied card when it is a permanent card).</summary>
    public ObjectState CopyFor(Permanent? owner) => new()
    {
        Permanent = owner is null ? null : Permanent?.CopyFor(owner),
        Cast = Cast?.Copy(),
        Spell = Spell?.Copy(),
        Permissions = Permissions?.Copy(),
        Exile = Exile?.Copy(),
        Choices = Choices?.Copy(),
        Activations = Activations is null ? null : new(Activations),
        AttackedOnTurn = AttackedOnTurn,
    };
}

/// <summary>CR 400.7d — how the spell was cast. Each member is documented on the
/// <see cref="Card"/> property of the same name.</summary>
internal sealed class CastStamps
{
    public IReadOnlyList<ManaColor>? PendingCastColors;
    public IReadOnlyDictionary<ManaColor, int>? PendingCastColorCounts;
    public int TotalManaSpentThisCast;
    public int? PendingDelveExiledCount;
    public bool WasKicked;
    public int TimesKicked;
    public bool WasBargained;
    public bool WasOffspringPaid;
    public bool WasCastForSurge;
    public bool HasGiftPromised;
    public bool WasCastForMadnessCost;
    public bool WasCast;
    public bool WasCastFromHand;
    public bool WasCastFromLibrary;
    public bool WasCastFromGraveyard;
    public bool WasCastForEscape;
    public bool WasCastFromSuspend;
    public bool WasPlacedFromLibrary;

    public CastStamps Copy() => (CastStamps)MemberwiseClone();
}

/// <summary>What holds only of a spell being cast or on the stack.</summary>
internal sealed class SpellStamps
{
    public SpellFace? CastFace;
    public IReadOnlyList<IReadOnlyList<object>>? PendingCastTargets;
    public bool PendingCastUncounterable;
    public bool ReturnToHandOnResolution;
    public bool ExileOnResolution;
    public bool ShuffleIntoLibraryOnResolution;

    /// <summary>CR 715.3d — what the card may do once this spell has put it
    /// into exile.</summary>
    public CastPermissions? PermissionOnceExiled;

    public SpellStamps Copy()
    {
        var copy = (SpellStamps)MemberwiseClone();
        copy.PermissionOnceExiled = PermissionOnceExiled?.Copy();
        return copy;
    }
}

/// <summary>Permissions to cast or play the card from where it is.</summary>
internal sealed class CastPermissions
{
    public ManaCost? RuntimeFlashbackCost;
    public ManaCost? RuntimeMiracleCost;
    public ManaCost? RuntimeGraveyardCastCost;
    public Player? RuntimeExileCastAllowedCaster;
    public ManaCost? RuntimeExileCastCost;
    public bool RuntimeExileCastSpendAsAnyColor;
    public bool RuntimeExileCastIsMadness;
    public Player? RuntimeExileLandPlayAllowedPlayer;
    public Player? RuntimeGraveyardNonOwnerCastAllowedCaster;
    public ManaCost? RuntimeGraveyardNonOwnerCastCost;
    public bool RuntimeGraveyardNonOwnerCastAnyTypeMana;
    public ManaCost? RuntimeEscapeCost;
    public int? RuntimeEscapeExileCount;
    public bool MayPlayFromGraveyard;

    public CastPermissions Copy() => (CastPermissions)MemberwiseClone();
}

/// <summary>What holds of the card in exile (CR 406.3, 702.62b). What it was
/// exiled with is a link between two objects and is the game's
/// (<see cref="ExileLinks"/>).</summary>
internal sealed class ExileStatus
{
    public bool ExiledFaceDown;
    public Player[]? FaceDownLookers;

    /// <summary>See <see cref="Card.FaceDownId"/>.</summary>
    public Guid? FaceDownId;
    public int? SuspendTimeCounters;

    /// <summary>CR 122.1 — a void counter (Dauthi Voidwalker). It is on this
    /// object only; the card that leaves exile is a new object without it
    /// (CR 400.7, 122.2).</summary>
    public bool VoidCounter;

    public ExileStatus Copy() => (ExileStatus)MemberwiseClone();
}

/// <summary>CR 614.12 — the choices a permanent can have made as it entered, one
/// typed slot for each kind.</summary>
internal sealed class ChoiceSlots
{
    /// <summary>A creature type (CR 205.3m): Cavern of Souls, Plague Engineer.</summary>
    public string? CreatureType;

    /// <summary>A card name (CR 201.3): Pithing Needle, Meddling Mage.</summary>
    public string? CardName;

    /// <summary>A color (CR 105.1): Coldsteel Heart, Utopia Sprawl.</summary>
    public ManaColor? Color;

    /// <summary>A card type (CR 205.2a): Cloud Key.</summary>
    public CardType? CardType;

    /// <summary>Another creature: Dauntless Bodyguard.</summary>
    public ObjectRef? Creature;

    /// <summary>A player: Trespasser's Curse.</summary>
    public Player? Player;

    public ChoiceSlots Copy() => (ChoiceSlots)MemberwiseClone();
}
