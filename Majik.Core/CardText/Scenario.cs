namespace Majik.Core.CardText;

/// <summary>
/// The six scenarios a node family or a frame is proved in (line-shape proof
/// design 4.6). A family is proved when every cell of every partition passes
/// or is excluded by a rule (<see cref="ScenarioExclusion"/>).
/// </summary>
public enum Scenario
{
    /// <summary>The node does what it says in a two-player game and refuses what it does not allow;
    /// played for every distinct reading (4.7). The family's own rules.</summary>
    Baseline,

    /// <summary>The permanent, the spell or the object acted on is controlled or cast by a player who
    /// does not own it: "you" is the controller, "its owner" the owner (CR 108.3, 109.5, 110.2).</summary>
    ControlChange,

    /// <summary>The source or the object left its zone or changed before the node resolved or applied
    /// (CR 113.7a, 400.7, 603.10, 608.2b, 608.2h).</summary>
    LastKnownInformation,

    /// <summary>The same node at three seats (CR 101.4, 102.2, 102.3, 800.4): a node that names players
    /// reaches exactly those, for each wording it uses; a node that names none works for a controller
    /// who is neither first nor active and changes nothing of the other two seats.</summary>
    ThreeSeats,

    /// <summary>A replacement or prevention effect changes an event the node causes or watches
    /// (CR 614, 615, 616).</summary>
    Replacement,

    /// <summary>A copy of the spell or of the permanent does what the node says, with the copy's
    /// controller as "you" (CR 707).</summary>
    Copy,
}
