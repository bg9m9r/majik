using System.Text.RegularExpressions;
using Majik.Core.CardText;

namespace Majik.Core.Api.Tests.Families;

/// <summary>One test marked <see cref="ProvesFamilyAttribute"/>.</summary>
public sealed record ProofCell(string Family, Scenario Scenario, string Partition, string? Wording, string Test);

/// <summary>A family as the guards see it: its data, and its proof when it has one.</summary>
public sealed record AuditedFamily(string Id, FamilyInfo Info, ProofRunner? Proof);

public enum FailureKind
{
    MissingCell,
    CellIsNoRealGame,
    CellForUnknownFamily,
    CellForUnknownPartition,
    ExclusionWithoutRule,
    ExclusionCitesItem,
    ExclusionNotAllowed,
    ExcludedButProved,
    ThreeSeatsWordingMissing,
    ThreeSeatsWordingNotDeclared,
    NoProof,
    ReadingNotPlayed,
    ReadingWithoutPartition,
    ReadingFailsItsCheck,
    MissingPairProof,
    MutantSurvives,
    FieldNotMutated,
}

public sealed record AuditFailure(string Family, FailureKind Kind, string Message)
{
    public override string ToString() => $"{Family}: {Kind}: {Message}";
}

/// <summary>
/// The logic of the first three guards of line-shape proof design 7.3, on data, so that the guard
/// tests run it over the discovered families and the fixture tests run it over families that are
/// deliberately wrong. Only a family proved by <see cref="ProofForm.Scenarios"/> is audited; a
/// whole-line family on per-card games (7.4) is listed in the report and not failed.
/// </summary>
public static partial class FamilyAudit
{
    private static readonly Scenario[] Required = [Scenario.Baseline, Scenario.ControlChange, Scenario.LastKnownInformation,
        Scenario.ThreeSeats, Scenario.Replacement, Scenario.Copy];

    /// <summary>What an exclusion's reason must start with: a rule of the Comprehensive Rules.</summary>
    [GeneratedRegex(@"^CR \d{3}(\.\d+[a-z]?)?")]
    private static partial Regex RuleStart();

    [GeneratedRegex(@"#\d+|open item|not implemented|nothing in the engine|engine (does|lacks|has no)", RegexOptions.IgnoreCase)]
    private static partial Regex NotARule();

    private static IEnumerable<AuditedFamily> Proved(IEnumerable<AuditedFamily> families) =>
        families.Where(f => f.Info.Form == ProofForm.Scenarios);

    // ── Guard 1: EveryFamily_IsProvedInEveryScenario ─────────────────────

    /// <summary>A scenario cell with no passing real-game test and no exclusion by rule; a partition with no
    /// cell; an exclusion with no rule, or one that cites an item; a cell that is no real game.</summary>
    public static IReadOnlyList<AuditFailure> Cells(
        IReadOnlyList<AuditedFamily> families, IReadOnlyList<ProofCell> cells, Func<string, (bool Real, string Why)> isRealGame)
    {
        var failures = new List<AuditFailure>();
        var known = families.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var cell in cells.Where(c => !known.Contains(c.Family)))
            failures.Add(new(cell.Family, FailureKind.CellForUnknownFamily, $"{cell.Test} proves no registered family"));

        foreach (var family in Proved(families))
        {
            var own = cells.Where(c => c.Family == family.Id).ToList();
            var partitions = family.Info.PartitionsOrDefault;
            if (family.Proof is null) failures.Add(new(family.Id, FailureKind.NoProof, "a family proved in the scenarios has an INodeProof"));

            foreach (var cell in own)
            {
                var (real, why) = isRealGame(cell.Test);
                if (!real) failures.Add(new(family.Id, FailureKind.CellIsNoRealGame, $"{cell.Test}: {why}"));
                var pair = cell.Partition.StartsWith(FamilyPairs.Prefix, StringComparison.Ordinal);
                if (!pair && !partitions.Contains(cell.Partition))
                    failures.Add(new(family.Id, FailureKind.CellForUnknownPartition, $"{cell.Test} holds for partition \"{cell.Partition}\", which the family does not declare"));
            }

            foreach (var exclusion in family.Info.Exclusions)
            {
                if (exclusion.Scenario is Scenario.Baseline or Scenario.ThreeSeats)
                    failures.Add(new(family.Id, FailureKind.ExclusionNotAllowed, $"{exclusion.Scenario} is required of every family"));
                if (NotARule().IsMatch(exclusion.Reason))
                    failures.Add(new(family.Id, FailureKind.ExclusionCitesItem, $"{exclusion.Scenario} is excluded for something that is no rule: \"{exclusion.Reason}\""));
                else if (!RuleStart().IsMatch(exclusion.Reason))
                    failures.Add(new(family.Id, FailureKind.ExclusionWithoutRule, $"{exclusion.Scenario} is excluded without a rule: \"{exclusion.Reason}\""));
                if (exclusion.Partition is { } p && !partitions.Contains(p))
                    failures.Add(new(family.Id, FailureKind.CellForUnknownPartition, $"the exclusion of {exclusion.Scenario} names partition \"{p}\", which the family does not declare"));
            }

            foreach (var partition in partitions)
            foreach (var scenario in Required)
            {
                var proved = own.Any(c => c.Scenario == scenario && c.Partition == partition);
                var excluded = family.Info.Exclusions.Any(e => e.Scenario == scenario && (e.Partition is null || e.Partition == partition));
                if (!proved && !excluded)
                    failures.Add(new(family.Id, FailureKind.MissingCell, $"{scenario} has no cell for partition \"{partition}\" and no exclusion by rule"));
                if (proved && excluded)
                    failures.Add(new(family.Id, FailureKind.ExcludedButProved, $"{scenario} for partition \"{partition}\" has a test and is also excluded"));
            }

            // 7.2 — each opponent wording has a three-seat cell; a node that names no player has one cell for that.
            var seatCells = own.Where(c => c.Scenario == Scenario.ThreeSeats).ToList();
            foreach (var wording in family.Info.Wordings.Where(w => !seatCells.Any(c => c.Wording == w)))
                failures.Add(new(family.Id, FailureKind.ThreeSeatsWordingMissing, $"no three-seat cell proves the wording \"{wording}\""));
            foreach (var cell in seatCells.Where(c => c.Wording is not null && !family.Info.Wordings.Contains(c.Wording)))
                failures.Add(new(family.Id, FailureKind.ThreeSeatsWordingNotDeclared, $"{cell.Test} proves the wording \"{cell.Wording}\", which FamilyInfo does not list"));
        }

        return failures;
    }

    /// <summary>The part of guard 2 that plays nothing (the catalog asks it, L8): every distinct reading the pool prints is among the
    /// <c>Baseline</c> cases and belongs to a declared partition. A family proved in the scenarios has every one of its readings.</summary>
    public static IReadOnlyList<AuditFailure> Planned(AuditedFamily family)
    {
        var failures = new List<AuditFailure>();
        if (family.Info.Form != ProofForm.Scenarios || family.Proof is not { } proof) return failures;
        var cases = proof.Cases.ToHashSet();
        foreach (var reading in proof.PoolReadings)
        {
            if (!cases.Contains(reading))
                failures.Add(new(family.Id, FailureKind.ReadingNotPlayed, $"the pool prints {reading}, which no Baseline case plays"));
            if (!family.Info.PartitionsOrDefault.Contains(proof.PartitionOf(reading)))
                failures.Add(new(family.Id, FailureKind.ReadingWithoutPartition, $"{reading} belongs to no declared partition"));
        }
        return failures;
    }

    // ── Guard 2: EveryReading_IsPlayed ────────────────────────────────────

    /// <summary>A distinct reading in the pool with no <c>Baseline</c> case, or one that does not pass;
    /// a reading with no partition; a dependent family with no pair proof (set and not set).</summary>
    public static async Task<IReadOnlyList<AuditFailure>> Readings(IReadOnlyList<AuditedFamily> families, IReadOnlyList<ProofCell> cells)
    {
        var failures = new List<AuditFailure>();
        foreach (var family in Proved(families).Where(f => f.Proof is not null))
        {
            var proof = family.Proof!;
            failures.AddRange(Planned(family));

            foreach (var reading in proof.Cases)
            {
                try
                {
                    await proof.Baseline(reading);
                }
                catch (Exception e)
                {
                    failures.Add(new(family.Id, FailureKind.ReadingFailsItsCheck, $"{reading}: {e.Message.ReplaceLineEndings(" ")}"));
                }
            }

            foreach (var other in family.Info.ReadsStateOf)
            foreach (var partition in new[] { FamilyPairs.Set(other), FamilyPairs.Unset(other) })
            {
                if (!cells.Any(c => c.Family == family.Id && c.Scenario == Scenario.Baseline && c.Partition == partition))
                    failures.Add(new(family.Id, FailureKind.MissingPairProof, $"reads the state {other} sets and has no pair cell \"{partition}\""));
            }
        }

        return failures;
    }

    // ── Guard 3: EveryProof_FailsWhenItsReadingIsMutated ─────────────────

    /// <summary>A mutated node that still passes the baseline; a field of the record that no mutation changes (4.10).</summary>
    public static async Task<IReadOnlyList<AuditFailure>> Mutations(IReadOnlyList<AuditedFamily> families)
    {
        var failures = new List<AuditFailure>();
        foreach (var family in Proved(families).Where(f => f.Proof is not null))
        {
            var proof = family.Proof!;
            var changed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reading in proof.Cases)
            foreach (var mutant in proof.Mutations(reading))
            {
                foreach (var field in proof.Fields.Where(f => !Equals(f.GetValue(reading), f.GetValue(mutant))))
                    changed.Add(field.Name);
                if (!await proof.Kills(reading, mutant))
                    failures.Add(new(family.Id, FailureKind.MutantSurvives, $"{mutant} passes the check of {reading}"));
            }

            foreach (var field in proof.Fields.Where(f => !changed.Contains(f.Name)))
                failures.Add(new(family.Id, FailureKind.FieldNotMutated, $"no mutation changes {proof.NodeType.Name}.{field.Name}"));
        }

        return failures;
    }

    // ── The output ───────────────────────────────────────────────────────

    /// <summary>Every family's cells and exclusions, one line each: what the reviewer checks against the rules text.</summary>
    public static IReadOnlyList<string> Report(IReadOnlyList<AuditedFamily> families, IReadOnlyList<ProofCell> cells)
    {
        var lines = new List<string>();
        foreach (var family in families.OrderBy(f => f.Id, StringComparer.Ordinal))
        {
            if (family.Info.Form == ProofForm.PerCardGames)
            {
                lines.Add($"{family.Id}: whole-line family on per-card games (not yet in the six scenarios)");
            }
            else
            {
                lines.Add($"{family.Id}: {string.Join(", ", family.Info.Rules)}; partitions [{string.Join(", ", family.Info.PartitionsOrDefault.Select(p => $"\"{p}\""))}]");
            }
            foreach (var cell in cells.Where(c => c.Family == family.Id).OrderBy(c => c.Scenario).ThenBy(c => c.Partition, StringComparer.Ordinal))
                lines.Add($"  cell {cell.Scenario} \"{cell.Partition}\"{(cell.Wording is null ? "" : $" wording \"{cell.Wording}\"")}: {cell.Test}");
            foreach (var exclusion in family.Info.Exclusions)
                lines.Add($"  exclusion {exclusion.Scenario}{(exclusion.Partition is null ? "" : $" \"{exclusion.Partition}\"")}: {exclusion.Reason}");
        }

        return lines;
    }
}
