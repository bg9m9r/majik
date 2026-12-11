using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.84 — unearth, one mechanism for every card that prints it
/// (<see cref="ZoneKeywords"/> adds it from the keyword line).
/// <para>"Unearth [cost]" means "[Cost]: Return this card from your graveyard
/// to the battlefield. It gains haste. Exile it at the beginning of the next
/// end step. If it would leave the battlefield, exile it instead of putting
/// it anywhere else. Activate only as a sorcery" (CR 702.84a). It works only
/// while the card is in a graveyard (CR 113.6), is offered there with the
/// priority actions (<see cref="ActivationZone"/>), and is paid and resolved
/// like any other activated ability (CR 602).</para>
/// <list type="bullet">
/// <item>The card is still in the graveyard while the ability is on the
/// stack. If it has left by the time the ability resolves, nothing happens
/// (CR 400.7).</item>
/// <item>The haste has no duration: it lasts while the permanent is that
/// object (CR 611.2a).</item>
/// <item>The exile at the beginning of the next end step is a delayed
/// triggered ability (CR 603.7), controlled by the player who activated
/// unearth. It can be countered; the replacement below still stands.</item>
/// <item>"If it would leave the battlefield, exile it instead of putting it
/// anywhere else" is a replacement effect (CR 614.1a) on that object. A move
/// to exile is not replaced, so the permanent a flicker returns is a new
/// object with none of this (CR 400.7).</item>
/// </list>
/// </summary>
public static class Unearth
{
    /// <summary>The printed name of the ability.</summary>
    public const string Keyword = "Unearth";

    /// <summary>The unearth ability of <paramref name="card"/> for
    /// <paramref name="costs"/>; <paramref name="label"/> is the keyword as
    /// printed ("Unearth {1}{R}").</summary>
    public static ActivatedAbility Build(Permanent card, Player owner, IReadOnlyList<ICost> costs, string label)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(costs);

        var returns = Effect.WithContext(
            $"{label}: return this card from your graveyard to the battlefield", Return);
        return new ActivatedAbility(
            source: card,
            controller: owner,
            costs: costs,
            effects: [returns],
            // CR 702.84a — "Activate only as a sorcery."
            sorcerySpeed: true,
            rebindSafe: true)
        {
            Label = label,
            KeywordName = Keyword,
            ActivatedFrom = ZoneType.Graveyard,
        };
    }

    private static void Return(ResolutionContext ctx)
    {
        if (ctx.Source is not { } card || ctx.Controller is not { } controller) return;
        // CR 400.7 — only the object whose ability was activated, still in
        // the graveyard.
        if (!ctx.SourceIsStillThatCard(card, ZoneType.Graveyard)) return;
        var zones = ResolvingGame.Zones(ctx, ZoneServiceRegistry.Get(controller));
        if (zones is null) return;

        zones.MoveCard(card, ZoneType.Graveyard, ZoneType.Battlefield, controller);
        // A replacement may have sent it elsewhere (CR 614.6).
        if (card.Zone != ZoneType.Battlefield) return;

        // "It gains haste."
        ResolvingGame.Effects(ctx, card.ActiveEffects)?.Register(AbilityEffects.Grant(card, "Haste"));

        // "If it would leave the battlefield, exile it instead of putting it
        // anywhere else."
        ResolvingGame.Replacements(ctx)?.Register(new UnearthExileReplacement(card));

        // "Exile it at the beginning of the next end step." The ability
        // resolves in a main phase, or in an end step that has already begun:
        // the next end step to begin is the one meant either way (CR 603.7c).
        var unearthed = TrackedObject.Of(card);
        var exile = new Effect(
            $"{Keyword}: exile {card.Name}",
            async rc =>
            {
                if (unearthed?.Current is not Permanent { Zone: ZoneType.Battlefield } still) return;
                var holder = still.Controller ?? still.Owner;
                await (ResolvingGame.Zones(rc, ZoneServiceRegistry.Get(holder))
                    ?.MoveCardAsync(still, ZoneType.Battlefield, ZoneType.Exile, rc, holder) ?? ValueTask.CompletedTask).ConfigureAwait(false);
            });
        ResolvingGame.Triggers(ctx, null)?.RegisterDelayed(new DelayedTriggeredAbility(
            source: card,
            controller: controller,
            condition: new EventTriggerCondition<StepStartedEvent>(
                static (e, _) => e.StepType == StepStateType.End),
            about: About.Objects(card),
            effects: [exile]));
    }
}

/// <summary>
/// CR 702.84a, 614.1a — "If it would leave the battlefield, exile it instead
/// of putting it anywhere else", for one unearthed permanent. It applies to
/// that object only (CR 400.7) and to every destination but exile.
/// </summary>
public sealed class UnearthExileReplacement : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    private readonly Permanent _card;
    private readonly TrackedObject? _unearthed;

    public UnearthExileReplacement(Permanent unearthed)
    {
        _card = unearthed ?? throw new ArgumentNullException(nameof(unearthed));
        _unearthed = TrackedObject.Of(unearthed);
    }

    ICard? IReplacementSource.Source => _card;

    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent.FromZone == ZoneType.Battlefield
        && intent.ToZone is not (ZoneType.Exile or ZoneType.Battlefield)
        && _unearthed is not null && _unearthed.Is(intent.Card);

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { ToZone = ZoneType.Exile };

    public string? Instead(ZoneMoveIntent intent) => $"{_card.Name} is exiled (unearth)";
}
