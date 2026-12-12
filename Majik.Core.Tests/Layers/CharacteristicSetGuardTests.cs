using System.Reflection;
using FluentAssertions;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;
using static Majik.Core.Tests.Layers.LayerBoard;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4586 — <see cref="LayerEngine"/> does not try one part before another
/// (CR 613.8a) when what the other's layer lets it change
/// (<see cref="LayerPart.Changes"/>) is nothing the first reads
/// (<see cref="ObjectFilter.Reads"/>, <see cref="ViewSelector.Reads"/>,
/// <see cref="Quantity.Reads"/>, <see cref="LayerPart.Reads"/>). A set that says
/// too little would hide a dependency, so each kind is held to its set here,
/// both ways: it changes or reads nothing outside it, and everything in it.
/// A new kind fails these tests until it has a case.
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class CharacteristicSetGuardTests
{
    private static readonly CharacteristicSet[] Each = Enum.GetValues<CharacteristicSet>()
        .Where(c => c is not (CharacteristicSet.None or CharacteristicSet.All)).ToArray();

    private const CharacteristicSet PowerAndToughness = CharacteristicSet.Power | CharacteristicSet.Toughness;

    private const CharacteristicSet TypeLine =
        CharacteristicSet.Types | CharacteristicSet.Subtypes | CharacteristicSet.Supertypes;

    [Fact]
    public void TheSetNamesEveryCharacteristic()
    {
        Each.Select(c => c.ToString()).Should().BeEquivalentTo(
            typeof(ObjectCharacteristics).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod is not null).Select(p => p.Name));
        Each.Aggregate(CharacteristicSet.None, (all, c) => all | c).Should().Be(CharacteristicSet.All);
    }

    // ---- what a part changes ----

    public static TheoryData<string, LayerPart, int> Parts()
    {
        var other = Creature("Other", 7, 9, CardSubtype.Wall) with
        {
            ManaCost = "{5}", Colors = [ManaColor.Blue], Types = [CardType.Artifact], Supertypes = [CardSupertype.Legendary],
            Abilities = [AbilityInstance.Printed(Keyword("Defender"))],
        };
        return new TheoryData<string, LayerPart, int>
        {
            { "copy", new LayerPart.Copy(CopySpec.Of(other)), (int)(CharacteristicSet.All & ~CharacteristicSet.Controller) },
            { "rule", new LayerPart.Rule(new RuleChange.CantBlock()), (int)CharacteristicSet.None },
            { "control: you", new LayerPart.Control(PlayerSelector.You), (int)(CharacteristicSet.Controller) },
            { "control: a player", new LayerPart.Control(PlayerSelector.Player(new LayerBoard().Alice)), (int)(CharacteristicSet.Controller) },
            { "type: add", new LayerPart.Type(TypeChange.Add([CardType.Artifact], [CardSubtype.Elf], [CardSupertype.Legendary])), (int)(TypeLine) },
            { "type: remove", new LayerPart.Type(TypeChange.Remove([CardType.Land], [CardSubtype.Dryad], [CardSupertype.Snow])), (int)(TypeLine) },
            { "type: add a subtype", new LayerPart.Type(TypeChange.Add(subtypes: [CardSubtype.Elf])), (int)(CharacteristicSet.Subtypes) },
            { "type: remove a card type", new LayerPart.Type(TypeChange.Remove(types: [CardType.Land])), (int)(CharacteristicSet.Types) },
            { "type: add a supertype", new LayerPart.Type(TypeChange.Add(supertypes: [CardSupertype.Legendary])), (int)(CharacteristicSet.Supertypes) },
            { "type: set land types", new LayerPart.Type(TypeChange.SetLandTypes(CardSubtype.Mountain)), (int)(CharacteristicSet.Subtypes | CharacteristicSet.Abilities) },
            { "colour: set", new LayerPart.Color(ColorChange.Set(ManaColor.Red)), (int)(CharacteristicSet.Colors) },
            { "colour: add", new LayerPart.Color(ColorChange.Add(ManaColor.Red)), (int)(CharacteristicSet.Colors) },
            { "abilities: add", new LayerPart.Abilities(AbilityChange.Add(Keyword("Flying"))), (int)(CharacteristicSet.Abilities) },
            { "abilities: remove all", LosesAllAbilities, (int)(CharacteristicSet.Abilities) },
            { "abilities: remove keyword", new LayerPart.Abilities(AbilityChange.RemoveKeyword("Reach")), (int)(CharacteristicSet.Abilities) },
            { "7a", new LayerPart.PtCda(PtFormula.Of(5, 5)), (int)(PowerAndToughness) },
            { "7b", BaseIs(0, 1), (int)(PowerAndToughness) },
            { "7c", Gets(1, 1), (int)(PowerAndToughness) },
            { "7d", new LayerPart.PtSwitch(), (int)(PowerAndToughness) },
        };
    }

    /// <summary>A creature land with something in every characteristic for a part to change.</summary>
    private static ObjectCharacteristics Probe => Creature("Probe", 1, 2, CardSubtype.Dryad, CardSubtype.Forest) with
    {
        ManaCost = "{1}{G}", Colors = [ManaColor.Green], Types = [CardType.Creature, CardType.Land],
        Supertypes = [CardSupertype.Snow], Abilities = [AbilityInstance.Printed(Keyword("Reach"))],
    };

    [Theory]
    [MemberData(nameof(Parts))]
    public void APartChangesWhatItsLayerLetsIt_AndNothingElse(string name, LayerPart part, int set)
    {
        var expected = (CharacteristicSet)set;
        var b = new LayerBoard();
        var source = b.Add(b.Alice, Permanent("Source", CardType.Enchantment));
        var probe = b.Add(b.Bob, Probe);
        var board = b.State;
        var rows = board.Objects.Select(o => o.Printed).ToArray();
        var before = rows[board.IndexOf(probe)];
        var scope = new EffectScope(new CharacteristicsView(board, rows), source, b.Alice);

        var after = part.Apply(before, new PartContext(scope, board.Find(probe)!, new Timestamp(9)));

        Each.Where(c => !Same(before, after, c)).Aggregate(CharacteristicSet.None, (all, c) => all | c)
            .Should().Be(expected, name);
        part.Changes.Should().Be(expected, name);
        part.Reads.Should().Be(CharacteristicSet.None, "a part with no formula is the same whatever the board");
    }

    /// <summary>
    /// What a part reads from the rows of the view other than the one it changes is held to its
    /// <see cref="LayerPart.Reads"/> by behaviour, not by its word: the part is applied to the
    /// source while every characteristic of another permanent is changed in turn. A part that
    /// read a row and said None would let the engine skip a trial that finds a dependency
    /// (CR 613.8a). A kind that does not say reads everything.
    /// </summary>
    [Theory]
    [MemberData(nameof(Parts))]
    public void APartReadsNoRowItDoesNotSay(string name, LayerPart part, int changes)
    {
        _ = changes;
        var found = Read(scope =>
        {
            var source = scope.View.Board.Find(scope.Source)!;
            var after = part.Apply(scope.View[scope.Source], new PartContext(scope, source, new Timestamp(9)));
            return string.Join("|", after.Name, after.ManaCost, string.Join(",", after.Colors.Order()),
                string.Join(",", after.Types.Order()), string.Join(",", after.Subtypes.Order()),
                string.Join(",", after.Supertypes.Order()), string.Join(",", after.Abilities.Select(a => a.Def.ToString())),
                after.Power, after.Toughness, after.Controller);
        });
        (found & ~part.Reads).Should().Be(CharacteristicSet.None, name);
    }

    [Fact]
    public void APartOfAKindThatDoesNotSayReadsEverything() =>
        typeof(LayerPart).GetProperty("Reads", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(new LayerPart.Text(TextChange.Custom(static (row, _) => row)))
            .Should().Be(CharacteristicSet.All);

    [Fact]
    public void APartThatCountsReadsWhatItsFormulaReads()
    {
        var elves = Quantity.Count(Selector.Permanents(ObjectFilter.Is(CardSubtype.Elf)));
        var formula = new PtFormula(elves, Quantity.CardTypesAmong(Selector.CardsIn(ZoneType.Graveyard)));
        const CharacteristicSet reads = CharacteristicSet.Subtypes | CharacteristicSet.Types;

        formula.Reads.Should().Be(reads);
        new LayerPart.PtCda(formula).Reads.Should().Be(reads);
        new LayerPart.PtSet(formula).Reads.Should().Be(reads);
        new LayerPart.PtModify(formula).Reads.Should().Be(reads);
        new PtFormula(null, 3).Reads.Should().Be(CharacteristicSet.None);
    }

    /// <summary>A function and a legacy class may change anything; a function may read anything,
    /// and a legacy class reads the live game, never the view.</summary>
    [Fact]
    public void TheEscapeHatchesSayEverything()
    {
        var text = new LayerPart.Text(TextChange.Custom(static (row, _) => row));
        text.Changes.Should().Be(CharacteristicSet.All);
        text.Reads.Should().Be(CharacteristicSet.All);

        var legacy = new LayerPart.Opaque(Sublayer.Type, "SomeLegacyEffect", static (row, _) => row);
        legacy.Changes.Should().Be(CharacteristicSet.All);
        legacy.Reads.Should().Be(CharacteristicSet.None);

        ((ViewSelector)Selector.CustomInView(static _ => [])).Reads.Should().Be(CharacteristicSet.All);
        Quantity.Custom(static (_, _) => 0).Reads.Should().Be(CharacteristicSet.All);
    }

    [Fact]
    public void EveryKindOfPartAndChangeHasACase()
    {
        var parts = Parts().Select(row => (LayerPart)row[1]).ToList();
        parts.Select(p => p.GetType())
            .Concat([typeof(LayerPart.Text), typeof(LayerPart.Opaque)])
            .Should().Contain(Kinds(typeof(LayerPart)), "a new part type says what it changes, with a case here");

        var changes = parts.Select(p => p switch
        {
            LayerPart.Type type => type.Change.GetType(),
            LayerPart.Color color => color.Change.GetType(),
            LayerPart.Abilities abilities => abilities.Change.GetType(),
            _ => null,
        }).Where(t => t is not null);
        changes.Should().Contain(
            Kinds(typeof(TypeChange)).Concat(Kinds(typeof(ColorChange))).Concat(Kinds(typeof(AbilityChange))),
            "a new kind of change has a case here");
        Kinds(typeof(TextChange)).Should().ContainSingle("the one kind of text change is the function; a data kind needs a case");
    }

    // ---- what a filter, a selector and a quantity read ----

    private static readonly ObjectFilter Creatures = ObjectFilter.Is(CardType.Creature);

    public static TheoryData<string, ObjectFilter, int> Filters() => new()
    {
        { "any", ObjectFilter.Any, (int)(CharacteristicSet.None) },
        { "card type", Creatures, (int)(CharacteristicSet.Types) },
        { "chosen creature type", ObjectFilter.OfChosenCreatureType, (int)CharacteristicSet.Subtypes },
        { "subtype", ObjectFilter.Is(CardSubtype.Elf), (int)(CharacteristicSet.Subtypes) },
        { "supertype", ObjectFilter.Is(CardSupertype.Legendary), (int)(CharacteristicSet.Supertypes) },
        { "colour", ObjectFilter.Is(ManaColor.Red), (int)(CharacteristicSet.Colors) },
        { "keyword", ObjectFilter.HasKeyword("Flying"), (int)(CharacteristicSet.Abilities) },
        { "you control", ObjectFilter.YouControl, (int)(CharacteristicSet.Controller) },
        { "with counters", ObjectFilter.HasCounters(), (int)(CharacteristicSet.None) },
        { "an opponent controls", ObjectFilter.OpponentControls, (int)(CharacteristicSet.Controller) },
        { "other", ObjectFilter.Other, (int)(CharacteristicSet.None) },
        { "and", Creatures & ObjectFilter.YouControl, (int)(CharacteristicSet.Types | CharacteristicSet.Controller) },
        { "or", ObjectFilter.Is(CardSubtype.Elf) | ObjectFilter.Is(ManaColor.Red), (int)(CharacteristicSet.Subtypes | CharacteristicSet.Colors) },
        { "not", !ObjectFilter.HasKeyword("Flying"), (int)(CharacteristicSet.Abilities) },
        { "token", ObjectFilter.Token, (int)(CharacteristicSet.None) },
        { "tapped", ObjectFilter.Tapped, (int)(CharacteristicSet.None) },
        { "monstrous", ObjectFilter.Monstrous, (int)CharacteristicSet.None },
        { "attacking", ObjectFilter.Attacking, (int)(CharacteristicSet.None) },
        { "attacking alone", new ObjectFilter.IsAttackingAlone(), (int)CharacteristicSet.None },
        { "blocking the source", new ObjectFilter.BlocksSource(), (int)CharacteristicSet.None },
        { "commander", new ObjectFilter.IsCommander(), (int)CharacteristicSet.None },
        { "enchanted", ObjectFilter.Enchanted, (int)CharacteristicSet.Subtypes },
        { "during your turn", ObjectFilter.DuringYourTurn, (int)(CharacteristicSet.None) },
        { "you own", ObjectFilter.OwnedByYou, (int)(CharacteristicSet.None) },
        { "you have cast no spell this turn", ObjectFilter.YouHaveCastNoSpellThisTurn, (int)(CharacteristicSet.None) },
        { "counters on the source", ObjectFilter.SourceHasCounters(CounterType.Level, 2, 4), (int)(CharacteristicSet.None) },
        { "blocking", new ObjectFilter.Blocking(), (int)CharacteristicSet.None },
        { "blocked", ObjectFilter.Blocked, (int)CharacteristicSet.None },
        { "named", ObjectFilter.Named("Source"), (int)CharacteristicSet.Name },
        { "has the source's name", ObjectFilter.SharesNameWithSource, (int)CharacteristicSet.Name },
        { "has something attached", ObjectFilter.HasAttached(Creatures), (int)CharacteristicSet.Types },
        { "exact power and toughness", new ObjectFilter.ExactPt(2, 2), (int)(CharacteristicSet.Types | PowerAndToughness) },
        { "power at least", ObjectFilter.PowerAtLeast(3), (int)(CharacteristicSet.Power | CharacteristicSet.Types) },
        { "power at most", ObjectFilter.PowerAtMost(2), (int)(CharacteristicSet.Power | CharacteristicSet.Types) },
        { "the attached host", ObjectFilter.AttachedHost, (int)(CharacteristicSet.None) },
        { "shares a creature type with the host", ObjectFilter.SharesCreatureTypeWithAttachedHost, (int)(CharacteristicSet.Subtypes) },
        { "you control one", ObjectFilter.YouControlA(Creatures), (int)(CharacteristicSet.Types | CharacteristicSet.Controller) },
        { "attached to the source", ObjectFilter.AttachedToSource, (int)(CharacteristicSet.None) },
        { "the source is attached", ObjectFilter.SourceAttached, (int)(CharacteristicSet.None) },
        { "unspent green below a threshold", ObjectFilter.UnspentBelow(ManaColor.Green, 2), (int)CharacteristicSet.None },
        { "your devotion is below", ObjectFilter.YourDevotionBelow(1, ManaColor.White), (int)(CharacteristicSet.ManaCost | CharacteristicSet.Controller) },
    };

    [Theory]
    [MemberData(nameof(Filters))]
    public void AFilterReadsWhatItSays_AndNothingElse(string name, ObjectFilter filter, int set)
    {
        var expected = (CharacteristicSet)set;
        filter.Reads.Should().Be(expected, name);
        var selector = (ViewSelector)Selector.Permanents(filter);
        selector.Reads.Should().Be(expected, "a selector over a zone reads what its filter reads");
        string Select(EffectScope scope) => string.Join(",", selector.Select(scope));
        var observed = Read(Select, probeIsAttachment: filter is ObjectFilter.WithAttached);
        // At strength 2, changing only the type cannot reveal a threshold of 3.
        // Test the boundary too, so a noncreature with a retained P/T row is distinguishable.
        if (filter is ObjectFilter.PowerCompared power) observed |= Read(Select, power.Value);
        observed.Should().Be(expected, name);
    }

    [Fact]
    public void EveryKindOfFilterHasACase()
    {
        var seen = new HashSet<Type>();
        foreach (var row in Filters()) Walk((ObjectFilter)row[1]);
        seen.Should().Contain(Kinds(typeof(ObjectFilter)).Where(type => type != typeof(ObjectFilter.IsSuspected)), "a new kind of filter says what it reads, with a case here");

        void Walk(ObjectFilter filter)
        {
            seen.Add(filter.GetType());
            foreach (var inner in filter.GetType().GetProperties().Where(p => p.PropertyType == typeof(ObjectFilter)))
                Walk((ObjectFilter)inner.GetValue(filter)!);
        }
    }

    public static TheoryData<string, Selector, int> Selectors() => new()
    {
        { "the source", Selector.Source, (int)(CharacteristicSet.None) },
        { "what it is attached to", Selector.AttachedTo, (int)(CharacteristicSet.None) },
        { "what it is attached to, while a creature", Selector.AttachedToMatching(Creatures), (int)(CharacteristicSet.Types) },
        { "a zone", Selector.CardsIn(ZoneType.Battlefield, Creatures), (int)(CharacteristicSet.Types) },
        { "a zone, any card", Selector.CardsIn(ZoneType.Battlefield), (int)(CharacteristicSet.None) },
    };

    [Theory]
    [MemberData(nameof(Selectors))]
    public void ASelectorReadsWhatItSays_AndNothingElse(string name, Selector selector, int set)
    {
        var expected = (CharacteristicSet)set;
        ((ViewSelector)selector).Reads.Should().Be(expected, name);
        Read(scope => string.Join(",", selector.Select(scope))).Should().Be(expected, name);
    }

    /// <summary>The probe is not the source, so the filtered source is held to its set apart.</summary>
    [Fact]
    public void AFilteredSourceReadsWhatItsFilterReads() =>
        ((ViewSelector)Selector.SourceMatching(Creatures)).Reads.Should().Be(CharacteristicSet.Types);

    public static TheoryData<string, Quantity, int> Quantities()
    {
        var creatures = Quantity.Count(Selector.Permanents(Creatures));
        return new TheoryData<string, Quantity, int>
        {
            { "a number", Quantity.Of(3), (int)(CharacteristicSet.None) },
            { "a count", creatures, (int)(CharacteristicSet.Types) },
            { "card types among", Quantity.CardTypesAmong(Selector.Permanents(ObjectFilter.Is(CardSubtype.Elf))), (int)(CharacteristicSet.Subtypes | CharacteristicSet.Types) },
            { "your unspent green", Quantity.Unspent(ManaColor.Green), (int)CharacteristicSet.None },
            { "your life", Quantity.YourLife, (int)(CharacteristicSet.None) },
            { "counters on the source", Quantity.CountersOnSource(CounterType.Charge), (int)(CharacteristicSet.None) },
            { "by counters on the source", Quantity.ByCountersOnSource(CounterType.Level, [(0, 1, 2)]), (int)(CharacteristicSet.None) },
            { "a sum", creatures + Quantity.Count(Selector.Permanents(ObjectFilter.Is(ManaColor.Red))), (int)(CharacteristicSet.Types | CharacteristicSet.Colors) },
            { "a difference", Quantity.YourLife - creatures, (int)(CharacteristicSet.Types) },
            { "negated", -Quantity.Count(Selector.Permanents(ObjectFilter.YouControl)), (int)(CharacteristicSet.Controller) },
        };
    }

    [Theory]
    [MemberData(nameof(Quantities))]
    public void AQuantityReadsWhatItSays_AndNothingElse(string name, Quantity quantity, int set)
    {
        var expected = (CharacteristicSet)set;
        quantity.Reads.Should().Be(expected, name);
        Read(scope => quantity.Evaluate(scope, scope.Source).ToString()).Should().Be(expected, name);
    }

    /// <summary>The two kinds the legacy adapter makes ask the live game and read no row of the
    /// view; they go with the adapter (step 6.15). Everything else has a case above.</summary>
    [Fact]
    public void EveryKindOfSelectorAndQuantityHasACase()
    {
        var core = typeof(LayerEngine).Assembly.GetTypes();

        var selectors = Selectors().Select(row => row[1].GetType()).Append(Selector.CustomInView(static _ => []).GetType());
        core.Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(ViewSelector)) && t.Name != "AffectedByLegacyEffect")
            .Should().BeSubsetOf(selectors, "a new kind of selector says what it reads, with a case here");

        var seen = new HashSet<Type> { Quantity.Custom(static (_, _) => 0).GetType() };
        foreach (var row in Quantities()) Walk((Quantity)row[1]);
        core.Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(Quantity)) && t.Name != "LegacyQuantity")
            .Should().BeSubsetOf(seen, "a new kind of quantity says what it reads, with a case here");

        void Walk(Quantity quantity)
        {
            seen.Add(quantity.GetType());
            foreach (var inner in quantity.GetType().GetProperties().Where(p => p.PropertyType == typeof(Quantity)))
                Walk((Quantity)inner.GetValue(quantity)!);
        }
    }

    /// <summary>
    /// The characteristics <paramref name="read"/> turns out to depend on: over a
    /// permanent in every combination of being red, a creature, an Elf,
    /// legendary, flying, yours and costing white mana, each characteristic is changed alone and the
    /// answer compared. The source is an Aura on that permanent.
    /// </summary>
    private static CharacteristicSet Read(Func<EffectScope, string> read, int probePower = 2, bool probeIsAttachment = false)
    {
        var b = new LayerBoard();
        var source = b.Add(b.Alice, Permanent("Source", CardType.Enchantment));
        var probe = b.Add(b.Alice, Permanent("Source", CardType.Artifact));
        if (probeIsAttachment) b.Attach(probe, source);
        else b.Attach(source, probe);
        b.Change(source, obj => obj with { ChosenCreatureType = CardSubtype.Elf });
        b.SetLife(b.Alice, 20);
        var board = b.State;
        var at = board.IndexOf(probe);
        var printed = board.Objects.Select(o => o.Printed).ToArray();

        var found = CharacteristicSet.None;
        for (var combination = 0; combination < 1 << 7; combination++)
        {
            var row = printed[at] with { Power = probePower, Toughness = 2, Controller = b.Bob };
            var toggles = new[]
            {
                CharacteristicSet.Colors, CharacteristicSet.Types, CharacteristicSet.Subtypes,
                CharacteristicSet.Supertypes, CharacteristicSet.Abilities, CharacteristicSet.Controller, CharacteristicSet.ManaCost,
            };
            for (var t = 0; t < toggles.Length; t++)
                if ((combination & (1 << t)) != 0) row = Changed(row, toggles[t], b, probeIsAttachment);

            var now = Answer(row);
            foreach (var characteristic in Each)
                if (Answer(Changed(row, characteristic, b, probeIsAttachment)) != now) found |= characteristic;
        }
        return found;

        string Answer(ObjectCharacteristics row)
        {
            var rows = (ObjectCharacteristics[])printed.Clone();
            rows[at] = row;
            return read(new EffectScope(new CharacteristicsView(board, rows), source, b.Alice));
        }
    }

    /// <summary><paramref name="row"/> with one characteristic changed and the others as they were.</summary>
    private static ObjectCharacteristics Changed(
        ObjectCharacteristics row, CharacteristicSet characteristic, LayerBoard b, bool probeIsAttachment) =>
        characteristic switch
        {
            CharacteristicSet.Name => row with { Name = row.Name + "!" },
            CharacteristicSet.ManaCost => row with { ManaCost = row.ManaCost + "{W}" },
            CharacteristicSet.Colors => row with { Colors = Toggled(row.Colors, ManaColor.Red) },
            CharacteristicSet.Types => row with { Types = Toggled(row.Types, CardType.Creature) },
            CharacteristicSet.Subtypes => row with { Subtypes = Toggled(row.Subtypes, probeIsAttachment ? CardSubtype.Aura : CardSubtype.Elf) },
            CharacteristicSet.Supertypes => row with { Supertypes = Toggled(row.Supertypes, CardSupertype.Legendary) },
            CharacteristicSet.Abilities => row with
            {
                Abilities = row.HasKeyword("Flying") ? [] : [AbilityInstance.Printed(Keyword("Flying"))],
            },
            CharacteristicSet.Power => row with { Power = (row.Power ?? 0) + 1 },
            CharacteristicSet.Toughness => row with { Toughness = (row.Toughness ?? 0) + 1 },
            CharacteristicSet.Controller => row with { Controller = row.Controller == b.Alice ? b.Bob : b.Alice },
            _ => throw new ArgumentOutOfRangeException(nameof(characteristic), characteristic, "one characteristic"),
        };

    private static System.Collections.Immutable.ImmutableHashSet<T> Toggled<T>(
        System.Collections.Immutable.ImmutableHashSet<T> set, T item) =>
        set.Contains(item) ? set.Remove(item) : set.Add(item);

    private static bool Same(ObjectCharacteristics a, ObjectCharacteristics b, CharacteristicSet characteristic) =>
        characteristic switch
        {
            CharacteristicSet.Name => a.Name == b.Name,
            CharacteristicSet.ManaCost => a.ManaCost == b.ManaCost,
            CharacteristicSet.Colors => a.Colors.SetEquals(b.Colors),
            CharacteristicSet.Types => a.Types.SetEquals(b.Types),
            CharacteristicSet.Subtypes => a.Subtypes.SetEquals(b.Subtypes),
            CharacteristicSet.Supertypes => a.Supertypes.SetEquals(b.Supertypes),
            CharacteristicSet.Abilities =>
                (ObjectCharacteristics.Blank with { Abilities = a.Abilities }).SameAs(ObjectCharacteristics.Blank with { Abilities = b.Abilities }),
            CharacteristicSet.Power => a.Power == b.Power,
            CharacteristicSet.Toughness => a.Toughness == b.Toughness,
            CharacteristicSet.Controller => a.Controller == b.Controller,
            _ => throw new ArgumentOutOfRangeException(nameof(characteristic), characteristic, "one characteristic"),
        };

    private static IEnumerable<Type> Kinds(Type closedSet) =>
        closedSet.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Where(t => t.IsSubclassOf(closedSet));
}
