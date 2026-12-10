using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Rules.Sba.Checks;

/// <summary>
/// CR 704.6d / 903.9a — in a Commander game, if a commander is in a graveyard
/// or in exile and was put there since state-based actions were last checked,
/// its owner may put it into the command zone.
/// <list type="bullet">
/// <item>The commander really is in the graveyard or in exile first: what
/// triggers on it dying or leaving has triggered, and an effect that exiled it
/// "until" something has lost it once it moves on (CR 400.7).</item>
/// <item>"Since state-based actions were last checked" is the object: each
/// arrival is a new object (CR 400.7), and the game records the one its owner
/// left where it is (<see cref="CommanderState.OwnerLeftItThere"/>), so an
/// owner is asked once per arrival and never again about that object.</item>
/// <item>The owner answers, whoever controlled it (a stolen commander's
/// controller is not asked), through
/// <see cref="CommandZoneReturn.AskOwnerAsync"/>. A copy of a commander is not
/// a commander (CR 903.3) and a token is in neither zone for long (CR 704.5d).</item>
/// <item>Several at once: each owner answers, in APNAP order (CR 101.4), then
/// the commanders move together (CR 704.3).</item>
/// </list>
/// A game without commanders has nothing to look for.
/// </summary>
public sealed class CommanderReturnCheck : IStateBasedActionCheck
{
    public string Name => "CommanderReturn";

    public async ValueTask<bool> ExecuteAsync(SbaContext ctx)
    {
        var commanders = ctx.Players.Select(p => p.Game).FirstOrDefault(g => g is not null)?.Commanders;
        if (commanders is null || commanders.Commanders.Count == 0 || ctx.ZoneService is not { } zones) return false;

        var arrivals = Arrivals(ctx.Players, commanders);
        if (arrivals.Count == 0) return false;

        // CR 704.3 — every answer is given, then the commanders move together.
        var returning = new List<(Card Commander, ZoneType From)>();
        foreach (var (owner, commander) in arrivals)
        {
            var question = CommandZoneReturn.QuestionFrom(commander.Name, commander.Zone);
            if (await CommandZoneReturn.AskOwnerAsync(owner, commander, question).ConfigureAwait(false))
                returning.Add((commander, commander.Zone));
            else
                commanders.NoteOwnerLeftItThere(commander);
        }

        // CR 704.3 — part of the pass's one event (the scope joins the pass's).
        using var together = zones.Simultaneously();
        foreach (var (commander, from) in returning)
        {
            zones.MoveCard(commander, from, ZoneType.Command);
            ctx.Report(
                $"{commander.Name} put into the command zone from {from.ToString().ToLowerInvariant()} by its owner (CR 903.9a)");
        }

        return returning.Count > 0;
    }

    /// <summary>The commanders in a graveyard or in exile whose owner has not
    /// answered for the object they are, with that owner: owners in APNAP
    /// order, each owner's in the order their commanders are listed.</summary>
    private static List<(Player Owner, Card Commander)> Arrivals(IReadOnlyList<Player> players, CommanderState commanders)
    {
        var found = new List<(Player Owner, Card Commander)>();
        foreach (var holder in players)
        {
            Look(holder.Zones.Graveyard);
            Look(holder.Zones.Exile);
        }

        if (found.Count < 2) return found;
        // Each owner's in the order their commanders are listed; then the
        // owners in APNAP order (before the first turn nobody is the active
        // player: seat order).
        var listed = commanders.Commanders.Select(c => c.Card).ToList();
        var inListedOrder = found.OrderBy(a => listed.IndexOf(a.Commander.Ref.CardId)).ToList();
        return ApnapOrdering.By(inListedOrder, static a => a.Owner, players, ApnapOrdering.ActiveAmong(players)).ToList();

        void Look(IZone zone)
        {
            var cards = zone.CardsView;
            for (var i = 0; i < cards.Count; i++)
            {
                // Only cards are here: a face-down permanent or a back face
                // became its card as it arrived (CR 708.9, 712.8a).
                if (cards[i] is not Card card || !commanders.IsCommander(card.Ref.CardId)) continue;
                if (commanders.OwnerLeftItThere(card)) continue;
                if (commanders.Of(card) is { } info && CommandZoneReturn.OwnerOf(info, card) is { } owner)
                    found.Add((owner, card));
            }
        }
    }
}
