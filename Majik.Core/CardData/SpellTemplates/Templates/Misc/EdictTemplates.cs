using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.SpellTemplates.Templates.Misc;

/// <summary>
/// The edict: "Each opponent / Target player / Target opponent sacrifices a
/// &lt;kind&gt; [of their choice]." (CR 701.16). The sacrificing player chooses
/// which of their permanents of the kind to sacrifice (CR 701.16a); the kind
/// is read from the printed words ("nontoken creature", "creature token",
/// "planeswalker", "artifact", "creature with flying", "creature or
/// planeswalker", "nonland permanent"). A kind with words this does not
/// understand is not bound, so the spell is never cast as a different edict.
/// Shared by <see cref="TargetPlayerSacrificesCreatureTemplate"/>,
/// <see cref="EachOpponentSacrificesCreatureTemplate"/> and, through the
/// modal composer, each mode of a modal edict (Sheoldred's Edict, Pick Your
/// Poison).
/// </summary>
public static class Edict
{
    private static readonly Regex Sentence = new(
        @"(?<who>each\s+opponent|target\s+player|target\s+opponent)\s+sacrifices\s+an?\s+(?<what>[^.;,]+?)(?:\s+of\s+their\s+choice)?\s*(?:\.|,|\s+and\s+(?!an?\s|(?:artifact|creature|enchantment|land|planeswalker|battle|permanent)s\b)|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string TypeWord = @"(?:nonland\s+)?(?:artifact|creature|enchantment|land|planeswalker|battle|permanent)";

    private static readonly Regex Kind = new(
        @"^(?<colors>(?:white|blue|black|red|green)(?:\s+or\s+(?:white|blue|black|red|green))*\s+)?(?<nontoken>nontoken\s+)?(?<types>" + TypeWord + @"(?:(?:\s*,\s*(?:or\s+)?|\s+or\s+)" + TypeWord + @")*)(?<token>\s+token)?(?:\s+with\s+(?<kw>flying|reach|trample|haste|deathtouch|lifelink|vigilance|menace|defender|first\s+strike|double\s+strike))?(?:\s+with\s+mana\s+value\s+(?<mv>\d+)\s+or\s+(?<cmp>less|greater))?(?<greatest>\s+with\s+the\s+greatest\s+mana\s+value\s+among\s+(?<among>" + TypeWord + @"s?(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+)" + TypeWord + @"s?)*)\s+they\s+control)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The edict in <paramref name="text"/>: who sacrifices ("each
    /// opponent", "target player", "target opponent") and the printed kind,
    /// or null when there is none or its kind is not understood.</summary>
    public static (string Who, string Kind)? Parse(string? text)
    {
        var m = Sentence.Match(text ?? string.Empty);
        if (!m.Success) return null;
        // "a creature of their choice with flying" (Clip Wings, Run Afoul):
        // the choice words may sit inside the kind.
        var kind = Regex.Replace(m.Groups["what"].Value.Trim().ToLowerInvariant(), @"\s+", " ")
            .Replace(" of their choice", "", StringComparison.Ordinal);
        if (Filter(kind) is null) return null;
        return (Regex.Replace(m.Groups["who"].Value.ToLowerInvariant(), @"\s+", " "), kind);
    }

    private static readonly Regex Reminder = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

    /// <summary>Whether the edict sentence is the whole of <paramref name="text"/>
    /// (reminder text aside): nothing printed before or after it.</summary>
    public static bool IsWhole(string? text)
    {
        var t = Reminder.Replace(text ?? string.Empty, string.Empty).Trim();
        var m = Sentence.Match(t);
        return m.Success && (t[..m.Index] + t[(m.Index + m.Length)..]).Trim().Length == 0;
    }

    // The shapes the two edict templates bound before #3876, wherever they
    // stood in the text. A spell of one of these shapes with more text is
    // bound for its edict only, as before (#3538; listed in EdictClassTests).
    private static readonly Regex LegacyTarget = new(
        @"target\s+(?:player|opponent)\s+sacrifices\s+a\s+creature(?:\s+of\s+their\s+choice)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex LegacyEach = new(
        @"each\s+opponent\s+sacrifices\s+a\s+creature",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The edict a template binds for <paramref name="text"/>: when
    /// the edict is the whole text (a spell is bound fully or not at all), or
    /// when it is a shape bound before #3876 with more text after it (#3538).
    /// <paramref name="targeted"/> picks "target player/opponent" or "each opponent".</summary>
    public static (string Who, string Kind)? ToBind(string? text, bool targeted)
    {
        if (Parse(text) is not { } e)
        {
            // A shape bound before #3876 whose kind is not understood
            // ("a creature of their choice that attacked or blocked this
            // turn"): bound as before, for a creature (#3538, listed), so no
            // spell castable then is uncastable now.
            var legacy = (targeted ? LegacyTarget : LegacyEach).Match(text ?? string.Empty);
            if (!legacy.Success) return null;
            var who = targeted
                ? (legacy.Value.Contains("opponent", StringComparison.OrdinalIgnoreCase) ? "target opponent" : "target player")
                : "each opponent";
            return (who, "creature");
        }
        if (e.Who.StartsWith("target", StringComparison.Ordinal) != targeted) return null;
        if (IsWhole(text)) return e;
        return (targeted ? LegacyTarget : LegacyEach).IsMatch(text ?? string.Empty) ? e : null;
    }

    /// <summary>The template parameters for an edict bound from
    /// <paramref name="text"/>: a legacy bind (a kind not understood) is marked,
    /// so text the kind needs is never counted as accounted for.</summary>
    internal static Dictionary<string, string> Params(string text, Dictionary<string, string> p)
    {
        if (Parse(text) is null) p["legacy"] = "1";
        return p;
    }

    /// <summary>Which permanents are of the printed kind, or null when the
    /// words are not understood.</summary>
    public static Func<Permanent, bool>? Filter(string kind)
    {
        var m = Kind.Match(kind);
        if (!m.Success) return null;
        var nontoken = m.Groups["nontoken"].Success;
        var token = m.Groups["token"].Success;
        var types = Regex.Matches(m.Groups["types"].Value, TypeWord, RegexOptions.IgnoreCase)
            .Select(x => Regex.Replace(x.Value.ToLowerInvariant(), @"\s+", " ")).ToList();
        var keyword = m.Groups["kw"].Success ? Regex.Replace(m.Groups["kw"].Value, @"\s+", " ") : null;
        var colors = Regex.Matches(m.Groups["colors"].Value, @"white|blue|black|red|green", RegexOptions.IgnoreCase)
            .Select(x => Enum.Parse<ManaColor>(x.Value, ignoreCase: true)).ToList();
        int? mv = m.Groups["mv"].Success ? int.Parse(m.Groups["mv"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        var orLess = m.Groups["cmp"].Value.Equals("less", StringComparison.OrdinalIgnoreCase);
        // "with the greatest mana value among creatures and planeswalkers they
        // control" (Soul Shatter): only those of the kind whose mana value is
        // the greatest among the listed types that player controls; ties are
        // the player's choice (CR 701.16a).
        var among = m.Groups["greatest"].Success
            ? Regex.Matches(m.Groups["among"].Value, TypeWord, RegexOptions.IgnoreCase)
                .Select(x => Regex.Replace(x.Value.ToLowerInvariant(), @"\s+", " ")).ToList()
            : null;
        bool Greatest(Permanent p)
        {
            if (among is null) return true;
            var owner = p.Controller ?? p.Owner;
            if (owner is null) return true;
            var max = owner.Zones.Battlefield.GetCards().OfType<Permanent>()
                .Where(q => among.Any(t => IsOfType(q, t)))
                .Select(q => q.ManaCostValue.TotalValue)
                .DefaultIfEmpty(int.MinValue).Max();
            return p.ManaCostValue.TotalValue >= max;
        }
        return p => (!nontoken || !p.IsToken)
            && Greatest(p)
            && (colors.Count == 0 || colors.Any(CardColors.GetColors(p).Contains))
            && (mv is not { } n || (orLess ? p.ManaCostValue.TotalValue <= n : p.ManaCostValue.TotalValue >= n))
            && (!token || p.IsToken)
            && types.Any(t => IsOfType(p, t))
            && (keyword is null || HasKeyword(p, keyword));
    }

    private static bool IsOfType(Permanent p, string word) => word switch
    {
        "permanent" => true,
        "creature" => p.IsEffectivelyCreature(),
        "planeswalker" => p.IsEffectivePlaneswalker(),
        _ when word.StartsWith("nonland ", StringComparison.Ordinal) =>
            !p.HasType(CardType.Land) && IsOfType(p, word["nonland ".Length..]),
        _ => Enum.TryParse<CardType>(word, ignoreCase: true, out var t) && p.HasType(t),
    };

    private static bool HasKeyword(Permanent p, string keyword)
    {
        IEnumerable<string> keywords = p.ActiveEffects is { } effects
            ? effects.Compute(p).Keywords
            : p.Abilities.OfType<KeywordAbility>().Select(k => k.Keyword);
        return keywords.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The spell: each opponent, or the targeted player, sacrifices
    /// a permanent of the kind of their choice (CR 701.16a). A player with
    /// none sacrifices nothing.</summary>
    public static SpellDefinition Spell(SpellBindContext ctx, string who, string kind)
    {
        var filter = Filter(kind) ?? throw new ArgumentException($"Unsupported edict kind '{kind}'.", nameof(kind));
        var caster = ctx.Caster;
        var eventBus = ctx.EventBus;
        var targeted = who.StartsWith("target", StringComparison.Ordinal);
        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: targeted
                ? new[] { new TargetRequest(who, 1, 1, Array.Empty<object>(), BotIntent.Removal) }
                : Array.Empty<TargetRequest>(),
            EffectFactory: p =>
            {
                IReadOnlyList<Player> victims = targeted
                    ? (p.Targets.Count > 0 && p.Targets[0].Count > 0 && ctx.Resolver(p.Targets[0][0]) is Player tp
                        ? new[] { tp }
                        : Array.Empty<Player>())
                    : (p.AllPlayers ?? ctx.Players ?? Array.Empty<Player>())
                        .Where(pl => !ReferenceEquals(pl, caster)).ToList();
                return new IEffect[]
                {
                    new Effect($"{who} sacrifices a {kind} of their choice", async rc =>
                    {
                        foreach (var victim in victims)
                        {
                            var candidates = victim.Zones.Battlefield.GetCards().OfType<Permanent>()
                                .Where(c => ReferenceEquals(c.Controller, victim) && filter(c))
                                .ToList();
                            if (candidates.Count == 0) continue;
                            var pick = candidates[0];
                            if (candidates.Count > 1)
                            {
                                var agent = (ReferenceEquals(victim, rc.Controller) ? rc.Agent : null)
                                    ?? AgentRegistry.Get(victim);
                                if (agent != null)
                                {
                                    var chosen = await agent.ChooseFromBattlefieldAsync(
                                        victim, candidates.Cast<ICard>().ToList(), BotIntent.Removal, rc.Ct)
                                        .ConfigureAwait(false);
                                    if (chosen is Permanent cp && candidates.Contains(cp)) pick = cp;
                                }
                            }
                            // CR 701.16 — a sacrifice ignores indestructible and
                            // regeneration. With a bus the sacrifice is published
                            // for the sacrificing player (CR 701.16a).
                            if (eventBus != null) Fx.Sacrifice(pick, victim, eventBus);
                            else Fx.Sacrifice(pick);
                        }
                    }),
                };
            });
    }
}

/// <summary>"Target player / Target opponent sacrifices a &lt;kind&gt;":
/// Diabolic Edict, Cruel Edict, Geth's Verdict (<see cref="Edict"/>).</summary>
public sealed class TargetPlayerSacrificesCreatureTemplate : ISpellTemplate
{
    public int Priority => 60;
    public string Name => "TargetPlayerSacrificesCreature";
    public BotIntent Intent => BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        Edict.ToBind(oracleText, targeted: true) is { } e
            ? Edict.Params(oracleText, new Dictionary<string, string> { ["who"] = e.Who, ["kind"] = e.Kind })
            : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        Edict.Spell(ctx,
            @params.TryGetValue("who", out var w) ? w : "target player",
            @params.TryGetValue("kind", out var k) ? k : "creature");
}

/// <summary>"Each opponent sacrifices a &lt;kind&gt;": Tribute to Hunger's
/// family and each mode of a modal edict (<see cref="Edict"/>).</summary>
public sealed class EachOpponentSacrificesCreatureTemplate : ISpellTemplate
{
    public int Priority => 60;
    public string Name => "EachOpponentSacrificesCreature";
    public BotIntent Intent => BotIntent.Removal;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText) =>
        Edict.ToBind(oracleText, targeted: false) is { } e
            ? Edict.Params(oracleText, new Dictionary<string, string> { ["kind"] = e.Kind })
            : null;

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        Edict.Spell(ctx, "each opponent", @params.TryGetValue("kind", out var k) ? k : "creature");
}
