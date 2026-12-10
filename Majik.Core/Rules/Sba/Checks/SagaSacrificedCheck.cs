using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>CR 704.5r — Saga with all chapters complete → sacrifice.</summary>
public sealed class SagaSacrificedCheck : IStateBasedActionCheck
{
    public string Name => "SagaSacrificed";

    public ValueTask<bool> ExecuteAsync(SbaContext ctx) => ValueTask.FromResult(Execute(ctx));

    private static bool Execute(SbaContext ctx)
    {
        var anyExecuted = false;
        foreach (var perm in ctx.Permanents)
        {
            if (perm.Zone != ZoneType.Battlefield) continue;
            if (perm.SagaState == null) continue;
            if (!perm.SagaState.ShouldBeSacrificed()) continue;

            ctx.PutIntoGraveyard(perm, $"Saga {perm.Name} sacrificed — final chapter complete", sacrificed: true);
            anyExecuted = true;
        }
        return anyExecuted;
    }
}
