using System.Text.RegularExpressions;

namespace Majik.Core.Api.Tests.Catalog;

/// <summary>
/// #5375 (step L3 of the line-shape proof design, 2.4 and 9.1) — the crude typed split of a catalog row into
/// nodes of the definition tree: <c>trigger</c>, <c>cost</c>, <c>condition</c>, <c>effect</c> (one instruction, with
/// slots where the typed pieces stood), <c>filter</c>, <c>quantity</c>, <c>duration</c> and <c>keyword</c>
/// (plus <c>granted keyword</c>, <c>modal</c> and <c>chapter</c> markers). It is regular expressions, not a grammar:
/// the grammar (step L5) replaces it reading by reading. A row it cannot cut is one node of kind <c>line</c>.
/// Each piece is cut from its clause and left as a slot (<c>&lt;F&gt;</c> filter, <c>&lt;DUR&gt;</c>,
/// <c>&lt;QTY&gt;</c>, <c>&lt;COND&gt;</c>, <c>&lt;KW&gt;</c>), so "Destroy target &lt;F&gt;." is one reading however the
/// filter is worded.
/// </summary>
public static class NodeSplitter
{
    public const string Keyword = "keyword", Cost = "cost", Trigger = "trigger", Condition = "condition", Effect = "effect",
        Filter = "filter", Quantity = "quantity", Duration = "duration", GrantedKeyword = "granted keyword",
        Modal = "modal", Chapter = "chapter", Line = "line";

    private static readonly string[] Keywords =
    [
        "flying", "first strike", "double strike", "deathtouch", "haste", "hexproof", "indestructible", "lifelink", "menace",
        "reach", "trample", "vigilance", "shroud", "fear", "intimidate", "defender", "flash", "prowess", "shadow", "flanking",
        "horsemanship", "skulk", "wither", "infect", "banding", "protection from [a-z]+(?: and from [a-z]+)?", @"ward \{M\}",
        "islandwalk", "swampwalk", "forestwalk", "mountainwalk", "plainswalk",
    ];

    private static readonly string Kw = "(?:" + string.Join('|', Keywords) + ")";
    private const string Col = "(?:white|blue|black|red|green|colorless|multicolored|monocolored)";
    private const string TypeWord = "(?:non)?(?:creature|artifact|enchantment|land|planeswalker|permanent|spell|card|instant|sorcery|battle|token|Aura|Equipment|Vehicle|player|opponent)s?";
    private const string Sub = "(?:[A-Z][a-z]+(?:-[A-Z][a-z]+)?)";
    private static readonly string Adj = $$"""(?:{{Col}}|legendary|basic|snow|tapped|untapped|attacking|blocking|enchanted|equipped|nontoken|other|historic|face-down|nonbasic|non-{{Sub}}|{{Sub}})""";
    private static readonly string Head = $$"""(?:{{TypeWord}}(?![A-Za-z]))""";
    private static readonly string Np = $$"""(?:(?:{{Adj}}(?:,? (?:or|and/or|and) |, | )?)*{{Head}}(?: {{Head}})*(?:(?:, (?:or |and/or )?| or | and/or ){{Adj}}*(?: )?{{Head}}(?: {{Head}})*)*)""";
    private static readonly string Suffix = $$"""(?: you control| you don't control| an opponent controls| your opponents control| you own| that player controls| defending player controls| with (?:{{Kw}}|power N or (?:less|greater)|toughness N or (?:less|greater)|mana value N or (?:less|greater)|mana value N|power greater than its base power|a [+-]N/[+-]N counter on it|N or more [a-z+/N-]+ counters on it)| without {{Kw}}| of the chosen (?:type|color)| named [^.,]+)""";

    private const RegexOptions Opts = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private static readonly Regex FilterRx = new($"(?<![A-Za-z]){Np}(?:{Suffix})*", Opts);
    private static readonly Regex DurationRx = new(@" (?:until end of turn|this turn|until your next turn|until end of combat|until the end of your next turn|this combat|for as long as [^.,]+|until [~a-z ]+ leaves the battlefield)", Opts);
    private static readonly Regex QuantityRx = new(@"(?:, where N is [^.]+| for each [^.,]+| equal to [^.,]+| N times| that much| that many)", Opts);
    private static readonly Regex[] ConditionRxs =
    [
        new(@"^If ([^,]+), ", Opts), new(@" as long as ([^.,]+)", Opts), new(@" unless ([^.,]+)", Opts),
        new(@" if ([^.,]+)(?=\.$)", Opts), new(@"^As long as ([^,]+), ", Opts),
    ];
    private static readonly Regex GrantRx = new($@"(\b(?:gains?|has|have|lose|loses) )({Kw}(?:(?:, and |, | and ){Kw})*)", Opts);
    private static readonly Regex TriggerRx = new(@"^((?:When|Whenever|At)\b[^,]*?)(?:, if ([^,]+))?, ", Opts);
    private static readonly Regex AbilityWordRx = new(@"^[A-Z][A-Za-z' -]+ — (?=[A-Z{+−-])", Opts);
    private static readonly Regex ChapterRx = new(@"^[IV, ]+ — ", Opts);
    private static readonly Regex ModalRx = new(@"Choose [^.]*—$", Opts);
    private static readonly Regex KeywordListRx = new(@", and |, | and ", Opts);
    private static readonly Regex SentenceRx = new(@"(?<=\.) ", Opts);
    private static readonly Regex ClauseRx = new(@", then |\. Then ", Opts);

    /// <summary>The nodes of one row (a normalised ability) of the given kind (<see cref="AbilityCatalog.KindOf"/>).
    /// Never empty: a row that cannot be cut is one <see cref="Line"/> node.</summary>
    public static IReadOnlyList<(string Kind, string Reading)> Split(string row, string rowKind)
    {
        var nodes = SplitBody(row, rowKind);
        return nodes.Count > 0 ? nodes : [(Line, row)];
    }

    private static List<(string Kind, string Reading)> SplitBody(string row, string rowKind)
    {
        var output = new List<(string, string)>();
        var body = row;
        if (body.StartsWith('•')) body = body[1..].Trim();
        if (ModalRx.IsMatch(body)) return [(Modal, body)];
        var chapter = ChapterRx.Match(body);
        if (chapter.Success && rowKind == "triggered")
        {
            output.Add((Chapter, "chapter"));
            body = body[chapter.Length..];
        }
        else if (AbilityWordRx.Match(body) is { Success: true } word) body = body[word.Length..];

        if (rowKind == "keyword")
        {
            var keyword = Slots(body, output);
            output.Insert(0, (Keyword, keyword));
            return output;
        }
        if (rowKind is "activated" or "mana")
        {
            var colon = body.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0)
            {
                foreach (var cost in body[..colon].Split(", "))
                    output.Add((Cost, Slots(cost.Trim(), output)));
                body = body[(colon + 2)..];
            }
        }
        else if (rowKind == "triggered" && !chapter.Success && TriggerRx.Match(body) is { Success: true } trigger)
        {
            output.Add((Trigger, Slots(trigger.Groups[1].Value, output)));
            if (trigger.Groups[2].Success) output.Add((Condition, Slots(trigger.Groups[2].Value, output)));
            body = body[trigger.Length..];
            body = body.Length == 0 ? body : char.ToUpperInvariant(body[0]) + body[1..];
        }

        foreach (var sentence in SentenceRx.Split(body))
        {
            var trimmed = sentence.Trim();
            if (trimmed.Length == 0) continue;
            foreach (var part in ClauseRx.Split(trimmed))
            {
                var clause = part.Trim().TrimEnd('.');
                if (clause.Length == 0) continue;
                output.Add((Effect, Slots(char.ToUpperInvariant(clause[0]) + clause[1..], output)));
            }
        }
        return output;
    }

    /// <summary>Replaces the typed pieces of one clause by slots and adds their nodes to <paramref name="output"/>.</summary>
    private static string Slots(string clause, List<(string Kind, string Reading)> output)
    {
        var s = GrantRx.Replace(clause, m =>
        {
            foreach (var granted in KeywordListRx.Split(m.Groups[2].Value)) output.Add((GrantedKeyword, granted));
            return m.Groups[1].Value + "<KW>";
        });
        s = DurationRx.Replace(s, m => { output.Add((Duration, m.Value.TrimStart())); return " <DUR>"; });
        s = QuantityRx.Replace(s, m =>
        {
            var inner = FilterRx.Replace(m.Value, f => { output.Add((Filter, f.Value.ToLowerInvariant())); return "<F>"; });
            output.Add((Quantity, inner.Trim(' ', ',')));
            return " <QTY>";
        });
        foreach (var rx in ConditionRxs)
        {
            s = rx.Replace(s, m =>
            {
                var cond = m.Groups[1].Value;
                var inner = FilterRx.Replace(cond, f => { output.Add((Filter, f.Value.ToLowerInvariant())); return "<F>"; });
                output.Add((Condition, inner));
                return m.Value.Replace(cond, "<COND>", StringComparison.Ordinal);
            });
        }
        return FilterRx.Replace(s, f => { output.Add((Filter, f.Value.ToLowerInvariant())); return "<F>"; });
    }
}
