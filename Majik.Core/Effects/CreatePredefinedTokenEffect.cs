using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Tokens;

namespace Majik.Core.Effects;

/// <summary>What a Role token is created attached to (CR 111.10j-r).</summary>
public enum RoleHost
{
    /// <summary>Not a Role: the token is attached to nothing.</summary>
    None,

    /// <summary>"attached to it": the permanent whose ability this is.</summary>
    Source,

    /// <summary>"attached to target creature": the ability's target.</summary>
    Target,
}

/// <summary>
/// "Create N [predefined] tokens" (CR 701.7, 111.10): the controller of the
/// resolving spell or ability creates them through the one builder,
/// <see cref="TokenFactory.CreatePredefined"/>, as one creation a doubler can
/// replace (CR 614.1a). With <paramref name="investigate"/> each is its own
/// investigate (CR 701.16a). With <paramref name="plusOneCounters"/> each
/// enters with that many +1/+1 counters: "incubate N" (CR 701.53a). A Role
/// is created attached to <paramref name="host"/>; with no such creature it
/// is not created (CR 303.4i).
/// </summary>
public sealed class CreatePredefinedTokenEffect(
    PredefinedToken token, int count, bool tapped = false, bool investigate = false, int plusOneCounters = 0,
    RoleHost host = RoleHost.None, int targetIndex = -1)
    : IEffect
{
    public string Description { get; } = investigate
        ? $"investigate{(count == 1 ? "" : $" {count} times")}"
        : token == PredefinedToken.Incubator && count == 1 && !tapped
            ? $"incubate {plusOneCounters}"
            : $"create {count} {(tapped ? "tapped " : "")}{token.Name} token{(count == 1 ? "" : "s")}"
              + (host == RoleHost.None ? "" : host == RoleHost.Source ? " attached to it" : " attached to the target");

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        // CR 608.2 — "you" is the controller of the resolving object.
        var you = ctx.Controller;
        var zones = ResolvingGame.Zones(ctx, ZoneServiceRegistry.Get(you));
        if (investigate)
        {
            for (var i = 0; i < count; i++) Fx.Investigate(you, zones);
            return ValueTask.CompletedTask;
        }

        var attachedTo = Host(ctx);
        if (token.IsAura && attachedTo is null) return ValueTask.CompletedTask;
        TokenFactory.CreatePredefined(
            token, you, count, zones, entersTapped: tapped, plusOneCounters: plusOneCounters, attachedTo: attachedTo);
        return ValueTask.CompletedTask;
    }

    private Permanent? Host(ResolutionContext ctx) => host switch
    {
        // CR 400.7 — "it" is the object the ability is about, not a later one of the same card.
        RoleHost.Source => ctx.Source is { } source && ctx.SourceIsTheObjectThatTriggered(source) ? source : null,
        RoleHost.Target => targetIndex >= 0 && targetIndex < ctx.ChosenTargets.Count && ctx.ChosenTargets[targetIndex].Count > 0
            ? ctx.ChosenTargets[targetIndex][0] as Permanent
            : null,
        _ => null,
    };
}
