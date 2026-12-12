using FluentAssertions;
using Majik.Core.Api.Tests.Catalog;
using Majik.Core.CardText;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;
using Majik.Core.Layers;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>
/// L11 criterion 1 and the reader guards of line-shape proof design 7.3, for the node pilot's families: the grammar reads a
/// whole line or nothing, no two families read a line to different nodes, and the node renders back to the line it was read
/// from. The gate is the share of the slice's lines that are read whole with a passing round trip.
/// </summary>
[Trait("Category", "Guard")]
public sealed class NodeReaderGuardTests(ITestOutputHelper output)
{
    /// <summary>L11 criterion 1: at least this share of the lines the crude split assigns to the slice is read whole and renders back.
    /// The share is posted with the pull request. The owner's decision (2026-12-10): the gate passes at 90% or more, with no waiver, so the test fails below it.</summary>
    public const double Gate = 0.90;

    /// <summary>What the families read today, as a floor: it only rises. The unread lines are each a node of their own
    /// (attached host, snow mana, a rider on a target, an ability word, a duration, a choice) and are printed by the test.</summary>
    public const double Floor = 0.9;

    private static readonly Grammar Engine = Grammar.Engine;

    public sealed record Outcome(PilotSlice.SliceLine Line, ActivatedAbilityDef? Tree, string? Rendered);

    public static IReadOnlyList<Outcome> Read(Grammar grammar) =>
    [
        .. PilotSlice.Lines.Select(line =>
        {
            var tree = grammar.ReadLine<ActivatedAbilityDef>(line.Printed, line.Card, out _);
            return new Outcome(line, tree, tree is null ? null : grammar.Start(line.Card).Render(NodeKind.Ability, tree));
        }),
    ];

    // One card passing cannot certify another occurrence with the same catalog spelling.
    private static int WholeReadings(IReadOnlyList<Outcome> outcomes) =>
        outcomes.GroupBy(o => o.Line.Normalised, StringComparer.Ordinal)
            .Count(group => group.All(o => o.Tree is not null && o.Rendered == o.Line.Printed));

    private static void Report(string name, IReadOnlyList<Outcome> outcomes, ITestOutputHelper output)
    {
        var lines = outcomes.Select(o => o.Line.Normalised).Distinct().Count();
        var read = outcomes.Where(o => o.Tree is not null).ToList();
        var back = read.Where(o => o.Rendered == o.Line.Printed).ToList();
        output.WriteLine($"{name}: {outcomes.Select(o => o.Line.Card.Name).Distinct().Count()} cards, {lines} distinct lines, {outcomes.Count} line occurrences");
        output.WriteLine($"{name} read whole and rendered back: {WholeReadings(outcomes)} distinct lines " +
            $"({WholeReadings(outcomes) * 100.0 / lines:F1}%), {back.Select(o => o.Line.Card.Name).Distinct().Count()} cards, " +
            $"{back.Count} of {outcomes.Count} occurrences");
        var strings = outcomes.GroupBy(o => o.Line.Printed, StringComparer.Ordinal).ToList();
        var exactStrings = strings.Count(group => group.All(o => o.Tree is not null && o.Rendered == o.Line.Printed));
        output.WriteLine($"Exact printed strings: {exactStrings}/{strings.Count} (every occurrence must match)");
        var targeted = back.Where(o => o.Tree!.Targets.Count != 0).ToList();
        output.WriteLine($"Target family: {WholeReadings(targeted)} exact keys, {targeted.Count} exact occurrences");
        foreach (var o in read.Where(o => o.Rendered != o.Line.Printed).DistinctBy(o => o.Line.Normalised))
            output.WriteLine($"ROUND TRIP: {o.Line.Printed}  =>  {o.Rendered}");
        var unread = outcomes.Where(o => o.Tree is null).ToList();
        var refused = unread.Where(o => UnreadInventory.IsOwnerRefusal(o.Line)).ToList();
        var otherUnread = unread.Except(refused).ToList();
        output.WriteLine($"{name} unread: {Count(otherUnread)}");
        output.WriteLine($"{name} {UnreadInventory.OwnerDecision}: {Count(refused)}");
        foreach (var o in unread.DistinctBy(o => o.Line.Normalised).OrderBy(o => o.Line.Normalised, StringComparer.Ordinal))
            output.WriteLine($"UNREAD {name}: {o.Line.Normalised}  [{o.Line.Card.Name}]");

        static string Count(IReadOnlyList<Outcome> rows) =>
            $"{rows.Select(o => o.Line.Normalised).Distinct(StringComparer.Ordinal).Count()} distinct lines, " +
            $"{rows.Select(o => o.Line.Printed).Distinct(StringComparer.Ordinal).Count()} printed strings, {rows.Count} occurrences";
    }

    [Fact]
    public void ThePartOneComparisonCohort_IsPreserved()
    {
        // PR #5427 at 2984aeadb, including the headings and final LF. Live rows are added at measurement time.
        var path = Path.Combine(AppContext.BaseDirectory, "NodePilot", "part1-lines.tsv");
        var bytes = System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n"));
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).Should()
            .Be("BC115AD700A47A365850C6120628B4029410A8DF6DB09F2227C9B4FB4B5FB5BF", "all original card-line occurrences belong in the denominator");
    }

    [Fact]
    public void HistoricalSourceFaces_ComeFromTheFrozenSeed()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "NodePilot", "part1-faces.json.gz"));
        using var json = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(json)).Should()
            .Be("2C906EA4EAAF1A244818175DB3BF6E2AED33CF07302ADFE487C000F06B170403", "scripts/pilot-cohort-faces.py extracts the frozen printings");
    }

    [Fact]
    public void TheCrudeSlice_IsReadWhole_AndRendersBack_AtLeastAsWellAsBefore()
    {
        var outcomes = Read(Engine).Where(o => o.Line.Frozen).ToList();
        Report("crude slice", outcomes, output);

        var back = WholeReadings(outcomes);
        var share = back / (double)outcomes.Select(o => o.Line.Normalised).Distinct().Count();
        output.WriteLine($"criterion 1: {share:P1} read whole and rendered back; the gate is {Gate:P0}: {(share >= Gate ? "met" : "NOT met")}");
        share.Should().BeGreaterThanOrEqualTo(Gate, "L11 criterion 1: the families read at least 90% of the slice whole, and the node renders back to the line");
        share.Should().BeGreaterThanOrEqualTo(Floor, "the families read at least what they read when this floor was set");
    }

    [Fact]
    public void EveryUnreadGroupingKey_HasAReproducibleReasonAndOwner()
    {
        var outcomes = Read(Engine);
        var table = UnreadInventory.Table(outcomes);
        var path = UnreadInventory.PathOfTable();
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_PILOT_UNREAD") == "1") File.WriteAllText(path, table);
        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(table, Majik.TestSupport.GeneratedTables.HowToRegenerate("pilot-unread"));
    }

    [Fact]
    public void OnlyTheBandingRowsAreRefusedByTheOwnerDecision()
    {
        var outcomes = Read(Engine);
        var refused = outcomes.Where(o => UnreadInventory.IsOwnerRefusal(o.Line)).ToArray();
        var banding = outcomes.Where(o => UnreadInventory.RefersToBanding(o.Line.Printed)).ToArray();

        refused.Should().BeEquivalentTo(banding);
        refused.Where(o => o.Line.Frozen).Should().HaveCount(7);
        refused.Should().OnlyContain(o => o.Tree == null);
        outcomes.Where(o => o.Line.Printed.Contains("gains flanking", StringComparison.OrdinalIgnoreCase))
            .Should().NotBeEmpty().And.OnlyContain(o => o.Tree != null && o.Line.Printed == o.Rendered);
    }

    [Fact]
    public void CardsCoveredByTheBandingDecisionAreRefused()
    {
        var cards = AbilityCatalog.Pool().Where(card =>
            card.ScryfallKeywords.Any(UnreadInventory.RefersToBanding)
            || PrintedLines.Of(card).Any(line => UnreadInventory.RefersToBanding(line.Text))).ToArray();

        cards.Should().HaveCount(47);
        cards.Where(card => card.IsImplemented
            || Majik.Core.CardData.CardImplementation.RefusalOf(card.Name) is null)
            .Select(card => card.Name).Should().BeEmpty();
    }

    [Fact]
    public void TheWholeSlice_IsReported_WithItsUnreadLines() => Report("slice", Read(Engine), output);

    [Theory]
    [InlineData("Pilot Probe remains tapped", DurationState.Tapped)]
    [InlineData("Pilot Probe remains on the battlefield", DurationState.OnBattlefield)]
    [InlineData("you control Pilot Probe", DurationState.ControlledByYou)]
    [InlineData("you control Pilot Probe and Pilot Probe remains tapped", DurationState.ControlledByYou, DurationState.Tapped)]
    public void DurationWordsFollowEachCondition(string words, params DurationState[] states)
    {
        var card = new CardData.CardEntity { Name = "Pilot Probe", TypeLine = "Artifact" };
        var grammar = Engine.Start(card);
        var printed = "for as long as " + words;
        var duration = grammar.Read<DurationDef.Conditional>(NodeKind.Duration, new Phrase(printed, card))!;
        duration.Conditions.Should().Equal(states.Select(s => new DurationCondition(DurationObject.Source, s)));
        grammar.Render(NodeKind.Duration, duration).Should().Be(printed);
        for (var i = 0; i < states.Length; i++)
        {
            var changed = states.Length > 1 ? duration.Conditions.RemoveAt(i) : duration.Conditions.SetItem(i,
                new DurationCondition(DurationObject.Source, states[i] == DurationState.Tapped ? DurationState.OnBattlefield : DurationState.Tapped));
            var mutation = new DurationDef.Conditional(changed, duration.SourceWords);
            grammar.Render(NodeKind.Duration, mutation).Should().NotBe(printed);
        }
    }

    [Fact]
    public void AReadNode_RendersBackToItsLine()
    {
        var wrong = Read(Engine).Where(o => o.Tree is not null && o.Rendered != o.Line.Printed).DistinctBy(o => o.Line.Normalised).ToList();

        wrong.Should().BeEmpty("a node that renders to other words than it was read from drops or adds a word: " +
            string.Join(" | ", wrong.Take(8).Select(o => $"{o.Line.Printed} => {o.Rendered}")));
    }

    [Fact]
    public void NoLineOfThePool_IsReadToDifferentNodes_ByTwoFamilies()
    {
        var conflicts = new List<string>();
        foreach (var card in AbilityCatalog.Pool())
        foreach (var printed in PrintedLines.Of(card).Where(l => l.Number > 0 && !l.IsModal))
        {
            try { Engine.ReadLine<ActivatedAbilityDef>(printed.Text, card, out _); }
            catch (Grammar.ConflictException e) { conflicts.Add($"{card.Name}: {e.Message}"); }
        }

        conflicts.Should().BeEmpty();
    }

    /// <summary>The word before a dash is a rule's, a condition's or flavor (CR 207.2c, 207.2d), and only flavor may be read past. A word
    /// that stands before an activated ability on two cards is a mechanic's until someone has looked at it, so a new set's
    /// keyword fails here before the frame reads it as decoration.</summary>
    [Fact]
    public void AWordBeforeADash_OnTwoCards_IsNotReadAsFlavor()
    {
        var words = AbilityCatalog.Pool()
            .SelectMany(card => PrintedLines.Of(card).Where(l => l.Number > 0)
                .Select(l => System.Text.RegularExpressions.Regex.Match(l.Text, "^([A-Z][^:—.(]+?) — [^:—\"]+: "))
                .Where(m => m.Success).Select(m => (Word: m.Groups[1].Value, card.Name)))
            .GroupBy(w => w.Word, w => w.Name, StringComparer.Ordinal).Where(g => g.Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => g.Key).ToList();

        words.Should().Contain(["Boast", "Exhaust", "Power-up"]);
        words.Where(w => !Majik.Core.CardText.Families.ActivatedFrameFamily.IsRulesWord(w)).Should().BeEmpty(
            "a keyword read as a flavor word loses its rule; add it to KeywordNames or to ActivatedFrameFamily's ability words");
    }

    [Theory]
    [InlineData("Visit")]    // CR 702.159: a keyword the first list of the frame did not have
    [InlineData("Threshold")]
    public void ALineWithARulesWord_IsNotRead(string word)
    {
        var card = new Majik.Core.CardData.CardEntity { Name = "Pilot Probe", TypeLine = "Creature — Probe" };

        Engine.ReadLine<ActivatedAbilityDef>("Shieldwall — {R}: ~ gets +1/+0 until end of turn.", card, out _)!.FlavorWord.Should().Be("Shieldwall");
        Engine.ReadLine<ActivatedAbilityDef>($"{word} — {{R}}: ~ gets +1/+0 until end of turn.", card, out _).Should().BeNull();
    }

    [Theory]
    [InlineData("{R}: ~ gets +1/+0 until end of turn")]                        // no full stop: not the whole line
    [InlineData("{R}: ~ gets +1/+0 until end of turn. Activate only once each turn.")] // a second sentence is not read
    [InlineData("{R}: ~ gets +1/+0 until end of turn and can't block this turn.")]
    [InlineData("{R}: ~ gets +1/+0 until your next turn.")]
    [InlineData("{R}: ~ gets +1 until end of turn.")]
    [InlineData("{R}: Creatures you control gets +1/+0 until end of turn.")]   // verb does not agree with the subject
    [InlineData("{R}: ~ get +1/+0 until end of turn.")]
    [InlineData("{R}: Creatures get +1/+0 until end of turn.")]                // "creatures" alone is no group the family reads
    [InlineData("Sacrifice a creature you control: ~ gets +1/+0 until end of turn.")]
    [InlineData("Sacrifice an creature: ~ gets +1/+0 until end of turn.")]     // the article does not follow the word
    [InlineData("Sacrifice a nonsense: ~ gets +1/+0 until end of turn.")]
    [InlineData("Discard two cards: ~ gets +1/+0 until end of turn.")]
    [InlineData("{R}: ~ gains protection from the color of your choice until end of turn.")]
    [InlineData("{R}: ~ gains flying, first strike until end of turn.")]       // a list of two takes "and"
    [InlineData("{R}: ~ gains flying and first strike and haste until end of turn.")]
    [InlineData("{R}: Target creature you control with power 5 or greater gains haste, until end of turn.")]
    [InlineData("{T}: Target Pilot Probe creature gets +1/+1 until end of turn.")] // The source's name is no subtype
    public void ALineThatIsNotTheWholeOfAReading_IsNotRead(string line)
    {
        var card = new Majik.Core.CardData.CardEntity { Name = "Pilot Probe", TypeLine = "Creature — Probe" };

        Engine.ReadLine<ActivatedAbilityDef>(line, card, out _).Should().BeNull(line);
    }

    [Fact]
    public void ALineThatIsRead_IsRead_ByItsCardsOwnWords()
    {
        var card = new Majik.Core.CardData.CardEntity { Name = "Pilot Probe", TypeLine = "Artifact — Equipment" };

        foreach (var line in new[]
        {
            "{1}{R}, {T}, Sacrifice Pilot Probe: Target creature gets +2/+0 and gains first strike, trample, and haste until end of turn.",
            "{R}: This Equipment gets +1/+0 until end of turn.",
            "{R}: This artifact gets +1/+0 until end of turn.",
            "{R}: Pilot Probe gets +1/+0 until end of turn.",
            "{S}: Pilot Probe gets +1/+0 until end of turn.",           // CR 107.4h
            "{1}{R/P}: Pilot Probe gets +1/+0 until end of turn.",      // CR 107.4f
            "{G/W/P}: Pilot Probe gets +1/+0 until end of turn.",
        })
        {
            var tree = Engine.ReadLine<ActivatedAbilityDef>(line, card, out var session);
            tree.Should().NotBeNull(line);
            session.Render(NodeKind.Ability, tree!).Should().Be(line);
        }
    }

    [Fact]
    public void TheCardsOwnName_IsReadAsAWholeName_NotInsideAWord()
    {
        var card = new Majik.Core.CardData.CardEntity { Name = "Ral, Pilot Probe", TypeLine = "Legendary Creature — Human" };

        SelfReference.Normalise("{R}: Ral gets +1/+0 until end of turn.", card).Should().Be("{R}: ~ gets +1/+0 until end of turn.");
        SelfReference.Normalise("Rally behind Ral.", card).Should().Be("Rally behind ~.");
    }

    [Fact]
    public void AReader_ThatDropsYouControl_FailsTheRoundTrip()
    {
        var families = Engine.Families.Where(f => f.Id != "affected.group").Append(new GroupDroppingYouControl());
        var broken = new Grammar(families);

        var outcomes = Read(broken).Where(o => o.Tree is not null).ToList();
        var yours = outcomes.Where(o => o.Line.Normalised.Contains(" you control ", StringComparison.Ordinal)
            && o.Line.Normalised.Contains("reatures you control g", StringComparison.Ordinal)).ToList();

        yours.Should().NotBeEmpty("the slice has groups you control");
        yours.Should().OnlyContain(o => o.Rendered != o.Line.Printed, "the round trip sees the dropped words");
    }

    /// <summary>One line for each shape of subject the group family reads beyond a plain group (#5456).</summary>
    public static TheoryData<string> CompoundSubjects() =>
    [
        "Each creature you control gets",
        "Each blocked creature gets",
        "Each 1/1 creature you control gets",
        "Each other creature you control with a +1/+1 counter on it gets",
        "Each creature you control that's a Fungus or a Saproling gets",
        "Each creature you control with flying, deathtouch, and/or lifelink gets",
        "Each equipped creature and Equipment you control gets",
        "Red creatures and white creatures you control get",
        "Enchanted creatures you control get",
        "Blocking creatures you control get",
        "Creatures you control named Pilot Probe get",
        "This creature and each other creature with the same name as it get",
    ];

    private static readonly Majik.Core.CardData.CardEntity Probe = new() { Name = "Pilot Probe", TypeLine = "Creature — Probe" };

    [Theory]
    [MemberData(nameof(CompoundSubjects))]
    public void ACompoundSubject_RendersBackFromItsTerms_AndNotWithOneDropped(string subject)
    {
        var line = $"{{R}}: {subject} +1/+0 until end of turn.";
        var tree = Engine.ReadLine<ActivatedAbilityDef>(line, Probe, out var session);
        tree.Should().NotBeNull(line);
        session.Render(NodeKind.Ability, tree!).Should().Be(line);

        var each = (Affected.Each)((EffectDef.ModifyPt)tree!.Effect).Who;
        var filter = ((ZoneSelector)each.Filter).Filter;
        var mutants = Changed(filter).ToList();
        mutants.Should().NotBeEmpty();
        foreach (var mutant in mutants)
        {
            var effect = new EffectDef.ModifyPt(new Affected.Each(Selector.Permanents(mutant), each.Distributive, each.SourceReference),
                new QuantityDef.Fixed(1), new QuantityDef.Fixed(0), Majik.Core.Layers.DurationDef.UntilEndOfTurn);
            string? rendered;
            try { rendered = Engine.Start(Probe).Render(NodeKind.Ability, new ActivatedAbilityDef(tree.Costs, tree.Targets, effect, tree.Timing)); }
            catch (InvalidOperationException) { continue; } // no words say it
            rendered.Should().NotBe(line, $"the terms {mutant} are not the ones the line was read to");
        }
    }

    [Theory]
    [InlineData("legendary creatures and planeswalkers you control")]
    [InlineData("attacking Ninjas and Rogues you control")]
    public void MovingASharedGroupModifierToTheFirstNounChangesTheReading(string phrase)
    {
        var session = Engine.Start(Probe);
        var legendary = phrase.StartsWith("legendary", StringComparison.Ordinal);
        var first = legendary ? ObjectFilter.Is(CardType.Creature) : ObjectFilter.Is(CardSubtype.Ninja);
        var second = legendary ? ObjectFilter.Is(CardType.Planeswalker) : ObjectFilter.Is(CardSubtype.Rogue);
        var modifier = legendary ? ObjectFilter.Is(CardSupertype.Legendary) : ObjectFilter.Attacking;
        var group = session.Read<Affected.Each>(NodeKind.Filter, new(phrase, Probe));
        ((ZoneSelector)group!.Filter).Filter.Should().Be(((first | second) & modifier) & ObjectFilter.YouControl);
        session.Render(NodeKind.Filter, group).Should().Be(phrase);
        var mutant = new Affected.Each(Selector.Permanents(((first & modifier) | second) & ObjectFilter.YouControl));
        var render = () => session.Render(NodeKind.Filter, mutant);
        render.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void MovingOrAddingTermsInAJoinedGroup_CannotKeepItsPrintedWords()
    {
        var creature = ObjectFilter.Is(Majik.Core.Cards.Types.CardType.Creature);
        var equipment = ObjectFilter.Is(Majik.Core.Cards.Types.CardSubtype.Equipment);
        var equipped = ObjectFilter.HasAttached(equipment);
        var first = creature & equipped;
        var original = (first | equipment) & ObjectFilter.YouControl;
        var session = Engine.Start(Probe);
        var family = new Majik.Core.CardText.Families.AffectedGroupFamily();
        string Render(Selector selector) => family.Render(new Affected.Each(selector, distributive: true), session);
        var printed = Render(Selector.Permanents(original));
        printed.Should().Be("each equipped creature and Equipment you control");

        foreach (var mutant in new[]
        {
            (first | (equipment & ObjectFilter.Token)) & ObjectFilter.YouControl,
            (first | (equipment & ObjectFilter.Any)) & ObjectFilter.YouControl,
            (creature | (equipment & equipped & ObjectFilter.Token)) & ObjectFilter.YouControl,
            first | (equipment & ObjectFilter.YouControl),
        })
        {
            var render = () => Render(Selector.Permanents(mutant));
            render.Should().Throw<InvalidOperationException>();
        }
        var graveyard = () => Render(Selector.CardsIn(Majik.Core.Zones.ZoneType.Graveyard, original));
        graveyard.Should().Throw<InvalidOperationException>();
    }

    /// <summary>The filter with one term left out, or widened to everything, anywhere in it.</summary>
    private static IEnumerable<Majik.Core.Targeting.ObjectFilter> Changed(Majik.Core.Targeting.ObjectFilter filter)
    {
        yield return Majik.Core.Targeting.ObjectFilter.Any;
        switch (filter)
        {
            case Majik.Core.Targeting.ObjectFilter.And(var a, var b):
                yield return a;
                yield return b;
                foreach (var m in Changed(a)) yield return m & b;
                foreach (var m in Changed(b)) yield return a & m;
                break;
            case Majik.Core.Targeting.ObjectFilter.Or(var a, var b):
                yield return a;
                yield return b;
                foreach (var m in Changed(a)) yield return m | b;
                foreach (var m in Changed(b)) yield return a | m;
                break;
        }
    }

    [Theory]
    [InlineData("Delver of Secrets", true)]
    [InlineData("Insectile Aberration", true)]
    [InlineData("Delver of Secrets // Insectile Aberration", false)]
    public void NamedSubjectsUseIndividualFaceNames(string name, bool read)
    {
        var card = Majik.Core.CardData.EmbeddedCardRepository.Shared.GetByName("Delver of Secrets // Insectile Aberration")!;
        var line = $"{{0}}: Creatures you control named {name} get +1/+1 until end of turn.";
        var tree = Engine.ReadLine<ActivatedAbilityDef>(line, card, out var session);
        if (read)
        {
            tree.Should().NotBeNull();
            session.Render(NodeKind.Ability, tree!).Should().Be(line);
        }
        else tree.Should().BeNull();
    }

    [Theory]
    [InlineData("Each 999999999999/1 creature you control gets")]
    [InlineData("Each creature with power 999999999999 or greater gets")]
    [InlineData("Each 01/1 creature you control gets")]
    [InlineData("Each creature you control with flying, unrecognized, and/or lifelink gets")]
    [InlineData("Each creatures you control get")]
    [InlineData("Each creature you control get")]                                          // "each" is singular
    [InlineData("Creature you control gets")]
    [InlineData("Creatures you control named Somebody Else get")]                          // another card's name
    [InlineData("Each creature you control with flying, deathtouch, or lifelink gets")]
    [InlineData("Each creature you control with flying and deathtouch gets")]
    [InlineData("Each creature you control that's a Fungus or Saproling gets")]
    [InlineData("Each red creature and white creature gets")]                               // two groups share a "you control"
    [InlineData("This creature and each other creature with the same name as it gets")]
    [InlineData("Somebody Else and each other creature with the same name as it get")]
    [InlineData("Attacking creatures banded with this creature get")]                       // banding (#5450)
    public void ASubjectThatIsNotTheWholeOfAReading_IsNotRead(string subject) =>
        Engine.ReadLine<ActivatedAbilityDef>($"{{R}}: {subject} +1/+0 until end of turn.", Probe, out _).Should().BeNull(subject);

    [Theory]
    [InlineData("Crovax the Cursed", "Legendary Creature — Vampire Noble", "Crovax")]
    [InlineData("Veldrane of Sengir", "Legendary Creature — Human Rogue", "Veldrane")]
    [InlineData("Tor Wauki the Younger", "Legendary Creature — Human Archer", "Tor Wauki")]
    [InlineData("Gideon of the Trials", "Legendary Planeswalker — Gideon Creature", "Veldrane", false)] // another card's name
    [InlineData("Crovax the Cursed", "Creature — Vampire Noble", "Crovax", false)]          // not legendary
    [InlineData("Tomb of Urami", "Legendary Land", "Tomb", false)]                           // no creature's or planeswalker's name
    [InlineData("Scion of the Ur-Dragon", "Legendary Creature — Dragon Avatar", "Scion creatures", false)] // a creature type
    [InlineData("Gideon of the Trials", "Legendary Planeswalker — Gideon", "Gideon")]
    [InlineData("Zurgo Helmsmasher", "Legendary Creature — Orc Warrior", "Zurgo", false)]    // no title: not read
    [InlineData("Shang-Chi and the Ten Rings", "Legendary Creature — Human Monk", "Shang-Chi and", false)]
    public void AShortName_IsReadOnlyWhenItIsTheCardsOwn_CR201_5c(string name, string typeLine, string subject, bool read = true)
    {
        var card = new Majik.Core.CardData.CardEntity { Name = name, TypeLine = typeLine };
        var line = $"{{B}}: {subject} gains flying until end of turn.";

        var tree = Engine.ReadLine<ActivatedAbilityDef>(line, card, out var session);

        if (!read) { tree.Should().BeNull(line); return; }
        ((EffectDef.GrantKeywords)tree!.Effect).Who.Should().Be(new Affected.ThisObject(subject), "the card names itself (CR 201.5c)");
        session.Render(NodeKind.Ability, tree).Should().Be(line);
    }

    [Theory]
    [InlineData("When Tuktuk dies, create Tuktuk the Returned.", "When ~ dies, create Tuktuk the Returned.")]
    [InlineData("Search for a card named Tuktuk.", "Search for a card named Tuktuk.")]
    public void AShortName_IsNotReadInsideAnotherName(string line, string normalised) =>
        SelfReference.Normalise(line, new Majik.Core.CardData.CardEntity { Name = "Tuktuk the Explorer", TypeLine = "Legendary Creature — Goblin" })
            .Should().Be(normalised);

    [Theory]
    [InlineData("Elf creature you control", "Elf creature")]
    [InlineData("Elf creature you control", "Goblin creature you control")]
    [InlineData("red creature", "creature")]
    [InlineData("blocking creature", "creature")]
    [InlineData("green creature blocking this creature", "green blocking creature")]
    [InlineData("green creature blocking this creature", "creature blocking this creature")]
    [InlineData("creature you control with toxic", "creature you control")]
    [InlineData("nonattacking, nonblocking creature", "nonblocking creature")]
    [InlineData("nonattacking, nonblocking creature", "nonattacking creature")]
    [InlineData("commander", "permanent")]
    [InlineData("creature that's attacking alone", "attacking creature")]
    [InlineData("tapped Merfolk or Kithkin creature", "Merfolk or Kithkin creature")]
    [InlineData("enchanted creature or enchantment creature", "enchantment creature")]
    public void WideningOrChangingTheExecutableTarget_FailsThePrintedRoundTrip(string original, string changed)
    {
        var card = new Majik.Core.CardData.CardEntity { Name = "Probe", TypeLine = "Artifact" };
        var line = $"{{R}}: Target {original} gains flying until end of turn.";
        var tree = Engine.ReadLine<ActivatedAbilityDef>(line, card, out _)!;
        var target = Engine.ReadLine<ActivatedAbilityDef>(line.Replace(original, changed, StringComparison.Ordinal), card, out _)!.Targets[0];
        var mutant = new ActivatedAbilityDef(tree.Costs, new([target with { Description = tree.Targets[0].Description }]), tree.Effect, tree.Timing);
        Engine.Start(card).Render(NodeKind.Ability, mutant).Should().NotBe(line);
    }

    [Fact]
    public void MovingSharedStatusToOneAlternative_CannotRenderTheSamePhrase()
    {
        const string text = "target attacking Wolf or Werewolf";
        var grammar = Engine.Start();
        var target = grammar.Read<TargetSpec>(NodeKind.Filter, new(text))!;
        var selector = (ZoneSelector)target.Filter;
        var (status, alternatives) = (ObjectFilter.And)selector.Filter;
        var (first, second) = (ObjectFilter.Or)alternatives;
        var mutant = target with { Filter = Selector.Permanents((status & first) | second) };
        var render = () => grammar.Render(NodeKind.Filter, mutant);
        render.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("another target legendary creature or non-Aura enchantment you control")]
    [InlineData("target enchanted creature or enchantment creature you control")]
    [InlineData("target Saga or enchantment creature you control")]
    public void MovingASharedControllerIntoEitherBranch_CannotRenderTheSamePhrase(string text)
    {
        var grammar = Engine.Start();
        var target = grammar.Read<TargetSpec>(NodeKind.Filter, new(text))!;
        var (branches, controller) = (ObjectFilter.And)((ZoneSelector)target.Filter).Filter;
        var (first, second) = (ObjectFilter.Or)branches;
        foreach (var filter in new[] { (first & controller) | second, first | (second & controller) })
        {
            var mutant = target with { Filter = Selector.Permanents(filter) };
            var render = () => grammar.Render(NodeKind.Filter, mutant);
            render.Should().Throw<InvalidOperationException>();
        }
    }

    [Fact]
    public void WideningTheMaximumOfASoleAttacker_CannotRenderASingleTarget()
    {
        var grammar = Engine.Start();
        var target = grammar.Read<TargetSpec>(NodeKind.Filter, new("target creature that's attacking alone"))!;
        var render = () => grammar.Render(NodeKind.Filter, target with { Max = 2 });
        render.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ExcludingTheSourceOfABlockingRequirement_ChangesTheRenderedPhrase()
    {
        const string text = "target creature blocking this creature";
        var grammar = Engine.Start();
        var target = grammar.Read<TargetSpec>(NodeKind.Filter, new(text))!;
        grammar.Render(NodeKind.Filter, target.Another()).Should().Be("another " + text);
    }

    [Theory]
    [InlineData("target ~ creature")]
    [InlineData("target green creature blocking ~")]
    [InlineData("target creature *")]
    [InlineData("target creature with toxical")]
    [InlineData("another target creature with an art sticker on it")]
    [InlineData("another target creature with a name sticker on it")]
    [InlineData("target tapped creature or Vehicle")]
    [InlineData("target green tapped creature or Vehicle")]
    [InlineData("target attacking Elf or planeswalker")]
    [InlineData("target enchanted creature or Vehicle")]
    [InlineData("target artifact or tapped creature")]
    [InlineData("target nonattacking creature or Vehicle")]
    [InlineData("target nonattacking, nonblocking creature or Vehicle")]
    [InlineData("target legendary creature or Vehicle")]
    [InlineData("target non-Aura enchantment or artifact")]
    [InlineData("target green creature or land")]
    [InlineData("target artifact or creature with flying")]
    [InlineData("target artifact, enchantment, or creature with flying")]
    public void ATargetPhraseWithUnconsumedTokensOrMixedScope_IsRefused(string text) =>
        Engine.Start().Read<TargetSpec>(NodeKind.Filter, new(text)).Should().BeNull();

    [Theory]
    [InlineData("target non-Aura permanent")]
    [InlineData("target non-Aura permanent you control")]
    [InlineData("target non-Doctor permanent")]
    [InlineData("target non-Island land")]
    public void ASubtypeExclusionWithAnExplicitObjectKind_RendersBack(string text)
    {
        var grammar = Engine.Start();
        var target = grammar.Read<TargetSpec>(NodeKind.Filter, new(text));
        target.Should().NotBeNull();
        grammar.Render(NodeKind.Filter, target!).Should().Be(text);
    }

    [Fact]
    public void EveryTargetSpellingThePoolReaderAdmits_RendersBackFromItsFilter()
    {
        var target = new Majik.Core.CardText.Families.TargetPhraseFamily();
        var admitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in AbilityCatalog.Pool())
        {
            var session = Engine.Start(card);
            foreach (var line in PrintedLines.Of(card).Where(line => line.Number > 0))
            foreach (System.Text.RegularExpressions.Match start in System.Text.RegularExpressions.Regex.Matches(line.Text, @"\b(?:another target|target) ", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                // A slot can occur anywhere in the printed line, including a
                // trigger or spell effect. Try each complete-token boundary.
                var tail = line.Text[start.Index..];
                for (var end = start.Length; end <= tail.Length; end++)
                {
                    if (end < tail.Length && !char.IsWhiteSpace(tail[end]) && tail[end] is not (',' or '.' or ';' or ':' or ')')) continue;
                    var text = tail[..end];
                    if (target.Read(new(text, card), session) is not { } spec) continue;
                    var expected = char.ToLowerInvariant(text[0]) + text[1..];
                    target.Render(spec, session).Should().Be(expected, $"the filter of {card.Name} contains all the printed terms");
                    admitted.Add(expected);
                }
            }
        }
        admitted.Should().Contain(["target attacking Cleric, Rogue, Warrior, or Wizard",
            "target tapped Merfolk or Kithkin creature", "target enchanted creature or enchantment creature"]);
        output.WriteLine($"Pool scan: {admitted.Count} admitted target spellings at complete-token boundaries");
    }

    [Fact]
    public void ChangingTheDuration_FailsThePrintedRoundTrip()
    {
        var card = new Majik.Core.CardData.CardEntity { Name = "Probe", TypeLine = "Creature" };
        const string line = "{R}: This creature gets +1/+0 until end of turn.";
        var tree = Engine.ReadLine<ActivatedAbilityDef>(line, card, out _)!;
        var effect = Mutant.With((EffectDef.ModifyPt)tree.Effect, nameof(EffectDef.ModifyPt.Duration),
            Majik.Core.Layers.DurationDef.UntilYourNextTurn);
        var mutant = new ActivatedAbilityDef(tree.Costs, tree.Targets, effect, tree.Timing);
        var render = () => Engine.Start(card).Render(NodeKind.Ability, mutant);
        render.Should().Throw<InvalidOperationException>();
    }

    /// <summary>The group family with a deliberate defect: it reads "you control" and forgets it.</summary>
    private sealed class GroupDroppingYouControl : INodeFamily<Affected.Each>
    {
        private readonly Majik.Core.CardText.Families.AffectedGroupFamily _real = new();

        public string Id => _real.Id;
        public NodeKind Kind => _real.Kind;
        public Type NodeType => _real.NodeType;
        public FamilyInfo Info => _real.Info;

        public Affected.Each? Read(Phrase phrase, IGrammar grammar) =>
            _real.Read(phrase with { Text = phrase.Text.Replace(" you control", "", StringComparison.Ordinal) }, grammar);

        public string Render(Affected.Each node, IRenderer renderer) => _real.Render(node, renderer);
    }
}
