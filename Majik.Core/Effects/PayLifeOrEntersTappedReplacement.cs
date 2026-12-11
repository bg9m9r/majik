using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614.1c — "As this land enters, you may pay N life. If you don't, it
/// enters tapped." On the async zone-move path (a land played from hand,
/// including the back face of a modal double-faced card) the controller's
/// agent is asked through the resolution context, so a remote seat gets a
/// yes/no prompt. #4710 — a move that cannot ask (the synchronous
/// <see cref="Majik.Core.Services.ZoneService.MoveCard"/>) takes the "if you
/// don't" branch: it enters tapped, no life is paid, and the skipped choice is
/// reported (#4142). Nothing blocks on a prompt.
/// </summary>
public sealed class PayLifeOrEntersTappedReplacement : IReplacementEffect<ZoneMoveIntent>
{
    private readonly ICard _land;
    private readonly int _life;

    /// <param name="land">The land this replacement is bound to.</param>
    /// <param name="life">The life paid for it to enter untapped.</param>
    public PayLifeOrEntersTappedReplacement(ICard land, int life)
    {
        _land = land ?? throw new ArgumentNullException(nameof(land));
        if (life < 1) throw new ArgumentOutOfRangeException(nameof(life));
        _life = life;
    }

    public ICard EntryAbilitySource => _land;
    public bool OneShot => false;
    public object? Tag => this;

    /// <summary>#3929 — "you may pay life": a player's choice.</summary>
    public bool RequiresChoice => true;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        ReferenceEquals(intent.Card, _land)
        && intent.ToZone == ZoneType.Battlefield
        && intent.FromZone != ZoneType.Battlefield;

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        var controller = intent.Controller ?? _land.Owner;
        // #4710 — no context to ask on: CR 614.1c "if you don't, it enters
        // tapped". The skipped choice is reported (#4142).
        if (controller is not null)
            Majik.Core.Services.ZoneServiceRegistry.Get(controller)?.ReportChoiceSkipped(_land, this);
        return intent with { EntersTapped = true };
    }

    /// <summary>What <see cref="Replace"/> would do, without reporting.</summary>
    public ZoneMoveIntent? Preview(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { EntersTapped = true };

    /// <summary>#4710 — not asked: "if you don't, it enters tapped" (CR 614.1c).</summary>
    public ZoneMoveIntent? IfNotAsked(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { EntersTapped = true };

    public async ValueTask<ZoneMoveIntent?> ReplaceAsync(
        ZoneMoveIntent intent, IReadOnlyList<object> history, ResolutionContext ctx)
    {
        var controller = intent.Controller ?? _land.Owner;
        // CR 119.4 — a player can pay life only up to their life total.
        if (controller is null || !(ctx.EntryBatch?.CanPayLife(controller, _life)
            ?? Majik.Core.Rules.LifePayment.CanPay(controller, _life))) return intent with { EntersTapped = true };

        var decisions = ctx.DecisionsOf(controller);
        if (decisions is null) return intent with { EntersTapped = true };

        bool pay;
        try
        {
            pay = await Majik.Core.Decisions.EffectQuestions.AsEntersAsync(
                decisions, controller, ctx.Game, $"Pay {_life} life for {_land.Name} to enter untapped?",
                _land.Name, ctx.Ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch when (!ctx.IsAwaitedEntry)
        {
            // An agent fault declines the optional payment.
            return intent with { EntersTapped = true };
        }

        if (!pay) return intent with { EntersTapped = true };

        // CR 118.8 / 119.4 — the life is paid.
        if (ctx.EntryBatch is { } batch) batch.ReserveLife(controller, _life);
        else
        {
            Majik.Core.Primitives.Fx.PayLife(controller, _life);
            await ctx.AwaitReturnsAsync().ConfigureAwait(false);
        }
        // Paying only avoids this land's own "enters tapped": an effect that
        // puts it onto the battlefield tapped, or another replacement, stands.
        return intent;
    }
}
