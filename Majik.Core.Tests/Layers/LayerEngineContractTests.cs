using System.Collections.Immutable;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.TestSupport;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4584 — what <see cref="LayerEngine.Compute"/> promises whatever the board:
/// it is a pure function, an effect cannot be given a wrong layer or a selector
/// that reads the live game, and the engine's own rules (counters, land mana,
/// CR 208.3) hold.
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class LayerEngineContractTests
{
    /// <summary>The same board and effects give the same view, and computing changes neither.</summary>
    [Fact]
    public void Compute_IsAFunctionOfItsArguments()
    {
        var b = new LayerBoard();
        b.Add(b.Alice, LordOfAtlantis);
        var drowner = b.Add(b.Alice, FloodpitsDrowner);
        var vault = b.Add(b.Alice, Mutavault);
        b.AnimateMutavault(b.Alice, vault);
        b.Add(b.Bob, BloodMoon);
        b.PutCounters(drowner, CounterType.PlusOnePlusOne);
        var state = b.State;
        var before = state.Objects.Select(o => o.Printed).ToArray();

        var first = LayerEngine.Compute(state, b.Effects);
        var second = LayerEngine.Compute(state, b.Effects);

        foreach (var (obj, now) in first.Objects) Describe(second[obj.Ref]).Should().Be(Describe(now));
        state.Objects.Select(o => o.Printed).Should().Equal(before, (x, y) => ReferenceEquals(x, y));
        first[drowner].PowerToughness().Should().Be((4, 3));
    }

    /// <summary>The engine's files name no game, service, registry or card object: only the
    /// data types of the layers, the selector, and the value types they are made of. The
    /// legacy adapter (<c>Layers/Legacy</c>) is the one place that reads a game.</summary>
    [Fact]
    public void TheEngine_ReferencesNoServiceAndNoGame()
    {
        string[] allowed =
        [
            "System.Collections.Immutable", "Majik.Core.Cards", "Majik.Core.Cards.Types", "Majik.Core.Counters",
            "Majik.Core.Players", "Majik.Core.Targeting", "Majik.Core.ValueObjects", "Majik.Core.Zones",
        ];
        var files = Ratchet.Working.Files("Majik.Core/Layers")
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) && !f.Contains("/Legacy/", StringComparison.Ordinal))
            .ToList();
        files.Should().Contain(f => f.EndsWith("/LayerEngine.cs", StringComparison.Ordinal));

        foreach (var file in files)
        {
            var text = Ratchet.Working.Read(file) ?? string.Empty;
            Regex.Matches(text, @"^using\s+(?:static\s+)?([\w.]+);", RegexOptions.Multiline)
                .Select(m => m.Groups[1].Value)
                .Should().BeSubsetOf(allowed, $"{file} is part of a pure function");
            // A sibling namespace is visible without a using (Effects.X, Game.Game), so the
            // code itself, comments apart, must not name one either.
            var code = Regex.Replace(text, @"^\s*//.*$", string.Empty, RegexOptions.Multiline);
            Regex.Matches(code, @"(?<![\w.])(?:Majik\.Core\.)?(Effects|Game|Services|Events|Simulation|Stack|Rules|Spells|Combat|StateMachine|Domain|CardData|Costs)\.[A-Z]\w*")
                .Select(m => m.Value)
                .Should().BeEmpty($"{file} must not reach a service or a game");
            // The value namespaces it may import also hold the card and player objects.
            Regex.Matches(code, @"(?<![\w.])(Permanent|ICard|Card|Creature|Player|Game|GameContext|IPlayer)(\s+\w|<|\?|\[)")
                .Select(m => m.Value)
                .Should().BeEmpty($"{file} must not name a card, a player or a game object");
        }
    }

    /// <summary>No member of the engine's types holds, takes or returns a card, a player, a game
    /// or anything of a service's namespace: what goes in and comes out is values.</summary>
    [Fact]
    public void TheEnginesTypes_HoldAndPassValuesOnly()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        string[] allowed =
        [
            "Majik.Core.Layers", "Majik.Core.Cards", "Majik.Core.Cards.Types", "Majik.Core.Counters",
            "Majik.Core.Players", "Majik.Core.Targeting", "Majik.Core.ValueObjects", "Majik.Core.Zones",
        ];
        Type[] objects = [typeof(ICard), typeof(Player), typeof(global::Majik.Core.Game.Game), typeof(SelectorView)];

        var types = typeof(LayerEngine).Assembly.GetTypes()
            .Where(t => t.Namespace == "Majik.Core.Layers").ToList();
        types.Should().Contain(typeof(LayerEngine)).And.Contain(typeof(LayerPart.Opaque));

        var used = types.SelectMany(t => t.GetFields(all).Select(f => (Member: $"{t.Name}.{f.Name}", Type: f.FieldType))
                .Concat(t.GetProperties(all).Select(p => (Member: $"{t.Name}.{p.Name}", Type: p.PropertyType)))
                .Concat(t.GetMethods(all).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)
                    .Select(x => (Member: $"{t.Name}.{m.Name}", Type: x))))
                .Concat(t.GetConstructors(all).SelectMany(c => c.GetParameters().Select(p => (Member: $"{t.Name}.ctor", Type: p.ParameterType)))))
            .SelectMany(u => Flatten(u.Type).Select(x => (u.Member, Type: x)))
            .Where(u => !u.Type.IsGenericParameter)
            .ToList();

        used.Where(u => u.Type.Namespace is { } ns && ns.StartsWith("Majik", StringComparison.Ordinal) && !allowed.Contains(ns)
                && !typeof(Majik.Core.Definitions.IDefinitionData).IsAssignableFrom(u.Type))
            .Select(u => $"{u.Member}: {u.Type.FullName}").Distinct()
            .Should().BeEmpty("the engine reaches no service");
        used.Where(u => objects.Any(o => o.IsAssignableFrom(u.Type)))
            .Select(u => $"{u.Member}: {u.Type.FullName}").Distinct()
            .Should().BeEmpty("the engine is given values, not the game's objects");

        static IEnumerable<Type> Flatten(Type type)
        {
            if (type.HasElementType) return Flatten(type.GetElementType()!);
            return type.IsGenericType ? type.GetGenericArguments().SelectMany(Flatten).Append(type.GetGenericTypeDefinition()) : [type];
        }
    }

    /// <summary>The sublayer of a part is its type: there is no way to say a layer number, and
    /// the parts of one effect apply in layer order whatever order they are listed in.</summary>
    [Fact]
    public void APartsLayer_IsItsType_WhateverOrderTheDefinitionListsThem()
    {
        var b = new LayerBoard();
        var oven = b.Add(b.Alice, Permanent("Witch's Oven", CardType.Artifact));
        // Listed backwards: 7c, 7b, 6, 4.
        b.ResolveOn(b.Alice, oven, Gets(1, 1), BaseIs(3, 3), Has("Haste"), IsAlso(CardType.Creature));

        var view = b.Compute()[oven];

        view.PowerToughness().Should().Be((4, 4), "7b sets before 7c adds");
        typeof(LayerEngine).GetMethods().Where(m => m.IsPublic && m.DeclaringType == typeof(LayerEngine))
            .Should().ContainSingle().Which.GetParameters().Select(p => p.ParameterType)
            .Should().Equal(typeof(BoardState), typeof(IReadOnlyList<ActiveEffect>));
        typeof(LayerPart).GetNestedTypes().Should().OnlyContain(t => t.IsSealed && t.IsSubclassOf(typeof(LayerPart)));
    }

    /// <summary>A definition takes only a selector that reads the view under construction
    /// (CR 613.6): the target pipeline's kinds read the live game and are refused when the
    /// definition is made, not when it is computed.</summary>
    [Fact]
    public void ADefinition_RefusesASelectorThatReadsTheLiveGame()
    {
        var make = () => ContinuousEffectDef.Of(Selector.Described("creature you control"), Gets(1, 1));
        make.Should().Throw<ArgumentException>().WithMessage("*view under construction*");

        Selector.Described("creature").ReadsCharacteristicsView.Should().BeFalse();
        Selector.Permanents().ReadsCharacteristicsView.Should().BeTrue();
        var count = () => Quantity.Count(Selector.Objects([]));
        count.Should().Throw<ArgumentException>();
    }

    /// <summary>A view selector is not evaluated against the live game before the game has a
    /// view of its own (structural step 6.10), and says so.</summary>
    [Fact]
    public void AViewSelector_IsNotReadFromTheLiveGame()
    {
        var read = () => Selector.Source.Select((SelectorView)null!);
        read.Should().Throw<NotSupportedException>().WithMessage("*6.10*");
    }

    /// <summary>Layer 7a holds characteristic-defining abilities only (CR 613.4a), and such an
    /// ability affects only its own object (CR 604.3a).</summary>
    [Fact]
    public void ACharacteristicDefiningPart_BelongsToACharacteristicDefiningAbilityOfItsOwnObject()
    {
        var cda = new LayerPart.PtCda(PtFormula.Of(1, 1));
        var asPlainStatic = () => new AbilityDef.Static(ContinuousEffectDef.Of(Selector.Source, cda));
        var overOthers = () => new AbilityDef.Static(ContinuousEffectDef.Of(Selector.Permanents(), cda), characteristicDefining: true);
        var created = () => new ActiveEffect(
            ContinuousEffectDef.Of(Selector.Source, cda), default, default, default, null, ExpiresAt.Never);

        asPlainStatic.Should().Throw<ArgumentException>().WithMessage("*613.4a*");
        overOthers.Should().Throw<ArgumentException>().WithMessage("*604.3a*");
        created.Should().Throw<ArgumentException>().WithMessage("*613.4a*");
    }

    /// <summary>The escape hatches take a function that captures nothing.</summary>
    [Fact]
    public void AnEscapeHatch_RefusesAFunctionThatCapturesState()
    {
        var captured = new List<ObjectRef>();
        var capturing = () => Selector.CustomInView(_ => captured);
        var quantity = () => Quantity.Custom((_, _) => captured.Count);

        capturing.Should().Throw<ArgumentException>().WithMessage("*captures*");
        quantity.Should().Throw<ArgumentException>().WithMessage("*captures*");
        Selector.CustomInView(static scope => [scope.Source]).ReadsCharacteristicsView.Should().BeTrue();
        Quantity.Custom(static (scope, _) => scope.View.Board.Objects.Length).Should().NotBeNull();
    }

    /// <summary>A static selector and a static quantity read the view under construction.</summary>
    [Fact]
    public void TheEscapeHatches_ReadTheViewUnderConstruction()
    {
        var b = new LayerBoard();
        var vault = b.Add(b.Alice, Mutavault);
        b.AnimateMutavault(b.Alice, vault);
        b.Add(b.Alice, Permanent("Synthetic Banner", CardType.Enchantment).WithAbilities(Static(
            Selector.CustomInView(static scope => scope.View.Objects
                .Where(o => o.Now.Is(CardType.Creature)).Select(o => o.Object.Ref).ToList()),
            new LayerPart.PtModify(PtFormula.Each(Quantity.Custom(static (scope, _) => scope.View.Objects.Count(o => o.Now.Is(CardType.Land))))))));

        b.Compute()[vault].PowerToughness().Should().Be((3, 3), "one creature, which layer 4 made; one land");
    }

    /// <summary>A board names each object once (CR 400.1), and the view answers only for objects
    /// of its board: a reference to an earlier object of the same card finds nothing (CR 400.7).</summary>
    [Fact]
    public void AView_AnswersOnlyForTheObjectsOfItsBoard()
    {
        var b = new LayerBoard();
        var bears = b.Add(b.Alice, GrizzlyBears);
        var view = b.Compute();
        var earlier = new ObjectRef(bears.CardId, bears.Incarnation - 1);

        view.TryGet(earlier, out _).Should().BeFalse();
        var read = () => view[earlier];
        read.Should().Throw<KeyNotFoundException>();
        var twice = () => new BoardState([b.State.Find(bears)!, b.State.Find(bears)!], []) { CreatureTypes = [] };
        twice.Should().Throw<ArgumentException>();
    }

    /// <summary>CR 305.6 — a land has the mana ability of each basic land type it has, an effect
    /// that removes all abilities in layer 6 removes it, and a nonland with a land type has none.</summary>
    [Fact]
    public void Rule305_6_ALandHasTheManaAbilityOfEachBasicLandTypeItHas()
    {
        var b = new LayerBoard();
        var forest = b.Add(b.Alice, Basic(CardSubtype.Forest));
        var arbor = b.Add(b.Alice, Creature("Dryad Arbor", 1, 1, CardSubtype.Forest, CardSubtype.Dryad) with { Types = [CardType.Land, CardType.Creature] });
        var bears = b.Add(b.Alice, GrizzlyBears with { Subtypes = [CardSubtype.Forest] });
        b.Trickster(b.Bob, arbor);

        var view = b.Compute();

        view[forest].Abilities.Select(a => a.Def).Should().Equal(new AbilityDef.BasicLandMana(CardSubtype.Forest));
        view[arbor].Abilities.Should().BeEmpty();
        view[bears].Abilities.Should().BeEmpty();
    }

    /// <summary>CR 122.1a — a counter named by a power and toughness change applies it in 7c,
    /// whatever the numbers; any other counter does nothing to characteristics.</summary>
    [Fact]
    public void Rule122_1a_PowerToughnessCounters_ApplyByTheirName()
    {
        var b = new LayerBoard();
        var bears = b.Add(b.Alice, GrizzlyBears);
        b.PutCounters(bears, CounterType.PlusOnePlusOne, 3);
        b.PutCounters(bears, CounterType.MinusOneMinusOne);
        b.PutCounters(bears, new CounterType("+2/+0"));
        b.PutCounters(bears, CounterType.Charge, 4);
        b.PutCounters(bears, CounterType.Loyalty, 2);

        b.Compute()[bears].PowerToughness().Should().Be((6, 4));
    }

    /// <summary>An effect whose source or locked object is not on the board does nothing and
    /// breaks nothing (CR 400.7).</summary>
    [Fact]
    public void AnEffectOnAnObjectThatIsGone_AppliesToNothing()
    {
        var b = new LayerBoard();
        var bears = b.Add(b.Alice, GrizzlyBears);
        var gone = new ObjectRef(Guid.NewGuid(), 3);
        b.Resolve(b.Alice, gone, [gone], Gets(3, 3));
        b.Resolve(b.Alice, gone, [], Gets(3, 3));

        b.Compute()[bears].PowerToughness().Should().Be((2, 2));
    }

    /// <summary>The comparison the engine tries parts with (CR 613.8a) reads every characteristic:
    /// two rows that differ in one are not the same, and two built apart with the same content
    /// are. A characteristic added to <see cref="ObjectCharacteristics"/> needs its case here.</summary>
    [Fact]
    public void SameAs_ComparesEveryCharacteristic_ByContent()
    {
        var granted = new LayerPart.Abilities(AbilityChange.AddKeywords("Flying"));
        var row = GrizzlyBears with { ManaCost = "{1}{G}", Colors = [Majik.Core.ValueObjects.ManaColor.Green], Supertypes = [CardSupertype.Snow] };
        var differing = new Dictionary<string, ObjectCharacteristics>
        {
            [nameof(ObjectCharacteristics.Name)] = row with { Name = "Runeclaw Bear" },
            [nameof(ObjectCharacteristics.ManaCost)] = row with { ManaCost = "{2}" },
            [nameof(ObjectCharacteristics.Colors)] = row with { Colors = [] },
            [nameof(ObjectCharacteristics.Types)] = row with { Types = [CardType.Creature, CardType.Artifact] },
            [nameof(ObjectCharacteristics.Subtypes)] = row with { Subtypes = [CardSubtype.Elf] },
            [nameof(ObjectCharacteristics.Supertypes)] = row with { Supertypes = [] },
            [nameof(ObjectCharacteristics.Abilities)] = row.WithAbilities(Keyword("Reach")),
            [nameof(ObjectCharacteristics.Power)] = row with { Power = 3 },
            [nameof(ObjectCharacteristics.Toughness)] = row with { Toughness = null },
            [nameof(ObjectCharacteristics.Controller)] = row with { Controller = new PlayerRef(Guid.NewGuid()) },
        };

        typeof(ObjectCharacteristics).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is not null).Select(p => p.Name)
            .Should().BeEquivalentTo(differing.Keys, "every characteristic has a case");
        foreach (var (name, other) in differing)
        {
            row.SameAs(other).Should().BeFalse($"{name} differs");
            other.SameAs(row).Should().BeFalse($"{name} differs");
        }

        var rebuilt = row with
        {
            Colors = [Majik.Core.ValueObjects.ManaColor.Green], Types = [CardType.Creature], Subtypes = [CardSubtype.Bear],
            Supertypes = [CardSupertype.Snow],
        };
        rebuilt.Equals(row).Should().BeFalse("the record compares its collections by reference");
        row.SameAs(rebuilt).Should().BeTrue();

        // An ability is the same when it is the same definition, gained at the same time the same way.
        var b = new LayerBoard();
        var context = new PartContext(default, b.State.Find(b.Add(b.Alice, row))!, new Timestamp(7));
        var once = granted.Apply(row, context);
        once.SameAs(granted.Apply(row, context)).Should().BeTrue();
        once.SameAs(granted.Apply(row, context with { EffectTimestamp = new Timestamp(8) })).Should().BeFalse("gained later");
        once.SameAs(row.WithAbilities(Keyword("Flying"))).Should().BeFalse("printed, not granted");
    }

    /// <summary>A position the engine does not reproduce yet is marked with the open issue that
    /// will (<see cref="LayerEngineIssues"/>), and the marks only fall (#4869: against main's count,
    /// no number is checked in).</summary>
    [Fact]
    public void ThePositionsNotReproducedYet_NameTheirIssue_AndOnlyFall()
    {
        const string marker = @"ExpectedFailure\.Because\(";
        static int Count(Ratchet.ITree tree, string pattern) =>
            tree.Files("Majik.Core.Tests/Layers")
                .Where(f => f.EndsWith(".cs", StringComparison.Ordinal)
                            && !f.EndsWith("/" + nameof(LayerEngineContractTests) + ".cs", StringComparison.Ordinal))
                .Sum(f => Regex.Matches(tree.Read(f) ?? string.Empty, pattern).Count);

        Count(Ratchet.Working, marker + @"LayerEngineIssues\.\w+,").Should().Be(Count(Ratchet.Working, marker),
            "every marker names its issue in LayerEngineIssues");
        Ratchet.Rises("layer-engine", tree => new Dictionary<string, int> { ["expected failures"] = Count(tree, marker) })
            .Should().BeEmpty("a position the engine reproduces loses its marker; none is added for an engine change");
    }

    /// <summary>
    /// CR 613.7n — an effect of an object's own static ability and an effect a resolving spell
    /// or ability created, with the same stamp (CR 611.2e: it put the object onto the
    /// battlefield and set its characteristics): the static ability's is earlier, so the
    /// created effect applies after it and wins.
    /// </summary>
    [Fact]
    public void Rule613_7n_OnAnEqualStamp_TheStaticAbilityIsEarlierThanTheCreatedEffect()
    {
        var b = new LayerBoard();
        var it = b.Add(b.Alice, Creature("Shapeshifter", 2, 2)
            .WithAbilities(Static(Selector.Source, new LayerPart.Color(ColorChange.Set(ManaColor.Blue)))));
        var board = b.State;
        var stamp = board.Find(it)!.Timestamp;
        var created = new ActiveEffect(
            new ContinuousEffectDef(Selector.Source, [new LayerPart.Color(ColorChange.Set(ManaColor.Red))], DurationDef.UntilEndOfTurn),
            it, b.Alice, stamp, [it], ExpiresAt.EndOfTurn(1));

        LayerEngine.Compute(board, [created])[it].Colors.Should().BeEquivalentTo([ManaColor.Red]);
    }

    private static string Describe(ObjectCharacteristics c) =>
        $"{c.Name}|{c.ManaCost}|{string.Join(",", c.Colors.Order())}|{string.Join(",", c.Types.Order())}|"
        + $"{string.Join(",", c.Subtypes.Order())}|{string.Join(",", c.Supertypes.Order())}|"
        + $"{string.Join(",", c.Abilities.Select(a => a.Def.ToString()))}|{c.Power}/{c.Toughness}|{c.Controller}";
}
