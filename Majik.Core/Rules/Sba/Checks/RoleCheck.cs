using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>
/// CR 303.7a, 704.5y — if a permanent has more than one Role controlled by
/// the same player attached to it, each of those Roles except the one with
/// the most recent timestamp is put into its owner's graveyard. Roles of
/// different controllers on one permanent stay.
/// </summary>
public sealed class RoleCheck : IStateBasedActionCheck
{
    public string Name => "Roles";

    public ValueTask<bool> ExecuteAsync(SbaContext ctx) => ValueTask.FromResult(Execute(ctx));

    private static bool Execute(SbaContext ctx)
    {
        var older = ctx.Permanents
            .Where(p => p.Zone == ZoneType.Battlefield && p.AttachedTo is not null && p.Controller is not null
                && CurrentTypes.HasSubtype(p, CardSubtype.Role))
            .GroupBy(p => (Host: p.AttachedTo!, Controller: p.Controller!))
            .Where(roles => roles.Count() > 1)
            // CR 613.7 — the one with the most recent timestamp stays.
            .SelectMany(roles => roles.OrderBy(r => r.Timestamp).SkipLast(1))
            .ToList();

        foreach (var role in older)
        {
            role.Unattach();
            AttachmentLegalityCheck.MoveAuraToGraveyard(
                ctx, role, "its controller has a newer Role on the same permanent");
        }
        return older.Count > 0;
    }
}
