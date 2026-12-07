using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4498 / CR 400.7 — the guard on "what a card forgets when it leaves the
/// battlefield". Per-object state of a permanent belongs in
/// <see cref="PermanentState"/>, which is replaced as a whole; anything stored
/// anywhere else has to be listed here with what it is.
/// </summary>
public class PermanentStateClassificationTests
{
    private const BindingFlags DeclaredInstance =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private const BindingFlags DeclaredAny = DeclaredInstance | BindingFlags.Static;

    /// <summary>The card, not an object on the battlefield: printed values, owner
    /// and controller, abilities, zone bookkeeping.</summary>
    private static readonly string[] TheCard =
    [
        "Card.InstanceId", "Card.Owner", "Card._controller", "Card.PrintedName",
        "Card._abilities", "Card._abilitiesView", "Card._frontFaceAbilities", "Card._backFaceAbilities",
        "Card._backFaceLoyaltyAbilities", "Card._pendingBehaviour", "Card._battlefieldRegistrations",
        "Card._cardTypes", "Card._cardTypesView", "Card._supertypes", "Card._supertypesView",
        "Card._subtypes", "Card._subtypesView", "Card._offBattlefieldTypes", "Card._offBattlefieldSubtypes",
        "Card.OffBattlefieldPower", "Card.OffBattlefieldToughness", "Card._printedManaCost",
        "Card._printedManaCostValue", "Card._splitCombinedCost", "Card.ColorIndicator", "Card.IsDevoid",
        "Card.TokenColorsOverride", "Card.AdventureSpec", "Card.SplitSpec", "Card._mdfcState", "Card.BackFaceOf",
        "Card._castTimingRestriction", "Card._restrictedCastZones", "Card.IsVanillaShell",
        "Card.SelfManagesEntersWithCounters", "Card.PrintedEvoke", "Card.PrintedFlashback",
        "Card.PrintedKickerCost", "Card.PrintedSpectacleCost", "Card.PrintedSuspend", "Card.MiracleCost",
        "Card.Intensity", "Card._zone", "Card.ZoneChangeCount", "Card.ZoneChanged", "Card.HeldBy",
        "Card._commitDepth", "Card._keepsIdentity",
        "Creature._basePower", "Creature._baseToughness",
        "Permanent._printedPowerToughness", "Permanent._definedPowerToughness", "Permanent._powerToughnessModifier",
        "Creature.IsCommander", "Planeswalker.StartingLoyalty", "ManifestedCreature.UnderlyingCard",
        "Permanent.IsToken", "Permanent.ActiveEffects", "Permanent.AdditionalLandPlaysGranted",
        "Permanent._faceDownIntrinsicAbilities",
    ];

    /// <summary>About a cast, or about the card's stay in a zone other than the
    /// battlefield; set and cleared by the cast flow, the zone setter or the
    /// zone service.</summary>
    private static readonly string[] CastOrOtherZone =
    [
        "Card._castFace", "Card._leftWithBackFaceUp", "Card._exiledFaceDown", "Card._faceDownLookers",
        "Card.ExiledWith", "Card.ExileOnResolution", "Card.ReturnToHandOnResolution",
        "Card.ShuffleIntoLibraryOnResolution", "Card.HasGiftPromised", "Card.MadnessCastX",
        "Card.MayPlayFromGraveyard", "Card.PendingCastColorCounts", "Card.PendingCastColors",
        "Card.PendingCastTargets", "Card.PendingCastUncounterable", "Card.PendingCastX",
        "Card.PendingDelveExiledCount", "Card.TotalManaSpentThisCast", "Card.RuntimeEscapeCost",
        "Card.RuntimeEscapeExileCount", "Card.RuntimeExileCastAllowedCaster", "Card.RuntimeExileCastCost",
        "Card.RuntimeExileCastIsMadness", "Card.RuntimeExileCastSpendAsAnyColor",
        "Card.RuntimeExileLandPlayAllowedPlayer", "Card.RuntimeFlashbackCost", "Card.RuntimeGraveyardCastCost",
        "Card.RuntimeGraveyardNonOwnerCastAllowedCaster", "Card.RuntimeGraveyardNonOwnerCastAnyTypeMana",
        "Card.RuntimeGraveyardNonOwnerCastCost", "Card.RuntimeMiracleCost", "Card.SuspendTimeCounters",
        "Card.TimesKicked", "Card.WasBargained", "Card.WasCast", "Card.WasCastForEscape",
        "Card.WasCastForMadnessCost", "Card.WasCastForSurge", "Card.WasCastFromGraveyard",
        "Card.WasCastFromHand", "Card.WasCastFromLibrary", "Card.WasCastFromSuspend", "Card.WasKicked",
        "Card.WasOffspringPaid", "Card.WasPlacedFromLibrary",
    ];

    /// <summary>The permanent's per-object state: the bag, the record of the one
    /// that left, and the trackers reset by ResetOnLeaveBattlefield.</summary>
    private static readonly string[] PerObject =
    [
        "Permanent._state", "Permanent.LastKnown",
        "Permanent.SagaState", "Permanent.ClassState", "Permanent.BattleState",
    ];

    /// <summary>Side tables keyed by a card or ability. A choice made "as it
    /// enters" is written again by the next entry; the rest is wiring, caches or
    /// a trigger's scratch value.</summary>
    private static readonly string[] SideTables =
    [
        // as-enters choices
        "CardNameChoice._chosen", "ColorChoiceRegistry._choices", "CreatureTypes._choices",
        "AdaptiveAutomatonFactory._chosenType", "BannerOfKinshipFactory._chosenType",
        "CavernOfSoulsFactory._chosenType", "CloudKeyFactory._chosenType", "DauntlessBodyguardFactory._chosen",
        "EngineeredPlagueFactory._chosenType", "MetallicMimicFactory._chosenType",
        "OracleManaBinder._chosenColors", "PatchworkBannerFactory._chosenType",
        "PlagueEngineerFactory._chosenType", "PlagueEngineerFactory._liveChoice",
        "SecludedCourtyardFactory._chosenType", "ThreeTreeCityFactory._chosenType",
        "TrespassersCurseFactory._enchanted", "UnclaimedTerritoryFactory._chosenType",
        // "exiled with it" links held by a factory
        "BomatCourierFactory._state", "DauthiVoidwalkerFactory._state", "EmperorOfBonesFactory._state",
        "ValgavothTerrorEaterFactory._state",
        // wiring, caches, trigger scratch
        "ContinuousEffectsService.ReportedReentry", "EnduringTenacityFactory._pendingAmounts",
        "FestivalOfEmbersFactory._gates", "GraveyardExileBinder.Bound", "HandReveals.Lists",
        "KavuPredatorFactory._pendingAmounts", "LurrusOfTheDreamDenFactory._gates",
        "ManaAbilityCosts.Declarations", "ProwessFactory.BoundServices",
        "SplinterTwinLifecycleAccessor._lifecycles", "SplitCards.Halves", "SplitCards.References",
        "TurnDriver._definitionMemo", "VitoThornOfTheDuskRoseFactory._pendingAmounts",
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
            TheCard.Concat(CastOrOtherZone).Concat(PerObject),
            "a new field on a card is either per-object state of a permanent (put it in PermanentState, "
            + "which is replaced when it leaves the battlefield, CR 400.7) or has to be listed here");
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
            "state kept beside a card survives its zone changes (CR 400.7): per-object state of a "
            + "permanent belongs in PermanentState");
    }

    // ---- PermanentState itself ------------------------------------------

    /// <summary>Written only on the record of an object that has left.</summary>
    private static readonly string[] SetAsItLeaves = ["Power", "Toughness"];

    private static PermanentState StateOf(Permanent permanent) =>
        (PermanentState)typeof(Permanent).GetProperty("State", DeclaredInstance)!.GetValue(permanent)!;

    private static PropertyInfo[] Properties() => typeof(PermanentState).GetProperties(DeclaredInstance);

    /// <summary>Everything the bag can hold, set to something a new object does not have.</summary>
    private static void Dirty(Permanent permanent)
    {
        var state = StateOf(permanent);
        foreach (var property in Properties().Where(p => p.SetMethod != null && p.Name != nameof(PermanentState.AttachedTo)))
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object value = type == typeof(bool) ? property.Name != "HasSummoningSickness"
                : type == typeof(int) ? 3
                : type == typeof(DateTime) ? DateTime.UnixEpoch
                : throw new InvalidOperationException($"teach this test to set {property.Name} ({type.Name})");
            property.SetValue(state, value);
        }
        state.Counters.Add(CounterType.PlusOnePlusOne, 2);
    }

    private static Dictionary<string, object?> Values(PermanentState state) =>
        Properties()
            .Where(p => p.SetMethod != null && p.Name != nameof(PermanentState.AttachedTo))
            .ToDictionary(p => p.Name, p => p.GetValue(state));

    private static Creature Bear() => new("Grizzly Bears", "{1}{G}", 2, 2);

    private static Creature OnTheBattlefield()
    {
        var bear = Bear();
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
        bear.AddImprinted(Bear());
        var had = Values(StateOf(bear));

        bear.SetZone(ZoneType.Graveyard);

        var now = StateOf(bear);
        Values(now).Should().BeEquivalentTo(Values(StateOf(Bear())), "a card has none of it (CR 400.7)");
        now.Counters.HasAny.Should().BeFalse();
        now.ImprintedCards.Should().BeEmpty();
        bear.AttachedTo.Should().BeNull();
        bear.Attachments.Should().BeEmpty();
        host.Attachments.Should().BeEmpty("the former host no longer lists it");
        worn.AttachedTo.Should().BeNull();

        var gone = bear.LastKnown!;
        Values(gone).Where(kv => !SetAsItLeaves.Contains(kv.Key))
            .Should().BeEquivalentTo(had.Where(kv => !SetAsItLeaves.Contains(kv.Key)));
        gone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
        gone.AttachedTo.Should().BeSameAs(host);
        gone.Attachments.Should().Equal(worn);
        gone.ImprintedCards.Should().ContainSingle();
        bear.CurrentOrLastKnown.Should().BeSameAs(gone);
    }

    [Fact]
    public void PowerAndToughness_AreRecordedAsItLastExisted()
    {
        var bear = OnTheBattlefield();
        bear.Counters.Add(CounterType.PlusOnePlusOne, 2);

        bear.SetZone(ZoneType.Graveyard);

        bear.Power.Should().Be(2, "the card in the graveyard has its printed power");
        bear.CurrentOrLastKnownPower.Should().Be(4, "CR 603.10a / 608.2h");
        bear.CurrentOrLastKnownToughness.Should().Be(4);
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
            ? ["IsTapped", "IsFaceDown", "LoyaltyBody", "EvokeWasPaid", "BlitzWasPaid"]
            : ["IsTapped", "IsFaceDown", "LoyaltyBody"];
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
}
