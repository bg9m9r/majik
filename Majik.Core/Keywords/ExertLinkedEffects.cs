using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// "It gets +P/+T [and gains K] until end of turn" as the effect of the
/// permanent's own ability: "it" is the ability's source as it resolves (CR
/// 608.2h). Nothing happens when it has left the battlefield (CR 400.7).
/// </summary>
public sealed class SourceGetsUntilEndOfTurnEffect(int power, int toughness, IReadOnlyList<string> keywords) : IEffect
{
    public int Power { get; } = power;
    public int Toughness { get; } = toughness;
    public IReadOnlyList<string> Keywords { get; } = keywords;

    public string Description =>
        $"it gets +{Power}/+{Toughness}{(Keywords.Count > 0 ? " and gains " + string.Join(" and ", Keywords) : "")} until end of turn";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if (ctx.Source is not { Zone: ZoneType.Battlefield } source) return ValueTask.CompletedTask;
        var effects = ((Players.Player?)ctx.Controller)?.Game?.Services.Effects ?? source.ActiveEffects;
        if (effects is null) return ValueTask.CompletedTask;
        if (Power != 0 || Toughness != 0) effects.Register(new PumpUntilEndOfTurnEffect(source, Power, Toughness));
        foreach (var keyword in Keywords) effects.Register(new GrantKeywordUntilEndOfTurnEffect(source, keyword));
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The linked "When you do" effects the text route reads after "You may exert
/// this creature as it attacks." (CR 701.43d). The whole sentence must be the
/// effect; anything else is read by nobody here, and the card's line is then
/// not built from its text.
/// </summary>
public static partial class ExertLinkedEffects
{
    [GeneratedRegex(@"^it gets \+(?<p>\d+)/\+(?<t>\d+)(?: and gains (?<keyword>[a-z]+(?: strike)?))? until end of turn$", RegexOptions.CultureInvariant)]
    private static partial Regex ItGets();

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["flying"] = "Flying", ["lifelink"] = "Lifelink", ["deathtouch"] = "Deathtouch", ["menace"] = "Menace",
        ["first strike"] = "First strike", ["double strike"] = "Double strike", ["trample"] = "Trample",
        ["vigilance"] = "Vigilance", ["haste"] = "Haste", ["reach"] = "Reach", ["hexproof"] = "Hexproof",
        ["indestructible"] = "Indestructible",
    };

    /// <summary>The effects of "When you do, <paramref name="effectText"/>.", or null.</summary>
    public static IReadOnlyList<IEffect>? Read(string effectText)
    {
        var m = ItGets().Match(effectText.Trim());
        if (!m.Success) return null;
        var keywords = new List<string>();
        if (m.Groups["keyword"].Success)
        {
            if (!Keywords.TryGetValue(m.Groups["keyword"].Value, out var keyword)) return null;
            keywords.Add(keyword);
        }
        return
        [
            new SourceGetsUntilEndOfTurnEffect(
                int.Parse(m.Groups["p"].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups["t"].Value, CultureInfo.InvariantCulture),
                keywords),
        ];
    }
}
