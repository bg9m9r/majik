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
/// only checks that every line names a test.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ThreeSeatProofAttribute(string card, int line, OpponentWordings wording)
    : Attribute, IThreeSeatProof
{
    public string Card { get; } = card;
    public int Line { get; } = line;
    public OpponentWordings Wording { get; } = wording;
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

    public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [[Card, .. arguments]];
}
