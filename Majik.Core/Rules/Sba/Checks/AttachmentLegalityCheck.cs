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
            if (isAura)
            {
                if (perm.Enchanted is { } host && CardData.AuraEnchant.CanEnchant(perm, host)) continue;
                perm.Unattach();
                MoveAuraToGraveyard(ctx, perm, "no legal attachment");
                anyExecuted = true;
                continue;
            }

            var bearer = perm.AttachedTo;
            if (bearer is null && !perm.IsAttachedToAnObjectThatIsGone) continue;
            // Rule 301.5c, 704.5n. Equipment can equip only another creature and
            // cannot itself be a creature. Fortifications also obey protection.
            if (bearer?.Zone == ZoneType.Battlefield && !Protection.IsProtectedFrom(bearer, perm)
                && (!CurrentTypes.HasSubtype(perm, CardSubtype.Equipment)
                    || (!perm.IsEffectivelyCreature() && !ReferenceEquals(bearer, perm) && bearer.IsEffectivelyCreature()))) continue;
            perm.Unattach();
            ctx.EventBus?.Publish(new StateBasedActionExecutedEvent($"{perm.Name} unattached — illegal bearer"));
            anyExecuted = true;
        }
        return anyExecuted;
    }

    /// <summary>The one way a state-based action puts an Aura into its
    /// owner's graveyard (CR 704.5m; <see cref="RoleCheck"/>, 704.5y).</summary>
    internal static void MoveAuraToGraveyard(SbaContext ctx, Permanent aura, string why)
    {
        ctx.PutIntoGraveyard(aura, $"Aura {aura.Name} put into graveyard — {why}");
    }
}
