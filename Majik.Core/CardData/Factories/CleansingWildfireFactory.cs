using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Spells;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Cleansing Wildfire (Zendikar Rising, {1}{R}).
///
/// Sorcery. Oracle text (verified against Scryfall):
///   "Destroy target land. Its controller may search their library for a
///    basic land card, put it onto the battlefield tapped, then shuffle.
///    Draw a card."
///
/// ## Analogue
/// The destroy-target-land + optional basic-land compensation search shape is
/// identical to <see cref="SunderingEruptionFactory"/> (the front face of
/// Sundering Eruption // Volcanic Fissure shares the first two sentences word
/// for word). Cleansing Wildfire drops the "creatures without flying can't
/// block this turn" rider and adds an unconditional "Draw a card" for the
/// caster.
///
/// Card shape comes from the embedded JSON (<c>cleansing-wildfire.json</c>)
/// via <see cref="CardDefinitionLoader.FromEmbeddedResource(string)"/> +
/// <see cref="CardDefinitionFactory"/>. The resolve-time body lives in
/// <see cref="BuildDefinition"/> because a <see cref="SpellDefinition"/> needs
/// a target resolver supplied by the caller's <see cref="GameContext"/> (not
/// expressible in the data-only JSON schema).
///
/// ## Implemented (v1)
/// - Sorcery identity at {1}{R}, mono-red, mana value 2.
/// - <b>Destroy target land</b> — single 1..1 <see cref="TargetRequest"/>
///   (Intent <see cref="BotIntent.Removal"/>) whose gatherer enumerates every
///   land permanent on the battlefield across all players (no "opponent"
///   restriction). On resolution the target land moves to its owner's
///   graveyard (CR 701.7b) iff it is still a land on the battlefield
///   (CR 608.2b — illegal target → that clause is a no-op).
/// - <b>Optional basic-land compensation</b> — the land's controller may
///   search for a basic land card and put it onto the battlefield tapped
///   (<see cref="LandSearchRider"/>), also when the land is indestructible.
/// - <b>Draw a card</b> — CR 608.2e left-to-right clause ordering: the caster
///   draws one card after the destroy + compensation clauses. The draw is
///   unconditional (not gated on the target being legal), routed through
///   <see cref="Fx.DrawCards"/> so replacement effects fire.
///
/// ## Deferred (matches every tutor factory)
/// - <b>Reveal event</b>: the tutored basic moves Library → Battlefield
///   without publishing a reveal event.
/// </summary>
[CardName("Cleansing Wildfire")]
public static class CleansingWildfireFactory
{
    public const string CardName = "Cleansing Wildfire";
    public const string Slug = "cleansing-wildfire";

    /// <summary>Build the card shape from the embedded JSON definition.</summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var def = CardDefinitionLoader.FromEmbeddedResource(Slug);
        return (Sorcery)CardDefinitionFactory.Build(def, owner);
    }

    /// <summary>
    /// Build the resolve-time <see cref="SpellDefinition"/> for Cleansing
    /// Wildfire. Single 1..1 "target land" request, no X. On resolution
    /// (CR 608.2e — left to right):
    ///   1. Destroy the target land if still legal (CR 701.8 / CR 608.2b).
    ///   2. Its controller may search for a basic land card, which enters
    ///      tapped (<see cref="LandSearchRider"/>).
    ///   3. The caster draws a card (unconditional).
    /// </summary>
    /// <param name="caster">Cleansing Wildfire's controller; draws the card.</param>
    /// <param name="targetResolver">Maps the agent-supplied raw target token to
    /// the live engine object. Pass <c>o =&gt; o</c> for tests.</param>
    public static SpellDefinition BuildDefinition(Player caster, Func<object, object> targetResolver)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(targetResolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest(
                    Description: "target land",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Removal,
                    // Live gatherer: all land permanents across every player.
                    CandidateGatherer: ctx => ctx.AllPlayers
                        .SelectMany(p => p.Zones.Battlefield.GetCards())
                        .Where(c => c.HasType(CardType.Land))
                        .Cast<object>()
                        .ToList()),
            },
            EffectFactory: p =>
            {
                var raw = p.Targets[0][0];
                var resolved = targetResolver(raw);
                return new IEffect[]
                {
                    new Effect(
                        $"{CardName}: destroy target land + compensation search + draw a card",
                        ctx => ResolveAsync(ctx, caster, resolved)),
                };
            });
    }

    private static async ValueTask ResolveAsync(ResolutionContext ctx, Player caster, object resolved)
    {
        // CR 701.8 — destroy target land; its controller may search for a
        // basic land card, put it onto the battlefield tapped, then shuffle.
        if (resolved is Permanent target
            && target.Zone == ZoneType.Battlefield
            && target.HasType(CardType.Land))
        {
            await (LandSearchRider.BasicLandCard with { EntersTapped = true })
                .DestroyThenSearchAsync(ctx, target, CardName)
                .ConfigureAwait(false);
        }

        // Draw a card. Routed through Fx.DrawCards so replacement effects
        // (e.g. Dredge, CR 614) get a chance.
        Fx.DrawCards(caster, 1);
    }
}
