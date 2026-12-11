using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.Cards;

/// <summary>
/// #4417 — the one place that says which face of a transforming double-faced
/// card is up. With its back face up a permanent has only the back face's
/// characteristics (CR 712.8e): <see cref="Name"/>, the type line, the colours
/// (<see cref="CardColors.GetColors"/>), power and toughness and
/// <see cref="Abilities"/> all read it here. Its mana value is still the front
/// face's. Anywhere but the battlefield it is its front face (CR 712.8a).
/// </summary>
public partial class Card
{
    internal void StampFaceChange() =>
        StampAgain(Game.TimestampAuthority.For(this).ForATransformedPermanent());

    internal void SyncFaceRegistrations()
    {
        if (Zone == Zones.ZoneType.Battlefield) _battlefieldRegistrations?.SyncFace(BattlefieldFaceOrdinal);
    }

    private int BattlefieldFaceOrdinal => this is Permanent { IsFaceDown: true } ? -1 : UpFaceOrdinal;

    // The abilities printed on one face only; every other ability (printed on
    // both, or granted by an effect) is there whichever face is up.
    private Dictionary<IAbility, FaceParagraph?>? _frontFaceAbilities;
    private Dictionary<IAbility, FaceParagraph?>? _backFaceAbilities;

    /// <summary>The back face while it is up, else null.</summary>
    public BackFaceCharacteristics? UpBackFace =>
        _mdfcState is { IsBackFace: true } state ? state.BackFaceCharacteristics : null;

    // CR 712.8a, 712.8d-e — one face's name, never the two joined (a card may
    // be built under the card data's "Front // Back" name).
    private string? TransformingFaceName =>
        _mdfcState is { BackFaceCharacteristics: not null } state ? state.ActiveFaceName : null;

    // CR 712.8e, 202.3b — a back face has no mana cost, but a transforming
    // permanent's mana value is its front face's: all generic, so it adds
    // nothing to devotion or colour.
    private (string Text, ValueObjects.ManaCost Value)? BackFaceUpCost
    {
        get
        {
            if (UpBackFace is null) return null;
            var text = $"{{{(_splitCombinedCost?.Value ?? _printedManaCostValue).TotalValue}}}";
            return (text, ValueObjects.ManaCost.Parse(text));
        }
    }

    /// <summary>Attach an ability printed on the front face only.</summary>
    public void AddFrontFaceAbility(IAbility ability) => AddFaceAbility(0, ability);

    /// <summary>Attach an ability printed on the back face only.</summary>
    public void AddBackFaceAbility(IAbility ability) => AddFaceAbility(1, ability);

    internal void AddFaceAbility(int ordinal, IAbility ability, FaceParagraph? paragraph = null)
    {
        if (ordinal is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(ordinal));
        AddAbility(ability);
        MarkAbilityFace(ordinal, ability, paragraph);
    }

    internal void MarkAbilityFace(int ordinal, IAbility ability, FaceParagraph? paragraph = null)
    {
        var face = ordinal switch
        {
            0 => _frontFaceAbilities ??= new(),
            1 => _backFaceAbilities ??= new(),
            _ => throw new ArgumentOutOfRangeException(nameof(ordinal)),
        };
        if (paragraph.HasValue) face[ability] = paragraph;
        else face.TryAdd(ability, null);
    }

    internal IEnumerable<IAbility> PrintedAbilitiesOnFace(int ordinal, FaceParagraph? paragraph = null)
    {
        var printed = ordinal == 0 ? _frontFaceAbilities : _backFaceAbilities;
        if (printed is null) return [];
        return AbilitiesOfEveryFace.Where(ability => printed.TryGetValue(ability, out var source)
            && (paragraph is null || source == paragraph));
    }

    internal bool HasAbilitiesOnFace(int ordinal) =>
        (ordinal == 0 ? _frontFaceAbilities : _backFaceAbilities) is { Count: > 0 };

    internal int UpFaceOrdinal => PrintedDefinition?.Layout == Layout.Flip
        ? this is Permanent { IsFlipped: true } ? 1 : 0
        : _mdfcState?.IsBackFace == true ? 1 : 0;

    private Dictionary<IAbility, FaceParagraph?>.KeyCollection? HiddenFaceAbilities =>
        UpFaceOrdinal == 1 ? _frontFaceAbilities?.Keys : _backFaceAbilities?.Keys;

    // CR 716.2a, 719.3c: the abilities printed in a section, each with what the permanent must be to have it.
    private Dictionary<IAbility, SectionGate>? _sectionAbilities;
    private List<Effects.ConditionalSelfGrant>? _selfGrants;

    private Effects.ContinuousEffectsService? SelfGrantService(Permanent permanent) =>
        permanent.ActiveEffects ?? (Controller ?? Owner)?.Game?.Services.Effects;

    internal bool HasStaticSelfGrant(Effects.ConditionalSelfGrant grant) =>
        this is Permanent { IsFaceDown: false } && _abilities.Contains(grant) && IsOnShownFace(grant);

    internal bool HasAttachedAbility(IAbility ability)
    {
        if (this is Permanent { ActiveEffects: { } effects } permanent) effects.SyncSelfAbilityGrants(permanent);
        return _abilities.Contains(ability) && IsOnUpFace(ability);
    }

    internal void GateAbility(IAbility ability, SectionGate gate) => (_sectionAbilities ??= new())[ability] = gate;

    private bool IsInAnOpenSection(IAbility ability) =>
        _sectionAbilities?.TryGetValue(ability, out var gate) != true
        || this is Permanent p && gate.Holds(p.ClassState?.CurrentLevel ?? 1, p.IsSolved);

    // CR 707.8: a single-faced object copying a double-faced permanent supplies only its up face.
    internal void KeepOnlyUpFace()
    {
        if (HiddenFaceAbilities is { } hidden)
            foreach (var ability in hidden) RemoveAbility(ability);
        _frontFaceAbilities = _backFaceAbilities = null;
        MdfcState = null;
    }

    /// <summary>The abilities of both faces, for wiring that must outlive a
    /// transform (trigger registration). Game rules read
    /// <see cref="Abilities"/>.</summary>
    internal IReadOnlyList<IAbility> AbilitiesOfEveryFace
    {
        get
        {
            if (_pendingBehaviour is not null) MaterializeBehaviour();
            return _abilitiesView ??= _abilities.AsReadOnly();
        }
    }

    /// <summary>The abilities of the face that is up, whether or not an effect has taken them: what the
    /// layers start from and what is copied (CR 707.2). Game rules read <see cref="Abilities"/>.</summary>
    internal IReadOnlyList<IAbility> AbilitiesOnUpFace
    {
        get
        {
            if (_pendingBehaviour is not null) MaterializeBehaviour();
            if (HiddenFaceAbilities is not null || _sectionAbilities is not null
                || (_selfGrants is { Count: > 0 } && this is Permanent { ActiveEffects.HasRegisteredCopyEffect: true })
                || _abilities.Any(a => CopiedFlipFace(a) is not null || a is Abilities.TriggeredAbility { RoomDoorOrdinal: not null }))
                return _abilities.Where(IsOnShownFace).ToList().AsReadOnly();
            return _abilitiesView ??= _abilities.AsReadOnly();
        }
    }

    private static int? CopiedFlipFace(IAbility ability) => ability switch
    {
        ActivatedAbility activated => activated.CopiedFlipFace,
        TriggeredAbility triggered => triggered.CopiedFlipFace,
        Effects.ConditionalSelfGrant grant => grant.CopiedFlipFace,
        _ => null,
    };

    /// <summary>False when the card does not have <paramref name="ability"/> now: it is printed on the
    /// face that is not up, in a section that is not open, or the permanent has lost it (CR 613.1f). Asked
    /// by everything that uses an ability it already holds: triggering, activating, mana and loyalty.</summary>
    internal bool IsOnUpFace(IAbility ability)
    {
        // A retained reference to the child is usable only while the layer-six grant attaches it.
        if (ability is ActivatedAbility { RequiresAttachment: true } or ManaAbility { RequiresAttachment: true }
            || SelfGrantOf(ability) is not null)
        {
            if (this is Permanent { ActiveEffects: { } effects } permanent) effects.SyncSelfAbilityGrants(permanent);
            if (!_abilities.Contains(ability)) return false;
        }
        return IsOnShownFace(ability) && !HasLost(ability);
    }

    internal Effects.ConditionalSelfGrant? SelfGrantOf(IAbility ability)
    {
        if (_selfGrants is null) return null;
        foreach (var grant in _selfGrants)
            if (ReferenceEquals(grant.Ability, ability)) return grant;
        return null;
    }

    // Only an ability on the card is one it can lose: a delayed trigger that names it is not (CR 603.7).
    private bool HasLost(IAbility ability) =>
        (this as Permanent)?.CurrentAbilityLoss() is { } loss && loss.Takes(ability) && _abilities.Contains(ability);

    private bool IsOnShownFace(IAbility ability)
    {
        if (!IsInAnOpenSection(ability)) return false;
        if (ability is Effects.ConditionalSelfGrant && this is Permanent { ActiveEffects: { } effects } permanent
            && Effects.CopyGifts.Latest(effects, permanent)?.Copy is { } copy && !copy.Abilities.Contains(ability))
            return false;
        if (CopiedFlipFace(ability) is { } half)
            return half == (this is Permanent { IsFlipped: true } ? 1 : 0);
        if (this is Permanent room && PrintedDefinition is { Layout: Definitions.Layout.Split } split
            && split.Faces[0].Printed.Subtypes.Contains(CardSubtype.Room))
            return (_frontFaceAbilities?.ContainsKey(ability) != true || room.IsDoorUnlocked(0))
                && (_backFaceAbilities?.ContainsKey(ability) != true || room.IsDoorUnlocked(1))
                && (ability is not TriggeredAbility { RoomDoorOrdinal: { } door } || room.IsDoorUnlocked(door));

        return HiddenFaceAbilities?.Contains(ability) != true &&
            (ability is not TriggeredAbility { RoomDoorOrdinal: { } ordinal }
                || this is Permanent copiedRoom && copiedRoom.IsDoorUnlocked(ordinal));
    }

    /// <summary>As <see cref="IsOnUpFace"/>, for the permanent as it last existed on the battlefield
    /// (CR 603.10a).</summary>
    /// <param name="gone">The permanent that left, as it last existed.</param>
    internal bool WasOnFaceAsItLeft(IAbility ability, PermanentState? gone) =>
        gone?.LostAbilities?.Contains(ability) != true
        && WasInAnOpenSection(ability, gone)
        && (CopiedFlipFace(ability) is { } half ? half == (gone?.IsFlipped == true ? 1 : 0)
            : (gone?.LeftWithBackFaceUp == true ? _frontFaceAbilities : _backFaceAbilities)?.ContainsKey(ability) != true);

    private bool WasInAnOpenSection(IAbility ability, PermanentState? gone) =>
        _sectionAbilities?.TryGetValue(ability, out var gate) != true
        || gate.Holds(gone?.LeftAtClassLevel ?? 1, gone?.IsSolved == true);

    /// <summary>CR 712.8a, 400.7 — a transforming permanent that leaves the
    /// battlefield is its front face again.</summary>
    internal void TurnFrontFaceUpAsItLeaves(PermanentState gone)
    {
        gone.LeftWithBackFaceUp = PrintedDefinition?.Layout == Layout.Flip ? gone.IsFlipped : UpFaceOrdinal == 1;
        if (_mdfcState is { } faces && (faces.BackFaceCharacteristics is not null
            || PrintedDefinition?.Layout is Definitions.Layout.Transform or Definitions.Layout.ModalDfc))
            faces.ReturnToFrontFace();
    }

    // The back face's printed keywords are abilities it has while that face is up.
    private void AttachBackFaceKeywords(MdfcState state)
    {
        if (state.BackFaceCharacteristics is not { Keywords.Count: > 0 } back) return;
        if ((Controller ?? Owner) is not { } controller) return;
        foreach (var keyword in back.Keywords)
        {
            if (_backFaceAbilities?.Keys.OfType<KeywordAbility>().Any(k => k.Keyword == keyword) == true) continue;
            AddBackFaceAbility(new KeywordAbility(keyword, this, controller));
        }
    }

    // A simulated copy shares the ability objects, so it shares their faces.
    private void CopyFaceStateFrom(Card source)
    {
        if (source._frontFaceAbilities is { } front) _frontFaceAbilities = new(front);
        if (source._backFaceAbilities is { } back) _backFaceAbilities = new(back);
        if (source._sectionAbilities is { } sections) _sectionAbilities = new(sections);
        _selfGrants = source._selfGrants is { } grants ? [.. grants] : null;
    }
}
