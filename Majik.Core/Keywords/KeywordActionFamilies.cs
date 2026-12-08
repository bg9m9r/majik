using System.Globalization;
using System.Text.RegularExpressions;

namespace Majik.Core.Keywords;

/// <summary>One keyword action (CR 701) the engine runs through one entry point.</summary>
/// <param name="Name">The family's name in a record's citation and in a
/// <see cref="Majik.Core.Events.KeywordActionEvent"/>.</param>
/// <param name="Rule">The rule that defines the action.</param>
/// <param name="EntryPoint">The one member every card's line reaches; it
/// publishes the family's event.</param>
/// <param name="ScryfallKeyword">The card data's keyword for the class
/// inventory (<c>CardEntity.ScryfallKeywords</c>).</param>
/// <param name="Proved">Whether the family has its mechanism proof (a guard
/// in <c>Majik.Core.Api.Tests</c> holds every proved family to one real-game
/// test for each interaction). A family that is not proved is cited by no
/// record.</param>
/// <param name="MaxAmount">The largest N the mechanism proof covers; a line
/// with a larger N is not read as the family's.</param>
public sealed record KeywordActionFamily(
    string Name, string Rule, string EntryPoint, string ScryfallKeyword, bool Proved, int MaxAmount = 1);

/// <summary>A printed line that is one keyword action: as a spell's or
/// ability's whole instruction, or as the whole effect of the permanent's own
/// "enters" or "dies" trigger.</summary>
/// <param name="Family">The action.</param>
/// <param name="Who">Who performs it, as printed and in lower case: "you",
/// "target player", "target opponent", "each opponent", "each player"; for
/// a fight, the first creature; "it" for the permanent itself exploring.</param>
/// <param name="Amount">The printed N; 1 when the action has none. For a
/// fight, 0.</param>
/// <param name="Other">For a fight, the second creature as printed; else empty.</param>
/// <param name="Trigger">"enters", "dies" or "enters or dies" when the line is
/// "When this [permanent] ..., [action]."; empty when the line is the
/// instruction alone.</param>
public sealed record KeywordActionLine(
    KeywordActionFamily Family, string Who, int Amount, string Other = "", string Trigger = "")
{
    /// <summary>What a done record's line says when the family proves it:
    /// <c>family:mill(target player;2)</c>, <c>family:scry(you;1;this enters)</c>.
    /// No comma (a record lists its proofs separated by commas).</summary>
    public string Citation => Majik.Core.CardData.CardRecords.FamilyProofPrefix + Family.Name + "(" + Who + ";"
        + (Other.Length > 0 ? Other : Amount.ToString(CultureInfo.InvariantCulture))
        + (Trigger.Length > 0 ? ";this " + Trigger : "") + ")";
}

/// <summary>
/// #4888 — the keyword actions (CR 701) as families: one entry point each,
/// one mechanism proof each, and the reader that says when a printed line is
/// one action with its parameters. A done record cites the family for such a
/// line (<see cref="KeywordActionLine.Citation"/>) once a real game has shown
/// that the card's line runs the entry point with the printed parameters
/// (<c>KeywordActionLinesInAGameTests</c> of <c>Majik.Core.Api.Tests</c>); the
/// family's proof then stands for the copies, replacement effects, zone changes
/// and seats of the line.
/// <para>
/// The reader takes whole lines only. A line that joins an action to something
/// else ("{1}, {T}: Scry 2.", "Draw a card. Investigate.", "Scry 2, then draw
/// a card.") is not one family's, and is proved by its own test.
/// </para>
/// </summary>
public static class KeywordActionFamilies
{
    public const string Scry = "scry";
    public const string Surveil = "surveil";
    public const string Mill = "mill";
    public const string Fight = "fight";
    public const string Investigate = "investigate";
    public const string Proliferate = "proliferate";
    public const string Explore = "explore";
    public const string Connive = "connive";
    public const string Amass = "amass";
    public const string Adapt = "adapt";
    public const string Populate = "populate";

    /// <summary>The actions the engine implements. The numbers a proved
    /// family's proof covers run from 1 to <see cref="KeywordActionFamily.MaxAmount"/>:
    /// its amounts test plays 1, the largest, and more than the library holds.</summary>
    public static readonly IReadOnlyList<KeywordActionFamily> All =
    [
        new(Scry, "CR 701.22", "ScryAction.Apply", "Scry", Proved: true, MaxAmount: 20),
        new(Surveil, "CR 701.25", "SurveilAction.Apply", "Surveil", Proved: true, MaxAmount: 20),
        new(Mill, "CR 701.17", "MillAction.Apply", "Mill", Proved: true, MaxAmount: 20),
        new(Fight, "CR 701.14", "Fx.Fight", "Fight", Proved: true),
        new(Investigate, "CR 701.16", "Fx.Investigate", "Investigate", Proved: true),
        new(Proliferate, "CR 701.34", "Proliferate.RunAsync", "Proliferate", Proved: true),
        new(Explore, "CR 701.44", "ExploreAction.ExploreAsync", "Explore", Proved: true),
        new(Connive, "CR 701.50", "ConniveAction.ApplyNAsync", "Connive", Proved: true, MaxAmount: 5),
        // Implemented, with no mechanism proof yet (#4888 is split per action).
        new(Amass, "CR 701.47", "AmassAction.Apply", "Amass", Proved: false),
        new(Adapt, "CR 701.46", "AdaptFactory", "Adapt", Proved: false),
        new(Populate, "CR 701.36", "PopulateTemplate", "Populate", Proved: false),
    ];

    /// <summary>Keyword actions of the card data that the engine does not
    /// implement, each with its rule. A card that prints one stays refused.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotImplemented = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Bolster"] = "CR 701.39",
        ["Discover"] = "CR 701.57",
    };

    /// <summary>Keyword actions a few cards run each in their own code: no
    /// entry point, so no family and no proof. Their lines are proved card
    /// by card.</summary>
    public static readonly IReadOnlyDictionary<string, string> NoSharedAction = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Exert"] = "CR 701.43",
    };

    private static readonly Dictionary<string, KeywordActionFamily> ByName =
        All.ToDictionary(f => f.Name, StringComparer.Ordinal);

    /// <summary>The family of this name.</summary>
    public static KeywordActionFamily Get(string name) => ByName[name];

    private const string Count = @"(?<n>a card|(?:\d+|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty) cards)";

    // The permanent's own trigger around an action.
    private const string This = @"When this (?:creature|artifact|land|enchantment|Vehicle|permanent) (?<trigger>enters or dies|enters|dies), ";

    private static readonly (string Family, Regex Shape)[] Shapes =
    [
        (Scry, Whole(@"Scry (?<n>\d+)\.")),
        (Surveil, Whole(@"Surveil (?<n>\d+)\.")),
        (Mill, Whole(@"Mill " + Count + @"\.")),
        (Mill, Whole(@"(?<who>Target player|Target opponent|Each opponent|Each player) mills " + Count + @"\.")),
        (Fight, Whole(@"(?<who>Target creature you control) fights (?<other>target creature you don't control)\.")),
        (Investigate, Whole(@"Investigate\.")),
        (Proliferate, Whole(@"Proliferate\.")),
        (Scry, Whole(This + @"scry (?<n>\d+)\.")),
        (Surveil, Whole(This + @"surveil (?<n>\d+)\.")),
        (Mill, Whole(This + @"mill " + Count + @"\.")),
        (Investigate, Whole(This + @"investigate\.")),
        (Proliferate, Whole(This + @"proliferate\.")),
        (Explore, Whole(This + @"(?<who>it) explores\.")),
    ];

    private static Regex Whole(string pattern) => new("^" + pattern + "$", RegexOptions.CultureInvariant);

    private static readonly string[] Words =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty",
    ];

    /// <summary>
    /// The action this printed line is, when the line is one action of
    /// a proved family with a number its proof covers; else null. The text is
    /// the line as a done record holds it (reminder text left out).
    /// </summary>
    public static KeywordActionLine? Read(string? line)
    {
        if (string.IsNullOrEmpty(line)) return null;
        foreach (var (name, shape) in Shapes)
        {
            var m = shape.Match(line);
            if (!m.Success) continue;
            var family = ByName[name];
            if (!family.Proved) return null;
            var amount = name == Fight ? 0 : m.Groups["n"].Success ? Number(m.Groups["n"].Value) : 1;
            if (name != Fight && (amount < 1 || amount > family.MaxAmount)) return null;
            return new KeywordActionLine(family,
                m.Groups["who"].Success ? m.Groups["who"].Value.ToLowerInvariant() : "you",
                amount,
                m.Groups["other"].Success ? m.Groups["other"].Value : "",
                m.Groups["trigger"].Success ? m.Groups["trigger"].Value : "");
        }
        return null;
    }

    private static int Number(string printed)
    {
        if (printed == "a card") return 1;
        var word = printed.Split(' ')[0];
        return int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : Array.IndexOf(Words, word);
    }
}
