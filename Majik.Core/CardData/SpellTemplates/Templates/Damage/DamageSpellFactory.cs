using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Services;

namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

internal static class DamageSpellFactory
{
    /// <summary>
    /// #3991 — deal spell damage through the one damage funnel
    /// (<see cref="DamageFunnel"/>): the intent goes through the
    /// ReplacementBus once and is dealt. Returns the damage dealt; 0 means it
    /// was prevented and the caller skips its event.
    ///
    /// CR 120.1 / 609.7 — the source of the damage is the spell: the card of
    /// the spell resolving on <paramref name="stack"/>, else the source of the
    /// object resolving now, so a replacement keyed on the source's colour,
    /// type or controller (protection, "prevent all damage from red sources",
    /// Soul-Scar Mage) reads the spell. <paramref name="fallbackSource"/> (the
    /// caster) is used only when nothing is resolving (a direct effect call).
    /// </summary>
    internal static int Deal(
        ReplacementBus? bus, Majik.Core.Stack.Stack? stack, object fallbackSource, object target, int n,
        IEventBus? events = null)
    {
        var source = (object?)(stack?.CurrentlyResolving as Majik.Core.Spells.ISpell)?.Card
            ?? DamageSourceScope.SourceOf(DamageSourceScope.Current)
            ?? fallbackSource;
        return DamageFunnel.Deal(target, n, source, bus: bus, events: events, spell: true);
    }

    /// <summary>
    /// #3538 — one spell's damage to one target, the way the damage
    /// templates deal it: through the game's replacement bus as a
    /// <see cref="DamageIntent"/> whose source is the resolving spell's card
    /// (CR 120.1, 609.7: prevention, protection and damage modifiers read
    /// it), then a <see cref="DamageDealtEvent"/>. Returns the damage dealt.
    /// A player who has left the game is dealt none (CR 800.4a). Dealt through
    /// the one damage funnel (#3991), which applies the bus once and publishes
    /// the one event (guarded by
    /// <c>LavaSpike_ItsDamage_GoesThroughTheBusOnce_WithItsCardAsTheSource</c>).
    /// </summary>
    internal static int Deal(
        ReplacementBus? replacements, Majik.Core.Stack.Stack? stack, IEventBus? bus,
        Player? caster, object target, int n)
    {
        if (n <= 0) return 0;
        if (target is Player { HasLost: true }) return 0;
        return Deal(replacements, stack, (object?)caster ?? target, target, n, bus);
    }

    /// <summary>
    /// "... and you gain N life" after a damage clause (Lightning Helix,
    /// Sacred Fire, Pharika's Cure): <paramref name="definition"/> with its
    /// caster gaining N (or X) life after the damage, through the player's
    /// replacement bus (CR 119.3, 119.7: a "can't gain life" effect stops the
    /// gain, not the damage). The amount is fixed by the text, not by the
    /// damage dealt. Unchanged when the text has no such clause.
    /// </summary>
    internal static SpellDefinition AndYouGainLife(
        SpellDefinition definition, Player caster, IReadOnlyDictionary<string, string> @params)
    {
        if (!@params.TryGetValue("gain", out var raw)) return definition;
        var fixedAmount = string.Equals(raw, "x", StringComparison.OrdinalIgnoreCase)
            ? (int?)null : SpellTemplateHelpers.WordToInt(raw);
        return definition with
        {
            EffectFactory = p =>
            {
                var gain = fixedAmount ?? p.X ?? 0;
                var effects = new List<IEffect>(definition.EffectFactory(p))
                {
                    Effect.WithContext($"you gain {gain} life", rc => Majik.Core.Primitives.Fx.GainLife(rc.YouOf(caster), gain)),
                };
                return effects;
            },
        };
    }

    internal static SpellDefinition DamageAnySpell(int n, Func<object, object> resolver) =>
        DamageAnySpell(n, resolver, replacements: null, caster: null, bus: null);

    internal static SpellDefinition DamageAnySpell(
        int n, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster) =>
        DamageAnySpell(n, resolver, replacements, caster, bus: null);

    internal static SpellDefinition DamageAnySpell(
        int n, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.AnyTarget()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { Effect.WithContext($"deal {n}", rc =>
            {
                var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? target, target, n, events: bus);
                if (amount <= 0) return;
            }) };
        });

    internal static SpellDefinition DamagePlayerSpell(int n, Func<object, object> resolver) =>
        DamagePlayerSpell(n, resolver, replacements: null, caster: null, bus: null);

    internal static SpellDefinition DamagePlayerSpell(
        int n, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster) =>
        DamagePlayerSpell(n, resolver, replacements, caster, bus: null);

    internal static SpellDefinition DamagePlayerSpell(
        int n, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Player()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { Effect.WithContext($"deal {n} to player", rc =>
            {
                if (target is not Player player) return;
                // CR 800.4a / 104.3a — a player who has already left the game
                // can't be dealt damage; LoseLife would throw on a lost player.
                if (player.HasLost) return;
                var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? target, player, n, events: bus);
                if (amount <= 0) return;
            }) };
        });

    // #4005 — each creature on the battlefield that the text names, whoever
    // controls it. The damage itself is dealt as before.
    internal static SpellDefinition DealsXDamageEachCreatureSpell(Player caster, SweepDescription? who = null)
    {
        var named = who ?? SweepDescription.Every;
        return new(
            Modes: Array.Empty<string>(), HasVariableX: true,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: p =>
            {
                var x = p.X ?? 0;
                return new IEffect[] { Effect.WithContext($"deal X={x} to each {named.Text}", ctx =>
                {
                    // "... and each player" / "and each planeswalker" too.
                    using var change = Fx.ChangeTogether(ctx);
                    foreach (var damaged in named.SelectDamaged(ctx.YouOf(caster), p, ctx.Game?.TurnState))
                    {
                        Majik.Core.Primitives.Fx.DealDamageAny(damaged, x);
                    }
                }) };
            })
        {
            // #4318 — X = 0 deals nothing, and neither does a sweep with nothing to hit.
            WouldChangeSomething = probe => probe.X is not 0 && named.NamesAnyDamaged(probe),
        };
    }

    internal static SpellDefinition DealsDamageEachCreatureSpell(int n, Player caster, SweepDescription? who = null)
    {
        var named = who ?? SweepDescription.Every;
        return new(
            Modes: Array.Empty<string>(), HasVariableX: false,
            TargetRequests: Array.Empty<TargetRequest>(),
            EffectFactory: p => new IEffect[] { Effect.WithContext($"deal {n} to each {named.Text}", ctx =>
            {
                // #4005 — each creature on the battlefield that the text names,
                // whoever controls it (the cast flow stamps every player on
                // ChosenSpellParams).
                // "... and each player" / "and each planeswalker" too.
                using var change = Fx.ChangeTogether(ctx);
                foreach (var damaged in named.SelectDamaged(ctx.YouOf(caster), p, ctx.Game?.TurnState))
                {
                    Majik.Core.Primitives.Fx.DealDamageAny(damaged, n);
                }
            }) })
        {
            // #4318 — Pyroclasm on a board with no creature.
            WouldChangeSomething = probe => n > 0 && named.NamesAnyDamaged(probe),
        };
    }

    internal static SpellDefinition EachOpponentLosesLifeSpell(int n, Player caster, bool damage = false) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { Effect.WithContext($"each opp loses {n}", rc =>
        {
            // CR 109 — iterate every non-caster player from the chosen params'
            // AllPlayers snapshot (plumbed in via SpellCastFlow). Without it
            // (legacy callers that build ChosenSpellParams manually) the
            // effect is a no-op rather than throwing — preserves prior
            // behaviour while the production cast path now does the right
            // thing. Used by Boltwave, Pyrohemia, etc.
            var allPlayers = p.AllPlayers;
            if (allPlayers == null) return;
            var you = rc.YouOf(caster);
            using var change = Fx.ChangeTogether(rc);
            foreach (var pl in ApnapOrdering.PlayersThisTurn(allPlayers))
            {
                if (ReferenceEquals(pl, you)) continue;
                // CR 800.4a — a player who has left the game can't lose life.
                if (pl.HasLost) continue;
                // #3991 — "deals N damage to each opponent" is damage, through
                // the funnel; "loses N life" is life loss (CR 119.3, 120.3).
                if (damage) Majik.Core.Primitives.Fx.DealDamage(pl, n);
                else Fx.LoseLife(pl, n);
            }
        }) });

    internal static SpellDefinition DamageCreatureSpell(int n, Func<object, object> resolver) =>
        DamageCreatureSpell(n, resolver, replacements: null, caster: null, bus: null);

    internal static SpellDefinition DamageCreatureSpell(
        int n, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster) =>
        DamageCreatureSpell(n, resolver, replacements, caster, bus: null);

    internal static SpellDefinition DamageCreatureSpell(
        int n, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { Effect.WithContext($"deal {n} to creature", rc =>
            {
                // CR 205.1b / 613.1d — a creature by current type (#4348).
                if (target is not Permanent creature || !creature.IsEffectivelyCreature()) return;
                var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? creature, creature, n, events: bus);
                if (amount <= 0) return;
            }) };
        });

    internal static SpellDefinition DealsXAnyTargetSpell(Func<object, object> resolver) =>
        DealsXAnyTargetSpell(resolver, replacements: null, caster: null, bus: null);

    internal static SpellDefinition DealsXAnyTargetSpell(
        Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster) =>
        DealsXAnyTargetSpell(resolver, replacements, caster, bus: null);

    internal static SpellDefinition DealsXAnyTargetSpell(
        Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: true,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.AnyTarget()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            var x = p.X ?? 0;
            return new IEffect[] { Effect.WithContext($"deal X={x}", rc =>
            {
                var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? target, target, x, events: bus);
                if (amount <= 0) return;
            }) };
        });

    internal static SpellDefinition DealsXCreatureSpell(Func<object, object> resolver) =>
        DealsXCreatureSpell(resolver, replacements: null, caster: null, bus: null);

    internal static SpellDefinition DealsXCreatureSpell(
        Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster) =>
        DealsXCreatureSpell(resolver, replacements, caster, bus: null);

    internal static SpellDefinition DealsXCreatureSpell(
        Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: true,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Creature()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            var x = p.X ?? 0;
            return new IEffect[] { Effect.WithContext($"deal X={x} to creature", rc =>
            {
                // CR 205.1b / 613.1d — a creature by current type (#4348).
                if (target is not Permanent creature || !creature.IsEffectivelyCreature()) return;
                var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? creature, creature, x, events: bus);
                if (amount <= 0) return;
            }) };
        });

    /// <summary>
    /// "~ deals N damage divided as you choose among up to <c>maxTargets</c>
    /// targets" — Arc Lightning (3 / up to 3 creatures), Chandra's Pyrohelix
    /// (2 / up to 2), Boulderfall (5 / any number), etc.
    /// <para>
    /// V1 lossy: we accept 1..maxTargets distinct targets and split N as
    /// evenly as possible across them (excess goes to the first). The real
    /// rule lets the caster pick the distribution at cast time, but the
    /// even-split is a reasonable default for the bot and is the only
    /// behaviour reachable without a target-distribution UI.
    /// </para>
    /// <para>
    /// <paramref name="targetType"/> selects whether the targets are
    /// creatures, players, or any. Defaults to "any target" since most
    /// divided-damage spells in Modern accept any-target.
    /// </para>
    /// </summary>
    internal static SpellDefinition DamageDividedAmongAnyTargetsSpell(
        int n, int maxTargets, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target("any target", 1, maxTargets)) },
        // CR 601.2d — declare the divide-damage announcement so SpellCastFlow
        // prompts the caster for the per-target split at cast time and records
        // it on ChosenSpellParams.DamageDivision. The EffectFactory below reads
        // that split (falling back to an even split only when no division was
        // announced, e.g. a single legal target or a non-prompting call site).
        DamageDivision: new DamageDivisionSpec(n, TargetSlotIndex: 0),
        EffectFactory: p =>
        {
            var slots = p.Targets.Count > 0 ? p.Targets[0] : Array.Empty<object>();
            // CR 601.2d — map the caster's announced split (keyed by the chosen
            // target's position in the divided slot, CR 119.4) onto each slot
            // position, so a slot that became an illegal target at resolution is
            // simply skipped without shifting the others' amounts. Falls back to
            // an even split when no division was announced.
            var announced = p.DamageDivisionOrEmpty;
            var perSlot = new int[slots.Count];
            if (announced.Count > 0)
            {
                foreach (var alloc in announced)
                {
                    if (alloc.TargetSlotPosition >= 0 && alloc.TargetSlotPosition < perSlot.Length)
                    {
                        perSlot[alloc.TargetSlotPosition] = alloc.Amount;
                    }
                }
            }
            else
            {
                // No division announced — degenerate to the historical even
                // split (remainder front-loaded) over the chosen slots.
                var fallback = Players.Agents.DamageDivisionDefaults.EvenSplit(n, slots.Count);
                for (var i = 0; i < perSlot.Length; i++) perSlot[i] = fallback[i];
            }

            return new IEffect[] { Effect.WithContext($"deal {n} divided among {slots.Count}", rc =>
            {
                if (slots.Count == 0 || n <= 0) return;
                using var change = Fx.ChangeTogether(rc.Controller ?? caster);
                for (int i = 0; i < slots.Count; i++)
                {
                    var share = perSlot[i];
                    if (share <= 0) continue;
                    var target = resolver(slots[i]);
                    if (target is null) continue; // illegal at resolution (CR 608.2b)
                    var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? target, target, share, events: bus);
                    if (amount <= 0) continue;
                }
            }) };
        });

    /// <summary>
    /// "~ deals N damage to each of one or two targets" (Prismari Charm):
    /// one request for <paramref name="min"/> to <paramref name="max"/>
    /// different targets (CR 115.4 — "targets" with no noun is any target;
    /// CR 601.2c), and each target still legal as it resolves takes N
    /// (CR 608.2b). Nothing is divided.
    /// </summary>
    internal static SpellDefinition DamageEachTargetSpell(
        int n, int min, int max, string description, Func<object, object> resolver,
        ReplacementBus? replacements, Player? caster, IEventBus? bus,
        Majik.Core.Stack.Stack? stack = null) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: new[] { TargetRequest.For(TargetSpec.Target(description, min: min, max: max), BotIntent.Burn) },
        EffectFactory: p =>
        {
            var slots = p.Targets.Count > 0 ? p.Targets[0] : Array.Empty<object>();
            return new IEffect[] { Effect.WithContext($"deal {n} to each of {slots.Count} targets", rc =>
            {
                using var change = Fx.ChangeTogether(rc.Controller ?? caster);
                foreach (var slot in slots)
                {
                    var target = resolver(slot);
                    if (target is null) continue; // illegal at resolution (CR 608.2b)
                    var amount = Deal(replacements, stack, (object?)(caster is null ? null : rc.YouOf(caster)) ?? target, target, n, events: bus);
                    if (amount <= 0) continue;
                }
            }) };
        });

    /// <summary>
    /// "~ deals N damage to each player" — Flame Rift family. Hits every
    /// player including the caster (CR 109.5 — "each player" is inclusive).
    /// </summary>
    internal static SpellDefinition DamageEachPlayerSpell(int n, Player caster) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { Effect.WithContext($"each player takes {n}", rc =>
        {
            var all = p.AllPlayers;
            // CR 800.4a / 104.3a — skip players who have already left the game;
            // LoseLife throws on a lost player.
            if (all == null) { Majik.Core.Primitives.Fx.DealDamage(rc.YouOf(caster), n); return; }
            using var change = Fx.ChangeTogether(rc);
            foreach (var pl in Majik.Core.Services.ApnapOrdering.PlayersThisTurn(all)) Majik.Core.Primitives.Fx.DealDamage(pl, n);
        }) });
}
