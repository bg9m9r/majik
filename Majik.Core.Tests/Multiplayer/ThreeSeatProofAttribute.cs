using System.Reflection;
using Majik.Core.CardData;
using Xunit.Sdk;

namespace Majik.Core.Tests.Multiplayer;

/// <summary>A claim that a test proves one wording of one printed line at
/// three seats; <see cref="ThreeSeatTable"/> builds the table from these.</summary>
public interface IThreeSeatProof
{
    string Card { get; }
    int Line { get; }
    OpponentWordings Wording { get; }
    IReadOnlyList<int> Modes { get; }
}

/// <summary>
/// Marks a <c>[Fact]</c> as the three-seat proof of one printed line (#4812).
/// <c>line</c> is the line's number in <c>three-seat-proofs.tsv</c>.
/// <para>
/// A test counts only if it plays a real game of three or more seats through
/// <c>TestGame</c>, with the card built by name, and asserts the printed
/// outcome for the seat a two-player shortcut would miss: "each opponent"
/// reaches both opponents; "target opponent" and "an opponent" can name the
/// third seat and touch only that one; "each player" reaches all three;
/// "defending player" is the attacked one. Reviewers enforce this; the guard
/// replays each modal claim and checks that the modes the game resolves at
/// three seats cover every printed mode using the wording.
/// Name those modes by their one-based printed positions. A wording in the
/// header has its own claim without a mode number.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ThreeSeatProofAttribute(string card, int line, OpponentWordings wording, params int[] modes)
    : Attribute, IThreeSeatProof
{
    public string Card { get; } = card;
    public int Line { get; } = line;
    public OpponentWordings Wording { get; } = wording;
    public IReadOnlyList<int> Modes { get; } = modes;
}

/// <summary>
/// One row of a <c>[Theory]</c> that proves the same template on several
/// cards: it gives the test the card's name, then <paramref name="arguments"/>,
/// and claims the line for that card, so the claim and the case cannot drift
/// apart. See <see cref="ThreeSeatProofAttribute"/> for what counts.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ThreeSeatCaseAttribute(string card, int line, OpponentWordings wording, params object[] arguments)
    : DataAttribute, IThreeSeatProof
{
    public string Card { get; } = card;
    public int Line { get; } = line;
    public OpponentWordings Wording { get; } = wording;

    /// <summary>The position in <c>arguments</c> of the zero-based mode passed to the game.</summary>
    public int ModeArgument { get; set; } = -1;

    public IReadOnlyList<int> Modes
    {
        get
        {
            if (ModeArgument == -1) return [];
            if (ModeArgument < 0 || ModeArgument >= arguments.Length
                || arguments[ModeArgument] is not int mode || mode < 0 || mode == int.MaxValue)
                throw new InvalidOperationException($"{Card} line {Line}: ModeArgument must point to a zero-based mode in the theory's arguments.");
            return [mode + 1];
        }
    }

    public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [[Card, .. arguments]];
}
