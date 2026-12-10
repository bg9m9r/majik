namespace Majik.Core.CardText;

/// <summary>The kind of typed node a family reads (line-shape proof design 4.2). It decides what
/// a proof's <c>Arrange</c> and <c>Check</c> must show.</summary>
public enum NodeKind
{
    Filter,
    Cost,
    Trigger,
    Condition,
    Effect,
    Quantity,
    Duration,
    Keyword,

    /// <summary>A whole-line family (4.5): the phrase is the line and the node is the whole ability.</summary>
    Ability,
}
