using Majik.Core.Counters;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// Base class for permanent cards (cards that stay on the battlefield).
/// Includes: Creatures, Lands, Enchantments, Artifacts, Planeswalkers.
/// </summary>
public class Permanent : Card
{
    // CR 400.7 — everything that belongs to the object on the battlefield, and
    // not to the card, is the permanent part of the card's ObjectState (see
    // PermanentState). A new piece of per-object state goes there;
    // ObjectStateClassificationTests fails on a field declared here that is not
    // classified. Made on first use.
    private protected PermanentState State => CurrentObject.Permanent ??= new PermanentState(this);

    /// <summary>The state of the object it is now (<see cref="IObjectView.Status"/>).</summary>
    internal PermanentState LiveState => State;

    /// <summary>CR 110.5, 710.4. The status belongs to this battlefield object.</summary>
    public bool IsFlipped => Zone == ZoneType.Battlefield && CurrentObject.Permanent?.IsFlipped == true;

    internal void Flip()
    {
        State.IsFlipped = true;
        ActiveEffects?.BumpGeneration();
        SyncFaceRegistrations();
        ActiveEffects?.SyncAbilityGrants();
    }

    // Set once it has left the battlefield: the card's, not the object's.
    private bool _hasBeenOnTheBattlefield;

    /// <summary>It was on the battlefield and is not now: a reference to it is
    /// to an object that no longer exists (CR 400.7).</summary>
    internal bool HasLeftTheBattlefield => _hasBeenOnTheBattlefield && Zone != ZoneType.Battlefield;

    /// <summary>
    /// Counters on this permanent (CR 122). +1/+1 and -1/-1 modify P/T
    /// via the layer system; others are opaque markers.
    /// </summary>
    public Majik.Core.Counters.CounterCollection Counters => State.Counters;

    /// <summary>
    /// Optional reference to the
    /// <see cref="Majik.Core.Effects.ContinuousEffectsService"/> that owns
    /// this permanent. When set, characteristic lookups that go through the
    /// layer system (P/T and keywords on creatures via
    /// <see cref="Creature"/>; effective colour via
    /// <see cref="GetEffectiveColors"/> on any permanent) consult it (CR
    /// 613). When null, printed/static values are returned.
    /// </summary>
    public Majik.Core.Effects.ContinuousEffectsService? ActiveEffects { get; set; }

    /// <summary>
    /// CR 105.3 / CR 613.1e — this permanent's <em>effective</em> colour
    /// set after the Layer-5 colour-changing pass. When
    /// <see cref="ActiveEffects"/> is set this consults the layer system
    /// (so "is all colors" / "becomes blue" effects are honoured); when
    /// null — or when no Layer-5 colour effect is active — it falls back to
    /// the printed/static derivation in
    /// <see cref="Majik.Core.Cards.CardColors.GetColors(Majik.Core.Cards.ICard)"/>.
    /// Returns only the five real colours; an empty set is colourless.
    /// </summary>
    public IReadOnlySet<ValueObjects.ManaColor> GetEffectiveColors()
    {
        if (ActiveEffects == null)
        {
            return Majik.Core.Cards.CardColors.GetColors(this);
        }
        return ActiveEffects.Compute(this).Colors;
    }

    /// <summary>
    /// CR 205.4 / CR 613.1d — this permanent's <em>effective</em> supertype
    /// set after the Layer-4 type-changing pass. When
    /// <see cref="ActiveEffects"/> is set this consults the layer system
    /// (so a granted supertype — the Ring-bearer "is legendary" clause via
    /// <see cref="Majik.Core.Effects.TypeEffects.GrantSupertype"/> — is honoured);
    /// when null it falls back to the printed supertypes. Mirrors
    /// <see cref="GetEffectiveColors"/>.
    /// </summary>
    public IReadOnlySet<Types.CardSupertype> GetEffectiveSupertypes()
    {
        if (ActiveEffects == null)
        {
            return IsFaceDown ? new HashSet<Types.CardSupertype>() : Supertypes.ToHashSet(); // CR 708.2a
        }
        return ActiveEffects.EffectiveSupertypes(this);
    }

    /// <summary>
    /// CR 205.4 — true iff this permanent currently has
    /// <paramref name="supertype"/> as an effective supertype (printed OR
    /// granted by an active <see cref="Majik.Core.Effects.TypeEffects.GrantSupertype"/>).
    /// The legend-rule SBA reads through this so a granted Legendary counts.
    /// </summary>
    public bool HasEffectiveSupertype(Types.CardSupertype supertype) =>
        GetEffectiveSupertypes().Contains(supertype);

    /// <summary>
    /// CR 205.3 / CR 613.1d — this permanent's <em>effective</em> subtype set
    /// after the Layer-4 type-changing pass. When <see cref="ActiveEffects"/>
    /// is set this consults the layer system (so a granted creature type — a
    /// "becomes a Dragon" Layer-4 effect, Changeling printed-subtype stamping —
    /// is honoured); when null it falls back to the printed subtypes. Mirrors
    /// <see cref="GetEffectiveColors"/> / <see cref="GetEffectiveSupertypes"/>.
    /// Read by protection-from-subtype
    /// (<see cref="Majik.Core.Rules.Protection.HasProtectionFromSubtype"/>).
    /// </summary>
    public IReadOnlySet<Types.CardSubtype> GetEffectiveSubtypes()
    {
        if (ActiveEffects == null)
        {
            return IsFaceDown ? new HashSet<Types.CardSubtype>() : Subtypes.ToHashSet(); // CR 708.2a
        }
        return ActiveEffects.EffectiveSubtypes(this);
    }

    /// <summary>
    /// CR 707.2 / CR 613.2 (Layer 1) — this permanent's <em>effective</em> name
    /// after the copy-effect pass. When <see cref="ActiveEffects"/> is set this
    /// consults the layer system (so a clone of a permanent named X reports
    /// "X" via an active
    /// <see cref="Majik.Core.Effects.CopyEffects"/>); when null it
    /// falls back to the printed <see cref="Card.Name"/>. Same-name matching
    /// ("another permanent named X", Izzet Staticaster) reads through this so a
    /// clone counts. Mirrors <see cref="GetEffectiveColors"/> /
    /// <see cref="GetEffectiveSupertypes"/>.
    /// </summary>
    public string GetEffectiveName()
    {
        if (ActiveEffects == null)
        {
            return CardNames.Printed(this).Display;
        }
        return ActiveEffects.EffectiveName(this);
    }

    /// <summary>
    /// CR 707.2 / CR 202.3 — this permanent's <em>effective</em> mana-cost
    /// string after the copy-effect pass (mana value is derived from it). When
    /// <see cref="ActiveEffects"/> is set this consults the layer system (a
    /// clone reports the copied source's mana cost); when null it falls back to
    /// the printed <see cref="Card.ManaCost"/>. Mirrors
    /// <see cref="GetEffectiveName"/>.
    /// </summary>
    public string GetEffectiveManaCost()
    {
        if (ActiveEffects == null)
        {
            return IsFaceDown ? string.Empty : ManaCost; // CR 708.2a
        }
        return ActiveEffects.EffectiveManaCost(this);
    }

    /// <summary>
    /// CR 202.3b / 707.2 — this permanent's <em>effective</em> mana value,
    /// derived from the (possibly copied) <see cref="GetEffectiveManaCost"/>
    /// string. When a <see cref="Majik.Core.Effects.CopyEffects"/>
    /// is active the value reflects the copied source's mana cost (a clone of a
    /// 6-mana creature has mana value 6, not its printed cost); when no copy is
    /// active it equals the printed <see cref="Card.ManaCostValue"/> total.
    /// Game-logic mana-value reads on a battlefield permanent ("permanent with
    /// mana value N or greater", a max-mana-value gate) route through this so a
    /// clone is measured by its copied identity. Mirrors how
    /// <see cref="GetEffectiveName"/> / <see cref="GetEffectiveManaCost"/> route
    /// reads through the effective surface instead of the immutable base field.
    /// </summary>
    public int GetEffectiveManaValue()
    {
        if (ActiveEffects == null)
        {
            return IsFaceDown ? 0 : ManaCostValue.TotalValue; // CR 708.2a
        }
        // The effective mana-cost string is parsed back into a mana value (the
        // same Parse the printed cost went through). A copy overwrites the
        // Layer-1 mana-cost slot, so this picks up the copied source's value.
        var effective = ActiveEffects.EffectiveManaCost(this);
        // CR 712.8e: a back face has no cost of its own. Its card counts the front face's, but a card
        // that copies a back face counts none, also when its own back face is up.
        if (string.Equals(effective, ManaCost, StringComparison.Ordinal)
            && (effective.Length > 0 || Definitions.SelectedFaces.CopyOn(this) is null))
        {
            // No copy changed the cost — avoid a re-parse, reuse the printed VO.
            return ManaCostValue.TotalValue;
        }
        return ValueObjects.ManaCost.Parse(effective).TotalValue;
    }

    /// <summary>True if this is a token (CR 111). Tokens cease to exist
    /// off battlefield via SBA 704.5d. Set via <see cref="MarkAsToken"/>.</summary>
    public bool IsToken { get; internal set; }

    /// <summary>CR 707.2, 111.4 — for a token made from a
    /// <see cref="Majik.Core.Tokens.TokenFactory.TokenSpec"/>, the characteristics
    /// the effect that created it gave it: what a token that's a copy of this
    /// one is created with (<see cref="Majik.Core.Tokens.TokenFactory.CopiableValuesOf"/>).
    /// Null for a card and for a token made another way.</summary>
    public Majik.Core.Tokens.TokenFactory.TokenSpec? TokenDefinition { get; internal set; }

    /// <summary>CR 310.8. A designation belongs to this battlefield object.</summary>
    internal Guid? BattleProtectorId
    {
        get => State.BattleProtectorId;
        set => State.BattleProtectorId = value;
    }

    internal bool IsBattle => CurrentTypes.HasType(this, CardType.Battle);

    /// <summary>Optional Saga-card tracker. SBA 704.5r consults this.
    /// Set via <see cref="AttachSagaState"/>.</summary>
    public Majik.Core.CardData.Sagas.SagaState? SagaState
    {
        get => !IsFaceDown && CurrentTypes.HasSubtype(this, CardSubtype.Saga) ? field ?? new(this) : null;
        internal set;
    }

    /// <summary>Optional Class-enchantment leveling tracker (CR 716).
    /// Set via <see cref="AttachClassState"/>; consulted by per-level
    /// activated / triggered abilities to gate on
    /// <see cref="Majik.Core.CardData.Classes.ClassState.CurrentLevel"/>.</summary>
    public Majik.Core.CardData.Classes.ClassState? ClassState { get; internal set; }

    /// <summary>CR 719.3b — whether this permanent is solved. It stays so until it leaves the battlefield
    /// (it is this object's state, CR 400.7).</summary>
    public bool IsSolved => State.IsSolved;

    /// <summary>CR 719.3a — it becomes solved (<see cref="Majik.Core.Definitions.CaseToSolveDef"/>).</summary>
    internal void Solve()
    {
        if (State.IsSolved) return;
        LiveState.IsSolved = true;
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>Mark this permanent as a token (CR 111). Tokens are
    /// removed off-battlefield by SBA 704.5d.</summary>
    public void MarkAsToken() => IsToken = true;

    // -----------------------------------------------------------------------
    // CR 708 — Face-down spells / permanents (Morph / Manifest / Disguise /
    // Cloak family). Minimal primitive shipped for Manifest dread
    // (CR 701.59) — see <see cref="MarkFaceDown"/> / <see cref="TurnFaceUp"/>.
    // -----------------------------------------------------------------------

    /// <summary>
    /// CR 708.2 — true while this permanent is face-down. Face-down
    /// permanents are 2/2 colourless creatures with no name, mana cost,
    /// or abilities (CR 708.2). Effective P/T overrides on
    /// <see cref="Creature.GetPower"/> / <see cref="Creature.GetToughness"/>
    /// consult this flag.
    /// </summary>
    public bool IsFaceDown => State.IsFaceDown;

    /// <summary>Rule 709.5. A Room's unlocked designations belong to this incarnation.</summary>
    internal Definitions.FaceSelection UnlockedDoors => State.UnlockedDoorBits switch
    {
        0 => Definitions.FaceSelection.Neither, 1 => Definitions.FaceSelection.Front,
        2 => Definitions.FaceSelection.Back, 3 => Definitions.FaceSelection.Both,
        _ => throw new InvalidOperationException("Invalid door designations."),
    };

    internal bool IsDoorUnlocked(int ordinal) => (State.UnlockedDoorBits & (1 << ordinal)) != 0;

    internal void SetDoor(int ordinal, bool unlocked)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ordinal, 1);
        var mask = 1 << ordinal;
        State.UnlockedDoorBits = unlocked ? State.UnlockedDoorBits | mask : State.UnlockedDoorBits & ~mask;
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// CR 708.2 — flip this permanent to face-down. Native abilities are
    /// suppressed via the <see cref="IsFaceDown"/> gate (callers read
    /// <see cref="EffectiveAbilities"/>); P/T overrides to 2/2. Idempotent.
    /// </summary>
    public void MarkFaceDown()
    {
        // CR 613.7f — a permanent receives a new timestamp each time it is
        // turned face down. One that enters face down is stamped as it enters.
        if (!State.IsFaceDown && Zone == ZoneType.Battlefield)
            StampAgain(TimestampAuthority.For(this).ForATurnedPermanent());
        State.IsFaceDown = true;
        State.FaceDownId ??= NewFaceDownId();
        SyncFaceRegistrations();
        // CR 708.2 — face-down flips the permanent to a 2/2 with no other
        // characteristics. Creature.GetPower/GetToughness short-circuit on
        // IsFaceDown, but the layer pipeline's seed (types/subtypes/keywords/
        // colours) also changes, so invalidate the memoization cache.
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>The <see cref="Card.FaceDownId"/> a permanent turned face down
    /// gets: one no zone has shown for this card.</summary>
    private protected virtual Guid NewFaceDownId() => Majik.Core.Game.DeterministicIdScope.NewId();

    /// <summary>
    /// CR 708.6 — turn this permanent face-up, restoring native
    /// characteristics. Idempotent. Caller (typically the
    /// "turn face up for mana cost" activated ability resolution body)
    /// is responsible for paying any cost; this method only flips the
    /// flag.
    /// </summary>
    public void TurnFaceUp()
    {
        // CR 613.7f — a permanent receives a new timestamp each time it is
        // turned face up.
        if (State.IsFaceDown && Zone == ZoneType.Battlefield)
            StampAgain(TimestampAuthority.For(this).ForATurnedPermanent());
        State.IsFaceDown = false;
        State.FaceDownId = null;
        SyncFaceRegistrations();
        // CR 708.6 — restoring native characteristics changes the layer
        // pipeline's seed; invalidate the memoization cache (see MarkFaceDown).
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// Abilities that are intrinsic to this permanent's face-down state —
    /// they survive the CR 708.2 ability-suppression that hides the
    /// underlying card's printed abilities. The only current member is the
    /// <b>ward {2}</b> a cloaked permanent has (CR 702.168a / CR 708.4):
    /// cloak's definition gives the face-down 2/2 ward {2}, so that ward is
    /// one of the face-down permanent's abilities even though the
    /// underlying card's printed abilities are hidden. Populated by
    /// <see cref="MarkFaceDownIntrinsicAbility"/>.
    /// </summary>
    private readonly HashSet<Majik.Core.Abilities.IAbility> _faceDownIntrinsicAbilities = new();

    /// <summary>
    /// Flag <paramref name="ability"/> (which must already be attached via
    /// <see cref="Card.AddAbility"/>) as intrinsic to this permanent's
    /// face-down state so it is surfaced by <see cref="EffectiveAbilities"/>
    /// while <see cref="IsFaceDown"/> is true. Used for the cloak ward {2}
    /// (CR 702.168a) — see <see cref="EffectiveAbilities"/>.
    /// </summary>
    public void MarkFaceDownIntrinsicAbility(Majik.Core.Abilities.IAbility ability)
    {
        if (ability is null) throw new ArgumentNullException(nameof(ability));
        _faceDownIntrinsicAbilities.Add(ability);
    }

    /// <summary><see cref="Card.Abilities"/>, which leaves out what a face-down permanent does not have.</summary>
    public IReadOnlyList<Majik.Core.Abilities.IAbility> EffectiveAbilities => Abilities;

    /// <summary>What it has lost of its abilities now (CR 613.1f, 305.7, 708.2); null for nothing.</summary>
    internal Effects.AbilityLoss? CurrentAbilityLoss()
    {
        if (ActiveEffects is { } effects && (IsFaceDown || effects.CanTakeAbilities)) return effects.LossOf(this);
        return IsFaceDown ? new Effects.AbilityLoss(false, FaceDownAbilitiesKept(removed: false)) : null;
    }

    /// <summary>Every ability of its own is gone (a later effect may have given it others). For an effect of a
    /// static ability that has no ability object to ask for (<see cref="Effects.ReplacementBus"/>).</summary>
    internal bool HasLostItsOwnAbilities => CurrentAbilityLoss() is not null;

    /// <summary>A "loses all abilities" applies, which takes what a subtype gives too (CR 613.1f). For a
    /// Siege's defeat ability (CR 310.11b), which is no object on the card (<see cref="Services.SiegeDefeat"/>).</summary>
    internal bool HasLostTheAbilitiesItsTypesGive => CurrentAbilityLoss() is { RemovesAll: true };

    /// <summary>CR 708.2a — the abilities of its own a face-down permanent keeps; null for a face-up one.
    /// The action that turns it face up is no ability it has (CR 116.2b), so no effect takes that.</summary>
    internal HashSet<Majik.Core.Abilities.IAbility>? FaceDownAbilitiesKept(bool removed)
    {
        if (!IsFaceDown) return null;
        var kept = new HashSet<Majik.Core.Abilities.IAbility>(ReferenceEqualityComparer.Instance);
        foreach (var ability in AbilitiesOfEveryFace)
        {
            if (ability is Majik.Core.Abilities.FaceDownActivatedAbility
                || !removed && _faceDownIntrinsicAbilities.Contains(ability))
                kept.Add(ability);
        }
        return kept;
    }

    // -----------------------------------------------------------------------
    // CR 607.2a — cards exiled with this permanent (imprint among them)
    // -----------------------------------------------------------------------

    /// <summary>The cards imprinted on this permanent that are still in exile:
    /// those exiled with it that are shown under it (Isochron Scepter, Chrome
    /// Mox, Agatha's Soul Cauldron).</summary>
    public IReadOnlyList<ICard> ImprintedCards => ExiledBy(Ref, imprintedOnly: true);

    /// <summary>Record <paramref name="card"/>, already in exile, as imprinted
    /// on this permanent.</summary>
    public void AddImprinted(ICard card) => RecordExiledBy(Ref, card, imprinted: true);

    /// <summary>
    /// CR 607.2a / 400.7 — the cards currently "exiled with" this permanent. A
    /// card that left exile is a new object and drops out, even if it comes
    /// back to exile later by another effect, and this permanent has none that
    /// an earlier object of the same card exiled. Live: read it each time it is
    /// needed.
    /// </summary>
    public IReadOnlyList<ICard> CardsExiledWithThis => ExiledBy(Ref);

    // CR 707.7: a static or replacement ability reads the links of its own copy effect.
    internal Layers.Timestamp ActiveCopyEffect =>
        ActiveEffects is { } effects ? Effects.CopyGifts.Latest(effects, this)?.Copy?.Since ?? default : default;

    internal IReadOnlyList<ICard> ExiledWithActiveAbilities(bool imprintedOnly = false) =>
        ExiledBy(Ref, imprintedOnly, ActiveCopyEffect);

    /// <summary>Attach a Saga tracker (CR 714) to this permanent.</summary>
    public void AttachSagaState(Majik.Core.CardData.Sagas.SagaState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        SagaState = state;
    }

    /// <summary>Attach a Class-leveling tracker (CR 716) to this permanent.</summary>
    public void AttachClassState(Majik.Core.CardData.Classes.ClassState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ClassState = state;
    }

    /// <summary>
    /// CR 301.5 / 303.4 — the permanent this one is attached to (Aura
    /// enchanting its target, Equipment equipped to a creature). Null when
    /// not attached.
    /// </summary>
    public Permanent? AttachedTo => State.AttachedTo;
    public object? Enchanted => State.Enchanted;

    internal void AttachAura(object host)
    {
        if (host is Permanent { Zone: ZoneType.Battlefield } bearer)
        {
            AttachTo(bearer);
            return;
        }
        if (ReferenceEquals(Enchanted, host)) return;
        Unattach();
        if (host is Player player) State.PlayerHost = player;
        else if (host is Card card) State.Host = TrackedObject.Of(card);
        else throw new ArgumentException("An Aura enchants a card or player.", nameof(host));
        StampAgain(TimestampAuthority.For(this).ForAnAttachment());
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>Permanents currently attached TO this one (auras, equipment,
    /// fortifications). Mirror of <see cref="AttachedTo"/>.</summary>
    public IReadOnlyList<Permanent> Attachments => State.Attachments;

    /// <summary>Attach this permanent to another. Idempotent if already
    /// attached to the target; throws if asked to attach to itself.</summary>
    public void AttachTo(Permanent target)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        if (ReferenceEquals(target, this))
            throw new InvalidOperationException("Permanent cannot attach to itself");
        if (ReferenceEquals(AttachedTo, target)) return;
        // CR 400.7 / 701.3b — an object that has left the battlefield can
        // neither be attached to nor, unless it is being cast again, be attached
        // ("equip" resolving after the Equipment or the creature is gone).
        if (target.HasLeftTheBattlefield || (HasLeftTheBattlefield && Zone != ZoneType.Stack)) return;

        Unattach();
        State.Host = TrackedObject.Of(target);
        target.State.AttachmentList.Add(TrackedObject.Of(this)!);
        // CR 613.7e — an Aura, Equipment or Fortification receives a new
        // timestamp each time it becomes attached: every attach comes here.
        StampAgain(TimestampAuthority.For(this).ForAnAttachment());
        // CR 613 — equipment/aura attach changes which permanent a Layer-6
        // grant (Sword of Fire and Ice protection, etc.) reconciles onto. The
        // grant lifecycle runs as a side effect of the Compute pipeline, so a
        // stale cache hit would skip it; invalidate both sides.
        ActiveEffects?.BumpGeneration();
        target.ActiveEffects?.BumpGeneration();
    }

    /// <summary>Detach this permanent from its current parent (if any).
    /// Used when bearer leaves the battlefield, attach is illegal, etc.</summary>
    public void Unattach()
    {
        if (State.Host is null && State.PlayerHost is null) return;
        State.PlayerHost = null;
        // The object it was attached to may be gone already (CR 400.7): then
        // only the link itself is left to drop.
        var formerHost = AttachedTo;
        formerHost?.State.ForgetAttachment(this);
        State.Host = null;
        // CR 613.6e — detach lifts grants the equipment fed onto its host;
        // invalidate so the next Compute re-runs the grant reconciliation.
        ActiveEffects?.BumpGeneration();
        formerHost?.ActiveEffects?.BumpGeneration();
    }

    /// <summary>CR 704.5n — it is attached to an object that no longer exists
    /// (the Equipment's creature left the battlefield): state-based actions
    /// then unattach it.</summary>
    internal bool IsAttachedToAnObjectThatIsGone => State.Host is { Current: null };

    /// <summary>
    /// Whether the permanent is tapped.
    /// </summary>
    public bool IsTapped => State.IsTapped;

    /// <summary>
    /// Whether this permanent has summoning sickness (CR 302.1).
    /// </summary>
    public bool HasSummoningSickness
    {
        get => State.HasSummoningSickness;
        internal set => State.HasSummoningSickness = value;
    }

    /// <summary>Clear summoning sickness once this permanent has been
    /// controlled continuously since the controller's most recent untap step.</summary>
    public void ClearSummoningSickness() => State.HasSummoningSickness = false;

    public Permanent(string name, string manaCost, IEnumerable<CardType> cardTypes, IEnumerable<CardSupertype>? supertypes = null, IEnumerable<CardSubtype>? subtypes = null)
        : base(name, manaCost, cardTypes, supertypes, subtypes)
    {
    }

    /// <summary>
    /// Simulation copy constructor. Chains to <see cref="Card(Card)"/> for the
    /// base state, then copies Permanent-level runtime state.
    /// Tap state, counters, summoning sickness, and attachment links are copied
    /// here as shallow scalars. <see cref="ActiveEffects"/> is intentionally
    /// left null — the cloned game does not wire up the layer service
    /// (simulation reads base characteristics directly).
    /// </summary>
    protected Permanent(Permanent src) : base(src)
    {
        // CR 208 — the card's printed values and its own abilities about them
        // (not per-object state, so not in the bag below).
        _printedPowerToughness = src._printedPowerToughness;
        _definedPowerToughness = src._definedPowerToughness;
        _powerToughnessModifier = src._powerToughnessModifier;
        // The base constructor copied the current object. A double-faced card's
        // setter there writes the face's loyalty; the source's stands.
        State.LoyaltyBody = src.State.LoyaltyBody;
        _hasBeenOnTheBattlefield = src._hasBeenOnTheBattlefield;
        AdditionalLandPlaysGranted = src.AdditionalLandPlaysGranted;
        IsToken = src.IsToken;
        TokenDefinition = src.TokenDefinition; // immutable record
        // ActiveEffects: left null — cloned game does not wire up the layer service.
        ClassState = src.ClassState; // CR 716.2b: shared until RebindBehaviour gives the copy its own.
        // SagaState: a complex attached tracker — skipped for sim v1.
        // AttachedTo / Attachments: re-linked in a later pass (Task 5).
    }

    /// <summary>
    /// Simulation pass-2c override: re-links Controller/Owner (via base), then
    /// re-links attachment references through the card remap table so that
    /// cloned permanents point at each other instead of at originals.
    /// <para>
    /// Sets backing fields directly (bypassing <see cref="AttachTo"/> event
    /// hooks) because <see cref="Permanent.ActiveEffects"/> is null on all
    /// cloned permanents — no cache bump is needed.
    /// </para>
    /// </summary>
    internal override void RelinkReferences(
        Card src,
        IReadOnlyDictionary<Guid, ICard> cards,
        IReadOnlyDictionary<Player, Player> players)
    {
        base.RelinkReferences(src, cards, players);
        var sp = (Permanent)src;

        // Re-link AttachedTo: if the source permanent was attached to something,
        // point this clone at the cloned host.
        State.EnchantOnly = sp.State.EnchantOnly?.CopyFor(c => (Card)cards[c.InstanceId]);
        State.PlayerHost = sp.State.PlayerHost is { } seat ? players[seat] : null;
        if (sp.State.Host?.Current is { } host && cards.TryGetValue(host.InstanceId, out var clonedHost))
        {
            State.Host = TrackedObject.Of(clonedHost);
        }

        // Re-link the attachments list by looking up each source attachment in
        // the card map. preserves: AttachedTo → Attachments mirror.
        State.AttachmentList.Clear();
        foreach (var attached in sp.Attachments)
        {
            if (cards.TryGetValue(attached.InstanceId, out var clonedAttached))
            {
                State.AttachmentList.Add(TrackedObject.Of(clonedAttached)!);
            }
        }

        // Abilities (mana abilities included) are given to the copy by
        // RebindBehaviour (#4148), after every card is relinked.
    }

    /// <summary>
    /// Tap the permanent (no attributed actor). CR 701.21.
    /// </summary>
    public void Tap() => Tap(causedBy: null);

    /// <summary>
    /// Tap the permanent, attributing the tap to <paramref name="causedBy"/>
    /// (the "you" in a "whenever you tap …" trigger, CR 603.2). Publishes a
    /// <see cref="Majik.Core.Domain.DomainEvents.PermanentTappedEvent"/> via
    /// the ambient <see cref="Majik.Core.Events.EventBusRegistry"/> — once per
    /// real tap, at every tap site. CR 701.21.
    /// </summary>
    public void Tap(Player? causedBy)
    {
        if (State.IsTapped)
        {
            throw new InvalidOperationException("Permanent is already tapped");
        }

        State.IsTapped = true;
        // CR 613 — tap state gates some continuous effects (Paradise Druid's
        // "hexproof as long as untapped", vehicles, etc.); invalidate.
        ActiveEffects?.BumpGeneration();

        // CR 701.21 — announce the tap so "whenever you tap a creature …"
        // triggers (Solitary Sanctuary) can observe it. Best-effort: the bus
        // is looked up via the per-game ambient registry (the leaf Permanent
        // carries no bus reference); null outside a game scope, where
        // publishing is a no-op (direct-construction unit tests).
        Majik.Core.Events.EventBusRegistry.Get(Controller ?? causedBy)
            ?.Publish(new Majik.Core.Domain.DomainEvents.PermanentTappedEvent(this, causedBy));
    }

    /// <summary>
    /// CR 614.1c / 110.5 — the permanent enters the battlefield tapped: it
    /// has that status as it arrives, and it did not become tapped (no tap
    /// happened). So no <see cref="Majik.Core.Domain.DomainEvents.PermanentTappedEvent"/>
    /// is published and "whenever ~ becomes tapped" does not trigger. Called by
    /// the zone-move pipeline only.
    /// </summary>
    internal void EnterTapped()
    {
        if (State.IsTapped) return;
        State.IsTapped = true;
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// CR 110.2 — what a change of controller does to a permanent on the
    /// battlefield. Called by the controller setter only
    /// (<see cref="Card.ChangeController"/>).
    /// </summary>
    internal void ChangedControlOnBattlefield(Majik.Core.Zones.Zone held, Majik.Core.Players.Player controller)
    {
        held.HandOver(this, (Majik.Core.Zones.Zone)controller.Zones.Battlefield);
        // CR 302.6 — its new controller has not controlled it continuously
        // since their most recent turn began.
        HasSummoningSickness = true;
        // CR 506.4 — a permanent whose controller changes is removed from combat.
        Majik.Core.Combat.CombatStatus.RemoveFromCombat(this);
    }

    /// <summary>
    /// CR 708.8 — a face-down permanent turned face up is the same permanent:
    /// the card it represented takes over its object as a whole, so all of its
    /// status comes with it, whatever <see cref="PermanentState"/> holds. Only
    /// the links that name the C# object are pointed at the card. Called by
    /// <see cref="Services.ZoneService.TurnFaceUpInPlace"/> only.
    /// </summary>
    internal void TakeOverStatusFrom(Permanent faceDown)
    {
        TakeObjectOf(faceDown);
        State.MoveLinks(faceDown, this);
        // CR 613.7f — the permanent was turned face up: a new timestamp, which
        // the effects of its static abilities have (CR 613.7a).
        StampAgain(TimestampAuthority.For(this).ForATurnedPermanent());
        ActiveEffects?.BumpGeneration();
        faceDown.ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// CR 400.7 — what ending the old object means for a permanent card beyond
    /// replacing its state: nothing stays linked to an object that is gone, and
    /// the state of one that left the battlefield is returned, to be kept as its
    /// last known information (CR 603.10a). Called by the Zone setter only, after
    /// the new <see cref="PermanentState"/> is in place and before the move is
    /// announced.
    /// </summary>
    /// <param name="from">The zone it left.</param>
    /// <param name="to">The zone it is in now.</param>
    /// <param name="was">The state of the object that ended, if it had any.</param>
    /// <param name="power">Its power on the battlefield, read before the zone changed.</param>
    /// <param name="toughness">Toughness companion to <paramref name="power"/>.</param>
    internal PermanentState? OnBecameNewObject(
        ZoneType from, ZoneType to, PermanentState? was, int? power, int? toughness,
        IReadOnlyList<Majik.Core.Effects.GrantedTrigger> grantedTriggers,
        IReadOnlySet<Majik.Core.Abilities.IAbility>? lost, ObjectNames? names)
    {
        if (from != ZoneType.Battlefield)
        {
            // CR 303.4a — a resolving Aura keeps its target.
            if (was is not null) Unlink(was, keepsHost: State.AttachedTo is not null);
            NameAgainOnItsHost();
            // CR 716.2a — a Class enters as a level-1 Class.
            if (to == ZoneType.Battlefield) ClassState?.ResetToLevelOne();
            return null;
        }

        var gone = was ?? new PermanentState(this);
        gone.Power = power;
        gone.Toughness = toughness;
        gone.GrantedTriggers = grantedTriggers;
        gone.LostAbilities = lost;
        gone.LeftWithNames = names;
        gone.Counters.OnMutated = null;
        _hasBeenOnTheBattlefield = true;
        // CR 301.5c, 303.4 — no attachment in either direction; state-based
        // actions (704.5m/n) then deal with what was attached to it.
        gone.EndLinks();
        Unlink(gone, keepsHost: false);
        gone.LeftAtClassLevel = ClassState?.CurrentLevel ?? 1;
        ClassState?.ResetToLevelOne(); // CR 716.2a
        TurnFrontFaceUpAsItLeaves(gone); // CR 712.8a
        // CR 506.4 — a permanent that leaves the battlefield is removed from
        // combat. Nothing to do here: the game's combat names the object that
        // was attacking or blocking (CombatState, by ObjectRef), and this is no
        // longer that object (CR 400.7).
        return gone;
    }

    /// <summary>CR 303.4a, 303.4f — what it is attached to as it enters (a
    /// resolving Aura, a token created attached) names it as the object it is
    /// now.</summary>
    internal void NameAgainOnItsHost()
    {
        if (State.AttachedTo is not { } host) return;
        host.State.ForgetAttachment(this);
        host.State.AttachmentList.Add(TrackedObject.Of(this)!);
    }

    // An object that ended is no longer on the list of what it was attached to;
    // the ended state itself keeps its links as they were. What was attached to
    // it is not touched: each of those names an object that is gone now
    // (CR 400.7), so it reads as attached to nothing, and state-based actions
    // put the Aura into the graveyard and unattach the Equipment (CR 704.5m,
    // 704.5n).
    private void Unlink(PermanentState was, bool keepsHost)
    {
        if (!keepsHost && was.AttachedTo is { } host)
        {
            host.State.ForgetAttachment(this);
            ActiveEffects?.BumpGeneration();
            host.ActiveEffects?.BumpGeneration();
        }

        foreach (var attached in was.Attachments) attached.ActiveEffects?.BumpGeneration();
    }

    /// <summary>What a permanent was on the pre-event battlefield (CR 603.10a, 608.2h).</summary>
    internal readonly record struct Departure(
        (int? Power, int? Toughness) Body, IReadOnlyList<Effects.GrantedTrigger> Granted, Effects.CopyEffects.Snapshot Copiable,
        IReadOnlySet<Majik.Core.Abilities.IAbility>? Lost, ObjectNames Names);

    private Departure? _heldAsItLeaves;

    private Departure ReadDeparture()
    {
        var body = CurrentCreatureBody();
        var granted = GrantedTriggersAsItLeaves();
        var copiable = Effects.CopyEffects.CopiableValuesOf(this);
        // CR 201.2a, 608.2h, 707.2: the same name characteristic is the
        // last known name and the name a copy of the departed object gets.
        return new(body, granted, copiable, LostAbilitiesNow(), copiable.Spec.Values.Names);
    }

    private IReadOnlySet<Majik.Core.Abilities.IAbility>? LostAbilitiesNow() =>
        CurrentAbilityLoss() is { } loss
            ? AbilitiesOfEveryFace.Where(loss.Takes).ToHashSet<Majik.Core.Abilities.IAbility>(ReferenceEqualityComparer.Instance)
            : null;

    // Rules 603.10a, 608.2h: all members of a simultaneous move see the same pre-event battlefield.
    internal void HoldAsItLeaves() => _heldAsItLeaves = ReadDeparture();

    internal void ReleaseAsItLeaves() => _heldAsItLeaves = null;

    internal Departure TakeAsItLeaves()
    {
        var departure = _heldAsItLeaves ?? ReadDeparture();
        _heldAsItLeaves = null;
        return departure;
    }

    internal (int? Power, int? Toughness) CurrentCreatureBody() =>
        IsEffectivelyCreature()
            ? (GetEffectivePower(), GetEffectiveToughness())
            : (null, null);

    /// <summary>CR 603.10a — the triggered abilities layer 6 effects have given
    /// it, to record as it leaves; read while it is still on the battlefield.</summary>
    internal IReadOnlyList<Majik.Core.Effects.GrantedTrigger> GrantedTriggersAsItLeaves() =>
        ActiveEffects?.GrantedTriggersOf(this) ?? [];

    /// <summary>
    /// CR 508.1f, 732.1 — NOT a tap anyone is told of yet: a creature chosen to
    /// attack is tapped while the attack's costs are paid. The declaration
    /// that stands takes this back and taps it announced
    /// (<see cref="Majik.Core.Primitives.Fx.Tap"/>); a reversed one only takes
    /// it back (<see cref="ReverseTap"/>), so nothing triggers.
    /// </summary>
    internal void HoldTapped()
    {
        if (State.IsTapped) return;
        State.IsTapped = true;
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// CR 732.1 / 614.1c — NOT an untap: takes back a tapped status that by the
    /// rules was never there (a reversed mana payment, a "enters tapped" entry
    /// that did not happen). Nothing is announced and no stun counter is used.
    /// </summary>
    internal void ReverseTap()
    {
        if (!State.IsTapped) return;
        State.IsTapped = false;
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// CR 701.26b — untap the permanent and publish a
    /// <see cref="Majik.Core.Domain.DomainEvents.PermanentUntappedEvent"/>, once
    /// per real untap. Game code untaps through
    /// <see cref="Majik.Core.Primitives.Fx.Untap"/>.
    /// </summary>
    public void Untap()
    {
        if (!State.IsTapped)
        {
            throw new InvalidOperationException("Permanent is not tapped");
        }

        State.IsTapped = false;
        // CR 613 — see Tap(): tap state gates some continuous effects.
        ActiveEffects?.BumpGeneration();
        Majik.Core.Events.EventBusRegistry.Get(Controller)
            ?.Publish(new Majik.Core.Domain.DomainEvents.PermanentUntappedEvent(this));
    }

    /// <summary>CR 701.31 — it is monstrous. A property of the object on the
    /// battlefield: a creature that returns is not monstrous.</summary>
    public bool IsMonstrous
    {
        get => State.IsMonstrous;
        internal set => State.IsMonstrous = value;
    }

    /// <summary>True if a loyalty ability (CR 606.5) has been activated
    /// on this permanent during the current turn. Reset by
    /// <see cref="ResetTurnState"/>.</summary>
    public bool LoyaltyAbilityActivatedThisTurn
    {
        get => State.LoyaltyAbilityActivatedThisTurn;
        internal set => State.LoyaltyAbilityActivatedThisTurn = value;
    }

    /// <summary>CR 701.43 — this object has been exerted this turn, by
    /// whatever exerted it ("If this creature hasn't been exerted this turn").
    /// A new object has not been (CR 400.7). Set by
    /// <see cref="Majik.Core.Keywords.ExertAction"/>, cleared in the cleanup
    /// step.</summary>
    public bool ExertedThisTurn
    {
        get => State.ExertedThisTurn;
        internal set => State.ExertedThisTurn = value;
    }

    // -----------------------------------------------------------------------
    // CR 306.5 / 711 — the loyalty body.
    //
    // Loyalty is loyalty counters (CR 306.5c): there is one store, the counter
    // bag, for every permanent that is a planeswalker. A planeswalker CARD is a
    // <see cref="Planeswalker"/> instance. A transform DFC whose FRONT face is
    // a creature (Ral, Monsoon Mage) is built as a <see cref="Creature"/>
    // instance, as is a Spark Double entering as a copy of a planeswalker:
    // re-classing the runtime object would touch zone/identity, so such a
    // permanent carries a loyalty BODY instead (the printed loyalty it has as a
    // planeswalker). The loyalty subsystem asks
    // <see cref="GetEffectiveLoyalty"/> / <see cref="IsEffectivePlaneswalker"/>
    // and never the concrete subclass.
    // -----------------------------------------------------------------------

    /// <summary>
    /// CR 306.5a — the printed loyalty of the planeswalker this permanent is
    /// (or is entering as), else <c>null</c>.
    /// </summary>
    internal virtual int? PrintedLoyalty => SelectedPrint is { } faces ? faces.Printed.FirstOrDefault()?.Loyalty : State.LoyaltyBody;

    /// <summary>True on a planeswalker card, whose printed loyalty is its own
    /// (<see cref="Planeswalker.StartingLoyalty"/>), so no loyalty body is
    /// granted to it.</summary>
    private protected virtual bool HasOwnLoyaltyBody => false;

    /// <summary>
    /// CR 711 — grant (or clear, with <c>null</c>) a planeswalker loyalty body
    /// on a non-planeswalker permanent; <paramref name="startingLoyalty"/> is
    /// the printed loyalty of the face or copied card. It places no counters:
    /// they are put on only as a permanent enters the battlefield
    /// (CR 306.5b, <see cref="Services.EntryCounters"/>). A permanent that
    /// transforms into a planeswalker, or becomes a copy of one, while it is
    /// already on the battlefield gets none, so it has loyalty 0 and goes to
    /// the graveyard (CR 306.5c, 704.5i); counters already on it stay.
    /// No-op on a real <see cref="Planeswalker"/>, whose body is its own card.
    /// </summary>
    public void SetTransientLoyalty(int? startingLoyalty)
    {
        if (startingLoyalty is < 0)
            throw new ArgumentException("Loyalty cannot be negative", nameof(startingLoyalty));
        if (HasOwnLoyaltyBody) return;
        State.LoyaltyBody = startingLoyalty;
    }

    /// <summary>
    /// CR 306.5a/c — this permanent's loyalty when it is a planeswalker, else
    /// <c>null</c>: on the battlefield the number of loyalty counters on it,
    /// elsewhere the printed loyalty.
    /// </summary>
    public int? GetEffectiveLoyalty() =>
        PrintedLoyalty is { } printed
            ? (Zone == ZoneType.Battlefield ? Counters.Count(CounterType.Loyalty) : printed)
            : null;

    /// <summary>
    /// True when this permanent has a working loyalty body — either a real
    /// <see cref="Planeswalker"/> or a non-planeswalker carrying a transient
    /// loyalty surface (CR 711 back-face planeswalker).
    /// </summary>
    public bool IsEffectivePlaneswalker() => GetEffectiveLoyalty().HasValue;

    /// <summary>
    /// CR 613.1c / 711 — true when this permanent's EFFECTIVE (layer-computed)
    /// card types include <see cref="Types.CardType.Creature"/>. Distinct from
    /// the C# instance type: a <see cref="Creature"/> instance flipped to a
    /// non-creature DFC back (a planeswalker back) is NOT effectively a
    /// creature, and a <see cref="Land"/> animated by a Layer-4 grant IS. When
    /// <see cref="ActiveEffects"/> is null this falls back to the printed
    /// types. Consulted by the creature-death SBA (CR 704.5f) so a flipped
    /// creature-front DFC is governed by the planeswalker-death SBA instead.
    /// </summary>
    public bool IsEffectivelyCreature()
    {
        if (ActiveEffects == null)
            return CardTypes.Contains(Types.CardType.Creature);
        // #4352 — CR 613.8: card types are settled in layers 1-4, so the read
        // stops there (ContinuousEffectsService.EffectiveTypes). An effect of a
        // later layer that asks "is it a creature?" (an anthem, a pump, a group
        // ability grant) then never re-enters the pass it is part of.
        return ActiveEffects.EffectiveTypes(this).Contains(Types.CardType.Creature);
    }

    /// <summary>
    /// CR 613.1f / 613.8 — true iff this permanent currently has
    /// <paramref name="keyword"/> (printed, or granted by a layer-6 effect, minus
    /// any layer-6 removal). Lifted from <see cref="Creature"/> (#4352) so a land
    /// animated into a creature answers keyword-gated effects ("creatures you
    /// control with flying get +1/+1") the same way. Reads the layer system's
    /// post-layer-6 keyword set without running layer 7
    /// (<see cref="Majik.Core.Effects.ContinuousEffectsService.EffectiveKeywords(Permanent)"/>),
    /// so a layer-7 effect may call it for the permanent it is deciding on.
    /// </summary>
    public bool HasEffectiveKeyword(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return false;
        if (ActiveEffects != null)
        {
            return ActiveEffects.EffectiveKeywords(this).Contains(keyword);
        }
        return Abilities
            .OfType<Majik.Core.Abilities.KeywordAbility>()
            .Any(k => string.Equals(k.Keyword, keyword, StringComparison.OrdinalIgnoreCase));
    }

    // -----------------------------------------------------------------------
    // Permanent-level combat body — effective P/T + marked-damage + lethal
    // damage (CR 613.1c / 119 / 704.5f). The combat damage / lethal-damage
    // model historically lived only on <see cref="Creature"/> (its
    // Power/Toughness props + private _damage field), so an animated NON-creature
    // C# instance — a manland (a <see cref="Land"/> computing as a creature via a
    // Layer-4 type grant) or a Karn-animated artifact — had NO P/T and NO damage
    // surface, even though <see cref="Effects.ContinuousEffectsService.Compute(Permanent)"/>
    // already upgrades its working row to a CreatureCharacteristics with the
    // animated body's P/T. This surface (the analogue of the transient-loyalty
    // body above, CR 711 Option B) lets every permanent that is EFFECTIVELY a
    // creature carry a combat body the combat / SBA subsystems can read —
    // without re-instancing the Land as a Creature (which churns zone refs /
    // attachments / combat-plan refs, the trap the deferral calls out).
    //
    // A real <see cref="Creature"/> OVERRIDES every member below to read/mutate
    // its own authoritative Power/Toughness/Damage fields, so it stays a single
    // source of truth (identical to how <see cref="Planeswalker"/> overrides the
    // loyalty surface). This non-Creature default reads P/T from the layer
    // system and marks damage in a parallel field that only matters while the
    // permanent is effectively a creature.
    // -----------------------------------------------------------------------

    // -----------------------------------------------------------------------
    // CR 208 — the power and toughness a card prints, and its own abilities
    // about them. A creature always has them; a Vehicle (CR 301.7) prints them
    // but has them only while something makes it a creature, so they live
    // here and the layer system seeds from them (CR 613.1).
    // -----------------------------------------------------------------------

    private (int Power, int Toughness)? _printedPowerToughness;

    /// <summary>
    /// CR 208.1 / 208.3 / 301.7a — the power and toughness printed on this
    /// card (or on its back face while that is up), or null when it prints
    /// none. A copiable value (CR 707.2). It is not the current power and
    /// toughness: a noncreature permanent has none (CR 208.3). For those read
    /// <see cref="GetEffectivePower"/>.
    /// </summary>
    public virtual (int Power, int Toughness)? PrintedPowerToughness =>
        SelectedPrint is { } faces ? faces.Stats : UpBackFace is null ? _printedPowerToughness
        : UpBackFace is { IsCreature: true } back ? (back.Power, back.Toughness)
        : null;

    /// <summary>
    /// CR 208.3 / 604.3 — the power and toughness this card has as a card,
    /// off the battlefield: the printed ones with its own defining ability
    /// applied. Null when it prints none.
    /// </summary>
    public virtual (int Power, int Toughness)? CardPowerAndToughness()
    {
        if (PrintedPowerToughness is not { } printed) return null;
        if (CharacteristicPowerToughness is not { } defined || CharacteristicContext.For(this) is not { } ctx)
            return printed;
        return (defined.Power?.Invoke(ctx) ?? printed.Power, defined.Toughness?.Invoke(ctx) ?? printed.Toughness);
    }

    /// <summary>Record the power and toughness the card prints (CR 208.1).</summary>
    public virtual void SetPrintedPowerToughness(int power, int toughness)
    {
        _printedPowerToughness = (power, toughness);
        ActiveEffects?.BumpGeneration();
    }

    private CharacteristicPowerToughness? _definedPowerToughness;

    /// <summary>CR 604.3 — this card's own ability that sets its power
    /// and/or toughness; null for a printed number, and while a back face is
    /// up (CR 712.8e: the front face's abilities are not the permanent's).</summary>
    public CharacteristicPowerToughness? CharacteristicPowerToughness =>
        UpBackFace is null ? _definedPowerToughness : null;

    /// <summary>Give this card its characteristic-defining ability (CR 604.3).</summary>
    public void DefinePowerToughness(CharacteristicPowerToughness ability)
    {
        _definedPowerToughness = ability ?? throw new ArgumentNullException(nameof(ability));
        ActiveEffects?.BumpGeneration();
    }

    private PowerToughnessModifier? _powerToughnessModifier;

    /// <summary>CR 613.4c — this card's own "gets +N/+N" static ability;
    /// null when it has none, and while a back face is up (CR 712.8e).</summary>
    public PowerToughnessModifier? PowerToughnessModifier =>
        UpBackFace is null ? _powerToughnessModifier : null;

    /// <summary>Give this card its own power and toughness modifying ability.</summary>
    public void DefinePowerToughnessModifier(PowerToughnessModifier ability)
    {
        _powerToughnessModifier = ability ?? throw new ArgumentNullException(nameof(ability));
        ActiveEffects?.BumpGeneration();
    }

    /// <summary>
    /// CR 613 / 708.2 — this permanent's EFFECTIVE power after the full layer
    /// pipeline. 0 when it is not effectively a creature (no P/T row). A real
    /// <see cref="Creature"/> overrides this to return its own
    /// <see cref="Creature.Power"/>. For an animated <see cref="Land"/> the value
    /// comes from the Layer-7b set-base P/T registered on animate, surfaced
    /// through <see cref="Effects.ContinuousEffectsService.Compute(Permanent)"/>'s
    /// creature-row upgrade.
    /// </summary>
    public virtual int GetEffectivePower()
    {
        if (ActiveEffects == null) return 0;
        return ActiveEffects.Compute(this) is Effects.CreatureCharacteristics cc ? cc.Power : 0;
    }

    /// <summary>CR 510.1a / 107.1b — the combat damage this permanent's power
    /// is worth: zero when the power is negative.</summary>
    public int CombatDamagePower() => Math.Max(0, GetEffectivePower());

    /// <summary>
    /// CR 613 / 708.2 — this permanent's EFFECTIVE toughness. 0 when not
    /// effectively a creature. A real <see cref="Creature"/> overrides this to
    /// return its own <see cref="Creature.Toughness"/>. See
    /// <see cref="GetEffectivePower"/>.
    /// </summary>
    public virtual int GetEffectiveToughness()
    {
        if (ActiveEffects == null) return 0;
        return ActiveEffects.Compute(this) is Effects.CreatureCharacteristics cc ? cc.Toughness : 0;
    }

    /// <summary>
    /// CR 119 — combat / noncombat damage marked on this permanent's creature
    /// body. A real <see cref="Creature"/> overrides this to read its own
    /// authoritative <see cref="Creature.Damage"/> (the two are the same store);
    /// a non-Creature effectively-creature permanent reads the parallel field.
    /// </summary>
    public virtual int MarkedDamage => State.MarkedDamage;

    /// <summary>
    /// CR 702.2b — set when a deathtouch source deals nonzero damage to this
    /// permanent's creature body; <see cref="HasLethalMarkedDamage"/> treats it
    /// as lethal regardless of toughness. <see cref="Creature"/> overrides this
    /// to read/write its own field so a real creature keeps one store. Cleared
    /// by <see cref="ClearMarkedDamage"/> at cleanup (CR 514.2).
    /// </summary>
    public bool MarkedForDestructionByDeathtouch
    {
        get => State.DealtDeathtouchDamage;
        set => State.DealtDeathtouchDamage = value;
    }

    /// <summary>
    /// CR 119.3 — mark <paramref name="amount"/> damage on this permanent's
    /// creature body, stamping the per-turn
    /// <see cref="WasDealtDamageThisTurn"/> flag at the common Permanent damage
    /// seam (CR 120.3; a 0-amount deal is not damage and is filtered). A real
    /// <see cref="Creature"/> overrides this to route to
    /// <see cref="Creature.TakeDamage"/> (its authoritative Damage field).
    /// </summary>
    public virtual void MarkDamage(int amount)
    {
        if (amount < 0)
            throw new ArgumentException("Damage amount cannot be negative", nameof(amount));
        RecordDamageDealt(amount);
        AddMarkedDamage(amount);
    }

    /// <summary>The one store of marked damage, for every kind of permanent.</summary>
    private protected void AddMarkedDamage(int amount) => State.MarkedDamage += amount;

    private protected void SetMarkedDamage(int amount) => State.MarkedDamage = amount;

    /// <summary>
    /// CR 514.2 / 701.15c — clear all marked damage (and the deathtouch flag)
    /// from this permanent's creature body. A real <see cref="Creature"/>
    /// overrides this to clear its own Damage field.
    /// </summary>
    public virtual void ClearMarkedDamage()
    {
        State.MarkedDamage = 0;
        MarkedForDestructionByDeathtouch = false;
    }

    /// <summary>
    /// CR 704.5f / 702.2b — true when this permanent's creature body has lethal
    /// marked damage (>= effective toughness, with toughness &gt; 0) OR carries
    /// the deathtouch destruction flag. Mirrors
    /// <see cref="Creature.IsDead"/> + <see cref="MarkedForDestructionByDeathtouch"/>
    /// at the Permanent level so the creature-death SBA can govern an animated
    /// non-creature combatant too.
    /// </summary>
    public bool HasLethalMarkedDamage()
    {
        if (MarkedForDestructionByDeathtouch) return true;
        var toughness = GetEffectiveToughness();
        return toughness > 0 && MarkedDamage >= toughness;
    }

    /// <summary>
    /// CR 704.5j — true when this permanent has a loyalty body that has dropped
    /// to 0 (so the planeswalker-death SBA destroys it). False when it carries
    /// no loyalty body.
    /// </summary>
    public bool IsLoyaltyDead() => GetEffectiveLoyalty() is { } loyalty && loyalty <= 0;

    /// <summary>
    /// CR 306.8 / 120.3c — remove <paramref name="amount"/> loyalty counters
    /// (damage / loyalty cost). Returns <c>false</c> when this permanent is not
    /// a planeswalker.
    /// </summary>
    public bool RemoveTransientLoyalty(int amount)
    {
        if (amount < 0)
            throw new ArgumentException("Loyalty removal cannot be negative", nameof(amount));
        if (PrintedLoyalty is null) return false;
        Primitives.Fx.RemoveCounter(this, CounterType.Loyalty, amount);
        return true;
    }

    /// <summary>
    /// CR 606.4 — add <paramref name="amount"/> loyalty counters as a loyalty
    /// cost (a "+N" ability). A cost is not an effect (CR 614.16), but the
    /// other counter replacements still apply. An effect that puts loyalty
    /// counters on a permanent uses <see cref="Services.CountersService"/>.
    /// Returns <c>false</c> when this permanent is not a planeswalker.
    /// </summary>
    public bool AddTransientLoyalty(int amount)
    {
        if (amount < 0)
            throw new ArgumentException("Loyalty addition cannot be negative", nameof(amount));
        if (PrintedLoyalty is null) return false;
        Services.CountersService.Add(this, CounterType.Loyalty, amount, replacements: null, byEffect: false);
        return true;
    }

    /// <summary>
    /// CR 305.2 / 720 — the number of <em>additional</em> land plays this
    /// permanent grants its controller each turn while it is on the
    /// battlefield ("you may play N additional land(s) on each of your
    /// turns"). 0 for the vast majority of permanents; +1 for Exploration /
    /// Dryad of the Ilysian Grove, +2 for Azusa, Lost but Seeking.
    ///
    /// This is a controller-scoped, battlefield-gated static (CR 603.6e —
    /// functions only while the source is on the battlefield). It is summed
    /// live by <see cref="Majik.Core.Game.LandDropTracker"/> over the
    /// permanents the active player controls, so it naturally appears when
    /// the permanent enters and disappears when it leaves (no per-turn
    /// re-application needed — the tracker recomputes on every land-play
    /// validation). Multiple sources stack additively (two Azusas = +4).
    /// </summary>
    public int AdditionalLandPlaysGranted { get; set; }

    // -----------------------------------------------------------------------
    // CR 701.15 — Regeneration shields
    //
    // A "regeneration effect" applies a replacement: the next time this
    // permanent would be destroyed this turn, instead tap it, remove all
    // damage, and remove it from combat. Shields stack (CR 701.15a — each
    // regeneration creates a separate shield) and clear during cleanup
    // (CR 514.2 — "until end of turn" effects end).
    //
    // Modeled as a counter on the permanent rather than a ReplacementBus
    // entry so the destroy gate in
    // <see cref="Majik.Core.CardData.OracleSpellBinder.MoveToGraveyard(Majik.Core.Cards.ICard, Majik.Core.Zones.ZoneMoveReason)"/>
    // can consume shields without needing a Replacements reference (the
    // many destroy-spell factories that route through MoveToGraveyard are
    // called from effect closures that don't capture the bus). The
    // lethal-damage state-based destroy (CR 704.5g / 704.5h) consumes them
    // too, in CreatureDeathCheck; a toughness-0 death (CR 704.5f) is not a
    // destruction and does not (#4045).
    // -----------------------------------------------------------------------

    /// <summary>True if this permanent has at least one active regeneration
    /// shield queued up (CR 701.15a).</summary>
    public bool HasRegenerationShield => State.RegenerationShields > 0;

    /// <summary>Number of regeneration shields queued on this permanent
    /// (CR 701.15a — multiple regeneration effects stack as separate
    /// shields, each consumed independently by the next destroy).</summary>
    public int RegenerationShieldCount => State.RegenerationShields;

    /// <summary>
    /// CR 701.15a — add one regeneration shield to this permanent. The
    /// next time it would be destroyed this turn,
    /// <see cref="ConsumeRegenerationShield"/> taps it, clears damage,
    /// and removes the shield instead of moving it to the graveyard.
    /// Shields stack and clear during cleanup.
    /// </summary>
    public void AddRegenerationShield() => State.RegenerationShields++;

    /// <summary>
    /// CR 701.15c — consume one regeneration shield. Taps the permanent
    /// (if untapped), clears marked damage (creatures only), and
    /// decrements the shield count. Returns <c>true</c> if a shield was
    /// available and consumed.
    /// </summary>
    public bool ConsumeRegenerationShield()
    {
        if (State.RegenerationShields <= 0) return false;
        State.RegenerationShields--;
        Majik.Core.Primitives.Fx.Tap(this, Controller);
        OnRegenerationShieldConsumed();
        // CR 701.19c, 506.4 — a creature that regenerates is removed from
        // combat: it stops being an attacking or blocking creature (and a
        // legal "attacking or blocking creature" target) without ending the
        // rest of the combat.
        Majik.Core.Combat.CombatStatus.RemoveFromCombat(this);
        return true;
    }

    /// <summary>
    /// CR 701.15c hook — called from <see cref="ConsumeRegenerationShield"/>
    /// after the permanent is tapped and the shield count is decremented.
    /// Defaults to a no-op; subclasses that hold per-turn combat damage
    /// (e.g. <see cref="Creature"/>) override to clear it.
    /// </summary>
    protected virtual void OnRegenerationShieldConsumed()
    {
    }

    /// <summary>
    /// CR 514.2 — clear regeneration shields during the cleanup step.
    /// Called by <see cref="Majik.Core.Game.TurnDriver"/> alongside the
    /// damage-clear / continuous-effect / replacement-bus EOT sweep.
    /// </summary>
    public void ClearRegenerationShields() => State.RegenerationShields = 0;

    /// <summary>
    /// CR 120.3 — true once this permanent has been dealt damage at least
    /// once during the current turn. Distinct from marked
    /// <see cref="Majik.Core.Cards.Creature.Damage"/>: a creature healed /
    /// regenerated (or whose damage became -1/-1 counters via wither) still
    /// "was dealt damage this turn", and a planeswalker that took loyalty-
    /// removing damage carries no marked-damage at all. The flag is stamped
    /// on every permanent-damage seam via <see cref="RecordDamageDealt"/>
    /// (combat + noncombat creature damage, wither/infect counter
    /// redirection, planeswalker damage) so payoffs that gate on "a creature
    /// that was dealt damage this turn" / "any target that was dealt damage
    /// this turn" (Needle Drop, CR 120.3) observe the precise condition.
    /// Cleared during the cleanup step (CR 514.2) alongside marked damage by
    /// <see cref="Majik.Core.Game.TurnDriver"/>.
    /// </summary>
    public bool WasDealtDamageThisTurn => State.WasDealtDamageThisTurn;

    /// <summary>
    /// CR 120.3 — record that this permanent was dealt
    /// <paramref name="amount"/> damage this turn, setting
    /// <see cref="WasDealtDamageThisTurn"/>. A non-positive amount is not
    /// "damage" and is ignored (CR 120.3 — 0 damage isn't dealt). The
    /// marked-damage / loyalty-removal / counter bookkeeping itself stays with
    /// the caller (e.g. <see cref="Majik.Core.Cards.Creature.TakeDamage"/>,
    /// the wither counter branches, planeswalker loyalty removal) — this only
    /// stamps the per-turn "was dealt damage" flag.
    /// </summary>
    public void RecordDamageDealt(int amount)
    {
        if (amount > 0) State.WasDealtDamageThisTurn = true;
    }

    /// <summary>
    /// CR 514.2 — clear the per-turn "was dealt damage this turn" flag during
    /// the cleanup step, alongside the marked-damage sweep.
    /// </summary>
    public void ClearWasDealtDamageThisTurn() => State.WasDealtDamageThisTurn = false;

    /// <summary>
    /// Clear per-turn flags (loyalty-once-per-turn, attacked-this-turn,
    /// summoning sickness). Called by the engine during the untap step.
    /// </summary>
    public virtual void ResetTurnState()
    {
        LoyaltyAbilityActivatedThisTurn = false;
        HasSummoningSickness = false;
    }

    /// <summary>
    /// CR 702.74b — set by <see cref="Majik.Core.Costs.EvokeAlternativeCost"/>
    /// when the spell was cast for its evoke cost. The "sacrifice this
    /// creature" ETB trigger added to evoke creatures (CR 702.74c) reads
    /// this as an intervening-if to decide whether to fire. Tagged on the
    /// permanent so it survives the Stack → Battlefield transition
    /// (we set it during the alt-cost's <c>OnResolved</c>, which runs
    /// before <see cref="Majik.Core.Services.StackResolver"/> moves the
    /// card to the battlefield and fires the ETB <see cref="CardMovedEvent"/>).
    /// </summary>
    public bool EvokeWasPaid
    {
        get => State.EvokeWasPaid;
        set => State.EvokeWasPaid = value;
    }

    /// <summary>
    /// CR 702.152b — set by <see cref="Majik.Core.Costs.BlitzAlternativeCost"/>
    /// when the spell was cast for its blitz cost. The three blitz riders added
    /// to blitz creatures (CR 702.152c — gains haste; "when this creature dies,
    /// draw a card"; and a delayed "sacrifice it at the beginning of the next
    /// end step") all gate on this flag so a creature cast for its normal mana
    /// cost (or returned to the battlefield some other way) gets none of them.
    /// Tagged on the permanent so it survives the Stack → Battlefield
    /// transition (we set it during the alt-cost's <c>OnResolved</c>, which runs
    /// before <see cref="Majik.Core.Services.StackResolver"/> moves the card to
    /// the battlefield and fires the ETB <see cref="Majik.Core.Domain.DomainEvents.CardMovedEvent"/>).
    /// Mirror of <see cref="EvokeWasPaid"/>.
    /// </summary>
    public bool BlitzWasPaid
    {
        get => State.BlitzWasPaid;
        set => State.BlitzWasPaid = value;
    }

    /// <summary>
    /// CR 508.1a relaxation — set by effects that let a creature "attack this
    /// turn as though it didn't have defender" (Nivix Cyclops, Axebane
    /// Stag/Assault Formation family). When true, the Defender keyword's
    /// can't-attack rule (CR 702.3b) is ignored for THIS creature for the rest
    /// of the turn; every OTHER attack-legality check (tapped, summoning
    /// sickness, "can't attack" restrictions) still applies normally. This is a
    /// per-turn permission grant, not a keyword removal — the creature still
    /// HAS defender (e.g. for "can't block" effects keyed on defender), it is
    /// merely permitted to be declared as an attacker. Cleared at cleanup
    /// (CR 514.2) alongside other "until end of turn" effects.
    /// </summary>
    public bool CanAttackAsThoughItDidntHaveDefenderThisTurn
    {
        get => State.CanAttackAsThoughItDidntHaveDefenderThisTurn;
        set => State.CanAttackAsThoughItDidntHaveDefenderThisTurn = value;
    }
}
