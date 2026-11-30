using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.CardData.SpellTemplates.Templates.Damage;

internal static class DamageSpellFactory
{
    /// <summary>
    /// Publish a generic <see cref="DamageDealtEvent"/> for spell-source
    /// damage (CR 119) so the portal can animate per-target damage pings.
    /// CR 120.2 — the source of the damage is the spell: the card of the spell
    /// resolving on <paramref name="stack"/> (the effect runs during its
    /// resolution, CR 608.2). <paramref name="caster"/> is the source only
    /// when no resolving spell is known (a direct effect call with no stack).
    /// </summary>
    internal static void EmitDamageDealt(
        IEventBus? bus, Player? caster, Majik.Core.Stack.Stack? stack, object target, int amount)
    {
        if (bus == null || caster == null || amount <= 0) return;
        var source = (stack?.CurrentlyResolving as Majik.Core.Spells.ISpell)?.Card;
        if (source != null) caster = null;
        switch (target)
        {
            case Creature c:
                bus.Publish(new DamageDealtEvent(
                    sourceCard: source, sourcePlayer: caster,
                    targetCard: c, targetPlayer: null,
                    amount: amount, damageType: DamageType.Spell));
                break;
            case Planeswalker pw:
                bus.Publish(new DamageDealtEvent(
                    sourceCard: source, sourcePlayer: caster,
                    targetCard: pw, targetPlayer: null,
                    amount: amount, damageType: DamageType.Spell));
                break;
            case Player p:
                bus.Publish(new DamageDealtEvent(
                    sourceCard: source, sourcePlayer: caster,
                    targetCard: null, targetPlayer: p,
                    amount: amount, damageType: DamageType.Spell));
                break;
        }
    }

    /// <summary>
    /// Push a spell-source damage intent through the ReplacementBus (when
    /// available) before committing it. Returns the final amount; 0 means
    /// the intent was cancelled or zeroed and the caller should skip the
    /// state mutation entirely.
    ///
    /// CR 120.1 / 609.7 — the source of the damage is the spell: the card of
    /// the spell resolving on <paramref name="stack"/>, so a replacement keyed
    /// on the source's colour, type or controller (protection, "prevent all
    /// damage from red sources", Soul-Scar Mage) reads the spell.
    /// <paramref name="fallbackSource"/> (the caster) is used only when no
    /// spell is resolving (a direct effect call with no stack).
    /// </summary>
    internal static int Filter(
        ReplacementBus? bus, Majik.Core.Stack.Stack? stack, object fallbackSource, object target, int n)
    {
        if (bus == null) return n;
        var source = (object?)(stack?.CurrentlyResolving as Majik.Core.Spells.ISpell)?.Card ?? fallbackSource;
        var intent = target switch
        {
            Creature c => new DamageIntent(source, n, TargetCreature: c),
            Planeswalker pw => new DamageIntent(source, n, TargetPlaneswalker: pw),
            Player pl => new DamageIntent(source, n, TargetPlayer: pl),
            _ => null,
        };
        if (intent == null) return n;
        var replaced = bus.Apply(intent);
        return replaced?.Amount ?? 0;
    }

    /// <summary>
    /// #3538 — one spell's damage to one target, the way the damage
    /// templates deal it: through the game's replacement bus as a
    /// <see cref="DamageIntent"/> whose source is the resolving spell's card
    /// (CR 120.1, 609.7: prevention, protection and damage modifiers read
    /// it), then a <see cref="DamageDealtEvent"/>. Returns the damage dealt.
    /// A player who has left the game is dealt none (CR 800.4a).
    /// When #3991 makes <c>Fx.DealDamage*</c> apply the bus itself, drop the
    /// <see cref="Filter"/> call here: the bus applies once per damage event
    /// (guarded by <c>LavaSpike_ItsDamage_GoesThroughTheBusOnce_WithItsCardAsTheSource</c>).
    /// </summary>
    internal static int Deal(
        ReplacementBus? replacements, Majik.Core.Stack.Stack? stack, IEventBus? bus,
        Player? caster, object target, int n)
    {
        if (n <= 0) return 0;
        if (target is Player { HasLost: true }) return 0;
        var amount = Filter(replacements, stack, (object?)caster ?? target, target, n);
        if (amount <= 0) return 0;
        Majik.Core.Primitives.Fx.DealDamageAny(target, amount);
        EmitDamageDealt(bus, caster, stack, target, amount);
        return amount;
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
                    new Effect($"you gain {gain} life", () => Majik.Core.Primitives.Fx.GainLife(caster, gain)),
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
        TargetRequests: new[] { new TargetRequest("any target", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"deal {n}", () =>
            {
                var amount = Filter(replacements, stack, (object?)caster ?? target, target, n);
                if (amount <= 0) return;
                Majik.Core.Primitives.Fx.DealDamageAny(target, amount);
                EmitDamageDealt(bus, caster, stack, target, amount);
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
        TargetRequests: new[] { new TargetRequest("target player", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"deal {n} to player", () =>
            {
                if (target is not Player player) return;
                // CR 800.4a / 104.3a — a player who has already left the game
                // can't be dealt damage; LoseLife would throw on a lost player.
                if (player.HasLost) return;
                var amount = Filter(replacements, stack, (object?)caster ?? target, player, n);
                if (amount <= 0) return;
                player.LoseLife(amount);
                EmitDamageDealt(bus, caster, stack, player, amount);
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
                    foreach (var damaged in named.SelectDamaged(caster, p, ctx.Game?.TurnState))
                    {
                        Majik.Core.Primitives.Fx.DealDamageAny(damaged, x);
                    }
                }) };
            });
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
                foreach (var damaged in named.SelectDamaged(caster, p, ctx.Game?.TurnState))
                {
                    Majik.Core.Primitives.Fx.DealDamageAny(damaged, n);
                }
            }) });
    }

    internal static SpellDefinition EachOpponentLosesLifeSpell(int n, Player caster) => new(
        Modes: Array.Empty<string>(), HasVariableX: false,
        TargetRequests: Array.Empty<TargetRequest>(),
        EffectFactory: p => new IEffect[] { new Effect($"each opp loses {n}", () =>
        {
            // CR 109 — iterate every non-caster player from the chosen params'
            // AllPlayers snapshot (plumbed in via SpellCastFlow). Without it
            // (legacy callers that build ChosenSpellParams manually) the
            // effect is a no-op rather than throwing — preserves prior
            // behaviour while the production cast path now does the right
            // thing. Used by Boltwave, Pyrohemia, etc.
            var allPlayers = p.AllPlayers;
            if (allPlayers == null) return;
            foreach (var pl in allPlayers)
            {
                if (ReferenceEquals(pl, caster)) continue;
                // CR 800.4a — a player who has left the game can't lose life.
                if (pl.HasLost) continue;
                pl.LoseLife(n);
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
        TargetRequests: new[] { new TargetRequest("target creature", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            return new IEffect[] { new Effect($"deal {n} to creature", () =>
            {
                if (target is not Creature creature) return;
                var amount = Filter(replacements, stack, (object?)caster ?? creature, creature, n);
                if (amount <= 0) return;
                creature.TakeDamage(amount);
                EmitDamageDealt(bus, caster, stack, creature, amount);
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
        TargetRequests: new[] { new TargetRequest("any target", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            var x = p.X ?? 0;
            return new IEffect[] { new Effect($"deal X={x}", () =>
            {
                var amount = Filter(replacements, stack, (object?)caster ?? target, target, x);
                if (amount <= 0) return;
                Majik.Core.Primitives.Fx.DealDamageAny(target, amount);
                EmitDamageDealt(bus, caster, stack, target, amount);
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
        TargetRequests: new[] { new TargetRequest("target creature", 1, 1, Array.Empty<object>()) },
        EffectFactory: p =>
        {
            var target = resolver(p.Targets[0][0]);
            var x = p.X ?? 0;
            return new IEffect[] { new Effect($"deal X={x} to creature", () =>
            {
                if (target is not Creature creature) return;
                var amount = Filter(replacements, stack, (object?)caster ?? creature, creature, x);
                if (amount <= 0) return;
                creature.TakeDamage(amount);
                EmitDamageDealt(bus, caster, stack, creature, amount);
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
        TargetRequests: new[] { new TargetRequest("any target", 1, maxTargets, Array.Empty<object>()) },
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

            return new IEffect[] { new Effect($"deal {n} divided among {slots.Count}", () =>
            {
                if (slots.Count == 0 || n <= 0) return;
                for (int i = 0; i < slots.Count; i++)
                {
                    var share = perSlot[i];
                    if (share <= 0) continue;
                    var target = resolver(slots[i]);
                    if (target is null) continue; // illegal at resolution (CR 608.2b)
                    var amount = Filter(replacements, stack, (object?)caster ?? target, target, share);
                    if (amount <= 0) continue;
                    Majik.Core.Primitives.Fx.DealDamageAny(target, amount);
                    EmitDamageDealt(bus, caster, stack, target, amount);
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
        TargetRequests: new[] { new TargetRequest(description, min, max, Array.Empty<object>(), BotIntent.Burn) },
        EffectFactory: p =>
        {
            var slots = p.Targets.Count > 0 ? p.Targets[0] : Array.Empty<object>();
            return new IEffect[] { new Effect($"deal {n} to each of {slots.Count} targets", () =>
            {
                foreach (var slot in slots)
                {
                    var target = resolver(slot);
                    if (target is null) continue; // illegal at resolution (CR 608.2b)
                    var amount = Filter(replacements, stack, (object?)caster ?? target, target, n);
                    if (amount <= 0) continue;
                    Majik.Core.Primitives.Fx.DealDamageAny(target, amount);
                    EmitDamageDealt(bus, caster, stack, target, amount);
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
        EffectFactory: p => new IEffect[] { new Effect($"each player takes {n}", () =>
        {
            var all = p.AllPlayers;
            // CR 800.4a / 104.3a — skip players who have already left the game;
            // LoseLife throws on a lost player.
            if (all == null) { if (!caster.HasLost) caster.LoseLife(n); return; }
            foreach (var pl in all) if (!pl.HasLost) pl.LoseLife(n);
        }) });
}
