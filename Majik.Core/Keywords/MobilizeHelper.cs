using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.181 — Mobilize N. "Whenever this creature attacks, create N tapped
/// and attacking 1/1 red Warrior creature tokens. Sacrifice them at the
/// beginning of the next end step."
///
/// <para>Shared by every Mobilize card: a factory attaches the attack trigger
/// with <see cref="AttachTo"/>, and the card-text keyword binder does the same
/// for a card with no factory. The tokens join combat through
/// <see cref="EntersAttacking"/> (CR 508.4), so they do not trigger "whenever a
/// creature attacks".</para>
/// </summary>
public static class MobilizeHelper
{
    public const int TokenPower = 1;
    public const int TokenToughness = 1;

    /// <summary>The 1/1 red Warrior token spec minted by Mobilize.</summary>
    public static TokenFactory.TokenSpec WarriorTokenSpec { get; } =
        new(
            Name: "Warrior",
            Power: TokenPower,
            Toughness: TokenToughness,
            Subtypes: new[] { CardSubtype.Warrior },
            Keywords: null,
            Colors: new[] { ManaColor.Red });

    /// <summary>
    /// Build (and optionally register) the Mobilize <paramref name="count"/>
    /// attack-triggered ability on <paramref name="source"/>.
    /// </summary>
    public static TriggeredAbility AttachTo(Permanent source, int count, TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count), "Mobilize N ≥ 0.");

        var owner = source.Owner;

        var effect = new Effect(
            $"{source.Name}: Mobilize {count} — create {count} tapped & attacking 1/1 red Warriors",
            ctx => ResolveAsync(ctx, source, count, ResolvingGame.Triggers(ctx, triggers)));

        var trigger = new TriggeredAbility(
            source: source,
            controller: owner ?? source.Controller!,
            condition: Triggers.OnAttackSelf(source),
            effects: new IEffect[] { effect },
            activeZones: new[] { ZoneType.Battlefield }) { KeywordName = "Mobilize" };

        source.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);
        return trigger;
    }

    private static async ValueTask ResolveAsync(
        ResolutionContext ctx, Permanent source, int count, TriggerManager? triggers)
    {
        // CR 109.5, 603.3a: the controller of the resolving trigger; the delayed
        // sacrifice it makes takes the same player (CR 603.7d).
        var controller = ctx.You(source);
        var tokens = await EntersAttacking.CreateTokensAsync(ctx, controller, WarriorTokenSpec, count)
            .ConfigureAwait(false);
        if (triggers is not null)
            SacrificeAtNextEndStep(source, controller, tokens, triggers);
    }

    /// <summary>
    /// CR 603.7 — delayed one-shot: sacrifice <paramref name="tokens"/> at the
    /// beginning of the next end step. The timestamp check keeps an end step
    /// already under way from counting.
    /// </summary>
    public static void SacrificeAtNextEndStep(
        ICard source,
        Player controller,
        IReadOnlyList<Creature> tokens,
        TriggerManager triggers)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        if (tokens.Count == 0) return;
        var resolvedAt = Majik.Core.Game.LogicalClockScope.Current.NextTimestamp();

        // CR 603.7c / 400.7 — "those tokens" are these objects.
        var created = About.Objects(tokens);
        var sacrifice = new Effect(
            $"{source.Name}: sacrifice {tokens.Count} tokens at the next end step",
            async rc =>
            {
                var you = rc.YouOf(controller);
                var leaving = new List<ICard>();
                foreach (var token in tokens)
                {
                    // CR 701.21a — a player sacrifices only what they control.
                    if (!created.Names(token)) continue;
                    if (token.Zone != ZoneType.Battlefield || !ReferenceEquals(token.Controller, you)) continue;
                    leaving.Add(token);
                }
                await Fx.SacrificeAsync(leaving, rc).ConfigureAwait(false);
            });

        triggers.RegisterDelayed(new DelayedTriggeredAbility(
            source: source,
            controller: controller,
            about: created,
            condition: new EventTriggerCondition<StepStartedEvent>(
                (e, _) => e.StepType == StepStateType.End && e.Timestamp > resolvedAt),
            effects: new IEffect[] { sacrifice }));
    }
}
