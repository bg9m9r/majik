using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Spellskite (New Phyrexia, {2}).
///
/// Artifact Creature — Horror 0/4. Oracle text:
///   "{U/P}: Change a target of target spell or ability to this
///    creature.
///    ({U/P} can be paid with either {U} or 2 life.)"
///
/// CR 107.4f / 118.8 — Phyrexian mana symbols may be paid with one mana
/// of the listed colour OR 2 life. CR 114.6 — changing targets.
///
/// ## Implemented (v1)
///
/// One <see cref="ActivatedAbility"/> costing {U/P}: the payment asks whether
/// {U} or 2 life pays it, as for any Phyrexian symbol.
///
/// When the chosen target
/// is a <see cref="Spell"/> with exactly one entry in
/// <see cref="Spell.ChosenTargets"/>, rewrite that entry to the Spellskite
/// itself. Multi-target spells (ChosenTargets.Count != 1) are rejected at
/// resolution as a no-op (CR 608.2b — illegal target → effect does
/// nothing). Same lossy-stub caveat as
/// <see cref="Majik.Core.Services.SpellRedirector"/>: the pre-built
/// effect closures captured by the redirected spell already baked in
/// their original target, so v1 only rewrites the spell's
/// <see cref="Spell.ChosenTargets"/> bookkeeping (visible to CR 608.2b
/// legality recheck) without flipping the actual damage / counter /
/// destroy landing site. A future revision of <c>CastPipeline</c>
/// + <see cref="StackResolver"/> can promote the v1 stub into real
/// semantics without touching this factory.
///
/// ## Deferred (v1 gaps)
///
/// - <b>Ability targets</b>: Spellskite's printed clause is "target spell
///   or ability". v1 only supports redirecting
///   spells — the engine's <see cref="ActivatedAbility"/> / triggered-
///   ability surface doesn't yet carry an editable "chosen targets" slot
///   parallel to <see cref="Spell.ChosenTargets"/>. Same gap as the
///   Deflection / Imp's Mischief / Shunt / Swerve binding in
///   <see cref="Majik.Core.CardData.SpellTemplates.Templates.Bespoke.RedirectTemplate"/>.
/// </summary>
[CardName("Spellskite")]
public static class SpellskiteFactory
{
    public const string CardName = "Spellskite";
    public const string PrintedManaCost = "{2}";
    public const int Power = 0;
    public const int Toughness = 4;

    /// <summary>Construct Spellskite — Artifact Creature — Horror 0/4 {2}.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Phyrexian, CardSubtype.Horror });

        // CR 301.1 / 302.1 — Artifact Creature: additively flag the
        // Artifact type so HasType-based lookups + colour identity see
        // both types (mirrors Wurmcoil Engine / Walking Ballista).
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);

        card.AddAbility(BuildRedirectAbility(card, owner, new ICost[] { new ManaCostCost("{U/P}") }));

        return card;
    }

    /// <summary>
    /// Build one redirect <see cref="ActivatedAbility"/> with the supplied
    /// cost list. Effect: on resolve, if the chosen target is a
    /// <see cref="Spell"/> with exactly one entry in
    /// <see cref="Spell.ChosenTargets"/>, rewrite that entry to
    /// <paramref name="spellskite"/>. Multi-target spells (or any other
    /// chosen target shape) resolve as a no-op (CR 608.2b).
    /// </summary>
    private static ActivatedAbility BuildRedirectAbility(
        Permanent spellskite,
        Player controller,
        ICost[] costs)
    {
        ActivatedAbility? ability = null;

        var effect = new Effect(
            $"{CardName}: redirect target single-target spell to {CardName}",
            rc =>
            {
                if (ability == null) return ValueTask.CompletedTask;
                if (ability.ChosenTargets.Count == 0
                    || ability.ChosenTargets[0].Count == 0) return ValueTask.CompletedTask;

                var picked = ability.ChosenTargets[0][0];
                if (picked is not Spell spell) return ValueTask.CompletedTask;
                // CR 114.6 / Spellskite-specific clause — only redirect a
                // spell with a SINGLE target. Multi-target picks are
                // ineligible → no-op (CR 608.2b).
                if (spell.ChosenTargets.Count != 1) return ValueTask.CompletedTask;

                // CR 115.7 — only if Spellskite is a legal target for it: with
                // the live game, one the spell's target request offers.
                spell.TryRedirectTarget(0, spellskite, rc.Game);
                return ValueTask.CompletedTask;
            });

        ability = new ActivatedAbility(
            source: spellskite,
            controller: controller,
            costs: costs,
            effects: new IEffect[] { effect },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target spell or ability"), BotIntent.Protection),
            });

        return ability;
    }
}
