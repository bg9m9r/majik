namespace Majik.Core.CardText;

/// <summary>
/// A scenario that cannot arise for a family, with the rule that makes it impossible, for
/// example <c>new(Scenario.LastKnownInformation, "CR 702.9b: flying is checked only while
/// blockers are declared; nothing resolves")</c> (line-shape proof design 4.6).
/// </summary>
/// <param name="Scenario">The scenario left out. Not <see cref="Scenario.Baseline"/> and not
/// <see cref="Scenario.ThreeSeats"/>: those are required of every family.</param>
/// <param name="Reason">Starts with the rule (<c>CR 702.9b: ...</c>). It never cites an open item,
/// a missing card or "nothing in the engine does this": a cell the engine cannot play is a blocked
/// cell (10.8) and the family is not proved.</param>
/// <param name="Partition">The partition it holds for; null for every partition.</param>
public sealed record ScenarioExclusion(Scenario Scenario, string Reason, string? Partition = null);
