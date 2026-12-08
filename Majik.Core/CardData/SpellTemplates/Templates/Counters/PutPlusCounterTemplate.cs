using System.Text.RegularExpressions;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Layers;

using Majik.Core.Cards;
namespace Majik.Core.CardData.SpellTemplates.Templates.Counters;

/// <summary>
/// "Put [a list of counters] on target creature": +1/+1 counters and keyword
/// counters (CR 122.1b) — "two +1/+1 counters and a reach counter", "a flying
/// counter, a deathtouch counter, and a lifelink counter". Decayed and exalted
/// counters are not read: the engine does not run those keywords.
/// </summary>
public sealed class PutPlusCounterTemplate : ISpellTemplate
{
    private const string Amount = "a|an|\\d+|one|two|three|four|five|six|seven|eight|nine|ten";
    private const string Kind =
        @"\+1/\+1|flying|first\s+strike|double\s+strike|deathtouch|haste|hexproof|indestructible|lifelink|menace|reach|shadow|trample|vigilance";
    private const string Item = "(?:" + Amount + @")\s+(?:" + Kind + @")\s+counters?";
    private const string Separator = @"(?:\s*,\s*and\s+|\s*,\s*|\s+and\s+)";

    private static readonly Regex Pattern = new(
        @"put\s+(?<list>" + Item + "(?:" + Separator + Item + @")*)\s+on\s+target\s+creature",
        RegexOptions.IgnoreCase);

    private static readonly Regex Each = new(
        "(?<n>" + Amount + @")\s+(?<kind>" + Kind + @")\s+counters?", RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "PutPlusCounter";
    public BotIntent Intent => BotIntent.Buff;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["list"] = m.Groups["list"].Value }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx)
    {
        var counters = new List<(CounterType Type, int Amount)>();
        foreach (Match item in Each.Matches(@params["list"]))
        {
            var kind = Regex.Replace(item.Groups["kind"].Value.ToLowerInvariant(), @"\s+", " ");
            var type = kind == "+1/+1"
                ? CounterType.PlusOnePlusOne
                : new CounterType(CounterRules.Keyword(new CounterType(kind))!);
            counters.Add((type, SpellTemplateHelpers.WordToInt(item.Groups["n"].Value)));
        }
        return CountersSpellFactory.PutCountersSpell(counters, ctx.Resolver);
    }
}
