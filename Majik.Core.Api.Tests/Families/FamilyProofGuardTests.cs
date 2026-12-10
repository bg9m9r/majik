using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Api.Tests.Families.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// Line-shape proof design 7.3, the first three guards (step L6). Each runs <see cref="FamilyAudit"/>
/// over the discovered families and the cells found by <see cref="ProvesFamilyAttribute"/>; the
/// tests after them run the same logic over families that are deliberately wrong, each showing that
/// the guard fails for one way a proof can be wrong. A whole-line family on per-card games
/// (<see cref="ProofForm.PerCardGames"/>) is listed and not failed until step L16.
/// </summary>
[Trait("Category", "Guard")]
public sealed class FamilyProofGuardTests(ITestOutputHelper output)
{
    private static readonly Scenario[] AllScenarios = Enum.GetValues<Scenario>();

    // ── The guards ───────────────────────────────────────────────────────

    [Fact]
    public void EveryFamily_IsProvedInEveryScenario()
    {
        foreach (var line in FamilyAudit.Report(FamilyRegistry.Audited, FamilyRegistry.Cells)) output.WriteLine(line);

        FamilyAudit.Cells(FamilyRegistry.Audited, FamilyRegistry.Cells, FamilyRegistry.IsRealGame).Should().BeEmpty();
    }

    // The node proofs refuse near misses by answering a target prompt with an object it does not allow (CR 115.1, 601.2c).
    [Fact]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryReading_IsPlayed() =>
        (await FamilyAudit.Readings(FamilyRegistry.Audited, FamilyRegistry.Cells)).Should().BeEmpty();

    [Fact]
    [ExpectsRefusedAnswer(typeof(Majik.Core.Decisions.ChooseTargets))]
    public async Task EveryProof_FailsWhenItsReadingIsMutated() =>
        (await FamilyAudit.Mutations(FamilyRegistry.Audited)).Should().BeEmpty();

    // ── The guards catch a family that is wrong ──────────────────────────

    private static AuditedFamily Family(FamilyInfo? info = null, ProofRunner? proof = null) =>
        new("fixture.wrong", info ?? Info(), proof ?? ProofRunner.For(new GainLifeFixtureProof()));

    private static FamilyInfo Info() => new() { Rules = ["CR 119.3"] };

    private static List<ProofCell> Cells(string family = "fixture.wrong", params string[] partitions) =>
    [
        .. (partitions.Length == 0 ? [""] : partitions).SelectMany(p => AllScenarios.Select(s =>
            new ProofCell(family, s, p, null, $"FakeProofTests.{s}"))),
    ];

    private static (bool, string) Real(string _) => (true, "");

    private static IReadOnlyList<FailureKind> Kinds(IEnumerable<AuditFailure> failures) => [.. failures.Select(f => f.Kind).Distinct()];

    [Fact]
    public void AFamilyWithEveryCell_Passes() =>
        FamilyAudit.Cells([Family()], Cells(), Real).Should().BeEmpty();

    [Fact]
    public void AMissingCellOfAnyScenario_Fails()
    {
        foreach (var scenario in AllScenarios)
        {
            var failures = FamilyAudit.Cells([Family()], [.. Cells().Where(c => c.Scenario != scenario)], Real);
            failures.Should().ContainSingle(because: scenario.ToString()).Which.Should().Match<AuditFailure>(
                f => f.Kind == FailureKind.MissingCell && f.Message.StartsWith(scenario.ToString(), StringComparison.Ordinal));
        }
    }

    [Fact]
    public void APartitionWithNoCell_Fails()
    {
        var info = Info() with { Partitions = ["mana", "tap"] };

        var failures = FamilyAudit.Cells([Family(info)], Cells(partitions: "mana"), Real);

        failures.Select(f => f.Kind).Should().OnlyContain(k => k == FailureKind.MissingCell).And.HaveCount(AllScenarios.Length);
        failures.Should().OnlyContain(f => f.Message.Contains("\"tap\"", StringComparison.Ordinal));
    }

    [Fact]
    public void AnExclusionByRule_StandsInForTheCell()
    {
        var info = Info() with { Exclusions = [new(Scenario.Copy, "CR 702.9b: flying is checked only while blockers are declared; nothing resolves")] };

        FamilyAudit.Cells([Family(info)], [.. Cells().Where(c => c.Scenario != Scenario.Copy)], Real).Should().BeEmpty();
    }

    [Theory]
    [InlineData("nothing resolves", FailureKind.ExclusionWithoutRule)]
    [InlineData("", FailureKind.ExclusionWithoutRule)]
    [InlineData("#3703 a copy of a permanent does not get its abilities", FailureKind.ExclusionCitesItem)]
    [InlineData("CR 707.2: Majik-Gaming/majik#3703 a copy gets no abilities yet", FailureKind.ExclusionCitesItem)]
    [InlineData("CR 707.2: nothing in the engine does this", FailureKind.ExclusionCitesItem)]
    public void AnExclusionThatCitesNoRule_OrCitesAnItem_Fails(string reason, FailureKind kind)
    {
        var info = Info() with { Exclusions = [new(Scenario.Copy, reason)] };

        FamilyAudit.Cells([Family(info)], [.. Cells().Where(c => c.Scenario != Scenario.Copy)], Real)
            .Should().ContainSingle().Which.Kind.Should().Be(kind);
    }

    [Theory]
    [InlineData(Scenario.ThreeSeats)]
    [InlineData(Scenario.Baseline)]
    public void TheScenariosEveryFamilyNeeds_CannotBeExcluded(Scenario scenario)
    {
        var info = Info() with { Exclusions = [new(scenario, "CR 101.4: a rule")] };

        Kinds(FamilyAudit.Cells([Family(info)], [.. Cells().Where(c => c.Scenario != scenario)], Real))
            .Should().Equal(FailureKind.ExclusionNotAllowed);
    }

    [Fact]
    public void ACellAndAnExclusionForOneScenario_Fail() =>
        Kinds(FamilyAudit.Cells(
                [Family(Info() with { Exclusions = [new(Scenario.Copy, "CR 707.2: a rule")] })], Cells(), Real))
            .Should().Equal(FailureKind.ExcludedButProved);

    [Fact]
    public void ACellThatIsNoRealGame_Fails() =>
        Kinds(FamilyAudit.Cells([Family()], Cells(), _ => (false, "the test is skipped"))).Should().Equal(FailureKind.CellIsNoRealGame);

    [Fact]
    public void ACellForAFamilyThatIsNotRegistered_Fails() =>
        Kinds(FamilyAudit.Cells([Family()], [.. Cells(), new ProofCell("fixture.nobody", Scenario.Copy, "", null, "FakeProofTests.Copy")], Real))
            .Should().Equal(FailureKind.CellForUnknownFamily);

    [Fact]
    public void AThreeSeatsCell_ForEachOpponentWording_IsRequired()
    {
        var info = Info() with { Wordings = ["each opponent", "target opponent"] };
        var cells = Cells().Select(c => c.Scenario == Scenario.ThreeSeats ? c with { Wording = "each opponent" } : c).ToList();

        var failures = FamilyAudit.Cells([Family(info)], cells, Real);

        failures.Should().ContainSingle().Which.Should().Match<AuditFailure>(
            f => f.Kind == FailureKind.ThreeSeatsWordingMissing && f.Message.Contains("target opponent", StringComparison.Ordinal));
    }

    [Fact]
    public void AThreeSeatsCell_ForAWordingTheFamilyDoesNotList_Fails()
    {
        var cells = Cells().Select(c => c.Scenario == Scenario.ThreeSeats ? c with { Wording = "each opponent" } : c).ToList();

        Kinds(FamilyAudit.Cells([Family()], cells, Real)).Should().Equal(FailureKind.ThreeSeatsWordingNotDeclared);
    }

    /// <summary>A fixture proof of the gain-life node with the parts a test replaces.</summary>
    private sealed class Variant(
        IEnumerable<GainLifeNode>? pool = null,
        IEnumerable<GainLifeNode>? cases = null,
        Func<GainLifeNode, IEnumerable<GainLifeNode>>? mutations = null,
        Func<GainLifeNode, string>? partition = null) : INodeProof<GainLifeNode>
    {
        private readonly GainLifeFixtureProof _real = new();

        public string FamilyId => "fixture.wrong";
        public IEnumerable<GainLifeNode> PoolReadings => pool ?? _real.PoolReadings;
        public IEnumerable<GainLifeNode> Cases => cases ?? PoolReadings;
        public string PartitionOf(GainLifeNode node) => partition?.Invoke(node) ?? "";
        public void Arrange(GainLifeNode node, Scene scene) => _real.Arrange(node, scene);
        public Task Play(GainLifeNode node, Scene scene) => _real.Play(node, scene);
        public void Check(GainLifeNode node, Scene scene, Snapshot before, Snapshot after) => _real.Check(node, scene, before, after);
        public IEnumerable<GainLifeNode> Mutations(GainLifeNode node) => mutations?.Invoke(node) ?? _real.Mutations(node);
    }

    private static AuditedFamily Played(Variant proof, FamilyInfo? info = null) => Family(info, ProofRunner.For(proof));

    [Fact]
    public async Task AReadingThePoolPrints_WithNoBaselineCase_Fails()
    {
        var failures = await FamilyAudit.Readings([Played(new Variant(cases: [new GainLifeNode(2), new GainLifeNode(3)]))], []);

        failures.Should().ContainSingle().Which.Should().Match<AuditFailure>(
            f => f.Kind == FailureKind.ReadingNotPlayed && f.Message.Contains("GainLifeNode { Amount = 4 }", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AReadingWithNoPartition_Fails() =>
        Kinds(await FamilyAudit.Readings([Played(new Variant(partition: _ => "elsewhere"))], [])).Should().Equal(FailureKind.ReadingWithoutPartition);

    [Fact]
    public async Task AReadingWhoseCheckFails_Fails()
    {
        var failures = await FamilyAudit.Readings(
            [Played(new Variant(pool: [new GainLifeNode(2)], cases: [new GainLifeNode(2)], mutations: _ => []))], []);
        failures.Should().BeEmpty("the real fixture proof passes");

        // The same proof, played for a node whose instruction differs from its own reading: it must not pass.
        var wrong = new BrokenPlay();
        Kinds(await FamilyAudit.Readings([Family(proof: ProofRunner.For(wrong))], [])).Should().Equal(FailureKind.ReadingFailsItsCheck);
    }

    /// <summary>A proof whose played node gains one life too few.</summary>
    private sealed class BrokenPlay : INodeProof<GainLifeNode>
    {
        private readonly GainLifeFixtureProof _real = new();
        public string FamilyId => "fixture.wrong";
        public IEnumerable<GainLifeNode> PoolReadings => [new(3)];
        public void Arrange(GainLifeNode node, Scene scene) { }
        public Task Play(GainLifeNode node, Scene scene) => _real.Play(node with { Amount = node.Amount - 1 }, scene);
        public void Check(GainLifeNode node, Scene scene, Snapshot before, Snapshot after) => _real.Check(node, scene, before, after);
        public IEnumerable<GainLifeNode> Mutations(GainLifeNode node) => [];
    }

    [Fact]
    public async Task ADependentFamily_NeedsAPairProof_WithTheStateSetAndNot()
    {
        var info = Info() with { ReadsStateOf = ["keyword.kicker"] };
        var proof = new Variant(mutations: _ => []);

        var failures = await FamilyAudit.Readings([Played(proof, info)], []);
        failures.Should().HaveCount(2).And.OnlyContain(f => f.Kind == FailureKind.MissingPairProof);

        var set = new ProofCell("fixture.wrong", Scenario.Baseline, FamilyPairs.Set("keyword.kicker"), null, "FakeProofTests.Set");
        var unset = set with { Partition = FamilyPairs.Unset("keyword.kicker") };
        (await FamilyAudit.Readings([Played(proof, info)], [set])).Should().ContainSingle().Which.Message.Should().Contain("unset");
        (await FamilyAudit.Readings([Played(proof, info)], [set, unset])).Should().BeEmpty();
    }

    [Fact]
    public async Task AMutatedReadingThatStillPasses_Fails()
    {
        // The mutation changes nothing the check can see: the same node.
        var failures = await FamilyAudit.Mutations([Played(new Variant(mutations: n => [n]))]);

        failures.Select(f => f.Kind).Should().Contain(FailureKind.MutantSurvives).And.Contain(FailureKind.FieldNotMutated);
    }

    /// <summary>A node with a field the interpreter ignores.</summary>
    private sealed record TwoFields(int Amount, string Note);

    private sealed class IgnoresNote(bool mutateNote) : INodeProof<TwoFields>
    {
        private readonly GainLifeFixtureProof _real = new();
        public string FamilyId => "fixture.wrong";
        public IEnumerable<TwoFields> PoolReadings => [new(3, "a")];
        public void Arrange(TwoFields node, Scene scene) { }
        public Task Play(TwoFields node, Scene scene) => _real.Play(new GainLifeNode(node.Amount), scene);
        public void Check(TwoFields node, Scene scene, Snapshot before, Snapshot after) => _real.Check(new GainLifeNode(node.Amount), scene, before, after);
        public IEnumerable<TwoFields> Mutations(TwoFields node) => mutateNote ? [node with { Note = "b" }, node with { Amount = 4 }] : [node with { Amount = 4 }];
    }

    [Fact]
    public async Task AFieldNoMutationChanges_Fails_AndAMutationOfAFieldTheInterpreterIgnores_Survives()
    {
        var noNote = await FamilyAudit.Mutations([Family(proof: ProofRunner.For(new IgnoresNote(mutateNote: false)))]);
        noNote.Should().ContainSingle().Which.Should().Match<AuditFailure>(
            f => f.Kind == FailureKind.FieldNotMutated && f.Message.EndsWith("TwoFields.Note", StringComparison.Ordinal));

        var note = await FamilyAudit.Mutations([Family(proof: ProofRunner.For(new IgnoresNote(mutateNote: true)))]);
        note.Should().ContainSingle().Which.Kind.Should().Be(FailureKind.MutantSurvives);
    }

    // ── The worked example and the output ───────────────────────────────

    [Fact]
    public void TheWorkedExample_HasAThreeSeatsCell_ForANodeThatNamesNoPlayer()
    {
        var family = FamilyRegistry.Audited.Single(f => f.Id == GainLifeFixtureFamily.FamilyId);
        family.Info.Wordings.Should().BeEmpty("the node names no player");
        FamilyRegistry.Cells.Should().ContainSingle(c => c.Family == family.Id && c.Scenario == Scenario.ThreeSeats && c.Wording == null);
        FamilyRegistry.Cells.Where(c => c.Family == family.Id).Select(c => c.Scenario).Distinct().Should().BeEquivalentTo(AllScenarios);
    }

    [Fact]
    public void TheOutput_ListsEveryFamilysCellsAndExclusions()
    {
        var excluded = Info() with
        {
            Partitions = ["mana"],
            Exclusions = [new(Scenario.Copy, "CR 702.9b: nothing resolves", "mana")],
        };
        var lines = FamilyAudit.Report([Family(excluded), .. FamilyRegistry.Audited], [.. Cells(partitions: "mana"), .. FamilyRegistry.Cells]);

        lines.Should().Contain(l => l.Contains("exclusion Copy \"mana\": CR 702.9b: nothing resolves", StringComparison.Ordinal));
        foreach (var cell in FamilyRegistry.Cells)
            lines.Should().Contain(l => l.Contains($"cell {cell.Scenario} \"{cell.Partition}\"", StringComparison.Ordinal) && l.EndsWith(cell.Test, StringComparison.Ordinal));
        foreach (var family in FamilyRegistry.Audited)
            lines.Should().Contain(l => l.StartsWith(family.Id + ":", StringComparison.Ordinal), $"{family.Id} is listed");
    }
}
