using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Payments;
using Majik.Core.Players;
using Majik.Core.Zones;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Game.Proposals;

/// <summary>
/// CR 601.2h, 602.2b, 732.1 — the game as it was before the first cost of a cast or an
/// activation was paid. When a later cost cannot be paid, <see cref="Undo"/> takes everything
/// back: each object that left is in its zone again, at its place and as the same object (CR
/// 400.7), with its counters, attachments and controller; so is what returned because of it
/// (CR 610.3); life, energy and mana are what they were, and nothing triggers. It is not an
/// event, so no replacement effect applies and no move is announced. A player who left the game
/// meanwhile did not do so to pay: they leave the game as it was before the payment (CR 800.4a).
/// <para>CR 732.1: what moved cards to a library or from one, or shuffled it, is never reversed.
/// Such a library stays as it is now, and so does each card that went to it or came from it,
/// wherever that card is. Everything else is taken back around them.</para>
/// </summary>
internal sealed class PaidCosts
{
    private readonly Game _game;
    private readonly IReadOnlyList<Player> _inGame;
    private readonly IReadOnlyList<Spell> _spells;
    private readonly List<(Zone Zone, ICard[] Cards)> _zones = new();
    private readonly Dictionary<Card, Card.ObjectBefore> _objects = new(ReferenceEqualityComparer.Instance);
    private readonly List<Action> _restore = new();
    private readonly Action<IEnumerable<ICard>> _triggers;
    private readonly List<ContinuousEffect> _ended = new();
    private readonly List<object> _used = new();

    private PaidCosts(Game game)
    {
        _game = game;
        _inGame = game.PlayersInGame;
        _spells = game.Services.Stack.GetAll().OfType<Spell>().ToList();
        foreach (var player in game.Players)
        {
            _restore.Add(player.RememberForReversal());
            foreach (var type in Enum.GetValues<ZoneType>())
            {
                if (type == ZoneType.None || player.Zones.GetZone(type) is not Zone zone) continue;
                var cards = zone.CardsView.ToArray();
                _zones.Add((zone, cards));
                foreach (var card in cards.OfType<Card>()) _objects[card] = card.RememberObject();
            }
        }
        _restore.Add(game.Services.TurnState.RememberForReversal());
        _triggers = game.Services.Triggers.RememberForReversal();
        game.Services.Effects.EndedSince = _ended;
        if (game.Services.Replacements is { } replacements) replacements.UsedSince = _used;
    }

    /// <summary>The game as it is now; null when nothing of <paramref name="cost"/> but its mana,
    /// or a source that taps, would have to be taken back.</summary>
    public static PaidCosts? Remember(TotalCost cost, PaymentPlan plan, PaymentContext context)
    {
        if (context.Payer.Game is not { } game) return null;
        var parts = cost.Parts.Where(part => part is not ManaCostCost).ToList();
        var simple = cost.Additional.IsEmpty && cost.Alternative is null && plan.LifePips.Count == 0
            && (parts.Count == 0 || parts is [AdditionalCost { CostType: AdditionalCostType.Tap }]);
        return simple ? null : new PaidCosts(game);
    }

    /// <summary>Every cost has been paid.</summary>
    public void Paid()
    {
        if (ReferenceEquals(_game.Services.Effects.EndedSince, _ended)) _game.Services.Effects.EndedSince = null;
        if (_game.Services.Replacements is { } replacements && ReferenceEquals(replacements.UsedSince, _used))
            replacements.UsedSince = null;
    }

    public void Undo()
    {
        Paid();
        var kept = WhatALibraryKeeps();
        var moved = _objects.Values.Where(was => !kept.Contains(was.Card)).Where(was => was.Card.Ref != was.Object || was.Card.Zone != was.Zone).ToList();
        // Made by what is undone (a token): it is in no zone.
        var made = _zones.SelectMany(z => z.Zone.CardsView).OfType<Card>().Where(c => !_objects.ContainsKey(c)).ToList();

        // What a permanent registered as it entered ends, and is made again by the one it was.
        foreach (var card in moved.Select(was => was.Card).Concat(made))
            if (card.Zone == ZoneType.Battlefield) card.NotifyZoneChange(ZoneType.Battlefield, ZoneType.None);

        var held = _zones.Select(z => (z.Zone, Cards: z.Zone.Type == ZoneType.Library && Changed(z.Zone, z.Cards)
            ? z.Zone.CardsView.ToArray()
            : kept.Count == 0 ? z.Cards
            : [.. z.Cards.Where(c => !kept.Contains(c)), .. z.Zone.CardsView.Where(kept.Contains)])).ToList();
        foreach (var (zone, cards) in held) zone.HoldAgain(cards);
        foreach (var was in _objects.Values)
            if (kept.Contains(was.Card)) continue;
            else if (was.Zone == ZoneType.Battlefield || was.Card.Ref != was.Object || was.Card.Zone != was.Zone)
                was.Card.BecomeAgain(was);
        foreach (var card in made) card.KeepIdentityWhile(() => card.Zone = ZoneType.None);
        foreach (var was in moved)
            if (was.Zone == ZoneType.Battlefield) was.Card.NotifyZoneChange(ZoneType.None, ZoneType.Battlefield);

        var effects = _game.Services.Effects;
        effects.Prune();
        foreach (var effect in _ended) effects.Resume(effect);
        if (kept.Count > 0) effects.Prune(); // the effects on what a library has kept
        foreach (var effect in _used) _game.Services.Replacements?.Resume(effect);
        effects.SyncAbilityGrants();
        foreach (var restore in _restore) restore();
        _triggers(moved.Select(was => (ICard)was.Card));
        foreach (var was in moved) _game.Services.Zones.NoteMoveTakenBack(was.Card);
        foreach (var player in _inGame)
            if (player.HasLost) _game.LeaveAsItWas(player, _spells);
    }

    private static bool Changed(Zone library, ICard[] before) => !library.CardsView.SequenceEqual(before);

    /// <summary>CR 732.1. The cards that went to a library or left one since, and what each of
    /// them held in exile: its duration is over, so that is back (CR 610.3).</summary>
    private HashSet<ICard> WhatALibraryKeeps()
    {
        var kept = new HashSet<ICard>(ReferenceEqualityComparer.Instance);
        foreach (var (zone, before) in _zones)
        {
            if (zone.Type != ZoneType.Library || !Changed(zone, before)) continue;
            var crossed = new HashSet<ICard>(before, ReferenceEqualityComparer.Instance);
            crossed.SymmetricExceptWith(zone.CardsView);
            kept.UnionWith(crossed);
        }
        foreach (var card in kept.OfType<Card>().ToList())
            if (_objects.TryGetValue(card, out var was) && was.State?.Permanent?.ReturnsOnDeparture is { } held)
                kept.UnionWith(held.Select(hold => hold.Card));
        return kept;
    }
}
