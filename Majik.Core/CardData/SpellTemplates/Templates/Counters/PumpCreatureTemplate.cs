using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
using Majik.Core.Cards.Types;
namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

public sealed class PumpCreatureTemplate : ISpellTemplate
{
    // "Target [attacking] creature [you control] gets +P/+T [and gains <keywords>] until
    // end of turn". The controller restriction and the gained keywords are
    // read (CreatureGrantPhrase) and applied; until #4730 both were matched
    // and dropped, so Blossoming Defense resolved as a bare +2/+2 on any
    // creature. A gained phrase the reader cannot read is left out of the
    // parameters, and the coverage check reports it as dropped.
    private static readonly Regex Pattern = new(
        @"target\s+(?<attacking>attacking\s+)?creature" + CreatureGrantPhrase.Who + @"\s+gets\s+\+(?<p>\d+)/\+(?<t>\d+)" + CreatureGrantPhrase.Gains + @"\s+until\s+end\s+of\s+turn",
        RegexOptions.IgnoreCase);

    // "Until end of turn, target creature [you control] gets +P/+T and becomes
    // a [creature type] in addition to its other types."
    private static readonly Regex Becomes = new(
        @"until\s+end\s+of\s+turn,\s+target\s+creature" + CreatureGrantPhrase.Who
        + @"\s+gets\s+\+(?<p>\d+)/\+(?<t>\d+)\s+and\s+becomes\s+an?\s+(?<type>[A-Za-z]+)\s+in\s+addition\s+to\s+its\s+other\s+types",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "PumpCreature";
    public BotIntent Intent => BotIntent.Buff | BotIntent.CombatTrick;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        CardSubtype? becomes = null;
        if (!m.Success)
        {
            m = Becomes.Match(oracleText);
            if (!m.Success || !Enum.TryParse<CardSubtype>(m.Groups["type"].Value, ignoreCase: true, out var type)) return null;
            becomes = type;
        }
        var @params = new Dictionary<string, string>
        {
            ["p"] = m.Groups["p"].Value,
            ["t"] = m.Groups["t"].Value,
        };
        if (becomes is { } added) @params["type"] = added.ToString();
        CreatureGrantPhrase.Add(m, @params);
        return @params;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        CountersSpellFactory.PumpSpell(
            int.Parse(@params["p"]),
            int.Parse(@params["t"]),
            ctx.Resolver,
            CreatureGrantPhrase.TargetPhrase(@params),
            CreatureGrantPhrase.GrantedKeywords(@params),
            @params.TryGetValue("type", out var type) ? Enum.Parse<CardSubtype>(type) : null);
}
