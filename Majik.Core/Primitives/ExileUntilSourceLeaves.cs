using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Services;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// The one mechanism for "exile … until this [permanent] leaves the
/// battlefield" on a single ability (Banishing Light, Glass Casket, Brain
/// Maggot, Kitesail Freebooter, …; #4120). One instance per source card; the
/// card's ability exiles through it and schedules the return on the source object.
/// <list type="bullet">
///   <item><b>The exile (CR 610.3c, 400.7).</b> As the ability resolves, the
///   card is exiled only if its source is still the object the ability
///   triggered for: on the battlefield and not moved since. A source that has
///   left (destroyed, bounced) or was flickered in response (back as a new
///   object) exiles nothing, so nothing is exiled for good.</item>
///   <item><b>The return (CR 610.3).</b> When the source leaves the
///   battlefield, every card exiled with it returns at once to the zone it
///   came from: a permanent to the battlefield under its owner's control, a
///   card from a hand to its owner's hand. It is a one-shot effect made
///   immediately after the event, not a triggered ability: it never uses the
///   stack (<see cref="TriggeredAbility.ResolvesAtOnce"/>). A returned card is
///   a new object (CR 400.7). A card that has left exile since stays where it
///   is; a token has ceased to exist (CR 111.8, 704.5d). The owner chooses a returning Aura's
///   host as it enters (Rule 303.4f/g).</item>
/// </list>
/// The two-ability form ("When this enters, exile … When this leaves, return
/// …": Oblivion Ring, Journey to Nowhere, Tidehollow Sculler) is a different
/// rule: its exile happens even when the source has left, and the card stays
/// exiled. It does not use this class.
/// </summary>
public sealed class ExileUntilSourceLeaves
{
    private readonly ICard _source;
    private readonly List<Held> _held = new();

    private sealed record Held(ICard Card, Player Owner, ZoneType From, TrackedObject? Exiled);

    private ExileUntilSourceLeaves(ICard source) => _source = source;

    /// <summary>The source's exile ability. A return is created only when a card is exiled (CR 610.3).</summary>
    public static ExileUntilSourceLeaves For(ICard source, Player controller, TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controller);
        return new ExileUntilSourceLeaves(source);
    }

    /// <summary>The cards exiled with the source and not yet returned.</summary>
    public IReadOnlyList<ICard> Exiled => _held.Select(h => h.Card).ToList();

    /// <summary>CR 610.3c — whether the resolving ability may exile: its
    /// source is still the object it triggered for
    /// (<see cref="ResolutionContext.SourceIsStillThatPermanent"/>).</summary>
    public bool CanExile(ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.SourceIsStillThatPermanent(_source);
    }

    /// <summary>CR 610.3c — as <see cref="CanExile(ResolutionContext)"/>, for
    /// an effect that reads its triggered ability rather than a context.</summary>
    public bool CanExile(TriggeredAbility trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return ResolutionContext.IsStillThatPermanent(_source, trigger.SourceObject);
    }

    /// <summary>Exile <paramref name="card"/> until the source leaves, if the
    /// source is still the object the ability triggered for. Returns whether
    /// it was exiled.</summary>
    public bool Exile(ResolutionContext ctx, ICard card) => CanExile(ctx) && ExileNow(card);

    /// <summary>As <see cref="Exile(ResolutionContext, ICard)"/>, for an
    /// effect that reads its triggered ability.</summary>
    public bool Exile(TriggeredAbility trigger, ICard card) => CanExile(trigger) && ExileNow(card);

    private bool ExileNow(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var owner = card.Owner;
        if (owner is null || _source is not Permanent source) return false;
        var from = card.Zone;
        var sourceObject = source.LiveState;
        TakeOut(card, owner);
        // The exile zone's add commits the move through the zone funnel.
        owner.Zones.Exile.AddCard(card);
        // A replacement may have sent it elsewhere (CR 614): then it is not
        // exiled with the source and nothing returns.
        if (card.Zone != ZoneType.Exile) return false;

        var held = new Held(card, owner, from, TrackedObject.Of(card));
        _held.Add(held);
        // CR 610.3, 707.4: the duration belongs to this battlefield object, including
        // while a later copy effect covers the ability that exiled the card.
        sourceObject.ReturnsOnDeparture += () =>
        {
            _held.Remove(held);
            Return(held);
        };
        return true;
    }

    private static void TakeOut(ICard card, Player owner)
    {
        if (card.Zone == ZoneType.Battlefield)
        {
            // A permanent sits in its controller's battlefield list.
            var controller = (card as Permanent)?.Controller ?? owner;
            controller.Zones.Battlefield.RemoveCard(card);
            if (!ReferenceEquals(controller, owner)) owner.Zones.Battlefield.RemoveCard(card);
            return;
        }
        owner.Zones.GetZone(card.Zone).RemoveCard(card);
    }

    private static void Return(Held h)
    {
        var card = h.Card;
        // CR 400.7 — a card that has left exile since is a new object, also
        // when it is in exile again.
        if (card.Zone != ZoneType.Exile || h.Exiled is { IsGone: true }) return;
        // CR 111.8 / 704.5d — a token that left the battlefield has ceased to exist.
        if (card is Permanent { IsToken: true }) return;

        var zones = ZoneServiceRegistry.Get(h.Owner) ?? Game.GameBuilder.BuildDetached().Services.Zones;
        zones.MoveCardTo(card, h.From, h.From == ZoneType.Battlefield ? h.Owner : null);
    }
}
