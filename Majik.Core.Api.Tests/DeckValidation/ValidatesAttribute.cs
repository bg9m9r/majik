namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// Marks a real-game test as proving one printed line of a card (#3825,
/// #3827). <c>line</c> is the line's number as <see cref="DeckValidation.Lines"/>
/// gives it (<see cref="Majik.Core.CardText.PrintedLines"/>): the paragraphs of
/// the Oracle text, reminder text ignored, from 1, except that a modal
/// paragraph, the header and its bullets, is one line (CR 700.2); line 0 is the
/// card's characteristics (mana cost, types, power and toughness, and a basic
/// land's intrinsic mana ability, CR 305.6). A test may prove several lines and
/// a line may have several tests. The tests that claim a modal line together
/// play every mode of it. Name the modes by their one-based printed positions.
/// <see cref="IsRestrictionCheck"/> marks a test that checks an unplayable mode.
/// Such a test supports the proof once other tests play all the modes.
/// <see cref="DeckValidationTableTests"/> builds the table from these claims.
/// <para>
/// A test counts only if it plays a real game through the game facade (cards
/// built by the dispatcher, each seat answered as a client answers) and
/// asserts the printed outcome on the game state: life, zones, counters,
/// characteristics, what may legally be done. Asserting only that a prompt
/// appeared does not prove a line. Where the line has a condition,
/// restriction or cost, the negative case is tested too. Reviewers enforce
/// the asserted gameplay. The guard replays modal tests and checks their claims
/// against the modes the game resolves.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ValidatesAttribute(string card, int line, params int[] modes) : Attribute
{
    public string Card { get; } = card;
    public int Line { get; } = line;
    public IReadOnlyList<int> Modes { get; } = modes;
    public bool IsRestrictionCheck { get; set; }
}
