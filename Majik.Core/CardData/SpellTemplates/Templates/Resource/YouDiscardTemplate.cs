using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.SpellTemplates.Templates.Resource;

/// <summary>
/// #3936 — "Discard N cards." said of the caster, usually the second step of
/// a sequence ("Draw two cards, then discard two cards": Faithless Looting).
/// CR 701.9a / 701.9b: the player discarding chooses the cards (not at
/// random), one at a time, asked of the caster's seat in the resolving game.
/// With fewer cards in hand the player discards them all (CR 701.9b). Each
/// card goes through <see cref="Fx.DiscardCard"/> with the resolving game's
/// event bus, so "whenever you discard" triggers and madness see it.
///
/// Only the caster's discard: "target player discards" is
/// <see cref="DiscardTemplate"/>; "at random" and "unless" riders are not
/// matched, so a card with one is not bound by this template. A discard that
/// is an additional cost (CR 601.2f, "As an additional cost to cast this
/// spell, discard a card") is paid at cast, not done at resolution: not matched.
/// </summary>
public sealed class YouDiscardTemplate : ISpellTemplate
{
    private static readonly Regex Pattern = new(
        @"(?<!additional\s+cost\s+to\s+cast\s+this\s+spell,\s+)(?<![\w'])discard\s+(?<n>\d+|a|one|two|three|four|five|six|seven)\s+cards?(?!\s+(?:at\s+random|unless|with|of|from|that|named))",
        RegexOptions.IgnoreCase);

    public int Priority => 50;
    public string Name => "YouDiscard";
    public BotIntent Intent => BotIntent.None;

    public SpellDefinition? TryBind(SpellBindContext ctx) =>
        SpellTemplateBindHelper.DefaultTryBind(this, ctx);

    public IReadOnlyDictionary<string, string>? TryExtractParams(string oracleText)
    {
        var m = Pattern.Match(oracleText);
        return m.Success
            ? new Dictionary<string, string> { ["n"] = m.Groups["n"].Value }
            : null;
    }

    public SpellDefinition Rehydrate(IReadOnlyDictionary<string, string> @params, SpellBindContext ctx) =>
        Spell(SpellTemplateHelpers.WordToInt(@params["n"]), ctx.Caster);

    internal static SpellDefinition Spell(int n, Player caster) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[]
        {
            new Effect($"discard {n}", async rc =>
            {
                var player = ResolvingGame.PlayerFor(rc, caster);
                var agent = rc.AgentFor(player);
                var bus = ResolvingGame.EventBus(rc, null);
                for (var i = 0; i < n; i++)
                {
                    var hand = player.Zones.Hand.GetCards().ToList();
                    if (hand.Count == 0) return;
                    ICard? pick = null;
                    if (agent is not null)
                        pick = await agent.ChooseFromHandAsync(player, hand, BotIntent.DiscardCost).ConfigureAwait(false);
                    // The discard is not optional (CR 701.9a): a seat that
                    // declines still discards.
                    if (pick is null || pick.Zone != ZoneType.Hand || !hand.Contains(pick)) pick = hand[^1];
                    Fx.DiscardCard(player, pick, wasCost: false, bus);
                }
            }),
        });
}
