using Majik.Core.CardText;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// Marks a real-game test as one cell of a node family's or frame's proof
/// (line-shape proof design 4.6): the family, the scenario, the partition it holds for
/// and, for <see cref="Scenario.ThreeSeats"/>, the opponent wording it covers (7.2).
/// <c>FamilyProofGuardTests</c> holds every proved family to a cell, or an exclusion
/// by rule, for each partition and scenario. It folds in the older
/// <see cref="ProvesKeywordActionAttribute"/> as those sources move (step L10).
/// </summary>
/// <remarks>A dependent family's pair proof (4.9) is a <see cref="Scenario.Baseline"/> cell whose
/// partition is <see cref="FamilyPairs.Set"/> or <see cref="FamilyPairs.Unset"/> of the family it reads.</remarks>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ProvesFamilyAttribute(string family, Scenario scenario) : Attribute
{
    public string Family { get; } = family;
    public Scenario Scenario { get; } = scenario;

    /// <summary>The partition the cell holds for; empty for a family with one.</summary>
    public string Partition { get; init; } = "";

    /// <summary>The opponent wording a three-seat cell covers; null for a node that names no player.</summary>
    public string? Wording { get; init; }
}

/// <summary>The partition names of a pair proof (4.9): the state another family's line sets, set and not set.</summary>
public static class FamilyPairs
{
    public const string Prefix = "pair:";

    public static string Set(string family) => $"{Prefix}{family}:set";

    public static string Unset(string family) => $"{Prefix}{family}:unset";
}
