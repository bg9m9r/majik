using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// CR 305.2 / 505.5b — a player plays no more lands in a turn than they are
/// allowed, only in their own main phase with the stack empty, and every land
/// play counts. The plays are counted here, from what the seats did, not read
/// from the engine's counter.
/// </summary>
public sealed class LandPlayInvariant : IInvariant
{
    private readonly Dictionary<(Player, int), int> _played = new();

    public string Rule => "305.2";
    public string Description => "Land plays stay within the turn's allowance";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        if (game.CompletedAction is not { PlayedALand: true } play) yield break;
        var key = (play.Actor, play.Turn);
        var before = _played.GetValueOrDefault(key);
        _played[key] = before + 1;
        var subject = $"{play.Actor.Name}:{play.Turn}:{before}";
        var what = $"{play.Actor.Name} played {play.Card?.Name} in {play.Step}";

        if (before + 1 > play.LandPlaysAllowed)
            yield return new("over-allowance", subject, $"{what}: land play {before + 1} of {play.LandPlaysAllowed}");
        if (!play.OwnTurn || play.Step is not (StepStateType.PreCombatMain or StepStateType.PostCombatMain) || !play.StackWasEmpty)
            yield return new("outside-own-main-phase", subject, $"{what} (own turn {play.OwnTurn}, stack empty {play.StackWasEmpty})");
        // The engine's counter did not move for an earlier play this turn.
        if (play.LandPlaysCounted < before)
            yield return new("play-not-counted", subject, $"{what}: the engine counted {play.LandPlaysCounted} of {before} earlier land plays");
    }
}

/// <summary>
/// CR 601.2 / 602.2 — an action taken from what the engine offered is carried
/// out: it is never reversed (CR 732.1) and never silently dropped.
/// </summary>
public sealed class OfferedIsExecutableInvariant : IInvariant
{
    private int _count;

    public string Rule => "601.2";
    public string Description => "An offered action is never reversed";
    public CheckPoint When => CheckPoint.All;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        if (game.CompletedAction is not { } taken) yield break;
        if (taken.Reversals.Count == 0 && taken.Happened) yield break;
        var kind = taken.Action switch
        {
            PriorityAction.PlayLand => "land",
            PriorityAction.CastSpell c => c.AlternativeCost is { } alt ? $"cast:{alt.GetType().Name}" : "cast",
            PriorityAction.ActivateAbility => "activate",
            PriorityAction.ActivateLoyaltyAbility => "loyalty",
            PriorityAction.ActivateManaAbility => "mana",
            _ => taken.Action.GetType().Name,
        };
        var why = taken.Reversals.Count > 0 ? string.Join(" / ", taken.Reversals) : "nothing happened and no reason was given";
        yield return new($"{kind}|{taken.Card?.Name ?? "?"}", $"{_count++}",
            $"{(taken.ByChaos ? "chaos" : "bot")} seat {taken.Actor.Name} chose it at turn {taken.Turn} {taken.Step}: {why}");
    }
}

/// <summary>
/// CR 732.1 — a cast or activation that cannot be completed is reversed: the game returns to
/// the state before it, apart from what the engine says it could not take back.
/// </summary>
public sealed class ReversedProposalInvariant : IInvariant
{
    public string Rule => "732.1";
    public string Description => "after a refused cast or activation the state is the state before it";
    public CheckPoint When => CheckPoint.Priority;

    public IEnumerable<Finding> Check(InvariantContext game)
    {
        if (game.CompletedAction is not { StateBefore: { } before } taken
            || taken.Happened || taken.EnteredBattlefield || taken.Kept.Count > 0) yield break;
        var after = game.Fingerprint(game.Stack);
        if (after == before) yield break;
        var differences = after.Split('\n').Except(before.Split('\n')).Select(line => line.Trim());
        var kind = taken.Action is PriorityAction.CastSpell ? "cast" : "activation";
        yield return new Finding($"refused {kind} left a change", $"{taken.Card?.InstanceId} turn {taken.Turn}",
            $"{taken.Card?.Name}: {string.Join(" / ", differences)}");
    }
}

/// <summary>The invariants a game is checked against.</summary>
public static class InvariantCatalog
{
    /// <summary>A fresh set for one game.</summary>
    public static IReadOnlyList<IInvariant> ForOneGame() => new IInvariant[]
    {
        new CardZoneInvariant(),
        new CommanderInvariant(),
        new DepartedPlayerInvariant(),
        new CommanderLeftBehindInvariant(),
        new PendingStateBasedActionInvariant(),
        new PendingTriggerInvariant(),
        new PermanentStatusInvariant(),
        new CombatStateInvariant(),
        new ManaPoolEmptiesInvariant(),
        new ManaUnitSourceInvariant(),
        new StackEmptyAtStepEndInvariant(),
        new LandPlayInvariant(),
        new OfferedIsExecutableInvariant(),
        new ReversedProposalInvariant(),
        new ReversedDeclarationInvariant(),
    };
}
