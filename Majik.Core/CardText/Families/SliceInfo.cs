namespace Majik.Core.CardText.Families;

/// <summary>What the node pilot's families (step L11, <c>Majik-Gaming/majik#5382</c>) say of themselves in common.</summary>
internal static class SliceInfo
{
    public const string Item = "Majik-Gaming/majik#5382";

    /// <summary>Capitalises the first letter: a phrase in the middle of a sentence is lower case, a sentence starts with one.</summary>
    public static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

    /// <summary>"a" or "an" before <paramref name="word"/>, by its first letter.</summary>
    public static string Article(string word) => "aeiouAEIOU".Contains(word[0]) ? "an" : "a";
}
