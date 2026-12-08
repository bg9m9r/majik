using System.Reflection;
using System.Runtime.ExceptionServices;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Bot.Tests.Invariants;

/// <summary>
/// #4610 — a seat that now and then answers with something the question does
/// not allow, and otherwise as <see cref="Inner"/> does. It says it is a remote
/// seat, so the channel refuses the answer and asks again, and the next answer
/// is the inner agent's: every spoiled answer is one refusal and the game plays
/// on. A prompt with no answer that is certainly illegal (a yes or no, a
/// priority action) is never spoiled, nor a combat declaration, which combat
/// judges (#4607).
/// </summary>
public class SaboteurAgent : DispatchProxy
{
    private System.Random _rng = null!;
    private bool _spoiledLast;

    public IPlayerAgent Inner { get; private set; } = null!;

    /// <summary>Spoiled answers given, by prompt method.</summary>
    public Dictionary<string, int> Spoiled { get; } = new(StringComparer.Ordinal);

    public static (IPlayerAgent Agent, SaboteurAgent Saboteur) Over(IPlayerAgent inner, int seed)
    {
        var agent = Create<IPlayerAgent, SaboteurAgent>();
        var saboteur = (SaboteurAgent)(object)agent;
        saboteur.Inner = inner;
        saboteur._rng = new System.Random(seed);
        return (agent, saboteur);
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "get_" + nameof(IPlayerAgent.Kind)) return SeatKind.Remote;
        // What it says about itself is no answer.
        if (typeof(Task).IsAssignableFrom(method.ReturnType))
        {
            if (!_spoiledLast && _rng.Next(3) == 0 && Spoil(method.Name, args!) is { } spoiled)
            {
                _spoiledLast = true;
                Spoiled[method.Name] = Spoiled.GetValueOrDefault(method.Name) + 1;
                return spoiled;
            }
            _spoiledLast = false;
        }
        try
        {
            return method.Invoke(Inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    private static Task<T> Answer<T>(T value) => Task.FromResult(value);

    /// <summary>An answer to <paramref name="prompt"/> that its question does
    /// not allow, or null where this prompt has none that is certain.</summary>
    private static object? Spoil(string prompt, object?[] args)
    {
        switch (prompt)
        {
            case nameof(IPlayerAgent.ChooseCardsToBottomAsync):
            {
                var (hand, count) = ((IReadOnlyList<ICard>)args[1]!, (int)args[2]!);
                return hand.Count > count ? Answer<IReadOnlyList<ICard>>(hand.Take(count + 1).ToList()) : null;
            }
            case nameof(IPlayerAgent.ChooseTargetsAsync):
            {
                var request = (TargetRequest)args[1]!;
                return request.MaxTargets < 20
                    ? Answer<IReadOnlyList<object>>(Enumerable.Range(0, request.MaxTargets + 1).Select(_ => new object()).ToList())
                    : null;
            }
            case nameof(IPlayerAgent.ChooseXAsync):
                return Answer(-1);
            case nameof(IPlayerAgent.ChooseModeAsync):
            case nameof(IPlayerAgent.ChooseModeAmongAsync):
            case nameof(IPlayerAgent.ChooseReplacementOrderAsync):
                return Answer(((IReadOnlyList<string>)args[1]!).Count);
            case nameof(IPlayerAgent.ChooseModesAsync):
            case nameof(IPlayerAgent.ChooseModesAmongAsync):
                return Answer<IReadOnlyList<int>>([((IReadOnlyList<string>)args[1]!).Count]);
            case nameof(IPlayerAgent.ChooseDamageDivisionAsync):
            {
                var targets = (IReadOnlyList<object>)args[3]!;
                return targets.Count > 0 ? Answer<IReadOnlyList<int>>([]) : null;
            }
            case nameof(IPlayerAgent.ChooseCombatDamageAssignmentAsync):
                return Answer<IReadOnlyList<int>>(new int[((CombatDamageChoice)args[1]!).Recipients.Count + 1]);
            case nameof(IPlayerAgent.OrderTriggersAsync):
            {
                var mine = (IReadOnlyList<ITriggeredAbility>)args[1]!;
                return mine.Count > 0 ? Answer<IReadOnlyList<ITriggeredAbility>>(mine.Skip(1).ToList()) : null;
            }
            case nameof(IPlayerAgent.ChooseScryDecisionAsync):
                return ((IReadOnlyList<ICard>)args[1]!).Count > 0 ? Answer(new ScryAction.ScryDecision([], [])) : null;
            case nameof(IPlayerAgent.ChooseSurveilDecisionAsync):
                return ((IReadOnlyList<ICard>)args[1]!).Count > 0 ? Answer(new SurveilAction.SurveilDecision([], [])) : null;
            case nameof(IPlayerAgent.ChooseAsync):
            {
                var request = (ChoiceRequest)args[1]!;
                return request.Kind != ChoiceKind.YesNo && request.Candidates is { Count: > 0 }
                    ? Answer<IReadOnlyList<object>>([new object()])
                    : null;
            }
            case nameof(IPlayerAgent.ChooseLibraryPickAsync):
                return Answer<ICard?>(new Instant("Not offered", "{U}"));
            default:
                return null;
        }
    }
}
