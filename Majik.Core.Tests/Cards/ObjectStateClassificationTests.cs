using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4498 / #4575 / CR 400.7 — the guard on "what a card forgets when it changes
/// zones". Per-object state belongs in <see cref="ObjectState"/>, which is
/// replaced as a whole; anything stored anywhere else has to be listed here with
/// what it is, and what a zone change keeps is listed move by move below.
/// </summary>
[Trait("Category", "Guard")]
public class ObjectStateClassificationTests
{
    private const BindingFlags DeclaredInstance =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private const BindingFlags DeclaredAny = DeclaredInstance | BindingFlags.Static;

    /// <summary>The card, not an object on the battlefield: printed values, owner
    /// and controller, abilities, zone bookkeeping.</summary>
    private static readonly string[] TheCard =
    [
        "Card.InstanceId", "Card.PrintedBuild", "Card._legacyPrint", "Card.Owner", "Card._controller", "Card.PrintedName",
        "Card._abilities", "Card._abilitiesView", "Card._nextTriggerSlot", "Card._frontFaceAbilities", "Card._backFaceAbilities", "Card._sectionAbilities",
        "Card._backFaceLoyaltyAbilities", "Card._pendingBehaviour", "Card._battlefieldRegistrations",
        "Card._cardTypes", "Card._cardTypesView", "Card._supertypes", "Card._supertypesView",
        "Card._subtypes", "Card._subtypesView", "Card._offBattlefieldTypes", "Card._offBattlefieldSubtypes",
        "Card.OffBattlefieldPower", "Card.OffBattlefieldToughness", "Card._printedManaCost",
        "Card._printedManaCostValue", "Card._splitCombinedCost", "Card.ColorIndicator", "Card.IsDevoid",
        "Card.TokenColorsOverride", "Card.AdventureSpec", "Card.SplitSpec", "Card._mdfcState", "Card.BackFaceOf",
        "Card._castTimingRestriction", "Card._restrictedCastZones", "Card.IsVanillaShell",
        "Card.SelfManagesEntersWithCounters", "Card.PrintedEvoke", "Card.PrintedFlashback",
        "Card.PrintedKickerCost", "Card.PrintedSpectacleCost", "Card.PrintedDiscardedThisTurnCost", "Card.PrintedSplice", "Card.PrintedAlternativeCost", "Card.UnreadAlternativeCost", "Card.PrintedSuspend", "Card.PrintedEscape", "Card.MiracleCost", "Card.PrintedGraveyardCastCost",
        // what the object is in every zone, until it ceases to exist (CR 707.12, 704.5e)
        "Card.IsCardCopy",
        "Card.Intensity", "Card.DefaultChosenColor", "Card._zone", "Card.ZoneChangeCount", "Card.Timestamp", "Card.ZoneChanged", "Card.HeldBy", "Card.RemovedFrom",
        "Card._commitDepth", "Card._keepsIdentity", "Card.HasLeftTheGame",
        // zone bookkeeping: what it was as it leaves, held during a simultaneous move (#5293)
        "Permanent._heldAsItLeaves",
        "Creature._basePower", "Creature._baseToughness",
        "Permanent._printedPowerToughness", "Permanent._definedPowerToughness", "Permanent._powerToughnessModifier",
        "Battle.StartingDefense", "Planeswalker.StartingLoyalty", "ManifestedCreature.UnderlyingCard",
        "Permanent.IsToken", "Permanent.TokenDefinition", "Permanent.ActiveEffects", "Permanent.AdditionalLandPlaysGranted",
        "Permanent._faceDownIntrinsicAbilities",
    ];

    /// <summary>Per-object state: the bag, the records of the object that left,
    /// and the trackers reset by Permanent.OnBecameNewObject.</summary>
    private static readonly string[] PerObject =
    [
        "Card._object", "Permanent._hasBeenOnTheBattlefield",
        "Permanent.SagaState", "Permanent.ClassState",
    ];

    /// <summary>Side tables keyed by a card or ability: wiring, caches and a
    /// trigger's scratch value only. What an object chose or exiled is not one
    /// of them: choices are <see cref="ChoiceSlots"/>, "exiled with" is
    /// <see cref="ExileLinks"/>. Shrink-only.</summary>
    private static readonly string[] SideTables =
    [
        // cache: which re-entries have already been reported, so each is reported once
        "ContinuousEffectsService.ReportedReentry",
        // cache: which contained faults an object has already reported
        "EngineDiagnostics.ReportedOnce",
        // trigger scratch: the life amount a trigger saw, until it resolves
        // wiring: the card's graveyard-cast permission registration
        // wiring: which cards already have their graveyard-exile ability bound
        "GraveyardExileBinder.Bound",
        // wiring: a hand's reveal list, kept per player
        "HandReveals.Lists",
        // trigger scratch: the damage amount a trigger saw, until it resolves
        // wiring: the card's graveyard-cast permission registration
        // cache: the cost declaration of a mana ability object
        "ManaAbilityCosts.Declarations",
        // wiring: which services a prowess ability is already subscribed to
        "ProwessFactory.BoundServices",
        // cache: the two halves built for a split card (printed data)
        "SplitCards.Halves",
        // cache: from a half back to the split card it was built from
        "SplitCards.References",
        // cache: the card definition looked up for a card
        "TurnDriver._definitionMemo",
        // trigger scratch: the life amount a trigger saw, until it resolves
    ];

    private static string Name(Type type, FieldInfo field)
    {
        var name = field.Name;
        if (name.StartsWith('<')) name = name[1..name.IndexOf('>')];
        return $"{type.Name}.{name}";
    }

    [Fact]
    public void EveryFieldOfACard_IsClassified()
    {
        var declared = typeof(Card).Assembly.GetTypes()
            .Where(t => typeof(Card).IsAssignableFrom(t))
            .SelectMany(t => t.GetFields(DeclaredInstance).Select(f => Name(t, f)));

        declared.Should().BeEquivalentTo(
            TheCard.Concat(PerObject),
            "a new field on a card is either per-object state (put it in a record of ObjectState, which "
            + "is replaced on every zone change, CR 400.7) or has to be listed here");
    }

    [Fact]
    public void EverySideTable_IsClassified()
    {
        var declared = typeof(Card).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(DeclaredAny)
                .Where(f => f.FieldType.IsGenericType
                            && f.FieldType.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>))
                .Select(f => Name(t, f)));

        declared.Should().BeEquivalentTo(
            SideTables,
            "state kept beside a card survives its zone changes (CR 400.7): per-object state "
            + "belongs in ObjectState");
    }

    // ---- PermanentState itself ------------------------------------------

    /// <summary>Written only on the record of an object that has left.</summary>
    private static readonly string[] SetAsItLeaves = ["Power", "Toughness", "LeftWithBackFaceUp", "LeftAtClassLevel", "GrantedTriggers", "LostAbilities", "LeftWithNames"];

    /// <summary>Links and collections, checked by name below.</summary>
    private static readonly string[] Links = ["Host", "EnchantOnly", "PlayerHost", "Counters", "AttachmentList"];

    private static PermanentState StateOf(Permanent permanent) =>
        (PermanentState)typeof(Permanent).GetProperty("State", DeclaredInstance)!.GetValue(permanent)!;

    private static PropertyInfo[] Properties() => typeof(PermanentState).GetProperties(DeclaredInstance);

    /// <summary>Everything the bag can hold, set to something a new object does not have.</summary>
    private static void Dirty(Permanent permanent)
    {
        var state = StateOf(permanent);
        foreach (var property in Properties().Where(p => p.SetMethod != null && !Links.Contains(p.Name)))
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object value = type == typeof(bool) ? property.Name != "HasSummoningSickness"
                : type == typeof(int) ? 3
                : type == typeof(List<Majik.Core.Primitives.DepartureHold>) ? new List<Majik.Core.Primitives.DepartureHold>()
                : type == typeof(DateTime) ? DateTime.UnixEpoch
                : type == typeof(Guid) ? Guid.NewGuid()
                : type == typeof(IReadOnlyList<Majik.Core.Effects.GrantedTrigger>) ? new Majik.Core.Effects.GrantedTrigger[1]
                : type == typeof(IReadOnlySet<Majik.Core.Abilities.IAbility>) ? new HashSet<Majik.Core.Abilities.IAbility>()
                : type == typeof(IReadOnlyList<string>) ? new[] { "A name" }
                : throw new InvalidOperationException($"teach this test to set {property.Name} ({type.Name})");
            property.SetValue(state, value);
        }
        state.Counters.Add(CounterType.PlusOnePlusOne, 2);
    }

    private static Dictionary<string, object?> Values(PermanentState state) =>
        Properties()
            .Where(p => p.SetMethod != null && !Links.Contains(p.Name))
            .ToDictionary(p => p.Name, p => p.GetValue(state));

    private static Creature Bear() => new("Grizzly Bears", "{1}{G}", 2, 2);

    // A player in no game, for a card that needs an owner or a field that holds one.
    private static Player APlayer(string name) => new(name);

    private static Creature OnTheBattlefield()
    {
        var bear = Bear();
        // Its owner keeps the last known information of what it was.
        bear.ChangeOwner(APlayer("Owner"));
        bear.SetZone(ZoneType.Hand);
        bear.SetZone(ZoneType.Battlefield);
        return bear;
    }

    [Fact]
    public void LeavingTheBattlefield_GivesTheCardANewState_AndKeepsTheOldOneAsLastKnown()
    {
        var bear = OnTheBattlefield();
        var host = OnTheBattlefield();
        var worn = OnTheBattlefield();
        Dirty(bear);
        bear.AttachTo(host);
        worn.AttachTo(bear);
        var exiled = Bear();
        exiled.SetZone(ZoneType.Exile);
        bear.AddImprinted(exiled);
        var asAPermanent = bear.Ref;
        var had = Values(StateOf(bear));

        bear.SetZone(ZoneType.Graveyard);

        var now = StateOf(bear);
        Values(now).Should().BeEquivalentTo(Values(StateOf(Bear())), "a card has none of it (CR 400.7)");
        now.Counters.HasAny.Should().BeFalse();
        bear.ImprintedCards.Should().BeEmpty();
        bear.AttachedTo.Should().BeNull();
        bear.Attachments.Should().BeEmpty();
        host.Attachments.Should().BeEmpty("the former host no longer lists it");
        worn.AttachedTo.Should().BeNull();

        var gone = bear.AsItLeft()!;
        Values(gone).Where(kv => !SetAsItLeaves.Contains(kv.Key))
            .Should().BeEquivalentTo(had.Where(kv => !SetAsItLeaves.Contains(kv.Key)));
        gone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        gone.AttachedTo.Should().BeSameAs(host);
        gone.Attachments.Should().Equal(worn);
        bear.ExiledBy(asAPermanent, imprintedOnly: true).Should().ContainSingle(
            "the object that left still names what it exiled (CR 607.2a, 608.2h)");
        ObjectViews.Of(bear, null).Status.Should().BeSameAs(gone);
    }

    [Fact]
    public void PowerAndToughness_AreRecordedAsItLastExisted()
    {
        var bear = OnTheBattlefield();
        bear.Counters.Add(CounterType.PlusOnePlusOne, 2);

        bear.SetZone(ZoneType.Graveyard);

        bear.Power.Should().Be(2, "the card in the graveyard has its printed power");
        ObjectViews.Of(bear, null).Power.Should().Be(4, "CR 603.10a / 608.2h");
        ObjectViews.Of(bear, null).Toughness.Should().Be(4);
    }

    [Theory]
    [InlineData(ZoneType.Hand)]
    [InlineData(ZoneType.Stack)]
    public void EnteringAgain_BringsOnlyWhatWasSetBeforeItLanded(ZoneType from)
    {
        var bear = OnTheBattlefield();
        bear.SetZone(from);
        Dirty(bear);

        bear.SetZone(ZoneType.Battlefield);

        var fresh = Values(StateOf(Bear()));
        var carried = Values(StateOf(bear))
            .Where(kv => !Equals(kv.Value, fresh[kv.Key]))
            .Select(kv => kv.Key);
        string[] expected = from == ZoneType.Stack
            ? ["IsTapped", "IsFaceDown", "FaceDownId", "LoyaltyBody", "EvokeWasPaid", "BlitzWasPaid"]
            : ["IsTapped", "IsFaceDown", "FaceDownId", "LoyaltyBody"];
        carried.Should().BeEquivalentTo(expected);
        // (A card put straight onto a board with a loyalty body gets that loyalty.)
        bear.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
    }

    [Fact]
    public void ASpellThatLeavesTheStackUnresolved_HasPaidNothingForTheNextCast()
    {
        var bear = Bear();
        bear.SetZone(ZoneType.Hand);
        bear.SetZone(ZoneType.Stack);
        bear.EvokeWasPaid = true;
        bear.BlitzWasPaid = true;

        bear.SetZone(ZoneType.Graveyard); // countered

        bear.EvokeWasPaid.Should().BeFalse();
        bear.BlitzWasPaid.Should().BeFalse();
    }

    [Fact]
    public void ASimulationCopy_CarriesTheWholeState()
    {
        var bear = OnTheBattlefield();
        Dirty(bear);

        var copy = (Permanent)bear.CloneForSim();


        Values(StateOf(copy)).Where(kv => !SetAsItLeaves.Contains(kv.Key))
            .Should().BeEquivalentTo(Values(StateOf(bear)).Where(kv => !SetAsItLeaves.Contains(kv.Key)));
        copy.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
    }

    // #4568 / CR 708.8 — turning face up moves the face-down permanent's state
    // as a whole. This sets every property PermanentState has, by reflection,
    // so one added later is checked here without an edit.
    [Fact]
    public void TurningFaceUp_CarriesEveryPropertyOfTheState()
    {
        var card = Bear();
        card.ChangeOwner(APlayer("Owner"));
        var faceDown = new ManifestedCreature(card);
        faceDown.ChangeOwner(card.Owner!);
        faceDown.SetZone(ZoneType.Hand);
        faceDown.SetZone(ZoneType.Battlefield);
        var host = OnTheBattlefield();
        var worn = OnTheBattlefield();
        Dirty(faceDown);
        faceDown.AttachTo(host);
        worn.AttachTo(faceDown);
        var had = Values(StateOf(faceDown));

        faceDown.TryTurnFaceUp().Should().BeSameAs(card);

        // Turning face up is what clears what said "face down".
        had["IsFaceDown"] = false;
        had["FaceDownId"] = null;
        Values(StateOf(card)).Should().BeEquivalentTo(had);
        card.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        card.AttachedTo.Should().BeSameAs(host);
        host.Attachments.Should().Equal(card);
        card.Attachments.Should().Equal(worn);
        worn.AttachedTo.Should().BeSameAs(card);
    }

    // ---- what a zone change keeps ----------------------------------------

    private static readonly Type[] Records =
        [typeof(CastStamps), typeof(SpellStamps), typeof(CastPermissions), typeof(ExileStatus), typeof(ChoiceSlots)];

    private static FieldInfo[] FieldsOf(Type record) => record.GetFields(DeclaredInstance);

    /// <summary>A record with every member set to something a new one does not have.</summary>
    private static object Filled(Type record)
    {
        var filled = Activator.CreateInstance(record)!;
        foreach (var field in FieldsOf(record))
        {
            var type = Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType;
            object value = type == typeof(bool) ? true
                : type == typeof(int) ? 3
                : type == typeof(Guid) ? Guid.NewGuid()
                : type == typeof(string) ? "Goblin"
                : type == typeof(ManaColor) ? ManaColor.Red
                : type == typeof(CardType) ? CardType.Artifact
                : type == typeof(ObjectRef) ? new ObjectRef(Guid.NewGuid(), 1)
                : type == typeof(ManaCost) ? ManaCost.Parse("{1}")
                : type == typeof(Player) ? APlayer("Alice")
                : type == typeof(Player[]) ? new[] { APlayer("Alice") }
                : type == typeof(SpellFace) ? new SpellFace("Face", ManaCost.Parse("{R}"), [CardType.Instant], [])
                : type == typeof(CastPermissions) ? new CastPermissions { RuntimeExileCastCost = ManaCost.Parse("{1}") }
                : type == typeof(IReadOnlyList<ManaColor>) ? new[] { ManaColor.Red }
                : type == typeof(IReadOnlyDictionary<ManaColor, int>) ? new Dictionary<ManaColor, int> { [ManaColor.Red] = 1 }
                : type == typeof(IReadOnlyList<IReadOnlyList<object>>) ? new IReadOnlyList<object>[] { [] }
                : throw new InvalidOperationException($"teach this test to set {record.Name}.{field.Name} ({type.Name})");
            field.SetValue(filled, value);
        }

        return filled;
    }

    private static ObjectState FilledObject(Permanent owner)
    {
        Dirty(owner);
        return new ObjectState
        {
            Permanent = StateOf(owner),
            Cast = (CastStamps)Filled(typeof(CastStamps)),
            Spell = (SpellStamps)Filled(typeof(SpellStamps)),
            Permissions = (CastPermissions)Filled(typeof(CastPermissions)),
            Exile = (ExileStatus)Filled(typeof(ExileStatus)),
            Choices = (ChoiceSlots)Filled(typeof(ChoiceSlots)),
        };
    }

    public static TheoryData<ZoneType, ZoneType> EveryZoneChange()
    {
        var moves = new TheoryData<ZoneType, ZoneType>();
        var zones = Enum.GetValues<ZoneType>();
        foreach (var from in zones)
        foreach (var to in zones.Where(z => z != from))
            moves.Add(from, to);
        return moves;
    }

    [Theory]
    [MemberData(nameof(EveryZoneChange))]
    public void AZoneChange_KeepsOnlyWhatIsListed(ZoneType from, ZoneType to)
    {
        var bear = Bear();
        var old = FilledObject(bear);

        var next = ObjectState.CarryOver(old, from, to, bear);

        // CR 400.7g, 601.2 — onto the stack: the permissions and what the cast
        // has announced. CR 400.7d — a resolving permanent: how it was cast.
        next.Cast.Should().BeSameAs(to == ZoneType.Stack || (from == ZoneType.Stack && to == ZoneType.Battlefield) ? old.Cast : null);
        next.Spell.Should().BeSameAs(to == ZoneType.Stack ? old.Spell : null);
        // CR 715.3d — into exile from the stack: only what the spell grants.
        next.Permissions.Should().BeSameAs(
            to == ZoneType.Stack ? old.Permissions
            : from == ZoneType.Stack && to == ZoneType.Exile ? old.Spell!.PermissionOnceExiled
            : null);
        next.Exile.Should().BeNull("what held in exile never comes along (CR 400.7, 406.3, 607.2a)");
        // CR 614.12 — a choice made as it enters is written before or as the
        // move onto the battlefield commits; no other move keeps one.
        next.Choices.Should().BeSameAs(to == ZoneType.Battlefield ? old.Choices : null);

        string[] kept = to switch
        {
            ZoneType.Stack => ["IsFaceDown", "FaceDownId"],
            ZoneType.Battlefield when from == ZoneType.Stack => ["IsTapped", "IsFaceDown", "FaceDownId", "LoyaltyBody", "EvokeWasPaid", "BlitzWasPaid"],
            ZoneType.Battlefield => ["IsTapped", "IsFaceDown", "FaceDownId", "LoyaltyBody"],
            _ => [],
        };
        var fresh = Values(StateOf(Bear()));
        var carried = next.Permanent is null
            ? []
            : Values(next.Permanent).Where(kv => !Equals(kv.Value, fresh[kv.Key])).Select(kv => kv.Key);
        carried.Should().BeEquivalentTo(kept);
        (next.Permanent?.Counters.HasAny ?? false).Should().BeFalse("CR 122.2");
    }

    [Fact]
    public void ACardThatChangesZones_HasNoneOfWhatTheObjectBeforeHad()
    {
        var bear = Bear();
        bear.SetZone(ZoneType.Hand);
        bear.SetZone(ZoneType.Graveyard);
        bear.GrantRuntimeFlashback(ManaCost.Parse("{1}"));
        bear.GrantRuntimeEscape(ManaCost.Parse("{1}"), 3);
        bear.SetWasCast(true);

        bear.SetZone(ZoneType.Hand);

        bear.RuntimeFlashbackCost.Should().BeNull();
        bear.RuntimeEscapeCost.Should().BeNull();
        bear.WasCast.Should().BeFalse();
    }

    // CR 732.1 — a reversed cast leaves nothing of the attempt, and gives back
    // what the card had where it was.
    [Fact]
    public void AReversedCast_GivesBackTheExiledObject()
    {
        var alice = APlayer("Alice");
        var bear = Bear();
        bear.SetOwner(alice);
        alice.Zones.Exile.AddCard(bear);
        bear.SetZone(ZoneType.Exile);
        bear.MarkExiledFaceDown([alice]);
        bear.GrantRuntimeExileCast(alice, ManaCost.Parse("{1}"));
        var checkpoint = CastCheckpoint.Of(bear);

        alice.Zones.Exile.RemoveCard(bear);
        bear.SetZone(ZoneType.Stack);
        bear.SetWasKicked(true);
        bear.SetZone(ZoneType.Exile);
        alice.Zones.Exile.AddCard(bear);
        checkpoint.Reverse();

        bear.IsExiledFaceDown.Should().BeTrue();
        bear.FaceDownExileLookers.Should().Equal(alice);
        bear.RuntimeExileCastAllowedCaster.Should().BeSameAs(alice);
        bear.WasKicked.Should().BeFalse();
        ObjectViews.Of(bear, null).Cast.WasKicked.Should().BeFalse("the attempt never happened");
    }

    [Fact]
    public void ASimulationCopy_CarriesEveryRecord()
    {
        var bear = Bear();
        bear.SetZone(ZoneType.Hand);
        var source = FilledObject(bear);

        var copy = source.CopyFor(Bear());

        object[] had = [source.Cast!, source.Spell!, source.Permissions!, source.Exile!, source.Choices!];
        object[] has = [copy.Cast!, copy.Spell!, copy.Permissions!, copy.Exile!, copy.Choices!];
        for (var i = 0; i < Records.Length; i++)
        {
            has[i].Should().NotBeSameAs(had[i]);
            foreach (var field in FieldsOf(Records[i]))
            {
                field.GetValue(has[i]).Should().BeEquivalentTo(field.GetValue(had[i]), field.Name);
            }
        }
    }
}
