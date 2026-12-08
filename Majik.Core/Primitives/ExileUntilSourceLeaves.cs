using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// The one mechanism for "exile … until this [permanent] leaves the
/// battlefield" on a single ability (Banishing Light, Glass Casket, Brain
/// Maggot, Kitesail Freebooter, …; #4120). One instance per source card; the
/// card's ability exiles through it and the return is built with it.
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
///   is; a token has ceased to exist (CR 111.8, 704.5d). An Aura returns only
///   attached to the permanent it enchanted when it was exiled, if that is
///   still on the battlefield as the same object; otherwise it stays in exile
///   (CR 303.4g). The owner choosing another object to enchant (CR 303.4f) is
///   not modelled.</item>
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

    private sealed record Held(ICard Card, Player Owner, ZoneType From, Permanent? Host, int? HostZoneChanges);

    private ExileUntilSourceLeaves(ICard source) => _source = source;

    /// <summary>
    /// The mechanism for <paramref name="source"/>: builds the return, adds it
    /// to the card's abilities (so the card binds it as it enters the
    /// battlefield) and registers it with <paramref name="triggers"/> when given.
    /// </summary>
    public static ExileUntilSourceLeaves For(ICard source, Player controller, TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(controller);
        var until = new ExileUntilSourceLeaves(source);
        var leaves = new EventTriggerCondition<CardMovedEvent>(
            (e, _) => ReferenceEquals(e.Card, source) && e.FromZone == ZoneType.Battlefield);
        var returnAll = new Effect(
            $"{source.Name}: the cards exiled until it left the battlefield return (CR 610.3)",
            until.ReturnAll);
        var ret = new TriggeredAbility(
            source: source,
            controller: controller,
            condition: leaves,
            effects: new IEffect[] { returnAll },
            // CR 603.10a — the leave is seen as the permanent last existed on
            // the battlefield.
            activeZones: new[] { ZoneType.Battlefield })
        {
            ResolvesAtOnce = true,
        };
        source.AddAbility(ret);
        triggers?.RegisterTriggeredAbility(ret);
        return until;
    }

    /// <summary>The cards exiled with the source and not yet returned.</summary>
    public IReadOnlyList<ICard> Exiled => _held.Select(h => h.Card).ToList();

    /// <summary>
    /// CR 400.7 — <paramref name="source"/> is on the battlefield and, when
    /// <paramref name="zoneChangesWhenTriggered"/> is known, has not changed
    /// zones since then.
    /// </summary>
    public static bool IsSameObjectOnTheBattlefield(ICard source, int? zoneChangesWhenTriggered)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Zone != ZoneType.Battlefield) return false;
        return zoneChangesWhenTriggered is not int then
            || source is not Card card
            || card.ZoneChangeCount == then;
    }

    /// <summary>CR 610.3c — whether the resolving ability may exile: its
    /// source is still the object it triggered for.</summary>
    public bool CanExile(ResolutionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return IsSameObjectOnTheBattlefield(_source, ctx.SourceZoneChangesWhenTriggered);
    }

    /// <summary>CR 610.3c — as <see cref="CanExile(ResolutionContext)"/>, for
    /// an effect that reads its triggered ability rather than a context.</summary>
    public bool CanExile(TriggeredAbility trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return IsSameObjectOnTheBattlefield(_source, trigger.SourceZoneChangesWhenTriggered);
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
        if (owner is null) return false;
        var from = card.Zone;
        var host = (card as Permanent)?.AttachedTo;
        var hostZoneChanges = (host as Card)?.ZoneChangeCount;

        TakeOut(card, owner);
        // The exile zone's add commits the move through the zone funnel.
        owner.Zones.Exile.AddCard(card);
        // A replacement may have sent it elsewhere (CR 614): then it is not
        // exiled with the source and nothing returns.
        if (card.Zone != ZoneType.Exile) return false;

        _held.Add(new Held(card, owner, from, host, hostZoneChanges));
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

    private void ReturnAll()
    {
        // CR 610.3 — the return happens once; a later leave of the same card
        // (a new object) returns only what it exiled itself.
        var held = _held.ToList();
        _held.Clear();
        foreach (var h in held) Return(h);
    }

    private static void Return(Held h)
    {
        var card = h.Card;
        // CR 400.7 — a card that has left exile since is a new object.
        if (card.Zone != ZoneType.Exile) return;
        // CR 111.8 / 704.5d — a token that left the battlefield has ceased to exist.
        if (card is Permanent { IsToken: true }) return;

        if (h.From != ZoneType.Battlefield)
        {
            // A card exiled from a hand (Brain Maggot) returns to its owner's hand.
            h.Owner.Zones.Exile.RemoveCard(card);
            h.Owner.Zones.GetZone(h.From).AddCard(card);
            // A hand add is not funnelled yet (#3932): set the zone.
            if (card.Zone != h.From) card.SetZone(h.From);
            return;
        }

        Permanent? host = null;
        if (CurrentTypes.HasSubtype(card, CardSubtype.Aura))
        {
            // CR 303.4g — an Aura with nothing to enchant stays in exile.
            if (h.Host is not { Zone: ZoneType.Battlefield } stillThere
                || (h.HostZoneChanges is int n && stillThere is Card hostCard && hostCard.ZoneChangeCount != n))
            {
                return;
            }
            host = stillThere;
        }

        h.Owner.Zones.Exile.RemoveCard(card);
        h.Owner.Zones.Battlefield.AddCard(card);
        // CR 610.3 — "under its owner's control".
        if (card is Card returned) returned.ChangeController(h.Owner);
        if (host != null && card is Permanent aura) aura.AttachTo(host);
    }
}
