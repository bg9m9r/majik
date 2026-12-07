using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Spells;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Faebloom Trick (Bloomburrow, {1}{U}).
///
/// Instant. Oracle text (verified against Scryfall):
///   "Create two 1/1 blue Faerie creature tokens with flying. When you do,
///    tap target creature an opponent controls."
///
/// ## Shape source
/// Card identity (name, {1}{U}, Instant) is loaded from
/// <c>Majik.Core/CardData/Cards/faebloom-trick.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/> — same posture as
/// <see cref="ChillingGraspFactory"/>. The token-creation body + tap rider are
/// attached in code below (the JSON ability schema does not yet express token
/// creation or a tap effect).
///
/// ## Implemented (v1)
/// - Instant {1}{U} (blue, mana value 2 per CR 202.2c / 202.3).
/// - The spell itself targets nothing. Resolution body:
///     1. Create two 1/1 blue Faerie creature tokens with flying under the
///        caster (CR 111 / 111.4 — one token per "create"; Flying per CR 702.9).
///     2. "When you do, tap target creature an opponent controls" is a
///        reflexive trigger (CR 603.12, <see cref="ReflexiveTrigger"/>) with
///        the spell as its source, fired only if the tokens were created. It
///        goes on the stack the next time a player would receive priority;
///        its target (BotIntent.Removal — tapping a blocker/attacker is a
///        tempo play) is chosen then, and with no legal target it is removed
///        (CR 603.3d). On resolution it taps the target if it is still a
///        Creature on the battlefield that an opponent controls (CR 608.2b).
/// </summary>
[CardName("Faebloom Trick")]
public static class FaebloomTrickFactory
{
    public const string CardName = "Faebloom Trick";
    public const string Slug = "faebloom-trick";

    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Construct Faebloom Trick as an Instant from the embedded JSON def, with
    /// owner / controller wired. Card shape only — the resolve closure is
    /// produced by <see cref="BuildDefinition"/>.
    /// </summary>
    public static Instant Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Instant)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the resolve-time <see cref="SpellDefinition"/> for Faebloom Trick.
    ///
    /// No targets. On resolution the two flying Faerie tokens are created under
    /// <paramref name="caster"/> (CR 111 / 111.4); when they are, the reflexive
    /// "tap target creature an opponent controls" fires (CR 603.12).
    /// </summary>
    /// <param name="caster">The player casting Faebloom Trick. The tokens are
    /// created under this player, and it controls the reflexive trigger. May be
    /// null in shape tests, in which case no tokens are created and nothing
    /// triggers.</param>
    /// <param name="zones">Optional ZoneService for replacement-bus-aware token
    /// creation. When null, raw zone manipulation is used (shape / dispatcher
    /// path).</param>
    public static SpellDefinition BuildDefinition(
        Player? caster = null,
        ZoneService? zones = null) =>
        new(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: _ => new IEffect[]
            {
                new Effect(
                    $"{CardName}: create two 1/1 blue flying Faerie tokens; when you do, tap target creature an opponent controls",
                    async rc =>
                    {
                        if (!CreateFaeries(caster, zones) || caster == null) return;

                        // CR 603.12 — "When you do": a reflexive trigger whose
                        // source is the spell and whose controller is the caster.
                        await ReflexiveTrigger.FireAsync(ReflexiveTrigger.Create(
                            rc.SourceCard ?? (object)caster,
                            caster,
                            "Tap target creature an opponent controls",
                            new IEffect[]
                            {
                                Effect.WithContext("Tap target creature an opponent controls", tapRc =>
                                {
                                    if (tapRc.ChosenTargets.Count > 0 && tapRc.ChosenTargets[0].Count > 0)
                                        TapTarget(tapRc.ChosenTargets[0][0], caster);
                                }),
                            },
                            new[] { OpponentCreatureRequest(caster) }), rc).ConfigureAwait(false);
                    }),
            });

    /// <summary>CR 115.1 — "target creature an opponent controls".</summary>
    private static TargetRequest OpponentCreatureRequest(Player caster) => new(
        "target creature an opponent controls",
        MinTargets: 1,
        MaxTargets: 1,
        LegalCandidates: Array.Empty<object>(),
        BotIntent.Removal,
        CandidateGatherer: gameCtx => gameCtx.AllPlayers
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .Creatures()
            .Where(c => !ReferenceEquals(c.Controller, caster))
            .Cast<object>()
            .ToList());

    /// <summary>
    /// CR 111 / 111.4 — create two 1/1 blue Faerie creature tokens with flying
    /// under <paramref name="caster"/>. Routed through
    /// <see cref="TokenFactory.CreateOnBattlefield"/> so CardMovedEvent fires
    /// (token-tribal / ETB triggers see the Faeries). Flying (CR 702.9) is
    /// attached via the TokenSpec keyword list — same shape as
    /// <see cref="BitterblossomFactory"/>'s Faerie token. Returns whether the
    /// tokens were created, which gates the reflexive trigger (CR 603.12).
    /// </summary>
    private static bool CreateFaeries(Player? caster, ZoneService? zones)
    {
        if (caster == null) return false;

        var spec = new TokenFactory.TokenSpec(
            Name: "Faerie",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Faerie },
            Keywords: new[] { "Flying" },
            Colors: new[] { ManaColor.Blue });

        // CR 111 — one token per "create"; "two" = two separate create events.
        TokenFactory.CreateOnBattlefield(spec, caster, zones);
        TokenFactory.CreateOnBattlefield(spec, caster, zones);
        return true;
    }

    /// <summary>
    /// CR 701.20 — tap the chosen target, gated at resolution by CR 608.2b
    /// (still a Creature on the battlefield) and CR 109.1 (an opponent — any
    /// player other than <paramref name="caster"/> — controls it). When
    /// <paramref name="caster"/> is null the opponent gate is skipped (shape
    /// tests). Already-tapped is a clean no-op (Permanent.Tap is guarded).
    /// </summary>
    private static void TapTarget(object raw, Player? caster)
    {
        if (raw is not Permanent target || !target.IsEffectivelyCreature()) return;
        if (target.Zone != ZoneType.Battlefield) return;

        var controller = target.Controller ?? target.Owner;

        // CR 109.1 — "an opponent controls". Self-targeting is illegal at
        // resolution → the tap does nothing (tokens were still created).
        if (caster != null && ReferenceEquals(controller, caster)) return;

        Majik.Core.Primitives.Fx.Tap(target, caster);
    }
}
