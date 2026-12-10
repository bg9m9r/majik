namespace Majik.Core.CardText;

/// <summary>How a family is proved today.</summary>
public enum ProofForm
{
    /// <summary>In the six scenarios (4.6): the family is proved once and a card that cites it needs
    /// only the per-card check.</summary>
    Scenarios,

    /// <summary>A whole-line family of before the framework (4.5, 7.4): proved only by the per-card
    /// game of each card it claims. It is not "family proved" until step L16 gives it the six
    /// scenarios.</summary>
    PerCardGames,
}

/// <summary>
/// What a family says about itself, as data (line-shape proof design 4.2): the rules it rests on,
/// its board item, the engine mechanisms it depends on, the state of other lines it reads, the
/// sections it accepts, the partitions of its scenario cells, the exclusions with their rule and
/// the opponent wordings its three-seat cells cover (7.2).
/// </summary>
public sealed record FamilyInfo
{
    /// <summary>The Comprehensive Rules it rests on ("CR 121.1").</summary>
    public required IReadOnlyList<string> Rules { get; init; }

    /// <summary>The board item that owns it ("Majik-Gaming/majik#1234").</summary>
    public string? Item { get; init; }

    /// <summary>The engine mechanism items it depends on.</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = [];

    /// <summary>The ids of the families that set state this family reads (kicked, cycled, turned face
    /// up). Each is proved as a pair: with the state set and without (4.9).</summary>
    public IReadOnlyList<string> ReadsStateOf { get; init; } = [];

    /// <summary>The links it sets (a pair's other half reads them).</summary>
    public IReadOnlyList<string> SetsLinks { get; init; } = [];

    /// <summary>The sections it accepts (modal header, level band, chapter); each is a partition.</summary>
    public IReadOnlyList<string> Sections { get; init; } = [];

    /// <summary>The partitions of the scenario cells (4.7). Empty means one partition, <c>""</c>.</summary>
    public IReadOnlyList<string> Partitions { get; init; } = [];

    /// <summary>The scenarios that cannot arise, each with its rule.</summary>
    public IReadOnlyList<ScenarioExclusion> Exclusions { get; init; } = [];

    /// <summary>The opponent wordings its three-seat cells cover ("each opponent", "target opponent",
    /// "each player", "an opponent", "defending player"). Empty for a node that names no player.</summary>
    public IReadOnlyList<string> Wordings { get; init; } = [];

    /// <summary>The cards whose old-route ability and definition-built card disagree in the generated per-card games (spec 4.9, 10.4):
    /// the proof of the line is not claimed for them until the two routes agree.</summary>
    public IReadOnlyList<string> OldRouteDisagreements { get; init; } = [];

    /// <summary>How the family is proved today.</summary>
    public ProofForm Form { get; init; } = ProofForm.Scenarios;

    /// <summary>The partitions, with the single unnamed one when none is declared.</summary>
    public IReadOnlyList<string> PartitionsOrDefault => Partitions.Count == 0 ? [""] : Partitions;
}
