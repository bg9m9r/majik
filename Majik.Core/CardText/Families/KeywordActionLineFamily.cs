using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Keywords;

namespace Majik.Core.CardText;

/// <summary>
/// A printed line that is wholly one keyword action (CR 701) of a proved family: as a spell's or ability's whole
/// instruction ("Scry 2.", "Target player mills three cards."), as the whole effect of the permanent's own "enters"
/// or "dies" trigger, as the whole effect of an activated ability with a mana cost (adapt, populate), or as the
/// optional cost to attack (exert). The reading is a <see cref="KeywordActionLine"/>; the parameters are its citation
/// (<c>family:mill(target player;2)</c>, <c>family:scry(you;1;this enters)</c>, <c>family:amass(you;2 Orcs;this enters)</c>,
/// <c>family:adapt(it;2;cost {1}{G})</c>, <c>family:exert(you;1;as it attacks)</c>). The trigger's permanent kind is the
/// line's own word (<see cref="LineReading.Self"/>). A line that joins an action to something else is not read.
/// <para>A count is printed as "a card" or as a word, as Oracle prints it; one printed with digits is not read, because
/// its render would not be the printed line.</para>
/// </summary>
public abstract class KeywordActionLineFamily : WholeLineFamily
{
    private static readonly string[] Words =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
        "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty",
    ];

    private const string Count = @"(?<n>a card|(?:two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty) cards)";

    // The permanent's own trigger around an action.
    private const string This = @"When this (?<kind>creature|artifact|land|enchantment|Vehicle|permanent) (?<trigger>enters or dies|enters|dies), ";

    // "Orcs 2": the printed creature type, then N (CR 701.47a).
    private const string Army = @"(?<subtype>[A-Z][a-z]+s) (?<n>\d+)";

    // An activated ability's cost of mana alone, or of mana and {T}.
    private const string ManaCost = @"(?<cost>(?:\{[0-9WUBRGCXSP/]+\})+(?:, \{T\})?)";

    private static Regex Whole(string pattern) => new("^" + pattern + "$", RegexOptions.CultureInvariant);

    private static readonly (string Action, Regex Shape)[] Shapes =
    [
        (KeywordActionFamilies.Scry, Whole(@"Scry (?<n>\d+)\.")),
        (KeywordActionFamilies.Surveil, Whole(@"Surveil (?<n>\d+)\.")),
        (KeywordActionFamilies.Mill, Whole(@"Mill " + Count + @"\.")),
        (KeywordActionFamilies.Mill, Whole(@"(?<who>Target player|Target opponent|Each opponent|Each player) mills " + Count + @"\.")),
        (KeywordActionFamilies.Fight, Whole(@"(?<who>Target creature you control) fights (?<other>target creature you don't control)\.")),
        (KeywordActionFamilies.Investigate, Whole(@"Investigate\.")),
        (KeywordActionFamilies.Proliferate, Whole(@"Proliferate\.")),
        (KeywordActionFamilies.Scry, Whole(This + @"scry (?<n>\d+)\.")),
        (KeywordActionFamilies.Surveil, Whole(This + @"surveil (?<n>\d+)\.")),
        (KeywordActionFamilies.Mill, Whole(This + @"mill " + Count + @"\.")),
        (KeywordActionFamilies.Investigate, Whole(This + @"investigate\.")),
        (KeywordActionFamilies.Proliferate, Whole(This + @"proliferate\.")),
        (KeywordActionFamilies.Explore, Whole(This + @"(?<who>it) explores\.")),
        (KeywordActionFamilies.Amass, Whole(@"Amass " + Army + @"\.")),
        (KeywordActionFamilies.Amass, Whole(This + @"amass " + Army + @"\.")),
        (KeywordActionFamilies.Adapt, Whole(ManaCost + @": Adapt (?<n>\d+)\.")),
        (KeywordActionFamilies.Populate, Whole(@"Populate\.")),
        (KeywordActionFamilies.Populate, Whole(This + @"populate\.")),
        (KeywordActionFamilies.Populate, Whole(ManaCost + @": Populate\.")),
        (KeywordActionFamilies.Exert, Whole(@"You may exert this creature (?<as>as it attacks)\.")),
    ];

    private static readonly string[] Kinds = ["creature", "artifact", "land", "enchantment", "Vehicle", "permanent"];

    private readonly KeywordActionFamily _action;

    /// <param name="action">The action's name, as <see cref="KeywordActionFamilies"/> and a citation have it.</param>
    protected KeywordActionLineFamily(string action) : base(action, KeywordActionFamilies.Get(action).Rule)
    {
        _action = KeywordActionFamilies.Get(action);
        Info = Info with { Exclusions = ExclusionsOf(action) };
    }

    /// <summary>The scenarios that cannot arise for an action, each with the rule that makes it impossible.</summary>
    private static IReadOnlyList<ScenarioExclusion> ExclusionsOf(string action) => action switch
    {
        KeywordActionFamilies.Scry =>
            [new(Scenario.Replacement, "CR 701.22a: scrying only looks at the top cards and puts them on the top or bottom of the library; no zone change, draw, damage or counter happens for a replacement effect (CR 614.1) to replace")],
        KeywordActionFamilies.Exert =>
            [new(Scenario.Replacement, "CR 701.43a: exerting is a choice that the creature will not untap during its controller's next untap step; no event happens for a replacement effect (CR 614.1) to replace")],
        _ => [],
    };

    /// <summary>The action the family reads.</summary>
    public KeywordActionFamily Action => _action;

    /// <summary>The action this printed line is, when the line is one action of this family with a number its mechanism
    /// proof covers; else null. The text is the line as a done record holds it (reminder text left out).</summary>
    public KeywordActionLine? ReadAction(string? line)
    {
        if (string.IsNullOrEmpty(line)) return null;
        foreach (var (name, shape) in Shapes)
        {
            if (name != Name) continue;
            var m = shape.Match(line);
            if (!m.Success) continue;
            var amount = name == KeywordActionFamilies.Fight ? 0 : m.Groups["n"].Success ? Number(m.Groups["n"].Value) : 1;
            if (name != KeywordActionFamilies.Fight && (amount < 1 || amount > _action.MaxAmount)) return null;
            return new KeywordActionLine(_action,
                name == KeywordActionFamilies.Adapt ? "it" : m.Groups["who"].Success ? m.Groups["who"].Value.ToLowerInvariant() : "you",
                amount,
                m.Groups["other"].Success ? m.Groups["other"].Value : "",
                m.Groups["trigger"].Success ? m.Groups["trigger"].Value : "",
                m.Groups["subtype"].Success ? m.Groups["subtype"].Value : "",
                m.Groups["cost"].Success ? m.Groups["cost"].Value : "",
                m.Groups["as"].Success ? m.Groups["as"].Value[3..] : "");
        }
        return null;
    }

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (ReadAction(text) is not { } action) return null;
        var kind = Shapes.Where(s => s.Action == Name).Select(s => s.Shape.Match(text)).FirstOrDefault(m => m.Success)?.Groups["kind"];
        return new LineReading(Name, Parameters(action), kind is { Success: true } ? kind.Value : null);
    }

    /// <summary>The parameters of a citation: the citation of the line, inside the parentheses.</summary>
    private string Parameters(KeywordActionLine action) => action.Citation[$"{CardRecords.FamilyProofPrefix}{Name}(".Length..^1];

    protected override string? PrintLine(LineReading reading)
    {
        if (From(reading.Parameters) is not { } action || Print(action, reading.Self) is not { } line) return null;
        // Only a line the reader takes: the render and the reader agree on what the family is.
        return ReadAction(line) is { } read && Parameters(read) == reading.Parameters ? line : null;
    }

    protected override string? SelfOf(CardEntity? card)
    {
        if (card is null) return null;
        return LineText.IsA(card, "Land") ? "land"
            : LineText.IsA(card, "Creature") ? "creature"
            : card.TypeLine.Contains("Vehicle", StringComparison.Ordinal) ? "Vehicle"
            : LineText.IsA(card, "Artifact") ? "artifact"
            : LineText.IsA(card, "Enchantment") ? "enchantment" : "permanent";
    }

    /// <summary>The line the parameters of a citation stand for, or null when they are not one of this action's.</summary>
    private KeywordActionLine? From(string parameters)
    {
        var parts = parameters.Split(';');
        if (parts.Length < 2) return null;
        string trigger = "", cost = "", subtype = "", other = "", asText = "";
        var amount = 0;
        if (Name == KeywordActionFamilies.Fight) other = parts[1];
        else
        {
            var number = parts[1].Split(' ', 2);
            if (!int.TryParse(number[0], NumberStyles.None, CultureInfo.InvariantCulture, out amount)) return null;
            if (number.Length == 2) subtype = number[1];
        }
        foreach (var part in parts.Skip(2))
        {
            if (part.StartsWith("this ", StringComparison.Ordinal)) trigger = part["this ".Length..];
            else if (part.StartsWith("cost ", StringComparison.Ordinal)) cost = part["cost ".Length..].Replace(" + ", ", ", StringComparison.Ordinal);
            else if (part.StartsWith("as ", StringComparison.Ordinal)) asText = part["as ".Length..];
            else return null;
        }
        return new KeywordActionLine(_action, parts[0], amount, other, trigger, subtype, cost, asText);
    }

    private string? Print(KeywordActionLine a, string? kind)
    {
        var amount = a.Amount.ToString(CultureInfo.InvariantCulture);
        string? When(string instruction) => a.Trigger.Length == 0 ? null
            : kind is not null && Kinds.Contains(kind) ? $"When this {kind} {a.Trigger}, {instruction}" : null;
        var spoken = a.Amount == 1 ? "a card" : a.Amount is >= 0 and < 21 ? $"{Words[a.Amount]} cards" : null;
        switch (Name)
        {
            case KeywordActionFamilies.Scry or KeywordActionFamilies.Surveil:
            {
                var verb = Name == KeywordActionFamilies.Scry ? "Scry" : "Surveil";
                return a.Trigger.Length == 0 ? $"{verb} {amount}." : When($"{verb.ToLowerInvariant()} {amount}.");
            }
            case KeywordActionFamilies.Mill when spoken is not null:
                if (a.Trigger.Length > 0) return When($"mill {spoken}.");
                return a.Who == "you" ? $"Mill {spoken}." : $"{char.ToUpperInvariant(a.Who[0])}{a.Who[1..]} mills {spoken}.";
            case KeywordActionFamilies.Fight:
                return $"{char.ToUpperInvariant(a.Who[0])}{a.Who[1..]} fights {a.Other}.";
            case KeywordActionFamilies.Investigate:
                return a.Trigger.Length == 0 ? "Investigate." : When("investigate.");
            case KeywordActionFamilies.Proliferate:
                return a.Trigger.Length == 0 ? "Proliferate." : When("proliferate.");
            case KeywordActionFamilies.Explore:
                return When("it explores.");
            case KeywordActionFamilies.Amass:
                return a.Trigger.Length == 0 ? $"Amass {a.Subtype} {amount}." : When($"amass {a.Subtype} {amount}.");
            case KeywordActionFamilies.Adapt:
                return $"{a.Cost}: Adapt {amount}.";
            case KeywordActionFamilies.Populate:
                return a.Cost.Length > 0 ? $"{a.Cost}: Populate." : a.Trigger.Length == 0 ? "Populate." : When("populate.");
            case KeywordActionFamilies.Exert:
                return a.As.Length > 0 ? $"You may exert this creature as {a.As}." : null;
            default:
                return null;
        }
    }

    private static int Number(string printed)
    {
        if (printed == "a card") return 1;
        var word = printed.Split(' ')[0];
        return int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : Array.IndexOf(Words, word);
    }
}

public sealed class ScryFamily() : KeywordActionLineFamily(KeywordActionFamilies.Scry);

public sealed class SurveilFamily() : KeywordActionLineFamily(KeywordActionFamilies.Surveil);

public sealed class MillFamily() : KeywordActionLineFamily(KeywordActionFamilies.Mill);

public sealed class FightFamily() : KeywordActionLineFamily(KeywordActionFamilies.Fight);

public sealed class InvestigateFamily() : KeywordActionLineFamily(KeywordActionFamilies.Investigate);

public sealed class ProliferateFamily() : KeywordActionLineFamily(KeywordActionFamilies.Proliferate);

public sealed class ExploreFamily() : KeywordActionLineFamily(KeywordActionFamilies.Explore);

public sealed class AmassFamily() : KeywordActionLineFamily(KeywordActionFamilies.Amass);

public sealed class AdaptFamily() : KeywordActionLineFamily(KeywordActionFamilies.Adapt);

public sealed class PopulateFamily() : KeywordActionLineFamily(KeywordActionFamilies.Populate);

public sealed class ExertFamily() : KeywordActionLineFamily(KeywordActionFamilies.Exert);

/// <summary>
/// "Connive" (CR 701.50): the action is proved (the mechanism proofs of <see cref="KeywordActionFamilies.Connive"/>), and
/// no printed line of the pool has a reader yet: a card that connives is proved card by card.
/// </summary>
public sealed class ConniveFamily() : KeywordActionLineFamily(KeywordActionFamilies.Connive)
{
    public override bool ReadsNoLineYet => true;
}
