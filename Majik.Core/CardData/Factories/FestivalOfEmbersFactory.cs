using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Festival of Embers (Modern Horizons 3 — {4}{R} red
/// Enchantment).
///
/// Oracle text (verified against Scryfall):
///   "During your turn, you may cast instant and sorcery spells from your
///    graveyard by paying 1 life in addition to their other costs.
///    If a card or token would be put into your graveyard from anywhere,
///    exile it instead.
///    {1}{R}: Sacrifice this enchantment."
///
/// Festival of Embers is the persistent-enchantment analogue of
/// <see cref="YawgmothsWillFactory"/> (cast spells from your graveyard +
/// graveyard→exile replacement), narrowed to <b>instant and sorcery</b>
/// spells, with a <b>+1 life rider</b> on each grave-cast and a self-sacrifice
/// activated ability. The graveyard→exile half is the
/// <see cref="DryadMilitantFactory"/> / Rest-in-Peace pattern (a CR 614
/// replacement gated on the enchantment being on the battlefield — NOT
/// EOT-expirable), scoped to the controller's own cards (and tokens).
///
/// The base card shape (name / Enchantment / {4}{R} / red) is materialised
/// from the embedded JSON definition (<c>festival-of-embers.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>; the replacement + sac ability are
/// layered on in C# (same posture as <see cref="SealOfFireFactory"/> /
/// <see cref="DryadMilitantFactory"/>).
///
/// ## Implemented (v1)
/// - <b>Enchantment shape</b> at {4}{R}, red (mana value 5).
/// - <b>Static grant — "During your turn, you may cast instant and sorcery
///   spells from your graveyard by paying 1 life in addition to their other
///   costs" (CR 601.3 / CR 118.8)</b>: registered with
///   <see cref="ZonePlayPermissions.WhileOnBattlefield"/>, so its controller holds
///   it while Festival is on the battlefield. The priority offer lists their
///   graveyard instants and sorceries during their turn
///   (<see cref="PlayPermissions.Casts"/>); a cast made this way pays the card's
///   own cost and 1 life. There is no once-per-turn cap (unlike Lurrus).
/// - <b>Static replacement — "If a card or token would be put into your
///   graveyard from anywhere, exile it instead" (CR 614)</b>: a
///   <see cref="FestivalOfEmbersGraveToExileReplacement"/> registered on the
///   supplied <see cref="ReplacementBus"/>, rewriting every
///   <see cref="ZoneMoveIntent"/> headed to <see cref="ZoneType.Graveyard"/>
///   whose moving card is owned by Festival's controller to
///   <see cref="ZoneType.Exile"/>. Gated on the enchantment being on the
///   battlefield (CR 614.6) so a destroyed / bounced Festival stops rewriting
///   immediately — NOT EOT-expirable (unlike Yawgmoth's Will, which is a
///   one-turn sorcery effect). "a card or token" — the rewrite keys on the
///   moving card's owner only, so token copies the controller owns are covered
///   too.
/// - <b>Activated — "{1}{R}: Sacrifice this enchantment" (CR 602)</b>: an
///   <see cref="ActivatedAbility"/> with a <see cref="ManaCostCost"/>("{1}{R}")
///   cost whose effect sacrifices Festival itself (CR 701.16a). When a bus is
///   supplied the sacrifice publishes a <see cref="PermanentSacrificedEvent"/>
///   crediting the controller (aristocrat seam).
///
/// ## Deferred (v1 gaps)
/// - <b>Replacement-ordering prompt</b> (CR 616.1): overlapping graveyard
///   replacements (Rest in Peace / Leyline of the Void / another Festival)
///   apply in registration order — affected-player choice deferred, same gap as
///   every other graveyard-replacement factory.
/// </summary>
[CardName("Festival of Embers")]
public static class FestivalOfEmbersFactory
{
    public const string CardName = "Festival of Embers";
    public const string Slug = "festival-of-embers";

    /// <summary>CR 118.8 — the life paid in addition to a grave-cast's other
    /// costs.</summary>
    public const int GraveCastLifeCost = 1;

    /// <summary>The self-sacrifice activated ability's mana cost.</summary>
    public const string SacrificeManaCost = "{1}{R}";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Construct Festival of Embers with its permission + sac ability
    /// only (no replacement-bus wiring). This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to — suitable for shape /
    /// dispatcher tests. The graveyard→exile replacement is skipped on this
    /// path (same v1 posture as <see cref="DryadMilitantFactory"/> /
    /// <see cref="RestInPeaceFactory"/>: the bus-aware overload registers it).
    /// </summary>
    public static Enchantment Create(Player owner) =>
        Create(owner, replacements: null, eventBus: null);

    /// <summary>
    /// Canonical builder.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="replacements">Bus on which the graveyard→exile replacement
    /// is registered. Null → the replacement half is skipped (card identity +
    /// permission + sac ability only).</param>
    /// <param name="eventBus">When non-null, the self-sacrifice cost / effect
    /// publishes a <see cref="PermanentSacrificedEvent"/> (CR 701.16a).</param>
    public static Enchantment Create(Player owner, ReplacementBus? replacements, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Enchantment,
        // {4}{R}, red). The JSON carries no abilities — behaviour is layered on.
        var card = (Enchantment)CardDefinitionFactory.Build(Definition, owner);
        Permanent abilitySource = card;

        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description:
                "During your turn, you may cast instant and sorcery spells from "
                + "your graveyard by paying 1 life in addition to their other costs.",
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));
        // CR 601.3 — the permission itself, held while Festival is on the
        // battlefield. The 1 life is paid with the other costs (CR 601.2f, h).
        ZonePlayPermissions.WhileOnBattlefield(card, new ZonePlayPermission
        {
            From = ZoneType.Graveyard,
            Spells = IsInstantOrSorcery,
            DuringYourTurnOnly = true,
            AdditionalLife = GraveCastLifeCost,
        });

        // ----------------------------------------------------------------
        // Static replacement — "If a card or token would be put into your
        // graveyard from anywhere, exile it instead." (CR 614)
        //
        // Gated on Festival being on the battlefield, so blink / bounce /
        // destroy stop the rewrite immediately. NOT EOT-expirable.
        // ----------------------------------------------------------------
        replacements?.Register<ZoneMoveIntent>(
            new FestivalOfEmbersGraveToExileReplacement(card));

        // ----------------------------------------------------------------
        // Activated — "{1}{R}: Sacrifice this enchantment." (CR 602)
        //
        // Mana cost {1}{R}; the effect sacrifices Festival itself. When a bus
        // is supplied the sacrifice publishes PermanentSacrificedEvent
        // (CR 701.16a). The sacrifice is the EFFECT here (not a cost), so it is
        // performed in the resolution closure.
        // ----------------------------------------------------------------
        var sacEffect = new Effect(
            $"{CardName}: sacrifice this enchantment",
            async rc =>
            {
                if (rc.SourceIsStillThatPermanent(abilitySource))
                    await SacrificeSelfAsync(abilitySource, owner, ResolvingGame.EventBus(rc, eventBus), rc).ConfigureAwait(false);
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[]
            {
                new ManaCostCost(SacrificeManaCost),
            },
            effects: new IEffect[] { sacEffect }));

        return card;
    }

    /// <summary>
    /// CR 304 / CR 305 — a card is an instant or sorcery card iff its card
    /// types include <see cref="CardType.Instant"/> or
    /// <see cref="CardType.Sorcery"/>.
    /// </summary>
    internal static bool IsInstantOrSorcery(ICard card)
    {
        if (card == null) return false;
        return card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery);
    }

    /// <summary>
    /// Move Festival from the battlefield to its owner's graveyard (CR 701.16a).
    /// When a bus is supplied, route through <see cref="Fx.Sacrifice(ICard)"/>
    /// so a <see cref="PermanentSacrificedEvent"/> is published. Idempotent —
    /// no-op if Festival is already off the battlefield.
    /// </summary>
    private static async ValueTask SacrificeSelfAsync(Permanent festival, Player owner, IEventBus? eventBus, ResolutionContext rc)
    {
        if (festival.Zone != ZoneType.Battlefield) return;

        if (eventBus != null)
        {
            await Fx.SacrificeAsync(festival, rc).ConfigureAwait(false);
            return;
        }

        owner.Zones.Battlefield.RemoveCard(festival);
        owner.Zones.Graveyard.AddCard(festival);
        festival.SetZone(ZoneType.Graveyard);
    }
}

/// <summary>
/// CR 614 replacement effect: while Festival of Embers is on the battlefield,
/// every <see cref="ZoneMoveIntent"/> headed to <see cref="ZoneType.Graveyard"/>
/// whose moving card is owned by Festival's controller ("your graveyard") is
/// rewritten to <see cref="ZoneType.Exile"/>. "a card or token … from anywhere"
/// — no source-zone gate, and token-ness is irrelevant (the rewrite keys on the
/// owner only). NOT EOT-expirable — the static stays live as long as Festival is
/// on the battlefield (CR 614.6).
/// </summary>
public sealed class FestivalOfEmbersGraveToExileReplacement : IReplacementEffect<ZoneMoveIntent>, IReplacementSource
{
    Majik.Core.Cards.ICard? IReplacementSource.Source => _source;

    private readonly Card _source;

    public FestivalOfEmbersGraveToExileReplacement(Card source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public bool OneShot => false;
    public object? Tag => this;

    public bool Applies(ZoneMoveIntent intent, IReadOnlyList<object> history)
    {
        if (_source.Zone != ZoneType.Battlefield) return false;
        if (intent.ToZone != ZoneType.Graveyard) return false;

        // "your graveyard" — only the controller's own cards (CR 109.5).
        var controller = _source.Controller;
        if (controller == null) return false;
        return ReferenceEquals(intent.Card.Owner, controller);
    }

    public ZoneMoveIntent? Replace(ZoneMoveIntent intent, IReadOnlyList<object> history) =>
        intent with { ToZone = ZoneType.Exile };
}
