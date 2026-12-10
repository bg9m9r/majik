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
/// registered while its layer 1 copy effect determines the copiable values (<see cref="CopyGifts"/>).
/// A definition card materializes its frames onto the copy (<see cref="Majik.Core.Definitions.CopiedFace"/>), the same call that
/// builds the card; a token that is a copy is built as the card (<see cref="Majik.Core.Tokens.TokenFactory.CreateCopies"/>).
/// </summary>
internal sealed class CopiedRegistrations(GameServices services)
{
    private readonly IReadOnlyList<object> _replacementsBefore = services.Replacements.All;
    private readonly List<ContinuousEffect> _effectsBefore = [.. services.Effects.RegisteredEffects];
    private readonly IReadOnlyList<(Type Event, Delegate Handler)> _handlersBefore = Handlers(services);

    /// <summary>
    /// Give <paramref name="target"/> what the build of the card named <paramref name="origin"/> registers.
    /// </summary>
    /// <returns>What the build registered, what was made for the permanent, and what could not be: a
    /// registration whose code is typed on another kind of card than the copy is (a creature's effect on
    /// a land, #5432). When one cannot be made, none is (a part made from a half-rebound capture would
    /// hold the template's card). The guard (CopiedRegistrationsGuardTests) holds the pool to it.</returns>
    internal static Outcome Give(
        Permanent target, string origin, CopyGifts gifts)
    {
        var controller = target.Controller ?? target.Owner;
        if (controller?.Game is not { } game || game.Services.Cards is not { } cards || cards.GetByName(origin) is null)
            return new Outcome(0, 0, []);

        var (template, seat) = GameBuilder.BuildTemplate(cards, "template");
        var build = new CopiedRegistrations(template.Services);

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

        return build.Collect(made, game, gifts, rebinder);
    }

    /// <summary>The registrations made by one card build. A token owns the originals. A permanent
    /// copying another card gets the same inventory rebound from the template game.</summary>
    internal Outcome Collect(Card made, Game.Game destination, CopyGifts gifts, SimRebinder? rebinder = null)
    {
        // Everything is rebound first and registered only when all of it could be: the rebinder shares one
        // copy of what several registrations hold (a factory's captured locals), and a rebind that fails part
        // way leaves that copy with the template's card in it, which a later registration would then reach.
        var notCarried = new List<string>();
        var registrations = new List<(Action Give, Action Take)>();
        var effects = new List<ContinuousEffect>();
        var entries = new List<Cards.BattlefieldRegistrations.Entry>();
        var found = 0;
        bool Rebound<T>(string what, object? made, out T again)
        {
            found++;
            try
            {
                again = rebinder is null ? (T)made! : (T)rebinder.Rebind(made)!;
                return true;
            }
            catch (InvalidCastException cast)
            {
                // Its code is typed on another kind of card than the copy is (#5432).
                notCarried.Add(what + " " + cast.Message);
                again = default!;
                return false;
            }
        }

        var replacements = destination.Services.Replacements;
        foreach (var replacement in services.Replacements.All.Except(_replacementsBefore, ReferenceEqualityComparer.Instance))
        {
            if (!Rebound($"replacement {replacement.GetType().Name}", replacement, out object again)) continue;
            registrations.Add((() => replacements.RegisterAny(again), () => replacements.UnregisterAny(again)));
        }

        foreach (var effect in services.Effects.RegisteredEffects.Except(_effectsBefore))
        {
            if (!Rebound($"continuous effect {effect?.GetType().Name}", effect, out ContinuousEffect again)) continue;
            effects.Add(again);
        }

        if (destination.Services.EventBus is EventBus bus)
        {
            foreach (var (eventType, handler) in Handlers(services).Where(h => !_handlersBefore.Any(b => ReferenceEquals(b.Handler, h.Handler))))
            {
                if (!Rebound($"handler for {eventType.Name}", handler, out Delegate again)) continue;
                registrations.Add((() => bus.SubscribeTyped(eventType, again), () => bus.UnsubscribeTyped(eventType, again)));
            }
        }

        foreach (var entry in made.BattlefieldRegistrationsMade)
        {
            if (!Rebound("registration while on the battlefield", entry, out Cards.BattlefieldRegistrations.Entry again)) continue;
            entries.Add(again);
        }

        if (notCarried.Count > 0) return new Outcome(found, 0, notCarried);

        foreach (var (give, take) in registrations) gifts.Add(give, take);
        foreach (var entry in entries) gifts.OwnBattlefieldEntry(entry);
        foreach (var effect in effects)
        {
            if (rebinder is not null) effect.RenewCreationTime(destination.Timestamps);
            gifts.Add(effect);
        }

        return new Outcome(found, found, []);
    }

    /// <summary>What a copy was given: <paramref name="Found"/> registrations the card's build makes, <paramref name="Made"/> of them made for the copy, and a description of each of the others.</summary>
    internal sealed record Outcome(int Found, int Made, IReadOnlyList<string> NotCarried);

    private static IReadOnlyList<(Type Event, Delegate Handler)> Handlers(GameServices services) =>
        services.EventBus is EventBus bus ? bus.TypedHandlers() : [];
}
