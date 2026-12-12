using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.Abilities;

/// <summary>Deals the damage received by a permanent to one declared target (CR 603.3d).</summary>
public abstract class DamageReceivedTrigger : TriggeredAbility
{
    protected DamageReceivedTrigger(
        ICard source, Player controller, TargetSpec target, Action<Player>? onPlayerDamaged = null)
        : base(source, controller, Triggers.DamageReceived(),
            effects: [DealReceivedDamage(onPlayerDamaged)], targetRequests: [RequestFor(target)])
    {
    }

    private static TargetRequest RequestFor(TargetSpec target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Min != 1 || target.Max != 1)
            throw new ArgumentException("Dealing the received damage requires exactly one target.", nameof(target));

        return TargetRequest.For(target, BotIntent.Removal);
    }

    private static IEffect DealReceivedDamage(Action<Player>? onPlayerDamaged) =>
        Effect.WithContext("Deal damage equal to the damage received", ctx =>
        {
            // CR 113.7a, 608.2b: the firing supplies its source and its rechecked target.
            if (ctx.Source is not { } source || ctx.TriggeringAmount is not (> 0 and var amount) ||
                ctx.ChosenTargets is not [[var target]])
                return;

            var (dealt, recipient) = DamageFunnel.DealWithResult(target, amount, source,
                events: ResolvingGame.EventBus(ctx, null));
            if (dealt > 0 && recipient is Player player)
                onPlayerDamaged?.Invoke(player);
        });
}
