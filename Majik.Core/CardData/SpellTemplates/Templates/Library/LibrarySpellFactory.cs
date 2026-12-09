using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.SpellTemplates.Templates.Library;

internal static class LibrarySpellFactory
{
    // "Preordain"-style: scry happens (default-all-bottom decision), then "draw a card"
    // tail clause fires. Cantrip portion is the substantive effect.
    /// <summary>#3936 — ", then draw N cards" right after "Scry N": read by
    /// the scry templates as their own parameter, so a draw is made only for
    /// the text the template matched (never for a draw elsewhere on the card,
    /// which its own clause binds).</summary>
    internal static readonly Regex ScryThenDrawTail = new(
        @"\G,?\s*then\s+draw\s+(?<n>a|an|\d+|one|two|three|four|five|six|seven)\s+cards?",
        RegexOptions.IgnoreCase);

    /// <summary>The scry template's parameters for its match
    /// <paramref name="m"/>: "n", and "draw" when ", then draw N cards"
    /// follows it.</summary>
    internal static Dictionary<string, string> ScryParams(string text, Match m)
    {
        var result = new Dictionary<string, string> { ["n"] = m.Groups["n"].Value };
        var tail = ScryThenDrawTail.Match(text, m.Index + m.Length);
        if (tail.Success) result["draw"] = tail.Groups["n"].Value;
        return result;
    }

    internal static SpellDefinition MillTargetSpell(int n, Func<object, object> resolver) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Player()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"mill {n}", () =>
            {
                if (target is not Player pl) return;
                MillAction.Apply(pl, n);
            }) };
        });

    internal static SpellDefinition MillSelfSpell(Player caster, int n) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { Effect.WithContext($"mill self {n}", rc =>
        {
            var you = rc.YouOf(caster);
            MillAction.Apply(you, n);
        }) });

    internal static SpellDefinition EachOpponentMillsSpell(Player caster, int n) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { Effect.WithContext($"each opponent mills {n}", rc =>
        {
            var you = rc.YouOf(caster);
            // Opponents are resolved via ChosenSpellParams.AllPlayers when
            // SpellCastFlow is updated to pass the full player list.
            // Until then, tests can supply players via the params.
            if (p.AllPlayers != null)
            {
                foreach (var pl in p.AllPlayers.Where(pl => !ReferenceEquals(pl, you)))
                    MillAction.Apply(pl, n);
            }
        }) });

    internal static SpellDefinition EachPlayerMillsSpell(Player caster, int n) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { new Effect($"each player mills {n}", () =>
        {
            // All players are resolved via ChosenSpellParams.AllPlayers when
            // SpellCastFlow is updated to pass the full player list.
            if (p.AllPlayers != null)
            {
                foreach (var pl in p.AllPlayers)
                    MillAction.Apply(pl, n);
            }
        }) });

    internal static SpellDefinition SurveilSelfSpell(Player caster, int n) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect($"surveil {n}", async ctx =>
        {
            var you = ctx.YouOf(caster);
            var peeked = SurveilAction.Peek(you, n);
            if (SurveilAction.NothingToSee(you, n, peeked)) return;

            // Consult the registered agent when available; fall back to the
            // pre-agent default (all-to-graveyard) when none is registered.
            // TODO: remove sync-over-async once IEffect.Execute becomes async.
            SurveilAction.SurveilDecision decision;
            if (ctx.Decisions.IsSeated(you))
            {
                decision = await ctx.Decisions.SurveilAsync(you, ctx.Game, peeked).ConfigureAwait(false);
            }
            else
            {
                decision = new SurveilAction.SurveilDecision(
                    ToGraveyard: peeked.ToList(),
                    TopOrder: Array.Empty<ICard>());
            }
            SurveilAction.Apply(you, n, decision);
        }) });

    internal static SpellDefinition ScryNSpell(Player caster, int n, int drawAfter) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect("scry+draw", async ctx =>
        {
            var you = ctx.YouOf(caster);
            var peeked = ScryAction.Peek(you, n);
            if (!ScryAction.NothingToSee(you, n, peeked))
            {
                // Consult the registered agent when available; fall back to the
                // pre-agent default (all-to-bottom) when none is registered.
                // TODO: remove sync-over-async once IEffect.Execute becomes async.
                ScryAction.ScryDecision decision;
                if (ctx.Decisions.IsSeated(you))
                {
                    decision = await ctx.Decisions.ScryAsync(you, ctx.Game, peeked).ConfigureAwait(false);
                }
                else
                {
                    decision = new ScryAction.ScryDecision(
                        ToBottom: peeked.ToList(),
                        TopOrder: Array.Empty<ICard>());
                }
                ScryAction.Apply(you, n, decision);
            }

            if (drawAfter > 0) DrawCards_(you, drawAfter);
        }) });

    /// <summary>CR 115.1 — the printed target phrase ("target creature card
    /// with mana value 3 or less from your graveyard") when the template
    /// captured it, so the engine's pool and the resolution recheck honour
    /// whose graveyard and the card's type, colour and mana value words;
    /// otherwise the kind label.</summary>
    private static string GraveyardTargetDescription(string kindRaw, string? description) =>
        !string.IsNullOrWhiteSpace(description) ? description
        : string.IsNullOrEmpty(kindRaw) ? "target card in graveyard" : $"target {kindRaw} card in graveyard";

    /// <summary>Normalises a captured target phrase for a request description.</summary>
    internal static string? TargetPhrase(System.Text.RegularExpressions.Match m) =>
        m.Groups["t"].Success
            ? System.Text.RegularExpressions.Regex.Replace(m.Groups["t"].Value.ToLowerInvariant(), @"\s+", " ").Trim()
            : null;

    /// <summary>"Return [up to] N target … cards from … graveyard to … hand":
    /// <paramref name="count"/> targets, any number up to it when
    /// <paramref name="upTo"/> (CR 115.1, 601.2c).</summary>
    internal static SpellDefinition ReanimateSpell(Func<object, object> resolver, string kindRaw, string? description = null,
        int count = 1, bool upTo = false) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(GraveyardTargetDescription(kindRaw, description), upTo ? 0 : count, count)) },
        EffectFactory: p =>
        {
            var targets = p.Targets.Count == 0 ? new List<object>() : p.Targets[0].Select(resolver).ToList();
            return new IEffect[] { new Effect("return from gy", () =>
            {
                foreach (var target in targets)
                {
                    if (target is not ICard card) continue;
                    var owner = card.Owner;
                    if (owner == null) continue;
                    if (card.Zone == ZoneType.Graveyard) owner.Zones.Graveyard.RemoveCard(card);
                    owner.Zones.Hand.AddCard(card);
                    card.SetZone(ZoneType.Hand);
                }
            }) };
        });

    internal static SpellDefinition ReanimateToBattlefieldSpell(
        Player caster,
        Func<object, object> resolver,
        string kindRaw,
        Majik.Core.Services.ZoneService? zones = null,
        string? description = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(GraveyardTargetDescription(kindRaw, description), 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("reanimate to battlefield", async rc =>
            {
                var youPlayer = rc.YouOf(caster);
                if (target is not ICard card) return;
                var owner = card.Owner;
                if (owner == null) return;
                if (card.Zone != ZoneType.Graveyard) return;
                // Reanimated permanent enters under the caster's control
                // (CR 110.2) — the caster of the reanimation spell, not the
                // graveyard's owner. Owner is unchanged.
                //
                // #4710 — the awaited move: a choice the returned permanent
                // makes as it enters (CR 614.1c "you may pay life / reveal a
                // card, or it enters tapped", CR 614.12 "as this enters,
                // choose") is asked, and its enters abilities trigger (CR
                // 603.6a).
                await Majik.Core.Services.ZoneService.PutOntoBattlefieldAsync(card, youPlayer, rc, zones)
                    .ConfigureAwait(false);
            }) };
        });

    internal static SpellDefinition ReturnAllFromGraveyardSpell(
        Player caster,
        string kindRaw,
        Majik.Core.Services.ZoneService? zones = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect($"return all {kindRaw} from gy", async rc =>
        {
            var you = rc.YouOf(caster);
            // Lossy v1: every card in the caster's graveyard returns to the
            // caster's battlefield. Type/subtype/supertype filter from the
            // oracle text is ignored — the resolver does not enforce it and
            // non-permanent cards in the graveyard will move too. Acceptable
            // because cards without a matching template have no behavior at
            // all; mass-reanimating a graveyard's worth of cards is a closer
            // approximation than nothing.
            //
            // CR 603.6a — route each move through ZoneService when available
            // so ETB triggers fire on every reanimated permanent. Direct
            // zone mutation (the fallback below) bypasses CardMovedEvent and
            // TriggerManager never observes the moves. Mirrors the single-
            // target ReanimateToBattlefieldSpell fix from PR #165.
            var snapshot = you.Zones.Graveyard.GetCards().ToList();
            // CR 603.6a, 613.7m — they enter at the same time (#5293).
            using var together = Majik.Core.Services.ZoneService.SimultaneouslyIn(you);
            foreach (var card in snapshot)
            {
                // #4710 — the awaited move, so a choice made as each one
                // enters (CR 614.1c, 614.12) is asked.
                await Majik.Core.Services.ZoneService.PutOntoBattlefieldAsync(card, you, rc, zones)
                    .ConfigureAwait(false);
            }
        }) });

    internal static SpellDefinition ExileFromGraveyardSpell(Func<object, object> resolver, string kindRaw, string? description = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(GraveyardTargetDescription(kindRaw, description), 1, 1)) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect("exile from gy", () =>
            {
                if (target is ICard card && card.Zone == ZoneType.Graveyard)
                    OracleSpellBinder.MoveToExile(card);
            }) };
        });

    // Impulse-style: look at top N, put one of those N into hand,
    // remaining N-1 go to <restDestination> (bottom of library or graveyard).
    // Routes through RevealAndChoose so the registered agent picks the
    // hand card (CR 701.15) instead of the historical FirstOrDefault
    // auto-pick. Bot agents pick the highest-value card; remote agents
    // surface the reveal modal.
    //
    // ImpulseMayRevealFilterTemplate calls this with optional=true (the
    // "you may reveal" cycle: Ancient Stirrings / Adventurous Impulse /
    // Commune with Nature etc.); LookAtTopPutOneInHandTemplate calls it
    // with optional=false (the mandatory "put one of them" cycle:
    // Impulse / Anticipate / Sleight of Hand). The shared
    // <see cref="Majik.Core.Zones.RevealAndChoose"/> helper handles both
    // optional and mandatory shapes uniformly — when eligible is empty
    // (which never happens in this template, since the predicate accepts
    // every revealed card) it returns null gracefully.
    internal static SpellDefinition LookAtTopPutOneInHandSpell(
        Player caster, int n, ZoneType restDestination, bool optional = false) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { new Effect($"impulse {n} -> {restDestination}", async ctx =>
        {
            var you = ctx.YouOf(caster);
            // Every revealed card is eligible at this template tier — the
            // calling template doesn't enforce a type / colour filter
            // (cards that need a filter use the named factory pattern
            // like Ancient Stirrings). The agent therefore picks freely
            // from the entire reveal pile.
            await Majik.Core.Zones.RevealAndChoose.RevealTopAndChooseAsync(
                ctx: ctx,
                caster: you,
                count: n,
                eligiblePredicate: _ => true,
                optional: optional,
                label: "Card to put into your hand",
                pickedDestination: ZoneType.Hand,
                restDestination: restDestination,
                reveals: false,
                sourceTag: $"impulse-{n}").ConfigureAwait(false);
        }) });

    /// <summary>
    /// Generalization of <see cref="LookAtTopPutOneInHandSpell"/> — keep K of
    /// the top N for the hand instead of 1. v1 stub keeps the topmost K
    /// deterministically; rest goes to the indicated destination.
    /// </summary>
    internal static SpellDefinition LookAtTopPutKInHandSpell(
        Player caster, int n, int k, ZoneType restDestination) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: _ => new IEffect[] { Effect.WithContext($"impulse {k}/{n} -> {restDestination}", rc =>
        {
            var you = rc.YouOf(caster);
            var library = you.Zones.Library.GetCards().Take(n).ToList();
            if (library.Count == 0) return;
            var kept = Math.Min(k, library.Count);
            for (var i = 0; i < kept; i++)
            {
                var keep = library[i];
                you.Zones.Library.RemoveCard(keep);
                you.Zones.Hand.AddCard(keep);
                keep.SetZone(ZoneType.Hand);
            }
            for (var i = kept; i < library.Count; i++)
            {
                var c = library[i];
                you.Zones.Library.RemoveCard(c);
                if (restDestination == ZoneType.Graveyard)
                {
                    you.Zones.Graveyard.AddCard(c);
                    c.SetZone(ZoneType.Graveyard);
                }
                else
                {
                    you.Zones.Library.AddCard(c);
                }
            }
        }) });

    // ---------- Primitives ----------

    // CR 121.1 — route the shared "draw N" cantrip tail through the centralised
    // Fx.DrawCards primitive (cantrip-factory-harvest pay-down). Fx.DrawCards
    // applies the CR 614 draw-replacement bus per draw AND flags the
    // draw-from-empty state-based loss (CR 120.3 / 704.5b) on a draw past an
    // empty library — both of which the prior hand-rolled loop skipped.
    private static void DrawCards_(Player player, int n)
        => Majik.Core.Primitives.Fx.DrawCards(player, n);

}
