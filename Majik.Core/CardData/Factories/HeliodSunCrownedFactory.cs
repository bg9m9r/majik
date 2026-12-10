using Majik.Core.ValueObjects;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Heliod, Sun-Crowned — {2}{W} Legendary Enchantment Creature — God 5/5.
/// "Indestructible
///  As long as your devotion to white is less than five, Heliod isn't a creature.
///  Whenever you gain life, put a +1/+1 counter on target creature or
///  enchantment you control.
///  {1}{W}: Another target creature gains lifelink until end of turn."
///
/// The devotion line is a layer 4 effect that holds while Heliod is on the
/// battlefield (CR 205.3d, 613.1d, 700.5). Both effects check their target
/// again as they resolve (CR 608.2b); "another" is measured against the
/// resolving source.
/// </summary>
[CardName("Heliod, Sun-Crowned")]
public static class HeliodSunCrownedFactory
{
    public const string CardName = "Heliod, Sun-Crowned";
    public const string PrintedManaCost = "{2}{W}";
    public const int Power = 5;
    public const int Toughness = 5;
    public const string LifelinkActivationCost = "{1}{W}";
    public const int DevotionToWhiteThreshold = 5;

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => TypeEffects.NotACreatureWhile(
            card, ObjectFilter.YourDevotionBelow(DevotionToWhiteThreshold, ManaColor.White)));
        return card;
    }

    /// <summary>The card with no game: the devotion ability applies to nothing.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.God });
        Permanent abilitySource = card;

        // Multi-type: Heliod is both an Enchantment AND a Creature.
        // CR 301.1 / 302.1 — additive type via Card.AddCardType (same
        // pattern as Esika's Chariot's Artifact + Creature shape).
        card.AddCardType(CardType.Enchantment);

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Indestructible (CR 702.12) — marker only; SBA reads via
        // CombatAbilities.HasIndestructible (same wiring shape as
        // Avacyn / The One Ring / Ulamog).
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Indestructible", card, owner));

        // ----------------------------------------------------------------
        // Lifegain triggered ability — CR 119.3 / 603.6a.
        //   "Whenever you gain life, put a +1/+1 counter on target
        //    creature or enchantment you control."
        // Wired via Triggers.OnLifeGainedByPlayer — fires on
        // LifeChangedEvent filtered to Heliod's controller AND
        // strictly-positive deltas (NewLife > PreviousLife). Resolution
        // recheck (CR 608.2b): chosen target is still on the controller's
        // battlefield and is still either a Creature or an Enchantment.
        // ----------------------------------------------------------------
        TriggeredAbility? lifegainTrigger = null;
        var lifegainEffect = new Effect(
            $"{CardName}: place a +1/+1 counter on target creature or enchantment you control",
            ctx =>
            {
                if (lifegainTrigger == null) return ValueTask.CompletedTask;
                var chosen = lifegainTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return ValueTask.CompletedTask;

                var raw = chosen[0][0];
                if (raw is not Permanent target) return ValueTask.CompletedTask;
                if (target.Zone != ZoneType.Battlefield) return ValueTask.CompletedTask; // CR 608.2b
                if (!ReferenceEquals(target.Controller, ctx.You(abilitySource))) return ValueTask.CompletedTask;
                if (!CurrentTypes.HasType(target, CardType.Creature)
                    && !CurrentTypes.HasType(target, CardType.Enchantment)) return ValueTask.CompletedTask;

                CountersService.Add(target, CounterType.PlusOnePlusOne, 1);
                return ValueTask.CompletedTask;
            });

        lifegainTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLifeGainedByPlayer(owner),
            effects: new IEffect[] { lifegainEffect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target creature or enchantment you control"), BotIntent.Buff),
            });

        card.AddAbility(lifegainTrigger);

        // ----------------------------------------------------------------
        // Activated ability — CR 602.
        //   "{1}{W}: Another target creature gains lifelink until end of
        //    turn."
        // Cost: ManaCostCost("{1}{W}"). "Another" enforced at resolve via
        // identity check vs source (CR 608.2b posture — same as Solitude /
        // Earthshaker Khenra's deferred choose-time filter).
        // ----------------------------------------------------------------
        ActivatedAbility? lifelinkGrantAbility = null;
        var lifelinkGrantEffect = new Effect(
            $"{CardName}: another target creature gains Lifelink until end of turn",
            ctx =>
            {
                // Read the chosen target off the live ResolutionContext (threaded
                // by ActivatedAbility.ResolveAsync from THIS resolving ability's
                // chosen targets) so a RebindTo'd (Agatha-re-homed) ability reads
                // the bearer ability's targets, not the captured original's. The
                // captured `lifelinkGrantAbility` is the ctx-less Execute()
                // fallback only.
                var chosen = ctx.ChosenTargets.Count > 0
                    ? ctx.ChosenTargets
                    : (lifelinkGrantAbility?.ChosenTargets
                        ?? (IReadOnlyList<IReadOnlyList<object>>)System.Array.Empty<IReadOnlyList<object>>());
                if (chosen.Count == 0 || chosen[0].Count == 0) return ValueTask.CompletedTask;

                var raw = chosen[0][0];
                if (raw is not Permanent target || !target.IsEffectivelyCreature()) return ValueTask.CompletedTask;
                if (target.Zone != ZoneType.Battlefield) return ValueTask.CompletedTask; // CR 608.2b

                // RE-SOURCE-SAFE (agatha-bespoke migration): "Another" is
                // measured against the live source off ResolutionContext.Source
                // (= the bearer after a RebindTo; otherwise this Heliod) rather
                // than the captured `card`, so Agatha's Soul Cauldron re-homes
                // "Another target creature" to mean "another than the BEARER"
                // (CR 707.2 / 613.1f). Falls back to the captured `card` only on
                // the ctx-less legacy Execute() path.
                var self = (ctx.Source as ICard) ?? abilitySource;
                if (ReferenceEquals(target, self)) return ValueTask.CompletedTask; // "Another"
                if (target.ActiveEffects == null) return ValueTask.CompletedTask;  // shape-only no-op

                // CR 613.1c Layer 6 — keyword grant (Lifelink), EOT-expirable.
                target.ActiveEffects.Register(
                    AbilityEffects.GrantUntilEndOfTurn(target, "Lifelink"));
                return ValueTask.CompletedTask;
            });

        lifelinkGrantAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(LifelinkActivationCost) },
            effects: new IEffect[] { lifelinkGrantEffect },
            // Agatha's Soul Cauldron re-home soundness — the "Another" check
            // reads ResolutionContext.Source, never the captured card.
            rebindSafe: true,
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("another target creature"), BotIntent.Buff),
            });

        card.AddAbility(lifelinkGrantAbility);

        return card;
    }
}
