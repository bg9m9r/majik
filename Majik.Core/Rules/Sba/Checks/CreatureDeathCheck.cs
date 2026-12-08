using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>CR 704.5f — a creature with toughness 0 or less is put into its
/// owner's graveyard; CR 704.5g / 704.5h — a creature with lethal damage, or
/// damage from a deathtouch source, is destroyed. Only the second is
/// destruction: indestructible (CR 702.12b) and destroy replacements
/// (regeneration, CR 701.15; totem armor, CR 614) apply to it and not to the
/// first (#4045).</summary>
public sealed class CreatureDeathCheck : IStateBasedActionCheck
{
    public string Name => "CreatureDeath";

    public ValueTask<bool> ExecuteAsync(SbaContext ctx) => ValueTask.FromResult(Execute(ctx));

    private static bool Execute(SbaContext ctx)
    {
        var anyExecuted = false;
        // CR 205.1b / 613.1d — every permanent that is a creature now, by its
        // layer-computed types and not by the class it was built as: a land
        // animated into a creature or a Karn-animated artifact is one, a
        // creature card with its planeswalker back face up (CR 712.8e) is not.
        // The projection is shared by the pass; iterating it while the loop
        // moves cards to the graveyard is safe (membership is fixed per pass).
        var permanents = ctx.Permanents;
        for (var i = 0; i < permanents.Count; i++)
        {
            if (TryDestroyCreature(permanents[i], ctx)) anyExecuted = true;
        }

        return anyExecuted;
    }

    /// <summary>CR 704.5f-h / 702.12 / 613.1f — put <paramref name="creature"/>
    /// into the graveyard if it is a creature with toughness 0 or less, or
    /// destroy it if it has lethal damage, no indestructible (intrinsic or
    /// externally granted) and no replacement intervenes. Reads the
    /// <see cref="Permanent"/>-level combat body, so the answer is the same for
    /// every class of permanent. Returns true when the SBA actually fired.</summary>
    private static bool TryDestroyCreature(Permanent creature, SbaContext ctx)
    {
        if (creature.Zone != ZoneType.Battlefield) return false;
        // CR 704.5f — this SBA applies only to permanents that are CURRENTLY
        // creatures (a planeswalker that is not one is governed by the
        // planeswalker-death SBA, CR 704.5i).
        if (!creature.IsEffectivelyCreature()) return false;
        // CR 704.5f — toughness 0 or less: put into the graveyard, which is
        // not destruction, so indestructible and regeneration do not apply.
        if (creature.GetEffectiveToughness() <= 0) return PutIntoGraveyard(creature, ctx);
        if (CombatAbilities.HasIndestructible(creature)) return false;
        // CR 702.12 / 613.1f — externally-granted indestructible (Darksteel
        // Forge on an Artifact Creature) also resists the destroy SBA.
        if (Majik.Core.Rules.IndestructibleGrantRegistry.HasGrantedIndestructible(creature)) return false;

        // CR 704.5g / 704.5h — lethal damage or deathtouch damage destroys it.
        if (!creature.HasLethalMarkedDamage()) return false;

        // CR 701.15 — a regeneration shield replaces the destruction.
        if (Regenerated(creature)) return false;

        if (ctx.Replacements != null)
        {
            var result = ctx.Replacements.Apply(new DestroyIntent(creature));
            if (result == null)
            {
                creature.MarkedForDestructionByDeathtouch = false;
                return false;
            }
        }

        return PutIntoGraveyard(creature, ctx);
    }

    /// <summary>CR 701.15c — use one of the permanent's regeneration shields
    /// (from a "regenerate" ability) in place of its destruction: it is
    /// tapped, its damage and the deathtouch mark are removed, and it leaves
    /// combat.</summary>
    private static bool Regenerated(Permanent perm)
    {
        if (!perm.ConsumeRegenerationShield()) return false;
        perm.MarkedForDestructionByDeathtouch = false;
        return true;
    }

    /// <summary>Put the creature into its owner's graveyard: the toughness-0
    /// case (CR 704.5f), where no destroy replacement applies, or a
    /// destruction nothing replaced. A replacement of the zone move itself
    /// (Rest in Peace, CR 614) applies through the zone service.</summary>
    private static bool PutIntoGraveyard(Permanent perm, SbaContext ctx)
    {
        if (ctx.ZoneService != null) ctx.ZoneService.MoveCardTo(perm, ZoneType.Graveyard);
        else perm.SetZone(ZoneType.Graveyard);

        ctx.EventBus?.Publish(new StateBasedActionExecutedEvent($"Creature {perm.Name} died"));
        return true;
    }
}
