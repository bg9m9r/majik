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

/// <summary>"Creatures you control get +P/+T until end of turn": the creatures
/// the controller controls as it resolves (CR 611.2c).</summary>
public sealed class CreaturesYouControlGetUntilEndOfTurnEffect(int power, int toughness) : IEffect
{
    public string Description => $"creatures you control get +{power}/+{toughness} until end of turn";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if ((Players.Player?)ctx.Controller is not { } you) return ValueTask.CompletedTask;
        foreach (var creature in you.Zones.Battlefield.GetCards().Creatures().ToList())
        {
            (you.Game?.Services.Effects ?? creature.ActiveEffects)?.Register(new PumpUntilEndOfTurnEffect(creature, power, toughness));
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>"Untap all other creatures you control": every creature the
/// controller controls but the ability's source (CR 701.26).</summary>
public sealed class UntapAllOtherCreaturesYouControlEffect : IEffect
{
    public string Description => "untap all other creatures you control";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if ((Players.Player?)ctx.Controller is not { } you) return ValueTask.CompletedTask;
        foreach (var creature in you.Zones.Battlefield.GetCards().Creatures().ToList())
        {
            if (!ReferenceEquals(creature, ctx.Source)) Primitives.Fx.Untap(creature);
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>"Draw a card": the ability's controller draws (CR 121.1).</summary>
public sealed class YouDrawEffect(int count) : IEffect
{
    public string Description => count == 1 ? "draw a card" : $"draw {count} cards";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if ((Players.Player?)ctx.Controller is not { } you) return;
        await Primitives.Fx.DrawCardsAsync(you, count, ctx).ConfigureAwait(false);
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

    [GeneratedRegex(@"^creatures you control get \+(?<p>\d+)/\+(?<t>\d+) until end of turn$", RegexOptions.CultureInvariant)]
    private static partial Regex TeamGets();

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
        var text = effectText.Trim();
        if (text == "untap all other creatures you control") return [new UntapAllOtherCreaturesYouControlEffect()];
        if (text == "draw a card") return [new YouDrawEffect(1)];
        var team = TeamGets().Match(text);
        if (team.Success)
        {
            return
            [
                new CreaturesYouControlGetUntilEndOfTurnEffect(
                    int.Parse(team.Groups["p"].Value, CultureInfo.InvariantCulture),
                    int.Parse(team.Groups["t"].Value, CultureInfo.InvariantCulture)),
            ];
        }
        var m = ItGets().Match(text);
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
