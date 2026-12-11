using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Decisions;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>CR 310.9, 704.5v-x. Defense, attachments and protector eligibility.</summary>
public sealed class BattleDestroyedCheck : IStateBasedActionCheck
{
    public string Name => "BattleDestroyed";

    public async ValueTask<bool> ExecuteAsync(SbaContext ctx)
    {
        var executed = false;
        foreach (var battle in ctx.Permanents)
        {
            if (battle.Zone != ZoneType.Battlefield || !battle.IsBattle) continue;
            if (battle.Counters.Count(CounterType.Defense) == 0 &&
                ctx.TriggerManager?.HasUnresolvedAbility(battle.Ref) != true)
            {
                ctx.PutIntoGraveyard(battle, $"Battle {battle.Name} put into graveyard (0 defense)");
                executed = true;
                continue;
            }
            if (battle.Enchanted is not null)
            {
                battle.Unattach();
                executed = true;
            }
            if (battle.Controller is not { } controller) continue;
            var siege = CurrentTypes.HasSubtype(battle, CardSubtype.Siege);
            var protector = BattleProtection.Protector(battle);
            var controllerProtectsSiege = siege && protector == controller;
            var missing = protector is null || protector.HasLost;
            if (!controllerProtectsSiege && (!missing || CombatStatus.Of(battle)?.IsBeingAttacked(battle) == true))
                continue;

            var candidates = BattleProtection.Candidates(controller, siege, ctx.Players);
            var choice = await PlayerDecisions.Of(controller).ChooseOpponent(controller, candidates,
                BattleProtection.Question(battle), source: battle).ConfigureAwait(false);
            if (choice is not null) battle.BattleProtectorId = choice.Id;
            else ctx.PutIntoGraveyard(battle, $"Battle {battle.Name} put into graveyard (no legal protector)");
            executed = true;
        }
        return executed;
    }
}
