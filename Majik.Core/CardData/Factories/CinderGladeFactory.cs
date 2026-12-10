using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Cinder Glade (Battle for Zendikar) — a member of
/// the "battle land" / "tango land" nonbasic dual cycle. Oracle text:
///   "({T}: Add {R} or {G}.)
///    This land enters tapped unless you control two or more basic lands."
///
/// <para>
/// The Land shell — both printed land subtypes (Mountain / Forest) plus the
/// two mana abilities {R}/{G} (CR 605.1 — mana abilities don't use the
/// stack) — is declared declaratively in
/// <c>Majik.Core/CardData/Cards/cinder-glade.json</c> and materialized via
/// <see cref="CardDefinitionFactory"/>, the same posture as
/// <see cref="ZagothTriomeFactory"/>. Mana flows from the printed subtypes
/// the same way every other dual-subtype land's data def does.
/// </para>
///
/// <para>
/// "Enters tapped unless you control two or more basic lands" (CR 614.1c) is
/// wired as a <see cref="ConditionalEntersTappedReplacement"/> when a
/// <see cref="ReplacementBus"/> is supplied. The predicate counts the
/// controller's battlefield lands carrying the Basic supertype
/// (<see cref="ICard.HasSupertype"/>), excluding this land itself by
/// reference equality so the count is correct whether the entering card is on
/// the battlefield at predicate time or not. The land enters untapped iff
/// that count is &gt;= 2.
/// </para>
///
/// <para>
/// This is the same shape as <see cref="CheckLandCycleFactory"/> — only the
/// predicate differs: check lands ask "do you control a [BasicA] or [BasicB]"
/// (subtype match), battle lands ask "do you control two or more basic lands"
/// (Basic-supertype count). The dedicated
/// <see cref="ConditionalEntersTappedBinder"/> only claims the
/// "N or more other lands" oracle form, so this count variant is wired here
/// in the factory rather than in a generic binder.
/// </para>
///
/// <para>
/// Single-arg dispatcher path constructs without a
/// <see cref="ReplacementBus"/> — the ETB-tapped replacement is omitted
/// (shape-only posture matching every other ETB-replacement factory's
/// single-arg path); the mana abilities are still attached. The full overload
/// wires the predicate when the bus is supplied.
/// </para>
/// </summary>
[CardName("Cinder Glade")]
public static class CinderGladeFactory
{
    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("cinder-glade");

    /// <summary>Construct Cinder Glade owned and controlled by
    /// <paramref name="owner"/> (shape-only path — no ETB-tapped
    /// replacement wired).</summary>
    public static Land Create(Player owner) => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): how this land enters (CR 614.1c, 614.12) is registered on the game's bus when the card is built; the binders do not read this wording, so before this it entered untapped in a game.</summary>
    public static Land Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsForTheGame(bus => Create(ctx.Owner, bus));
    }

    /// <summary>Construct Cinder Glade with an optional
    /// <see cref="ReplacementBus"/> for full "enters tapped unless you control
    /// two or more basic lands" wiring (CR 614.1c).</summary>
    internal static Land Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);

        // ----------------------------------------------------------------
        // Enters tapped unless you control two or more basic lands
        // (CR 614.1c). Predicate returns true => enters untapped, false =>
        // enters tapped. The card itself is excluded from the count via
        // reference equality so the replacement is correct whether the
        // entering card is on the battlefield at predicate time or not.
        // "basic lands" => lands carrying the Basic supertype (CR 205.4a),
        // not a subtype match — this is what distinguishes the battle-land
        // predicate from the check-land predicate.
        // ----------------------------------------------------------------
        if (replacements != null)
        {
            replacements.Register(new ConditionalEntersTappedReplacement(
                land,
                entersUntappedIf: (controller, self) =>
                    CountControllerBasicLands(controller, self) >= 2));
        }

        return land;
    }

    private static int CountControllerBasicLands(Player controller, ICard self) =>
        BattlefieldGroupGatherer.ControlledBy(controller)
            .Count(c => !ReferenceEquals(c, self)
                && c.HasType(CardType.Land)
                && c.HasSupertype(CardSupertype.Basic));
}
