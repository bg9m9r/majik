using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>CR 704.5m/n — Auras illegally attached (CR 303.4c: to nothing, to
/// an object that left, or to one the enchant ability does not allow) go to graveyard;
/// Equipment / Fortifications attached to an illegal permanent become
/// unattached. Protection makes the attachment illegal (CR 702.16c-d).</summary>
public sealed class AttachmentLegalityCheck : IStateBasedActionCheck
{
    public string Name => "AttachmentLegality";

    public ValueTask<bool> ExecuteAsync(SbaContext ctx) => ValueTask.FromResult(Execute(ctx));

    private static bool Execute(SbaContext ctx)
    {
        var anyExecuted = false;
        foreach (var perm in ctx.Permanents)
        {
            if (perm.Zone != ZoneType.Battlefield) continue;
            var isAura = CurrentTypes.HasType(perm, CardType.Enchantment) && CurrentTypes.HasSubtype(perm, CardSubtype.Aura);
            if (perm.AttachedTo == null)
            {
                // CR 704.5m — an Aura not attached to an object or player is
                // put into its owner's graveyard (e.g. Pacifism after its
                // creature was flickered: the returning creature is a new
                // object, CR 400.7). Aura spells, bestow and Animate Dead
                // attach before the Aura lands, and ReturnAsAuraOnDeathEffect
                // in the same effect, so those Auras stay. Any other Aura put
                // onto the battlefield without being cast (a flickered Aura)
                // is not yet attached to a chosen object (CR 303.4f, #3577)
                // and so goes to the graveyard here. A Curse
                // enchants a player, which the engine tracks outside
                // AttachedTo, so it is attached to something. A bestowed card
                // is not printed as an Aura (BestowKeyword) and reverts to a
                // creature instead (CR 702.103f). Equipment attached to
                // nothing simply stays (CR 301.5c).
                if (!isAura)
                {
                    // CR 704.5n — an Equipment or Fortification attached to an
                    // object that is gone (its creature left the battlefield,
                    // CR 400.7) becomes unattached and stays. Nothing took the
                    // link off as the creature left: this does.
                    if (perm.IsAttachedToAnObjectThatIsGone)
                    {
                        perm.Unattach();
                        ctx.EventBus?.Publish(new StateBasedActionExecutedEvent($"{perm.Name} unattached — bearer gone"));
                        anyExecuted = true;
                    }
                    continue;
                }
                if (CurrentTypes.HasSubtype(perm, CardSubtype.Curse)) continue;
                MoveAuraToGraveyard(ctx, perm, "not attached to anything");
                anyExecuted = true;
                continue;
            }
            // CR 702.16c-d / 704.5m-n — a permanent with protection from a
            // quality of the Aura, Equipment or Fortification attached to it
            // is an illegal object to attach to (#3892, the one predicate).
            var protectedFrom = perm.AttachedTo.Zone == ZoneType.Battlefield
                && Protection.IsProtectedFrom(perm.AttachedTo, perm);
            // CR 301.5c / 704.5n — an Equipment equips only a creature, never
            // itself, and an Equipment that is also a creature (Karn's +1, an
            // animated artifact; no reconfigure card is implemented) can't
            // equip a creature: attached so, it becomes unattached.
            var illegalEquip = !isAura && perm.AttachedTo.Zone == ZoneType.Battlefield && !protectedFrom
                && CurrentTypes.HasSubtype(perm, CardSubtype.Equipment)
                && (perm.IsEffectivelyCreature()
                    || ReferenceEquals(perm.AttachedTo, perm)
                    || !perm.AttachedTo.IsEffectivelyCreature());
            // CR 303.4c / 704.5m — an Aura attached to an object its enchant
            // ability no longer allows (an animated land that stopped being a
            // creature under "Enchant creature"; a creature that changed
            // controller under "Enchant creature you control", CR 303.4e) is
            // put into its owner's graveyard. Read from the printed enchant
            // line, the same reading its cast targets with (AuraEnchant).
            var cannotEnchant = isAura && perm.AttachedTo.Zone == ZoneType.Battlefield && !protectedFrom
                && !Majik.Core.CardData.AuraEnchant.CanEnchant(perm, perm.AttachedTo);
            if (perm.AttachedTo.Zone == ZoneType.Battlefield && !protectedFrom && !illegalEquip && !cannotEnchant) continue;

            if (illegalEquip)
            {
                perm.Unattach();
                ctx.EventBus?.Publish(new StateBasedActionExecutedEvent(
                    $"{perm.Name} unattached — an Equipment equips only a creature, and not while it is a creature itself"));
                anyExecuted = true;
                continue;
            }

            if (isAura)
            {
                perm.Unattach();
                MoveAuraToGraveyard(ctx, perm, protectedFrom ? "enchanted permanent has protection from it"
                    : cannotEnchant ? "its enchant ability no longer allows what it is attached to"
                    : "no legal attachment");
            }
            else
            {
                perm.Unattach();
                ctx.EventBus?.Publish(new StateBasedActionExecutedEvent(
                    protectedFrom ? $"{perm.Name} unattached — bearer has protection from it" : $"{perm.Name} unattached — bearer gone"));
            }
            anyExecuted = true;
        }
        return anyExecuted;
    }

    /// <summary>The one way a state-based action puts an Aura into its
    /// owner's graveyard (CR 704.5m; <see cref="RoleCheck"/>, 704.5y).</summary>
    internal static void MoveAuraToGraveyard(SbaContext ctx, Permanent aura, string why)
    {
        if (ctx.ZoneService != null) ctx.ZoneService.MoveCardTo(aura, ZoneType.Graveyard);
        else aura.SetZone(ZoneType.Graveyard);
        ctx.EventBus?.Publish(new StateBasedActionExecutedEvent(
            $"Aura {aura.Name} put into graveyard — {why}"));
    }
}
