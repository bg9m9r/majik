using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Game;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

public sealed class GrantKeywordTilEotTemplate : ISpellTemplate
{
    // "Target creature [you control] gains <keyword> until end of turn". The
    // controller restriction is part of the target (#4730: it was matched and
    // dropped, so Without Weakness could target an opponent's creature).
    private static readonly Regex Pattern = new(
        @"target\s+creature" + CreatureGrantPhrase.Who + @"\s+gains?\s+(?<kw>flying|trample|first\s+strike|double\s+strike|deathtouch|lifelink|vigilance|haste|reach|menace|indestructible|hexproof|shroud|shadow)\s+until\s+end\s+of\s+turn",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "GrantKeywordTilEot";
    public BotIntent Intent => BotIntent.CombatTrick | BotIntent.Buff;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        if (!m.Success) return null;
        // One keyword, kept in the spelling the text has (Rehydrate
        // normalises it), with the controller restriction when there is one.
        var @params = new Dictionary<string, string> { ["kw"] = m.Groups["kw"].Value };
        CreatureGrantPhrase.AddTarget(m, @params);
        return @params;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        CountersSpellFactory.GrantKeywordSpell(
            CountersSpellFactory.NormaliseKeyword(Regex.Replace(@params["kw"], @"\s+", " ")), ctx.Resolver,
            CreatureGrantPhrase.TargetPhrase(@params));
}
