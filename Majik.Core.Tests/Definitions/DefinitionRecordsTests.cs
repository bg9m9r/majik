using System.Collections;
using System.Reflection;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Game;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Xunit;
using static Majik.Core.Definitions.PrintedTransformCreatureFaces;

namespace Majik.Core.Tests.Definitions;

/// <summary>
/// L5 (#4623) — the records of a definition: value equality for every one, constructors that
/// refuse impossible values, and the guards over what they hold.
/// </summary>
[Trait("Category", "Guard")]
public class DefinitionRecordsTests
{
    private static ObjectFilter Artifact() => ObjectFilter.Is(CardType.Artifact);

    private static ModeDef Mode(string text, string target = "target creature") =>
        new(text, Seq.Of(TargetSpec.Target(target)), EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)));

    private static AsEntersChoiceDef Choice() =>
        new(ChoiceSlot.Creature, ObjectFilter.Is(CardType.Creature) & ObjectFilter.Other, "Choose another creature");

    /// <summary>One way to make each concrete record of a definition. A new leaf of any base
    /// fails <see cref="EveryRecordOfADefinitionIsCovered"/> until it has a row.</summary>
    private static readonly (Type Type, Func<object> Make)[] Makers =
    [
        (typeof(CostDef.Mana), () => new CostDef.Mana("{X}{B}")),
        (typeof(CostDef.TapSelf), () => new CostDef.TapSelf()),
        (typeof(CostDef.SacrificeSelf), () => new CostDef.SacrificeSelf()),
        (typeof(CostDef.Sacrifice), () => new CostDef.Sacrifice(Artifact(), 1, "an artifact")),
        (typeof(CostDef.Discard), () => new CostDef.Discard(1)),
        (typeof(EffectDef.ModifyPt), () => EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(2), QuantityDef.AnnouncedX)),
        (typeof(EffectDef.GrantKeywords), () => EffectDef.Grant(new Affected.ThisObject(), "Flying", "Reach")),
        (typeof(EffectDef.Sequence), () => new EffectDef.Sequence(Seq.Of(
            EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(1)),
            EffectDef.Grant(new Affected.ThisObject(), "Flying")))),
        (typeof(EffectDef.Modal), () => new EffectDef.Modal(1, 1, Seq.Of(Mode("a"), Mode("b", "target Pirate")))),
        (typeof(Affected.ThisObject), () => new Affected.ThisObject()),
        (typeof(Affected.TriggeringPermanent), () => new Affected.TriggeringPermanent()),
        (typeof(Affected.Target), () => new Affected.Target(0)),
        (typeof(Affected.Linked), () => new Affected.Linked(new LinkDef.Chosen(ChoiceSlot.Creature))),
        (typeof(Affected.Each), () => new Affected.Each(Selector.Permanents(ObjectFilter.Is(CardType.Creature) & ObjectFilter.YouControl))),
        (typeof(Affected.AttachedHost), () => new Affected.AttachedHost(Attachment.Enchanted)),
        (typeof(QuantityDef.Fixed), () => new QuantityDef.Fixed(3)),
        (typeof(QuantityDef.X), () => new QuantityDef.X()),
        (typeof(QuantityDef.Speed), () => new QuantityDef.Speed()),
        (typeof(QuantityDef.Negated), () => new QuantityDef.Negated(QuantityDef.AnnouncedX)),
        (typeof(LinkDef.Chosen), () => new LinkDef.Chosen(ChoiceSlot.Creature)),
        (typeof(ActivatedAbilityDef), () => new ActivatedAbilityDef(
            Seq.Of<CostDef>(new CostDef.Mana("{R}"), new CostDef.TapSelf()), Seq.Of(TargetSpec.Target("target creature")),
            EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(1), QuantityDef.Of(1)), TimingDef.AnyTime)),
        (typeof(LevelBandActivation), () => new LevelBandActivation(new PtEffects.Band(2, 4, 3, 3),
            Seq.Of(new ActivatedAbilityDef(Seq.Of<CostDef>(new CostDef.TapSelf()), default,
                EffectDef.Grant(new Affected.ThisObject(), "Flying"), TimingDef.AnyTime)))),
        (RuleEffects.AdditionalBlocks(Selector.Source, 1).GetType(), () => RuleEffects.AdditionalBlocks(Selector.Source, 1)),
        (typeof(PrintedMarker), () => new PrintedMarker(new PrintedKeyword("Trample", null, null))),
        (typeof(ManaWard), () => new ManaWard(new PrintedKeyword("Ward", "{3}", 3), new CostDef.Mana("{3}"))),
        (typeof(PrintedActivation), () => new PrintedActivation(new ActivatedAbilityDef(
            Seq.Of<CostDef>(new CostDef.Mana("{1}")), default, new EffectDef.TransformSelf(), TimingDef.AnyTime),
            "{1}: Transform this creature.")),
        (typeof(TapMana), () => new TapMana(Seq.Of("{C}{C}"))),
        (typeof(BinderActivation), () => new BinderActivation(
            "{T}: This creature deals 1 damage to any target.", "Face")),
        (typeof(TapTransform), () => new TapTransform("creature", "{T}, Tap an untapped creature you control: Transform this creature.")),
        (typeof(EndStepTransform), () => new EndStepTransform(3,
            "At the beginning of your end step, if you gained 3 or more life this turn, transform this creature.")),
        (typeof(AsEntersChoiceDef), Choice),
        (typeof(GraveyardCastPermissionDef), () => new GraveyardCastPermissionDef()),
        (typeof(MaxSpeedDef), () => new MaxSpeedDef(new GraveyardCastPermissionDef())),
        (typeof(ChapterDef), () => new ChapterDef(Seq.Of(1, 2), "I, II — Target creature gains flying until end of turn.",
            EffectDef.Grant(new Affected.Target(0), "Flying"), Seq.Of(TargetSpec.Target("target creature")))),
        (typeof(ReadAheadDef), () => new ReadAheadDef()),
        (typeof(ClassLevelDef), () => new ClassLevelDef(2, new CostDef.Mana("{1}{R}"),
            Seq.Of<FrameDef>(new UnreadSectionLineDef("You have no maximum hand size.")))),
        (typeof(BecomesClassLevelDef), () => new BecomesClassLevelDef(2, "When this Class becomes level 2, target creature gains flying until end of turn.",
            EffectDef.Grant(new Affected.Target(0), "Flying"), Seq.Of(TargetSpec.Target("target creature")))),
        (typeof(CaseToSolveDef), () => new CaseToSolveDef("To solve: You control three or more artifacts.",
            new ConditionDef.YouControlAtLeast(3, ObjectFilter.Is(CardType.Artifact)))),
        (typeof(CaseSolvedDef), () => new CaseSolvedDef(Seq.Of<FrameDef>(new UnreadSectionLineDef("Solved: You win.")))),
        (typeof(UnreadSectionLineDef), () => new UnreadSectionLineDef("You have no maximum hand size.")),
        (typeof(ConditionDef.MaxSpeed), () => new ConditionDef.MaxSpeed()),
        (typeof(ConditionDef.YouControlAtLeast), () => new ConditionDef.YouControlAtLeast(3, ObjectFilter.Is(CardType.Artifact))),
        (typeof(UnlockBounceDef), () => new UnlockBounceDef(0)),
        (typeof(CombatHitDrawDef), () => new CombatHitDrawDef(1)),
        (typeof(ControllerStepDef), () => new ControllerStepDef(Majik.Core.StateMachine.StepStateType.Upkeep, new EffectDef.TransformSelf())),
        (typeof(EffectDef.PayLifeForManaUntilEndOfTurn), () => new EffectDef.PayLifeForManaUntilEndOfTurn(1, "{C}")),
        (typeof(EffectDef.ExileTopForPlay), () => new EffectDef.ExileTopForPlay(2)),
        (typeof(EffectDef.TransformSelf), () => new EffectDef.TransformSelf()),
        (typeof(EffectDef.FlipSelf), () => new EffectDef.FlipSelf()),
        (typeof(EffectDef.TokenAndFlip), () => new EffectDef.TokenAndFlip(1, 1, ManaColor.Green, CardSubtype.Snake, 10)),
        (typeof(EffectDef.DrawAndFlip), () => new EffectDef.DrawAndFlip(9)),
        (typeof(OracleTriggeredAbilityBinder.PrintedDiesTrigger), () => new OracleTriggeredAbilityBinder.PrintedDiesTrigger(
            "return it to the battlefield flipped")),
        (typeof(PrintedFlipFaces.CreatureBoostAndGrant), () => new PrintedFlipFaces.CreatureBoostAndGrant(2, 2, "Flying",
            new ActivatedAbilityDef(Seq.Of<CostDef>(new CostDef.Mana("{R}")), default,
                EffectDef.Pump(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(0)), TimingDef.AnyTime),
            "{R}: This creature gets +1/+0 until end of turn.")),
        (typeof(PrintedFlipFaces.FlipTrigger), () => new PrintedFlipFaces.FlipTrigger(PrintedFlipFaces.TriggerKind.Life, 30,
            "When you have 30 or more life, flip this creature.")),
        (typeof(PrintedFlipFaces.SpiritOrArcaneCounter), () => new PrintedFlipFaces.SpiritOrArcaneCounter(
            "Whenever you cast a Spirit or Arcane spell, you may put a ki counter on this creature.")),
        (typeof(EffectDef.ConvertSelf), () => new EffectDef.ConvertSelf()),
        (typeof(EffectDef.RevealTopIf), () => new EffectDef.RevealTopIf(Seq.Of(CardType.Instant), new EffectDef.TransformSelf())),
        (typeof(SpellDef), () => new SpellDef(Seq.Of(TargetSpec.Target("target creature")),
            EffectDef.Grant(new Affected.Target(0), "Flying"))),
        (typeof(ModeDef), () => Mode("a")),
        (typeof(TimingDef), () => TimingDef.Sorcery),
        (typeof(PrintedFace), () => new PrintedFace("Name", "{1}{R}", Seq.Of(CardType.Creature), Seq.Of(CardSubtype.Human),
            Seq<CardSupertype>.Empty, 1, 2)),
        (typeof(FaceDef), () => new FaceDef(
            new PrintedFace("Name", "{1}{R}", Seq.Of(CardType.Creature), Seq<CardSubtype>.Empty, Seq<CardSupertype>.Empty, 1, 2),
            Seq.Of<AbilityDef>(new AbilityDef.Keyword("Flying")))),
        (typeof(CardDefinition), () => CardDefinition.Creature("Name", "{1}{R}", 1, 2).WithKeyword("Flying").Build()),
    ];

    [Fact]
    public void EveryRecordOfADefinitionIsCovered_ByAMakerHere()
    {
        var bases = new[] { typeof(CostDef), typeof(EffectDef), typeof(Affected), typeof(QuantityDef), typeof(LinkDef), typeof(FrameDef), typeof(ConditionDef) };
        var concrete = typeof(CardDefinition).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && bases.Any(b => b.IsAssignableFrom(t)) && t != typeof(CardDefinition))
            .Concat([typeof(FaceDef), typeof(PrintedFace), typeof(SpellDef), typeof(ModeDef), typeof(TimingDef), typeof(CardDefinition)])
            .Distinct().ToList();

        concrete.Should().BeSubsetOf(Makers.Select(m => m.Type), "each record needs its equality proved below");
    }

    public static IEnumerable<object[]> AllMakers() => Makers.Select(m => new object[] { m.Type.Name, m.Type });

    [Theory]
    [MemberData(nameof(AllMakers))]
    public void EveryRecord_ComparesByValue(string name, Type type)
    {
        var make = Makers.Single(m => m.Type == type).Make;
        var a = make();
        var b = make();

        if (type != typeof(TimingDef)) a.Should().NotBeSameAs(b, name); // two timings are two singletons
        a.GetType().Should().Be(type);
        a.Equals(b).Should().BeTrue(name);
        a.GetHashCode().Should().Be(b.GetHashCode(), name);
    }

    [Fact]
    public void ARecord_DiffersWhenOneThingInItDoes()
    {
        var a = CardDefinition.Creature("Name", "{1}{R}", 1, 2).WithKeyword("Flying").Build();

        a.Should().NotBe(CardDefinition.Creature("Name", "{1}{R}", 1, 2).WithKeyword("Reach").Build());
        a.Should().NotBe(CardDefinition.Creature("Name", "{1}{R}", 1, 3).WithKeyword("Flying").Build());
        a.Should().NotBe(CardDefinition.Creature("Name", "{1}{R}", 1, 2).WithKeyword("Flying").WithKeyword("Reach").Build());
        a.Should().NotBe(new CardDefinition("Name", Layout.Split, a.Faces));
        new EffectDef.Sequence(Seq.Of(
                EffectDef.Grant(new Affected.ThisObject(), "Flying"), EffectDef.Grant(new Affected.ThisObject(), "Reach")))
            .Should().NotBe(new EffectDef.Sequence(Seq.Of(
                EffectDef.Grant(new Affected.ThisObject(), "Reach"), EffectDef.Grant(new Affected.ThisObject(), "Flying"))),
                "the order printed is part of the definition");
    }

    [Fact]
    public void ASeq_ComparesItsItemsInOrder_AndTheDefaultIsEmpty()
    {
        Seq.Of(1, 2).Equals(Seq.Of(1, 2)).Should().BeTrue();
        (Seq.Of(1, 2) == Seq.Of(1, 2)).Should().BeTrue();
        Seq.Of(1, 2).Equals(Seq.Of(2, 1)).Should().BeFalse("the order is part of it");
        Seq.Of(1, 2).Equals(Seq.Of(1)).Should().BeFalse();
        Seq.Of(1, 2).GetHashCode().Should().Be(Seq.Of(1, 2).GetHashCode());
        default(Seq<int>).Equals(Seq<int>.Empty).Should().BeTrue();
        default(Seq<int>).Count.Should().Be(0);
        Seq.Of("a", "b").Should().Equal("a", "b");
    }

    // ---- impossible values are refused ----

    [Fact]
    public void ImpossibleValues_AreRefusedByTheConstructor()
    {
        var two = Seq.Of(Mode("a"), Mode("b"));
        ((Action)(() => new EffectDef.Modal(2, 1, two))).Should().Throw<ArgumentException>("a minimum above the maximum");
        ((Action)(() => new EffectDef.Modal(1, 3, two))).Should().Throw<ArgumentException>("more modes chosen than there are");
        ((Action)(() => new EffectDef.Modal(1, 1, Seq.Of(Mode("a"))))).Should().Throw<ArgumentException>("a modal spell has modes");
        ((Action)(() => new CostDef.Sacrifice(Artifact(), 0, "nothing"))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => new CostDef.Discard(0))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => new EffectDef.Sequence(Seq.Of<EffectDef>(EffectDef.Grant(new Affected.ThisObject(), "Flying")))))
            .Should().Throw<ArgumentException>("one step is not a sequence");
        ((Action)(() => EffectDef.Grant(new Affected.ThisObject()))).Should().Throw<ArgumentException>("no keyword");
        ((Action)(() => new EffectDef.GrantKeywords(new Affected.ThisObject(),
            Seq.Of(new AbilityDef.Keyword("Ward") { Value = 2 }), DurationDef.UntilEndOfTurn))).Should().Throw<ArgumentException>();
        ((Action)(() => new EffectDef.ModifyPt(new Affected.ThisObject(), QuantityDef.Of(1), QuantityDef.Of(1), DurationDef.Indefinite)))
            .Should().Throw<ArgumentException>("only until end of turn is built");
        ((Action)(() => new CardDefinition("Name", Layout.Normal, Seq<FaceDef>.Empty))).Should().Throw<ArgumentException>();
        ((Action)(() => new SpellDef(Seq.Of(TargetSpec.Target("target creature")), new EffectDef.Modal(1, 1, Seq.Of(Mode("a"), Mode("b"))))))
            .Should().Throw<ArgumentException>("a modal spell's targets are its modes'");
    }

    private static FaceDef Face(params AbilityDef[] abilities) =>
        new(new PrintedFace("Name", "{W}", Seq.Of(CardType.Creature), Seq<CardSubtype>.Empty, Seq<CardSupertype>.Empty, 1, 1),
            new Seq<AbilityDef>(abilities));

    private static ActivatedAbilityDef ReadsTheChoice() => new(
        Seq<CostDef>.Empty, Seq<TargetSpec>.Empty,
        EffectDef.Grant(new Affected.Linked(new LinkDef.Chosen(ChoiceSlot.Creature)), "Flying"), TimingDef.AnyTime);

    [Fact]
    public void AReaderOfALink_NeedsExactlyOneSetterOfItsSlotOnTheSameFace()
    {
        ((Action)(() => Face(ReadsTheChoice()))).Should().Throw<ArgumentException>().WithMessage("*Creature*0*");
        ((Action)(() => Face(Choice(), Choice(), ReadsTheChoice()))).Should().Throw<ArgumentException>().WithMessage("*Creature*2*");
        ((Action)(() => Face(new AsEntersChoiceDef(ChoiceSlot.Color, ObjectFilter.Any, "Choose a color"), ReadsTheChoice())))
            .Should().Throw<ArgumentException>("a setter of another slot is not the setter");
        ((Action)(() => Face(Choice(), ReadsTheChoice()))).Should().NotThrow();
        ((Action)(() => Face(ReadsTheChoice(), Choice()))).Should().NotThrow("order does not matter, only the face");
    }

    // ---- what a definition holds ----

    [Fact]
    public void EveryTypeOfDefinitionData_IsInitOnly_AndHoldsNoGameObject()
    {
        var forbidden = new[] { typeof(Card), typeof(Player), typeof(Delegate), typeof(GameServices), typeof(Majik.Core.Zones.IZone) };
        var problems = new List<string>();
        foreach (var type in typeof(CardDefinition).Assembly.GetTypes().Where(t => typeof(IDefinitionData).IsAssignableFrom(t)))
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.IsInitOnly) problems.Add($"{type.Name}.{field.Name} is not init-only");
                foreach (var held in Held(field.FieldType))
                    if (forbidden.Any(f => f.IsAssignableFrom(held)))
                        problems.Add($"{type.Name}.{field.Name} holds {held.Name}");
            }
        }
        problems.Should().BeEmpty("a definition is data shared by every game and every copy of one");
    }

    private static IEnumerable<Type> Held(Type type)
    {
        yield return type;
        if (type.IsArray) foreach (var inner in Held(type.GetElementType()!)) yield return inner;
        if (type.IsGenericType)
            foreach (var argument in type.GetGenericArguments())
                foreach (var inner in Held(argument)) yield return inner;
    }

    // ---- layouts ----

    [Fact]
    public void EveryLayoutOfThePool_MapsToALayout_AndAnUnknownOneFails()
    {
        var layouts = EmbeddedCardRepository.Shared
            .Search(null, implementedOnly: false, limit: int.MaxValue)
            .Select(card => card.Layout).Distinct().ToList();

        layouts.Should().NotBeEmpty();
        foreach (var layout in layouts) ((Action)(() => Layouts.FromSeed(layout))).Should().NotThrow(layout);
        ((Action)(() => Layouts.FromSeed("a layout from the future"))).Should().Throw<ArgumentOutOfRangeException>();
        Layouts.FromSeed("normal").Should().Be(Layout.Normal);
        Layouts.FromSeed("modal_dfc").Should().Be(Layout.ModalDfc);
    }

    [Fact]
    public void ThePrintedFace_ProjectsToTheCopiableValues_WithColoursFromTheCostAndTheIndicator()
    {
        var face = new PrintedFace("Name", "{2}{R/G}{W}", Seq.Of(CardType.Creature), Seq.Of(CardSubtype.Human),
            Seq.Of(CardSupertype.Legendary), 2, 3, null, Seq.Of(ManaColor.Blue));

        var characteristics = face.ToCharacteristics();

        characteristics.Name.Should().Be("Name");
        characteristics.Power.Should().Be(2);
        characteristics.Toughness.Should().Be(3);
        characteristics.Colors.Should().BeEquivalentTo([ManaColor.Red, ManaColor.Green, ManaColor.White, ManaColor.Blue]);
        characteristics.Abilities.Should().BeEmpty("line 0 is the face without its abilities");
        characteristics.Types.Should().Contain(CardType.Creature);
        characteristics.Supertypes.Should().Contain(CardSupertype.Legendary);
    }
}
