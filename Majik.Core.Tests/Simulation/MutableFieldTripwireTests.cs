using System.Reflection;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// Reflection-based tripwire: every instance field declared on Card,
/// Permanent, Creature, and Player must appear in the per-type allow-list
/// below. Adding a field to one of these types FAILS this test until the
/// field is classified here AND handled in GameStateCloner.
///
/// Allow-list entries use NORMALIZED names: backing fields of the form
/// &lt;PropName&gt;k__BackingField are mapped to "PropName" before comparison.
/// Plain backing fields (e.g. _zone) use their raw names.
///
/// Classification markers used in comments:
///   COPIED        – copied by the type's copy-ctor / CloneEmpty
///   SHARED-IMMUT  – definition data; shared by reference (never mutated after ctor)
///   SKIPPED-DEFER – reference-bearing / complex; consciously deferred (see note)
/// </summary>
[Trait("Category", "Guard")]
public sealed class MutableFieldTripwireTests
{
    // -----------------------------------------------------------------------
    // Allow-lists
    // -----------------------------------------------------------------------

    private static readonly Dictionary<Type, HashSet<string>> Known = new()
    {
        [typeof(Card)] = new HashSet<string>
        {
            // ── raw backing fields ──────────────────────────────────────────
            "_abilities",                           // COPIED (AddRange — shared ability refs, definition)
            "_nextTriggerSlot",                     // COPIED by Card(Card) so each simulation continues its own trigger creation sequence
            "_object",                              // COPIED (ObjectState.CopyFor, #4575; ObjectStateClassificationTests.ASimulationCopy_*; players re-linked in Card.RelinkReferences)
            "_battlefieldRegistrations",            // COPIED IN PART + REBOUND: casting restrictions only (CarryCastingRestrictionsFrom, #4441). The other while-on-battlefield registrations (#3654 stage 1) are not carried (#3696; the clone's continuous effects are cloned with the effects service)
            "ZoneChanged",                          // NOT COPIED: live-game listeners (the trigger binding of a context-built card); a sim clone has none
            "_abilitiesView",                       // DERIVED-CACHE: lazy AsReadOnly wrapper over _abilities; not copied — clone re-creates lazily over its OWN list
            "_cardTypesView",                       // DERIVED-CACHE: lazy AsReadOnly wrapper over _cardTypes; not copied — clone re-creates lazily
            "_supertypesView",                      // DERIVED-CACHE: lazy AsReadOnly wrapper over _supertypes; not copied — clone re-creates lazily
            "_subtypesView",                        // DERIVED-CACHE: lazy AsReadOnly wrapper over _subtypes; not copied — clone re-creates lazily
            "_commitDepth",                         // NOT COPIED: nonzero only inside one ZoneService commit of this card (#3929); a clone is taken between actions, never inside one
            "HasLeftTheGame",                       // NOT COPIED: true only for a card that left the game with its owner (CR 800.4a); it is in no zone, so no clone ever holds it
            "RemovedFrom",              // A provisional removal by a direct zone caller. Zone placement clears it.
            "HeldBy",                               // NOT COPIED: the live zone list holding the card (#3929); GameStateCloner adds each clone to its cloned zone, which sets it
            "_keepsIdentity",                       // NOT COPIED: true only inside one ZoneService face-up swap of this card (CR 708.8, #3929); never between actions
            "_backFaceLoyaltyAbilities",            // COPIED (AddRange — back-face loyalty DETACH LEDGER; sub-refs of _abilities, shared refs so a flip-back in sim detaches exactly these). Pairs with _mdfcState SKIPPED-DEFER.
            "_frontFaceAbilities",                  // COPIED (CopyFaceStateFrom: a new set of the same ability refs; CR 712.8d)
            "_backFaceAbilities",                   // COPIED (CopyFaceStateFrom, as above; CR 712.8e)
            "_sectionAbilities",                    // COPIED (CopyFaceStateFrom: the same ability refs with their Class level or Case gate)
            "_selfGrants",                          // COPIED (CopyFaceStateFrom), then rebound with the abilities on the simulated card.
            "_cardTypes",                           // COPIED (AddRange — definition)
            "_controller",                          // COPIED (set null; re-linked via RelinkReferences)
            "_pendingBehaviour",                    // NOT COPIED: set on a copy by GameStateCloner pass 2d (#4148), the copy's own rebinder until first use
            "BackFaceOf",                         // COPIED, then re-pointed by SimRebinder to the clone of the set-aside card (GameStateCloner clones it; CR 712.8a)
            "_splitCombinedCost",                   // COPIED (immutable value tuple — CR 709.4b combined split cost)
            "_printedManaCost",                     // SHARED-IMMUT (definition string)
            "_printedManaCostValue",                // SHARED-IMMUT (immutable value object)
            "PrintedName",                          // SHARED-IMMUT (definition string)
            "PrintedBuild",                     // SHARED: printed build inputs, independent of the game
            "DefaultChosenColor",                   // COPIED (definition: the color a "choose a color" card has until one is chosen, #4577)
            "SplitSpec",                            // COPIED (immutable SplitCardSpec record)
            "_mdfcState",                           // SKIPPED-DEFER: complex, has lambda callbacks — see Task 8 concern
            "_offBattlefieldTypes",                 // SHARED-IMMUT (off-battlefield CDA def — shared by ref in copy-ctor)
            "_offBattlefieldSubtypes",              // SHARED-IMMUT (off-battlefield CDA def — shared by ref in copy-ctor)
            "_restrictedCastZones",                 // COPIED (AddRange — definition)
            "_castTimingRestriction",               // SHARED-IMMUT (self cast-timing predicate — definition data, shared by ref in copy-ctor)
            "_subtypes",                            // COPIED (AddRange — definition)
            "_supertypes",                          // COPIED (AddRange — definition)
            "_zone",                                // COPIED (_zone = src._zone)
            "_legacyPrint",                         // immutable physical face record shared with the copy
            "ZoneChangeCount",                      // COPIED (ZoneChangeCount = src.ZoneChangeCount)
            "Timestamp",                            // COPIED (Timestamp = src.Timestamp; CR 613.7, replaced on every zone change)

            // ── auto-property backing fields (normalized to PropName) ────────
            "AdventureSpec",                        // COPIED (definition ref — AdventureSpec = src.AdventureSpec)
            "ColorIndicator",                       // COPIED (immutable list ref)
            "InstanceId",                           // COPIED (InstanceId = src.InstanceId — stable identity)
            "Intensity",                            // COPIED (Intensity = src.Intensity)
            "IsDevoid",                             // COPIED (IsDevoid = src.IsDevoid)
            "IsVanillaShell",                       // COPIED (IsVanillaShell = src.IsVanillaShell)
            "ManaCost",                             // SHARED-IMMUT (definition string)
            "ManaCostValue",                        // SHARED-IMMUT (immutable value object)
            "MiracleCost",                          // COPIED (immutable value-object ref — printed miracle cost, CR 702.94)
            "Name",                                 // SHARED-IMMUT (definition string)
            "OffBattlefieldPower",                  // COPIED (OffBattlefieldPower = src.OffBattlefieldPower — off-battlefield CDA def)
            "OffBattlefieldToughness",              // COPIED (OffBattlefieldToughness = src.OffBattlefieldToughness — off-battlefield CDA def)
            "Owner",                                // COPIED (null initially; re-linked via RelinkReferences)
            "SelfManagesEntersWithCounters",        // COPIED (SelfManagesEntersWithCounters = src.SelfManagesEntersWithCounters — factory self-manages X counters)
            "PrintedFlashback",                     // COPIED (immutable record — printed flashback, CR 702.34a)
            "PrintedSuspend",                       // COPIED (immutable value — printed suspend, CR 702.62a)
            "PrintedEscape",                        // COPIED (immutable record — printed escape, CR 702.138a)
            "PrintedGraveyardCastCost",             // COPIED (immutable string — printed graveyard-cast cost, CR 601.3; CardCopyCloneTests)
            "IsCardCopy",                           // COPIED (a copy of a card made to be cast, CR 707.12; CardCopyCloneTests)
            "PrintedKickerCost",                    // COPIED (immutable value — printed kicker, CR 702.33a)
            "PrintedEvoke",                         // COPIED (immutable record — printed evoke, CR 702.74a)
            "PrintedSpectacleCost",                 // COPIED (immutable value — printed spectacle, CR 702.118a)
            "PrintedDiscardedThisTurnCost",         // COPIED (immutable value — printed discard-gated cost, CR 118.9)
            "PrintedSplice",                        // COPIED (immutable value — printed splice onto Arcane, CR 702.47a)
            "PrintedAlternativeCost",               // COPIED (immutable value: printed alternative cost, CR 118.9)
            "UnreadAlternativeCost",                // COPIED (immutable value: an alternative cost line the grammar does not read)
            "TokenColorsOverride",                  // COPIED (immutable list ref)
        },

        [typeof(Permanent)] = new HashSet<string>
        {
            "_heldAsItLeaves",              // NOT COPIED: transient, held only while a simultaneous move is being made (#5293); no copy is made in the middle of one
            "_faceDownIntrinsicAbilities",  // SKIPPED-DEFER: HashSet<IAbility> — ability refs; face-down ward rarely active; deferred
            "_printedPowerToughness",       // COPIED (CR 208.1 printed value tuple)
            "_definedPowerToughness",       // SHARED-IMMUT (CR 604.3 definition; its evaluators capture no game state, #4432)
            "_powerToughnessModifier",      // SHARED-IMMUT (CR 613.4c definition; its evaluators capture no game state, #4476)
            "_hasBeenOnTheBattlefield", // COPIED (_hasBeenOnTheBattlefield = src._hasBeenOnTheBattlefield)
            "ActiveEffects",            // SKIPPED-DEFER: service ref — intentionally null in sim clone (documented in copy-ctor)
            "AdditionalLandPlaysGranted", // COPIED (AdditionalLandPlaysGranted = src.AdditionalLandPlaysGranted)
            "ClassState",               // COPIED (ClassState = src.ClassState, then rebound to the copy's own with its abilities, #4148)
            "IsToken",                  // COPIED (IsToken = src.IsToken)
            "TokenDefinition",          // SHARED-IMMUT (CR 111.4, 707.2: the record the token was created from; TokenDefinition = src.TokenDefinition)
            "SagaState",                // SKIPPED-DEFER: complex attached tracker — Task 6 deferred
        },

        [typeof(PermanentState)] = new HashSet<string>
        {
            "UntapCount",               // COPIED by value in PermanentState.CopyFor
            "ControlChangeCount",       // COPIED by value in PermanentState.CopyFor
            "Counters",                 // COPIED (deep-copied per type)
            "ReturnsOnDeparture",       // COPIED and rebound to the simulated cards and owners (CopiedExileAbilitiesInAGameTests)
            "IsTapped",                 // COPIED
            "IsFaceDown",               // COPIED
            "IsFlipped",                // COPIED (MemberwiseClone preserves this object's status)
            "BattleProtectorId",        // COPIED (MemberwiseClone preserves the protector seat id)
            "UnlockedDoorBits",         // COPIED (MemberwiseClone preserves the Room designations)
            "IsSolved",                 // COPIED (MemberwiseClone preserves the Case's solved designation, CR 719.3b)
            "FaceDownId",               // COPIED (MemberwiseClone: a copy knows a face-down object by the same id; FaceDownIdCloneTests, #5008)
            "EnchantOnly",              // COPIED by Permanent.RelinkReferences and ObjectSnapshot.CopyFor.
            "PlayerHost",               // COPIED by Permanent.RelinkReferences and ObjectSnapshot.CopyFor.
            "Host",                     // COPIED (re-linked in RelinkReferences pass; AttachedTo reads it)
            "_asItEnded",               // COPIED (re-linked in RelinkReferences pass: the links of an object that left)
            "AttachmentList",           // COPIED (rebuilt in RelinkReferences pass)
            "MarkedDamage",             // COPIED
            "DealtDeathtouchDamage",    // COPIED
            "WasDealtDamageThisTurn",   // COPIED
            "HasSummoningSickness",     // COPIED
            "RegenerationShields",      // COPIED
            "LoyaltyAbilityActivatedThisTurn", // COPIED
            "ExertedThisTurn",          // COPIED
            "LoyaltyBody",              // COPIED
            "EvokeWasPaid",             // COPIED
            "BlitzWasPaid",             // COPIED
            "CanAttackAsThoughItDidntHaveDefenderThisTurn", // COPIED
            "IsMonstrous",              // COPIED
            "Power",                    // SKIPPED: set only on a record of an object that left
            "Toughness",                // SKIPPED: as Power
            "LeftWithBackFaceUp",       // SKIPPED: as Power
            "LeftAtClassLevel",         // SKIPPED: as Power
            "GrantedTriggers",          // SKIPPED: as Power; the ability objects and trigger manager of the live game, so CopyFor leaves a copy none (#5237)
            "LostAbilities",            // SKIPPED: as GrantedTriggers; ability objects of the live game, read only as the departure is announced (CR 603.10a)
        },

        [typeof(Creature)] = new HashSet<string>
        {
            // ── raw backing fields ──────────────────────────────────────────
            "_basePower",               // COPIED (_basePower = src._basePower)
            "_baseToughness",           // COPIED (_baseToughness = src._baseToughness)
        },

        [typeof(Player)] = new HashSet<string>
        {
            // ── raw backing fields ──────────────────────────────────────────
            "_detachedMemory",          // NOT COPIED: for a player seated in no game; BuildCopy carries the records into the copy's game (#4576)
            "_detachedExileLinks",      // NOT COPIED: as _detachedMemory; BuildCopy carries the "exiled with" links into the copy's game (#4577)
            "_citysBlessingBus",        // SKIPPED-DEFER: IEventBus ref — not needed in sim clone (sim doesn't use event bus)
            "_emblems",                 // COPIED (_emblems.AddRange(src._emblems) — immutable emblem refs)
            "_hasCitysBlessing",        // COPIED (clone._hasCitysBlessing = _hasCitysBlessing)
            "_hasLost",                 // COPIED (clone._hasLost = _hasLost)
            "_lifeTotal",               // COPIED (via startingLife ctor arg → _lifeTotal)
            "_costSpend",               // SKIPPED-TRANSIENT: set only while a cost is being paid (#4094, #4455); null between actions
            "_manaPaymentPermissions",   // COPIED (each permission rebuilds its ability for the cloned player)
            "_manaPool",                // COPIED (clone._manaPool = _manaPool)
            "_manaProvenance",          // COPIED (clone._manaProvenance.AddRange(_manaProvenance))
            "_otherCounters",           // COPIED (foreach loop copies all entries)

            // ── auto-property backing fields (normalized) ────────────────────
            "AutoPayKeepsLastLife",     // COPIED (clone.AutoPayKeepsLastLife = AutoPayKeepsLastLife, #4023)
            "NeverPaysLastLifeForMana", // COPIED (clone.NeverPaysLastLifeForMana = NeverPaysLastLifeForMana, #4115)
            "CompanionUsedThisGame",    // COPIED (clone.CompanionUsedThisGame = CompanionUsedThisGame)
            "EnergyCounters",           // COPIED (clone.EnergyCounters = EnergyCounters)
            "Game",                     // SET BY THE SANDBOX: SandboxGame seats each cloned player in its own services (#4001)
            "HasNoMaximumHandSizeForRestOfGame", // COPIED (clone.HasNoMaximumHandSizeForRestOfGame = ...)
            "Id",                       // COPIED (clone.Id = Id — stable identity)
            "LifeGainedThisTurn",       // COPIED (clone.LifeGainedThisTurn = LifeGainedThisTurn)
            "Speed",                    // COPIED (CloneEmpty preserves the player's speed).
            "LastSpeedTriggerTurn",      // COPIED (CloneEmpty preserves the turn that already used the speed trigger).
            "LifeLostThisTurn",         // COPIED (clone.LifeLostThisTurn = LifeLostThisTurn)
            "Name",                     // SHARED-IMMUT (passed as ctor arg)
            "PoisonCounters",           // COPIED (clone.PoisonCounters = PoisonCounters)
            "SimCastingRestrictions",   // SET BY THE CLONER: the copy's own casting restrictions (#4441)
            "SpellsCastThisTurn",       // COPIED (clone.SpellsCastThisTurn = SpellsCastThisTurn)
            "InstantAndSorcerySpellsCastThisTurn", // COPIED
            "CardsDrawnThisTurn",       // COPIED
            "_spellCostReductions",     // COPIED (AddRange of immutable ability refs)
            "Replacements",             // SET BY THE SANDBOX: SandboxGame attaches its own bus to each cloned player
            "Ring",                     // SKIPPED-DEFER: RingState ref-bearing — deferred per CloneEmpty comment
            "TriedToDrawFromEmptyLibrary", // COPIED (clone.TriedToDrawFromEmptyLibrary = TriedToDrawFromEmptyLibrary)
            "_damageIncidentsThisTurn", // COPIED (preserves the damage tally for reversal)
            "Zones",                    // COPIED (empty ZoneManager created by ctor; zone cards added in later passes)
        },
    };

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Normalize a field name: strip auto-property backing-field wrapper so
    /// &lt;PropName&gt;k__BackingField becomes "PropName". Plain fields (_foo,
    /// publicField) pass through unchanged.
    /// </summary>
    private static string Normalize(string rawFieldName)
    {
        // Compiler-generated backing fields look like: <PropertyName>k__BackingField
        if (rawFieldName.StartsWith('<') && rawFieldName.Contains(">k__BackingField"))
        {
            var end = rawFieldName.IndexOf('>');
            return rawFieldName.Substring(1, end - 1);
        }
        return rawFieldName;
    }

    // -----------------------------------------------------------------------
    // Tests
    // -----------------------------------------------------------------------

    public static IEnumerable<object[]> Types() =>
        new[] { typeof(Card), typeof(Permanent), typeof(PermanentState), typeof(Creature), typeof(Player) }
            .Select(t => new object[] { t });

    [Theory]
    [MemberData(nameof(Types))]
    public void NoUnacknowledgedInstanceFields(Type t)
    {
        // DeclaredOnly: only fields declared on THIS type, not inherited ones —
        // each type's allow-list covers its own fields, base-type fields are
        // covered by the base type's own entry.
        var actual = t
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(f => !f.IsLiteral)          // exclude const fields
            .Select(f => Normalize(f.Name))    // normalize backing-field names
            .ToHashSet();

        var unknown = actual.Except(Known[t]).ToList();
        unknown.Should().BeEmpty(
            $"new instance field(s) on {t.Name} must be classified in MutableFieldTripwireTests.Known " +
            $"AND handled in GameStateCloner. Unknown fields: {string.Join(", ", unknown)}");
    }
}
