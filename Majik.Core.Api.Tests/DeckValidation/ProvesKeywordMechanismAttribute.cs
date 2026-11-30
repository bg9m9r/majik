namespace Majik.Core.Api.Tests.DeckValidation;

/// <summary>
/// #3963 — marks a real-game test that proves a keyword mechanism of
/// <see cref="Majik.Core.Abilities.KeywordEnforcement.Mechanisms"/>: the
/// test plays <paramref name="card"/>'s <paramref name="keyword"/> in a game
/// and checks the keyword's effect. <c>UnprovenKeywordsGuardTests</c>
/// requires one such test for every keyword in every row of
/// <see cref="Majik.Core.Abilities.KeywordEnforcement.Rows"/>, and that the
/// classifier gives that card's keyword this mechanism.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ProvesKeywordMechanismAttribute(string mechanism, string card, string keyword) : Attribute
{
    public string Mechanism { get; } = mechanism;
    public string Card { get; } = card;
    public string Keyword { get; } = keyword;
}
