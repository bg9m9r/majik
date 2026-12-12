using Majik.Core.Keywords;
using Majik.Core.Players;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>CR 704.5z, 702.179a — controlling a permanent with start your engines! starts your speed.</summary>
public sealed class StartYourEnginesCheck : IStateBasedActionCheck
{
    public string Name => SpeedRules.Start;

    public ValueTask<bool> ExecuteAsync(SbaContext ctx)
    {
        HashSet<Player>? starters = null;
        foreach (var permanent in ctx.Permanents)
        {
            if (permanent.Controller is not { Speed: 0, HasLost: false } controller
                || !SpeedRules.HasStartAbility(permanent)) continue;
            (starters ??= []).Add(controller);
        }

        if (starters is null) return ValueTask.FromResult(false);
        foreach (var player in starters)
        {
            void Start() => SpeedRules.Change(player, 1);
            if (ctx.ZoneService is { } zones) zones.AfterTheseMoves(Start);
            else Start();
            ctx.Report($"{player.Name}'s speed becomes 1.");
        }
        return ValueTask.FromResult(true);
    }
}
