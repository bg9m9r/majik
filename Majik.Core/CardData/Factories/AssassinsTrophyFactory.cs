using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Assassin's Trophy (Guilds of Ravnica, {B}{G}).
///
/// Instant. Oracle text:
///   "Destroy target permanent an opponent controls. Its controller
///    searches their library for a basic land card, puts it onto the
///    battlefield, then shuffles."
///
/// ## Implemented (v1)
/// - Instant shape, mana cost {B}{G}, owner / controller.
/// - <b>Destroy target permanent an opponent controls</b> — a single
///   1..1 "target permanent an opponent controls"
///   <see cref="TargetRequest"/> (CR 115.1). v1 sets
///   <c>LegalCandidates</c> to empty (no choose-time filter); the
///   "opponent controls" constraint is enforced at resolve time
///   (CR 608.2b — if the target's controller is the same as the caster
///   at resolution, the spell does nothing).
/// - <b>Its controller may search for a basic land card</b> — destroy
///   (CR 701.8) and search (CR 701.23) resolve through
///   <see cref="Majik.Core.Zones.LandSearchRider"/>; the land enters untapped.
///
/// ## Deferred (v1 gaps)
/// - <b>Resolve-time opponent check</b>: if the target's controller has
///   changed (e.g. control-effect) to the caster by the time the spell
///   resolves, the spell does nothing (CR 608.2b target legality).
/// </summary>
[CardName("Assassin's Trophy")]
public static class AssassinsTrophyFactory
{
    public const string CardName = "Assassin's Trophy";
    public const string PrintedManaCost = "{B}{G}";

    /// <summary>
    /// Construct the Assassin's Trophy card shape (Instant, {B}{G}).
    /// Resolve behaviour is built on demand via
    /// <see cref="BuildSpellDefinition"/>.
    /// </summary>
    public static Instant Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Instant(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the <see cref="SpellDefinition"/> used when Assassin's Trophy
    /// is cast. Single 1..1 "target permanent an opponent controls" request;
    /// on resolution:
    /// <list type="number">
    ///   <item>Confirms the target is still on the battlefield and is
    ///     controlled by an opponent of <paramref name="caster"/>
    ///     (CR 608.2b target-legality / opponent check).</item>
    ///   <item>Destroys the target; its controller may search for a basic
    ///     land card (<see cref="Majik.Core.Zones.LandSearchRider"/>).</item>
    /// </list>
    /// </summary>
    /// <param name="caster">The player casting Assassin's Trophy. Used at
    /// resolve time to enforce the "opponent controls" constraint
    /// (CR 608.2b).</param>
    /// <param name="resolver">Resolves the raw target token to a live
    /// engine object (chosen target → live game object).</param>
    public static SpellDefinition BuildSpellDefinition(
        Player caster,
        Func<object, object> resolver)
    {
        ArgumentNullException.ThrowIfNull(caster);
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                new TargetRequest(
                    "target permanent an opponent controls",
                    1, 1,
                    Array.Empty<object>(),
                    BotIntent.Removal),
            },
            EffectFactory: chosen =>
            {
                var raw = resolver(chosen.Targets[0][0]);
                return new IEffect[]
                {
                    new Effect(
                        $"{CardName}: destroy target permanent + basic-land tutor",
                        async ctx =>
                        {
                            if (raw is not Permanent target) return;

                            // CR 608.2b — resolution-time legality check.
                            if (target.Zone != ZoneType.Battlefield) return;

                            // Opponent-controls check: if the target's
                            // controller is the same player as the caster
                            // at resolution, the spell does nothing
                            // (CR 608.2b target-legality / last-known info).
                            var targetController = target.Controller ?? target.Owner;
                            if (targetController == caster) return;

                            // CR 701.8 — destroy, then "its controller may search
                            // their library for a basic land card, put it onto the
                            // battlefield, then shuffle" (untapped).
                            await Majik.Core.Zones.LandSearchRider.BasicLandCard
                                .DestroyThenSearchAsync(ctx, target, CardName)
                                .ConfigureAwait(false);
                        }),
                };
            });
    }
}
