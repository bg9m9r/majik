using Majik.Core.Abilities;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Tokens;

namespace Majik.Core.Effects;

/// <summary>
/// "Create N [predefined] tokens" (CR 701.7, 111.10): the controller of the
/// resolving spell or ability creates them through the one builder,
/// <see cref="TokenFactory.CreatePredefined"/>, as one creation a doubler can
/// replace (CR 614.1a). With <paramref name="investigate"/> each is its own
/// investigate (CR 701.16a).
/// </summary>
public sealed class CreatePredefinedTokenEffect(PredefinedToken token, int count, bool tapped = false, bool investigate = false)
    : IEffect
{
    public string Description { get; } = investigate
        ? $"investigate{(count == 1 ? "" : $" {count} times")}"
        : $"create {count} {(tapped ? "tapped " : "")}{token.Name} token{(count == 1 ? "" : "s")}";

    public ValueTask ExecuteAsync(ResolutionContext ctx)
    {
        // CR 608.2 — "you" is the controller of the resolving object.
        var you = ctx.Controller;
        var zones = ResolvingGame.Zones(ctx, ZoneServiceRegistry.Get(you));
        if (investigate)
        {
            for (var i = 0; i < count; i++) Fx.Investigate(you, zones);
        }
        else TokenFactory.CreatePredefined(token, you, count, zones, entersTapped: tapped);
        return ValueTask.CompletedTask;
    }
}
