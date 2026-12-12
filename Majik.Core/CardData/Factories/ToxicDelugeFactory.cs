using Majik.Core.Costs;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Toxic Deluge (Commander 2013, {2}{B}).
///
/// Sorcery. Oracle text (Scryfall):
///   "As an additional cost to cast this spell, pay X life.
///    All creatures get -X/-X until end of turn."
///
/// ## Implementation
///
/// <see cref="Definition"/> is the live cast path. X is announced with the
/// cast (CR 601.2b) and paid as life with the spell's costs by
/// <see cref="PayXLifeAdditionalCost"/> (CR 601.2f, 601.2h, 119.4: a caster
/// with less than X life can't cast it with that X). X is not paid as mana
/// (<see cref="Majik.Core.Game.SpellDefinition.XInManaCost"/> is false). On
/// resolution <see cref="BuildResolveEffect"/> registers a
/// <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(c, -X, -X) on every creature on
/// the battlefield (layer 7c, CR 613.4; it ends in the cleanup step,
/// CR 514.2). A creature left with 0 toughness dies to the state-based
/// action (CR 704.5f), indestructible or not. The other cards of the class
/// are served by <see cref="PayXLifeSpellsFactory"/>.
///
/// CR rule references: 107.1b (X in costs / effects), 109.5 (symmetric
/// sweep), 117.5 (mana cost), 119.4 (paying life), 514.2 (EOT cleanup),
/// 601.2f (additional costs at cast time), 613.4 (continuous-effects
/// layer 7c), 704.5f (toughness 0 creature-death SBA).
/// </summary>
[CardName("Toxic Deluge")]
public static class ToxicDelugeFactory
{
    public const string CardName = "Toxic Deluge";
    public const string PrintedManaCost = "{2}{B}";

    /// <summary>
    /// Default X used when the caller doesn't supply one. Midrange
    /// wrath value — wipes most aggro / midrange creatures (toughness
    /// ≤ 5) without burning the caster down. Used by the v1 fallback;
    /// the bot / future spell-cost pipeline can override.
    /// </summary>
    public const int DefaultX = 5;

    /// <summary>
    /// Build a Toxic Deluge sorcery owned by <paramref name="owner"/>.
    /// Card shape only — the resolve effect (pay X life + -X/-X sweep)
    /// is built on demand via <see cref="BuildResolveEffect"/>.
    /// </summary>
    /// <summary>
    /// The live cast path's definition (<see cref="NamedSpellDefinitions"/>).
    /// CR 601.2b / 601.2f / 119.4 — X is announced with the cast and paid as
    /// life with the spell's costs (<see cref="PayXLifeAdditionalCost"/>), not
    /// as mana; the sweep reads the same X.
    /// </summary>
    public static Majik.Core.Game.SpellDefinition Definition(Majik.Core.CardData.SpellTemplates.SpellBindContext ctx) =>
        new(Array.Empty<string>(), HasVariableX: true, Array.Empty<Majik.Core.Players.Agents.TargetRequest>(),
            p => BuildResolveEffect(p.AllPlayers ?? new[] { ctx.Caster }, p.X ?? 0),
            AdditionalCosts: new IAdditionalCost[] { new PayXLifeAdditionalCost() })
        { XInManaCost = false };

    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build Toxic Deluge's resolve effect.
    ///
    /// Two halves, sequenced:
    /// <list type="number">
    ///   <item>If <paramref name="caster"/> is non-null, pay
    ///     <paramref name="x"/> life via
    ///     <see cref="Player.LoseLife"/> (v1 fold-into-resolve; see
    ///     class doc for the cast-time deferral). The payment is
    ///     capped to the caster's remaining life total — at zero life
    ///     the loop short-circuits, matching the engine's
    ///     <see cref="Player.LifeTotal"/> floor.</item>
    ///   <item>Register a <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(c,
    ///     -X, -X) per creature on every supplied player's battlefield
    ///     (CR 109.5 — symmetric sweep). EOT cleanup is handled by the
    ///     shared layer-system expiry (CR 514.2).</item>
    /// </list>
    /// </summary>
    /// <param name="allPlayers">All players whose battlefields should be
    /// swept. Typically <c>Game.Players</c>.</param>
    /// <param name="caster">The casting player who pays X life. When
    /// null, the life payment is skipped (shape-only tests — sweep
    /// still applies).</param>
    /// <param name="x">The chosen X — magnitude of the life payment AND
    /// the -X/-X sweep. Must be non-negative; defaults to
    /// <see cref="DefaultX"/>.</param>
    public static IReadOnlyList<IEffect> BuildResolveEffect(
        IReadOnlyList<Player> allPlayers,
        int x = DefaultX)
    {
        ArgumentNullException.ThrowIfNull(allPlayers);
        if (x < 0)
            throw new ArgumentOutOfRangeException(nameof(x),
                "Toxic Deluge X must be non-negative (CR 107.1b — X in costs).");

        return new IEffect[]
        {
            new Effect(
                $"{CardName}: all creatures -{x}/-{x} EOT",
                () =>
                {
                    // ---------------------------------------------------------
                    // Step 2 — symmetric -X/-X sweep (CR 109.5 + CR 613.4).
                    // Same shape every -N/-N sweep uses; EOT cleanup runs
                    // through the shared layer-system expiry (CR 514.2).
                    // ---------------------------------------------------------
                    using var change = Majik.Core.Primitives.Fx.ChangeTogether(allPlayers);
                    foreach (var pl in allPlayers)
                    {
                        foreach (var c in pl.Zones.Battlefield.GetCards().Creatures().ToList())
                        {
                            if (c.ActiveEffects != null)
                            {
                                c.ActiveEffects.Register(
                                    PtEffects.PumpUntilEndOfTurn(c, -x, -x));
                            }
                        }
                    }
                }),
        };
    }
}
