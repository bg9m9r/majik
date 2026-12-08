namespace Majik.Core.Api.Tests.Families;

/// <summary>What a keyword action's mechanism proof covers (#4888).</summary>
public enum KeywordActionProof
{
    /// <summary>The action does what its rule says in a real game, with the
    /// numbers the family claims (also more than there is).</summary>
    Action,

    /// <summary>A replacement effect applies to what the action does (CR 614).</summary>
    Replacement,

    /// <summary>A copy of the spell, or a copy of the permanent with the
    /// ability, does the action too (CR 707).</summary>
    Copy,

    /// <summary>An object left its zone before the action (CR 400.7, 608.2b, 608.2h).</summary>
    ZoneChange,

    /// <summary>With three seats the action reaches the players its text names.</summary>
    ThreeSeats,
}

/// <summary>
/// Marks a real-game test as a mechanism proof of a keyword action family
/// (<see cref="Majik.Core.Keywords.KeywordActionFamilies"/>), the way
/// <c>ProvesKeywordMechanismAttribute</c> marks a keyword's.
/// <c>KeywordActionFamilyGuardTests</c> holds every proved family to one test
/// of each kind, or a written reason why the kind does not apply.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ProvesKeywordActionAttribute(string family, KeywordActionProof proof) : Attribute
{
    public string Family { get; } = family;
    public KeywordActionProof Proof { get; } = proof;
}
