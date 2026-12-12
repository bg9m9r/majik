using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Zones;
using Majik.Core.Targeting;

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
        if (ctx.Source is not { Zone: ZoneType.Battlefield } source || ctx.SourceHasLeft(source)) return ValueTask.CompletedTask;
        var effects = ((Players.Player?)ctx.Controller)?.Game?.Services.Effects ?? source.ActiveEffects;
        if (effects is null) return ValueTask.CompletedTask;
        if (Power != 0 || Toughness != 0) effects.Register(PtEffects.PumpUntilEndOfTurn(source, Power, Toughness));
        using (Majik.Core.Primitives.Fx.ChangeTogether(effects))
        {
            foreach (var keyword in Keywords) effects.Register(AbilityEffects.GrantUntilEndOfTurn(source, keyword));
        }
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
        using (Majik.Core.Primitives.Fx.ChangeTogether(ctx))
        {
            foreach (var creature in you.Zones.Battlefield.GetCards().Creatures().ToList())
            {
                (you.Game?.Services.Effects ?? creature.ActiveEffects)?.Register(PtEffects.PumpUntilEndOfTurn(creature, power, toughness));
            }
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
        using (Majik.Core.Primitives.Fx.ChangeTogether(ctx))
        {
            foreach (var creature in you.Zones.Battlefield.GetCards().Creatures().ToList())
            {
                // CR 400.7 — a source that left and came back is another creature.
                if (!ReferenceEquals(creature, ctx.Source) || ctx.SourceHasLeft(creature)) Primitives.Fx.Untap(creature);
            }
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

/// <summary>"This creature deals N damage to each opponent": the ability's
/// source deals it (CR 120.3), to each opponent of its controller still in the
/// game (CR 102.2).</summary>
public sealed class SourceDealsDamageToEachOpponentEffect(int amount) : IEffect
{
    public string Description => $"this creature deals {amount} damage to each opponent";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if ((Players.Player?)ctx.Controller is not { } you || ((ICard?)ctx.Source ?? ctx.SourceCard) is not { } source) return ValueTask.CompletedTask;
        // In APNAP order (CR 101.4).
        using (Majik.Core.Primitives.Fx.ChangeTogether(ctx))
        {
            foreach (var opponent in Primitives.EachPlayer.OpponentsOf(ctx, you)) Primitives.Fx.DealDamageFrom(source, opponent, amount);
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>"You gain N life" (CR 119.3).</summary>
public sealed class YouGainLifeEffect(int amount) : IEffect
{
    public string Description => $"you gain {amount} life";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if ((Players.Player?)ctx.Controller is { } you) Primitives.Fx.GainLife(you, amount);
        return ValueTask.CompletedTask;
    }
}

/// <summary>"Tap target [permanent]" (CR 701.26a): the ability's one target,
/// if it is still a permanent on the battlefield.</summary>
public sealed class TapTheTargetEffect : IEffect
{
    public string Description => "tap target creature an opponent controls";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if (ctx.ChosenTargets is [[Permanent { Zone: ZoneType.Battlefield } target, ..], ..])
            Primitives.Fx.Tap(target, (Players.Player?)ctx.Controller);
        return ValueTask.CompletedTask;
    }
}

/// <summary>"[You may] discard a card. If you do, draw a card." (CR 701.9a):
/// the controller chooses the card; with no card in hand nothing is discarded
/// and no card is drawn. The "you may" is the ability's own prompt (CR 603.5).</summary>
public sealed class DiscardACardThenDrawEffect : IEffect
{
    public string Description => "discard a card. If you do, draw a card";

    public async ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        if ((Players.Player?)ctx.Controller is not { } you) return;
        var hand = you.Zones.Hand.GetCards().ToList();
        if (hand.Count == 0) return;
        var card = hand.Count == 1 || ctx.DecisionsOf(you) is not { } decisions
            ? hand[0]
            : (await decisions.Ask(new Decisions.ChooseOne<Cards.ICard>(
                you,
                new Decisions.DecisionContext(Decisions.DecisionReason.FromHand) { Intent = BotIntent.Discard },
                hand), ctx.Ct).ConfigureAwait(false))!;
        Primitives.Fx.DiscardCard(you, card, wasCost: false, you.Game?.Services.EventBus);
        await Primitives.Fx.DrawCardsAsync(you, 1, ctx).ConfigureAwait(false);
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

    [GeneratedRegex(@"^this creature deals (?<n>\d+) damage to each opponent and you gain (?<life>\d+) life$", RegexOptions.CultureInvariant)]
    private static partial Regex DrainsEachOpponent();

    private const string TapTheirs = "tap target creature an opponent controls";

    /// <summary>The targets <paramref name="effectText"/> names: "target
    /// creature an opponent controls" (CR 115.1), an opponent of the player
    /// choosing.</summary>
    public static IReadOnlyList<Players.Agents.TargetRequest>? TargetsOf(string effectText) =>
        effectText.Trim() != TapTheirs ? null :
        [
            Majik.Core.Players.Agents.TargetRequest.For(
                TargetSpec.Matching(
                    TapTheirs,
                    static view => view.Game.AllPlayers
                        .SelectMany(p => p.Zones.Battlefield.GetCards())
                        .Creatures()
                        .Where(c => !ReferenceEquals(c.Controller, view.Viewer))
                        .Cast<object>()
                        .ToList()),
                BotIntent.Removal),
        ];

    /// <summary><see cref="TargetsOf"/> in the shape the linked ability of
    /// <see cref="ExertAsItAttacksAbility"/> takes, or null.</summary>
    public static Func<Permanent, Players.Player, IReadOnlyList<Players.Agents.TargetRequest>>? WhenYouDoTargetsOf(string effectText) =>
        TargetsOf(effectText) is { } requests ? (_, _) => requests : null;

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
        if (text == TapTheirs) return [new TapTheTargetEffect()];
        if (text == "you may discard a card. If you do, draw a card") return [new DiscardACardThenDrawEffect()];
        var drain = DrainsEachOpponent().Match(text);
        if (drain.Success)
        {
            return
            [
                new SourceDealsDamageToEachOpponentEffect(int.Parse(drain.Groups["n"].Value, CultureInfo.InvariantCulture)),
                new YouGainLifeEffect(int.Parse(drain.Groups["life"].Value, CultureInfo.InvariantCulture)),
            ];
        }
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
