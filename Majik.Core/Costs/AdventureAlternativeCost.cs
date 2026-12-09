using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 715 — Adventure. Cast an adventurer card from hand as its
/// alternative-characteristics (Instant or Sorcery) spell, paying the
/// Adventure mana cost INSTEAD of the printed creature cost (CR 715.3,
/// 715.3a). On resolution the card is exiled instead of going to the
/// graveyard or the battlefield (CR 715.3d); while it remains in exile
/// the player who cast the adventure may cast the creature from exile for its
/// printed mana cost — modelled via the existing
/// <see cref="Card.RuntimeExileCastAllowedCaster"/> probe surface +
/// <see cref="ExileCastAlternativeCost"/>, same shape Ragavan / Cascade /
/// Suspend already use.
///
/// Legality (see <see cref="CanCastFor"/>):
///   - card carries a non-null <see cref="Card.AdventureSpec"/>
///     (only adventurer cards expose this metadata),
///   - card is in its owner's hand (CR 715.3 — "as a player plays an
///     adventurer card, the player chooses whether they play the card
///     normally or as an Adventure"; "plays" is restricted to the
///     standard cast-from-hand zone unless another effect grants an
///     alternative source),
///   - caster is the card's owner (no opponent-cast permission here;
///     casts from opponent's library via Ragavan etc. take the printed
///     creature path through <see cref="ExileCastAlternativeCost"/>).
///
/// Sorcery-speed gating for sorcery Adventures (CR 117.1 + CR 715.3b —
/// "while on the stack as an Adventure, the spell has only its
/// alternative characteristics") is enforced in
/// <see cref="Majik.Core.Game.SpellCastFlow"/> via
/// <see cref="IsLegalInContext"/> — same pattern Pitch alt-cost uses for
/// its own contextual ("if it's not your turn") gate.
/// </summary>
public sealed class AdventureAlternativeCost : IFaceCastCost
{
    public string Description => $"Adventure {AlternativeManaCost}";
    public ManaCost AlternativeManaCost => WithoutPayingManaCost ? ManaCost.Zero : _adventureCost;
    private readonly ManaCost _adventureCost;

    /// <summary>The adventure as an effect casts it without paying its mana
    /// cost (CR 118.9a).</summary>
    public bool WithoutPayingManaCost { get; init; }

    /// <summary>
    /// CR 715.3d — Adventure spells exile on resolution instead of being
    /// put into their owner's graveyard. Engine plumbing: stamped onto
    /// <see cref="Spells.Spell.PostResolutionZoneOverride"/> by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> at cast time; consulted
    /// by <see cref="Majik.Core.Services.StackResolver"/> instead of the
    /// printed-type default.
    /// </summary>
    public ZoneType? PostResolutionZone => ZoneType.Exile;

    /// <summary>True when the Adventure half is a Sorcery (vs Instant).
    /// Drives the sorcery-speed gate.</summary>
    public bool IsSorcerySpeed { get; }

    public AdventureAlternativeCost(ManaCost adventureCost, bool isSorcerySpeed)
    {
        _adventureCost = adventureCost ?? throw new ArgumentNullException(nameof(adventureCost));
        IsSorcerySpeed = isSorcerySpeed;
    }

    /// <summary>The adventure <paramref name="spec"/> describes, for its
    /// card: its mana cost and timing, and the spell cast.</summary>
    public AdventureAlternativeCost(Majik.Core.CardData.Adventures.AdventureSpec spec)
        : this((spec ?? throw new ArgumentNullException(nameof(spec))).ManaCost, spec.IsSorcery)
    {
        Spec = spec;
    }

    /// <summary>The adventure, when the cost was built from one.</summary>
    public Majik.Core.CardData.Adventures.AdventureSpec? Spec { get; }

    /// <inheritdoc/>
    public string FaceName => Spec?.Name ?? "Adventure";

    /// <summary>
    /// CR 715.3 — the adventure spell: the card's <see cref="Card.AdventureSpec"/>
    /// definition, with targets resolved as chosen.
    /// </summary>
    public Majik.Core.Game.SpellDefinition? Definition(ICard card, Player caster, Majik.Core.Game.GameContext ctx) =>
        (Spec ?? (card as Card)?.AdventureSpec)?.BuildDefinition(caster, raw => raw);

    /// <summary>CR 715.3b — on the stack an adventure has only its
    /// alternative characteristics: its name, mana cost and type.</summary>
    public SpellFace? Face(ICard card) =>
        (Spec ?? (card as Card)?.AdventureSpec) is { } adventure
            ? SpellFace.Spell(adventure.Name, adventure.ManaCost, adventure.AdventureType)
            : null;

    // CR 715.3 — cast from hand only via this surface, unless an effect casts
    // the card from where it is (ConditionsHold).
    public bool CanCastFor(ICard card, Player caster) =>
        card?.Zone == ZoneType.Hand && ConditionsHold(card, caster);

    public bool ConditionsHold(ICard card, Player caster)
    {
        if (card == null || caster == null) return false;
        // CR 715 — only adventurer cards. AdventureSpec lives on the
        // concrete Card type (not the ICard contract) since it is engine-
        // owned mutable metadata, mirroring MdfcState / RuntimeFlashbackCost.
        if (card is not Card concrete || concrete.AdventureSpec == null) return false;
        // Owner-only cast permission.
        return ReferenceEquals(card.Owner, caster);
    }

    /// <summary>
    /// CR 117.1 + CR 715.3b — sorcery-speed gate. For Sorcery Adventures
    /// the cast must occur on the caster's turn during a main phase with
    /// an empty stack (the empty-stack/main-phase check is enforced by
    /// the rest of <see cref="Majik.Core.Game.SpellCastFlow"/>; this
    /// hook only enforces the "caster is active player" half — same
    /// shape <see cref="PitchAlternativeCost.IsLegalInContext"/> uses).
    /// Instant Adventures always return true.
    /// </summary>
    public bool IsLegalInContext(Player activePlayer, Majik.Core.StateMachine.StepStateType? currentPhase, bool stackIsEmpty, Player caster)
    {
        if (!IsSorcerySpeed) return true;
        if (!ReferenceEquals(caster, activePlayer)) return false;
        if (currentPhase is { } phase && !phase.IsMain()) return false;
        if (!stackIsEmpty) return false;
        return true;
    }

    public void OnResolved(ICard card, Player caster)
    {
        // CR 715.3d — "while [the card] remains exiled, that player may
        // play it." The card is still on the stack here; StackResolver moves
        // it to exile (Spell.PostResolutionZoneOverride) and the permission
        // belongs to the exiled object (CR 400.7), so it is handed to the
        // spell to give as it gets there. The player who cast the Adventure
        // may then cast the creature face through ExileCastAlternativeCost.
        if (card is Card concreteCard)
        {
            // CR 715.4 — the creature is cast for its own mana cost, not the
            // adventure's (which the card still has while it resolves).
            ValueObjects.ManaCost printed;
            using (concreteCard.ReadAsFace(null)) printed = concreteCard.ManaCostValue;
            concreteCard.GrantExileCastOnceExiled(caster, printed);
        }
    }
}
