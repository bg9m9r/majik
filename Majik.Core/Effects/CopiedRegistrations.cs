using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Simulation;

namespace Majik.Core.Effects;

/// <summary>
/// CR 707.2 — the static abilities and replacement effects of a card built from code (a factory, a
/// binder), given to a permanent that is a copy of it by a copy effect (a permanent that enters as a
/// copy, one that becomes one). What a card's build puts into the game is code that holds the card it
/// belongs to, so a copy gets its own: the card is built as a game builds it, in a game nobody plays
/// (<see cref="GameBuilder.BuildTemplate"/>), so everything that build registers (replacement effects,
/// continuous effects, event handlers, what the card holds for while it is on the battlefield) is that
/// card's and nothing else's. Each of those is then made again for the copy
/// (<see cref="SimRebinder"/>: the same object over the copy, the game's services the copy's game's) and
/// registered. It lasts as long as the copy effect does
/// (<see cref="RuleEffects.WhileCopying"/>). A definition card has no such registrations: its frames are
/// materialized onto the copy (<see cref="Majik.Core.Definitions.CopiedFace"/>), the same call that
/// builds the card; a token that is a copy is built as the card (<see cref="Majik.Core.Tokens.TokenFactory.CreateCopies"/>).
/// </summary>
internal static class CopiedRegistrations
{
    /// <summary>
    /// Give <paramref name="target"/> what the build of the card named <paramref name="origin"/> registers.
    /// </summary>
    /// <returns>What the build registered, what was made for the permanent, and what could not be: a
    /// registration whose code is typed on another kind of card than the copy is (a creature's effect on
    /// a land). The guard (CopiedDefinitionCardsGuardTests) holds the pool to it.</returns>
    internal static Outcome Give(
        Permanent target, string origin, ContinuousEffectsService effects, bool expiresAtEndOfTurn, ObjectTracking tracking)
    {
        var controller = target.Controller ?? target.Owner;
        if (controller?.Game is not { } game || game.Services.Cards is not { } cards || cards.GetByName(origin) is null)
            return new Outcome(0, 0, []);

        var (template, seat) = GameBuilder.BuildTemplate(cards, "template");
        var scratch = template.Services;
        var replacementsBefore = scratch.Replacements.All;
        var effectsBefore = scratch.Effects.RegisteredEffects.ToList();
        var handlersBefore = Handlers(scratch);

        Card made;
        // The template has its own clock and registries; its ids must not use the live game's sequence.
        using (DeterministicIdScope.Push(DeterministicIdSource.ForACopyOfNoSource()))
        {
            made = (Card)template.CreateCard(seat, origin);
        }

        var rebinder = new SimRebinder(
            new Dictionary<Guid, ICard> { [made.InstanceId] = target },
            new Dictionary<Player, Player> { [seat] = controller },
            new SimServices(game.Services),
            new Dictionary<object, object>(ReferenceEqualityComparer.Instance) { [template] = game },
            keepsOtherCards: true);

        var undo = new List<Action>();
        var notCarried = new List<string>();
        var found = 0;
        // One carried thing: what the build made, rebound to the copy; false (and listed) when its code is
        // typed on another kind of card than the copy is.
        bool Rebound<T>(string what, object? made, out T again)
        {
            found++;
            try
            {
                again = (T)rebinder.Rebind(made)!;
                return true;
            }
            catch (InvalidCastException cast)
            {
                notCarried.Add(what + " " + cast.Message);
                again = default!;
                return false;
            }
        }

        foreach (var replacement in scratch.Replacements.All.Except(replacementsBefore, ReferenceEqualityComparer.Instance))
        {
            if (!Rebound($"replacement {replacement.GetType().Name}", replacement, out object again)) continue;
            game.Services.Replacements.RegisterAny(again);
            undo.Add(() => game.Services.Replacements.UnregisterAny(again));
        }

        foreach (var effect in scratch.Effects.RegisteredEffects.Except(effectsBefore))
        {
            if (!Rebound($"continuous effect {effect?.GetType().Name}", effect, out ContinuousEffect again)) continue;
            again.RenewCreationTime();
            effects.Register(again);
            undo.Add(() => effects.Unregister(again));
        }

        if (game.Services.EventBus is EventBus bus)
        {
            foreach (var (eventType, handler) in Handlers(scratch).Where(h => !handlersBefore.Any(b => ReferenceEquals(b.Handler, h.Handler))))
            {
                if (!Rebound($"handler for {eventType.Name}", handler, out Delegate again)) continue;
                bus.SubscribeTyped(eventType, again);
                undo.Add(() => bus.UnsubscribeTyped(eventType, again));
            }
        }

        foreach (var (register, restrictsCasting) in made.BattlefieldRegistrationsMade)
        {
            if (!Rebound("registration while on the battlefield", register, out Func<Action> again)) continue;
            ((Card)target).AddBattlefieldRegistration(again, restrictsCasting);
            undo.Add(() => ((Card)target).RemoveBattlefieldRegistration(again));
        }

        if (undo.Count > 0)
        {
            effects.Register(RuleEffects.WhileCopying(target, expiresAtEndOfTurn, tracking, () =>
            {
                foreach (var take in undo) take();
            }));
        }

        return new Outcome(found, found - notCarried.Count, notCarried);
    }

    /// <summary>What a copy was given: <paramref name="Found"/> registrations the card's build makes, <paramref name="Made"/> of them made for the copy, and a description of each of the others.</summary>
    internal sealed record Outcome(int Found, int Made, IReadOnlyList<string> NotCarried);

    private static IReadOnlyList<(Type Event, Delegate Handler)> Handlers(GameServices services) =>
        services.EventBus is EventBus bus ? bus.TypedHandlers() : [];
}
