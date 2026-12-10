namespace Majik.Core.CardText;

/// <summary>
/// What a whole-line family (line-shape proof design 4.5) reads a printed line into: the family and the parameters
/// a done record cites it by (<c>family:name(parameters)</c>), and the one word of the line that the parameters
/// leave out, when the line has one (<see cref="Self"/>).
/// </summary>
/// <param name="Family">The family's name in a citation.</param>
/// <param name="Parameters">The parameters of the citation. They contain no comma (a record's proofs are separated by one).</param>
/// <param name="Self">What the line calls the card itself when that is not in the parameters: "land" or "artifact" for
/// "This land deals 1 damage to you." (CR 109.2), "~" when the line names the card. Not part of a citation: a card's
/// own kind and name come from the card.</param>
/// <param name="Rest">The words of the line a citation leaves out because a per-card game plays them (the effect of a printed
/// zone ability, its label and its "activate only" clauses); null for a family whose citation carries every word. The render
/// writes them back.</param>
public sealed record LineReading(string Family, string Parameters, string? Self = null, string? Rest = null);
