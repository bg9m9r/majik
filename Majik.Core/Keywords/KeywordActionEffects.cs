using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.47 — "amass [subtype] N" as the effect of a spell or ability: the
/// player who controls it as it resolves amasses (CR 608.2), through the one
/// <see cref="AmassAction.AmassAsync"/>.
/// </summary>
public sealed class AmassEffect(CardSubtype subtype, int count, Player? controllerAsBuilt = null) : IEffect
{
    public CardSubtype Subtype { get; } = subtype;
    public int Count { get; } = count;

    public string Description => $"amass {Subtype}s {Count}";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        var you = KeywordActionEffects.You(ctx, controllerAsBuilt);
        if (you is null) return;
        await AmassAction.AmassAsync(you, Subtype, Count, ctx.AgentFor(you), ctx.Ct).ConfigureAwait(false);
    }
}

/// <summary>
/// CR 701.36 — "populate" as the effect of a spell or ability: the player who
/// controls it as it resolves populates, through the one
/// <see cref="PopulateAction.PopulateAsync"/>.
/// </summary>
public sealed class PopulateEffect(Player? controllerAsBuilt = null) : IEffect
{
    public string Description => "populate";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        var you = KeywordActionEffects.You(ctx, controllerAsBuilt);
        if (you is null) return;
        await PopulateAction.PopulateAsync(you, ctx.AgentFor(you), ctx.Ct).ConfigureAwait(false);
    }
}

/// <summary>
/// CR 701.39a — "bolster N" as the effect of a spell or ability: the player
/// who controls it as it resolves bolsters, through the one
/// <see cref="BolsterAction.BolsterAsync"/>.
/// </summary>
public sealed class BolsterEffect(int count, Player? controllerAsBuilt = null) : IEffect
{
    public int Count { get; } = count;

    public string Description => $"bolster {Count}";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        var you = KeywordActionEffects.You(ctx, controllerAsBuilt);
        if (you is null) return;
        await BolsterAction.BolsterAsync(you, Count, ctx.AgentFor(you), ctx.Ct).ConfigureAwait(false);
    }
}

/// <summary>
/// CR 701.57a — "discover N" as the effect of a spell or ability: the player
/// who controls it as it resolves discovers, through the one
/// <see cref="DiscoverAction.DiscoverAsync"/>.
/// </summary>
public sealed class DiscoverEffect(int count, Player? controllerAsBuilt = null) : IEffect
{
    public int Count { get; } = count;

    public string Description => $"discover {Count}";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        var you = KeywordActionEffects.You(ctx, controllerAsBuilt);
        if (you is null) return;
        await DiscoverAction.DiscoverAsync(ctx, you, Count).ConfigureAwait(false);
    }
}

/// <summary>
/// CR 701.46a — "adapt N" as the effect of the permanent's own ability: "this
/// permanent" is the ability's source as it resolves, through the one
/// <see cref="AdaptAction.Adapt"/>.
/// </summary>
public sealed class AdaptEffect(int count) : IEffect
{
    public int Count { get; } = count;

    public string Description => $"adapt {Count}";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if (ctx.Source is { } permanent) AdaptAction.Adapt(permanent, Count);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The text routes' reader of an effect that is exactly one of these keyword
/// actions: "amass Orcs 2", "populate", "bolster 2", "discover 4". The whole effect text must be the
/// action; an action joined to something else is read by nobody here.
/// </summary>
public static partial class KeywordActionEffects
{
    [GeneratedRegex(@"^amass (?<subtype>[A-Z][a-z]+)s (?<n>\d+)\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AmassText();

    [GeneratedRegex(@"^populate\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PopulateText();

    [GeneratedRegex(@"^bolster (?<n>[1-9]\d?)\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BolsterText();

    [GeneratedRegex(@"^discover (?<n>[1-9]\d?)\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscoverText();

    /// <summary>The effect <paramref name="effectText"/> is, or null.</summary>
    public static IEffect? Read(string? effectText, Player? controllerAsBuilt = null)
    {
        var text = effectText?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (TryReadAmass(text, out var subtype, out var count)) return new AmassEffect(subtype, count, controllerAsBuilt);
        if (PopulateText().IsMatch(text)) return new PopulateEffect(controllerAsBuilt);
        if (TryReadBolster(text, out var bolster)) return new BolsterEffect(bolster, controllerAsBuilt);
        if (TryReadDiscover(text, out var discover)) return new DiscoverEffect(discover, controllerAsBuilt);
        return null;
    }

    /// <summary>"discover 4" (CR 701.57a): N.</summary>
    public static bool TryReadDiscover(string text, out int count)
    {
        count = 0;
        var m = DiscoverText().Match(text);
        return m.Success
            && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count);
    }

    /// <summary>"bolster 2" (CR 701.39a): N.</summary>
    public static bool TryReadBolster(string text, out int count)
    {
        count = 0;
        var m = BolsterText().Match(text);
        return m.Success
            && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count);
    }

    /// <summary>"amass Orcs 2" (CR 701.47a): the creature type and N.</summary>
    public static bool TryReadAmass(string text, out CardSubtype subtype, out int count)
    {
        subtype = default;
        count = 0;
        var m = AmassText().Match(text);
        return m.Success
            && Enum.TryParse(m.Groups["subtype"].Value, ignoreCase: true, out subtype)
            && Enum.IsDefined(subtype)
            && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out count)
            && count > 0;
    }

    /// <summary>"You" of a resolving spell or ability (CR 608.2): its
    /// controller; for an effect run with no context, the controller it was
    /// built for.</summary>
    internal static Player? You(ResolutionContext ctx, Player? controllerAsBuilt) =>
        (Player?)ctx.Controller ?? controllerAsBuilt ?? ctx.Source?.Controller;
}
