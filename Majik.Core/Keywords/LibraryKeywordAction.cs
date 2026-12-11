using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

internal static class LibraryKeywordAction
{
    // CR 701.22c. Keep every private snapshot until all players have answered.
    private sealed record Look(LibraryActionIntent Intent, IReadOnlyList<ICard> Seen);

    internal static async ValueTask RunAsync(IReadOnlyList<Player> participants, LibraryOperation operation, int count,
        ResolutionContext ctx, bool keepUnasked = false, IEventBus? eventBus = null)
    {
        // CR 701.22b, 701.25c. Zero never becomes a replaceable event.
        if (count <= 0 || participants.Count == 0) return;
        var settled = new List<LibraryActionIntent>();
        foreach (var player in participants)
        {
            var proposed = new LibraryActionIntent(player, operation, count);
            var result = player.Replacements is { } bus
                ? await bus.ApplyAsync(proposed, ctx).ConfigureAwait(false)
                : proposed;
            if (result is { Count: > 0 }) settled.Add(result);
        }

        var looks = settled.Where(i => i.Operation != LibraryOperation.Draw)
            .ToDictionary(i => i.AffectedPlayer, i => new Look(i, Fx.LookAtTopN(i.AffectedPlayer, i.Count + i.ExtraSeen)));
        foreach (var (intent, seen) in looks.Values)
            LookAt.Publish(eventBus ?? EventBusRegistry.Get(intent.AffectedPlayer), intent.AffectedPlayer, intent.AffectedPlayer,
                ZoneType.Library, seen, intent.Operation.ToString());
        var decisions = ctx.Decisions;
        Separate? Partition(Player player)
        {
            if (!looks.TryGetValue(player, out var look) || look.Seen.Count == 0 || !decisions.IsSeated(player)) return null;
            var reason = look.Intent.Operation == LibraryOperation.Scry ? DecisionReason.Scry : DecisionReason.Surveil;
            return new Separate(player, new DecisionContext(reason) { View = ctx.Game }, look.Seen);
        }
        var answers = await decisions.AskInApnapOrder<Separation>(participants, ctx.Game?.ActivePlayer,
            (player, _) => Partition(player), ctx.Ct).ConfigureAwait(false);
        var partitions = answers.ToDictionary(a => a.Player, a => a.Answer);
        foreach (var intent in settled)
        {
            var player = intent.AffectedPlayer;
            if (intent.Operation == LibraryOperation.Draw)
            {
                // CR 121.2, 121.2a, 614.6. One draw-count instruction, then one intent per card.
                await Fx.DrawCardsAsync(player, intent.Count, ctx).ConfigureAwait(false);
                continue;
            }
            var seen = looks[player].Seen;
            var partition = partitions.GetValueOrDefault(player) ??
                (keepUnasked ? new Separation(seen, []) : new Separation([], seen));
            await CommitAsync(intent, partition, ctx).ConfigureAwait(false);
        }

        // CR 701.22d / 701.25d: all moves are visible to the first completion observer.
        // A surviving positive action completes even on an empty library.
        foreach (var (intent, seen) in looks.Values)
        {
            var bus = eventBus ?? EventBusRegistry.Get(intent.AffectedPlayer);
            var isSurveil = intent.Operation == LibraryOperation.Surveil;
            if (isSurveil) bus?.Publish(new SurveilEvent(intent.AffectedPlayer, intent.Count, seen));
            bus?.Publish(new KeywordActionEvent(isSurveil ? KeywordActionFamilies.Surveil : KeywordActionFamilies.Scry,
                intent.AffectedPlayer, intent.Count, seen));
        }
    }

    private static async ValueTask CommitAsync(LibraryActionIntent intent, Separation partition, ResolutionContext ctx)
    {
        var player = intent.AffectedPlayer;
        if (intent.Operation == LibraryOperation.Scry)
        {
            ScryAction.Arrange(player, partition.Kept, partition.Rest);
            return;
        }

        // CR 701.25a: destination replacements see the original library.
        // Even the first card-moved observer sees the entire partition committed.
        var zones = ZoneServiceRegistry.Get(player);
        if (zones != null && partition.Rest.Count > 0)
        {
            await zones.MoveCardsToAsync(
                partition.Rest.Select(card => new ZoneMove(card, ZoneType.Graveyard, player)).ToArray(), ctx,
                prepared: () => ScryAction.Arrange(player, partition.Kept, [])).ConfigureAwait(false);
            return;
        }
        foreach (var card in partition.Rest)
        {
            player.Zones.Library.RemoveCard(card);
            player.Zones.Graveyard.AddCard(card);
        }
        ScryAction.Arrange(player, partition.Kept, []);
    }
}
