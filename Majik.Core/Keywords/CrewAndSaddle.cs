using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.StateMachine;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.122 crew and CR 702.171 saddle: activated abilities whose cost is
/// <see cref="TapCreaturesWithTotalPowerCost"/>, offered and paid like any
/// other. <c>KeywordBinder</c> adds them from the printed keyword line.
/// </summary>
public static class CrewAndSaddle
{
    /// <summary>
    /// CR 702.122a — "Crew N": this permanent becomes an artifact creature
    /// until end of turn. It has its printed power and toughness (CR 301.7b);
    /// <paramref name="printed"/> supplies them for a Vehicle the engine did not
    /// build as a creature, and is null for one it did.
    /// </summary>
    public static ActivatedAbility Crew(
        Permanent vehicle, Player controller, int power, (int Power, int Toughness)? printed = null) =>
        CrewFor(vehicle, controller, new TapCreaturesWithTotalPowerCost(vehicle, power), $"Crew {power}", printed);

    /// <summary>
    /// A crew ability paid with <paramref name="cost"/>: the printed cost, or
    /// one a card lets its controller pay instead (Heart of Kiran).
    /// </summary>
    public static ActivatedAbility CrewFor(
        Permanent vehicle, Player controller, ICost cost, string label, (int Power, int Toughness)? printed = null)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        var becomes = new Effect($"{label}: becomes an artifact creature until end of turn", ctx =>
        {
            if (SourceStillOnTheBattlefield(ctx) is not { } source) return ValueTask.CompletedTask;
            if (ResolvingGame.Effects(ctx, source.ActiveEffects) is not { } effects) return ValueTask.CompletedTask;
            effects.Register(new AddCardTypeEffect(source, CardType.Artifact, expiresAtEndOfTurn: true));
            effects.Register(new AddCardTypeEffect(source, CardType.Creature, expiresAtEndOfTurn: true));
            if (printed is { } pt)
                effects.Register(new AnimateLandSetPTEffect(source, pt.Power, pt.Toughness, expiresAtEndOfTurn: true));
            return ValueTask.CompletedTask;
        });
        return new ActivatedAbility(
            source: vehicle, controller: controller, costs: [cost], effects: [becomes], rebindSafe: true)
        {
            Label = label,
            // A bot crews only for an attack or a block it would not otherwise have.
            WouldChangeSourceSomething = (game, source) =>
                source is Permanent p && !p.IsEffectivelyCreature() && CanStillFight(game, p) && !IsWaiting(game, p),
        };
    }

    /// <summary>
    /// CR 702.171a — "Saddle N": this permanent becomes saddled until end of
    /// turn. Activate only as a sorcery.
    /// </summary>
    public static ActivatedAbility Saddle(Permanent mount, Player controller, int power)
    {
        ArgumentNullException.ThrowIfNull(mount);
        var label = $"Saddle {power}";
        var saddles = new Effect($"{label}: becomes saddled until end of turn", ctx =>
        {
            if (SourceStillOnTheBattlefield(ctx) is { } source
                && ResolvingGame.Effects(ctx, source.ActiveEffects) is { } effects)
                effects.Register(new SaddledEffect(source));
            return ValueTask.CompletedTask;
        });
        return new ActivatedAbility(
            source: mount, controller: controller, costs: [new TapCreaturesWithTotalPowerCost(mount, power)],
            effects: [saddles], sorcerySpeed: true, rebindSafe: true)
        {
            Label = label,
            WouldChangeSourceSomething = (_, source) => source is Permanent p && !IsSaddled(p),
        };
    }

    /// <summary>CR 702.171b — whether <paramref name="permanent"/> is saddled.</summary>
    public static bool IsSaddled(Permanent permanent) =>
        permanent?.ActiveEffects?.RegisteredEffects.OfType<SaddledEffect>()
            .Any(e => ReferenceEquals(e.Source, permanent) && e.IsActive()) == true;

    // Its crew ability is already on the stack: a second one adds nothing.
    private static bool IsWaiting(GameContext game, Permanent p) =>
        game.Stack.GetAll().Any(o => o is ActivatedAbility { Label: not null } a && ReferenceEquals(a.Source, p));

    // CR 400.7 — the permanent that left and came back is a new object.
    private static Permanent? SourceStillOnTheBattlefield(ResolutionContext ctx) =>
        ctx.Source is { } source
        && Majik.Core.Primitives.ExileUntilSourceLeaves.IsSameObjectOnTheBattlefield(
            source, ctx.SourceZoneChangesWhenActivated)
            ? source
            : null;

    // Its controller's turn up to the declaration of attackers, or another
    // player's turn up to the declaration of blockers.
    private static bool CanStillFight(GameContext game, Permanent p)
    {
        if (p.IsTapped || game.CurrentPhase is not { } step) return false;
        return ReferenceEquals(game.ActivePlayer, p.Controller)
            ? step is StepStateType.PreCombatMain or StepStateType.BeginningOfCombat
            : step is StepStateType.BeginningOfCombat or StepStateType.DeclareAttackers;
    }
}
