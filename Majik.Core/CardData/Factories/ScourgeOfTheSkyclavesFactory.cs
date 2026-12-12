using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.Core.Services;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Scourge of the Skyclaves (Zendikar Rising,
/// {1}{B}). Creature — Demon, printed power/toughness "*/*".
///
/// ## Card text (Scryfall verified)
/// "Kicker {4}{B}
///  When you cast this spell, if it was kicked, each player loses half their
///  life, rounded up.
///  Scourge of the Skyclaves's power and toughness are each equal to 20
///  minus the highest life total among players."
///
/// ## Base shape
/// Name / Creature / Demon / {1}{B} are materialised from the embedded JSON
/// definition (<c>scourge-of-the-skyclaves.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> — same JSON-backed posture as
/// <see cref="KroxaTitanFactory"/>. JSON ships <c>power/toughness = 0</c> as
/// the seed; the Layer 7a CDA overwrites it on every Compute.
///
/// ## Implemented (v1)
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// - <b>Kicker (CR 702.33)</b>: shipped as a real
///   <see cref="KickerAdditionalCost"/> via <see cref="BuildAdditionalCost"/>
///   (same primitive Burst Lightning / Goblin Bushwhacker use). Caller
///   layers the cost onto the cast; on payment the cost stamps
///   <see cref="Card.WasKicked"/> = true. Registered in
///   <see cref="Players.Agents.KickerAltCostProbe.DefaultLookup"/> so the
///   bot's kicker probe recognises Scourge as a {4}{B}-kicker card.
///
/// ## Notes
/// - "Half their life, rounded up" is computed against each player's life AT
///   resolution (CR 608.2), one independent loss per player. A player at 0 or
///   negative life loses nothing (ceil(≤0 / 2) ≤ 0 → <see cref="Fx.LoseLife"/>
///   no-ops). Life loss is NOT damage (CR 119.3) — unpreventable.
/// </summary>
[CardName("Scourge of the Skyclaves")]
public static class ScourgeOfTheSkyclavesFactory
{
    public const string CardName = "Scourge of the Skyclaves";
    public const string Slug = "scourge-of-the-skyclaves";

    /// <summary>CR 702.33 — printed Kicker cost: {4}{B}.</summary>
    public const string KickerCostText = "{4}{B}";

    /// <summary>CR 613.2 — the CDA subtracts the highest life from 20.</summary>
    public const int CdaBase = 20;

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Demon, {1}{B}, seed 0/0). The CDA below defines the real P/T.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => ComputePT(ctx.Players.Select(p => p.LifeTotal).ToList())));

        // ----------------------------------------------------------------
        // Cast trigger — CR 603.3 / 603.4 / 702.33b.
        //   "When you cast this spell, if it was kicked, each player loses
        //    half their life, rounded up."
        // Keyed on SpellCastEvent for this card (same shape as Cascade);
        // ActiveZones = { Stack } so it is live while Scourge is on the
        // stack as a spell. The "if it was kicked" rider is an
        // intervening-if (CR 603.4) on Card.WasKicked.
        // ----------------------------------------------------------------
        var castEffect = new Effect(
            $"{CardName}: each player loses half their life, rounded up",
            ctx =>
            {
                // CR 603.4 — second-pass intervening-if. Defensive re-check
                // at resolution mirrors Goblin Bushwhacker's posture.
                if (!ctx.SourceView(abilitySource).Cast.WasKicked) return ValueTask.CompletedTask;

                // "Each player" — read every player from the LIVE game at
                // resolution (ctx.Game.AllPlayers). No captured resolver, so
                // the half-life loss is correct on the routed prod build.
                var players = ctx.Game?.AllPlayers;
                if (players == null) return ValueTask.CompletedTask;

                // CR 608.2 — snapshot the loss per player at resolution; each
                // is an independent life-loss (CR 119.3, not damage).
                using (Fx.ChangeTogether(ctx))
                {
                    foreach (var player in ApnapOrdering.PlayersThisTurn(players))
                    {
                        if (player == null) continue;
                        Fx.LoseLife(player, HalfRoundedUp(player.LifeTotal));
                    }
                }

                return ValueTask.CompletedTask;
            });

        var castTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<SpellCastEvent>(
                (e, _) => ReferenceEquals(e.Spell.Card, abilitySource)),
            effects: new IEffect[] { castEffect },
            // CR 603.4 — queue-time intervening-if. False (not kicked) = the
            // trigger doesn't go on the stack at all.
            interveningIfFor: firing => firing.SourceView(abilitySource).Cast.WasKicked,
            activeZones: new[] { ZoneType.Stack });

        card.AddAbility(castTrigger);
        triggers?.RegisterTriggeredAbility(castTrigger);

        return card;
    }

    /// <summary>
    /// CR 702.33 — construct Scourge's kicker rider ({4}{B}) for the supplied
    /// <paramref name="card"/> instance. Layer the returned cost onto the
    /// cast to pay the kicker (same wiring shape as Goblin Bushwhacker).
    /// </summary>
    public static IAdditionalCost BuildAdditionalCost(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return new KickerAdditionalCost(card, ManaCost.Parse(KickerCostText));
    }

    /// <summary>
    /// CR 613.2 — Scourge's CDA value: <c>clamp(20 - highest life among
    /// players, 0, 20)</c>. Highest life ≥ 20 floors to 0; the printed 20 cap
    /// covers the all-players-at-or-below-0 edge. An empty / null player list
    /// yields the printed 20 (no life to subtract).
    /// </summary>
    public static int ComputePT(IReadOnlyList<int> lifeTotals)
    {
        // CR 613.2 — "highest life total among players." With no players the
        // CDA reduces to its printed 20 (nothing to subtract).
        var highest = (lifeTotals == null || lifeTotals.Count == 0)
            ? 0
            : lifeTotals.Max();

        var value = CdaBase - highest;
        if (value < 0) return 0;
        if (value > CdaBase) return CdaBase;
        return value;
    }

    /// <summary>
    /// "Half their life, rounded up" — ceil(life / 2) for life &gt; 0; 0 for
    /// life ≤ 0 (a player at or below 0 loses nothing). Integer-only ceiling
    /// via <c>(life + 1) / 2</c>.
    /// </summary>
    public static int HalfRoundedUp(int life)
    {
        if (life <= 0) return 0;
        return (life + 1) / 2;
    }

}
