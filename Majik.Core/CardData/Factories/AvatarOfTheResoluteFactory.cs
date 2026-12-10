using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Avatar of the Resolute (Magic Origins, {G}{G}).
///
/// Creature — Avatar 3/2. Oracle text (verified against Scryfall):
///   "Reach, trample
///    This creature enters with a +1/+1 counter on it for each other creature
///    you control with a +1/+1 counter on it."
///
/// ## Shape source
/// Card identity (name, {G}{G}, 3/2, Creature — Avatar, green) is loaded from
/// <c>Majik.Core/CardData/Cards/avatar-of-the-resolute.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/> — same data-driven identity pattern as
/// <see cref="NarnamRenegadeFactory"/> and <see cref="AmbushViperFactory"/>.
/// The Reach / Trample keyword markers and the dynamic enters-with-counters
/// clause are wired in code below: the JSON ability schema does not yet express
/// keyword markers or a dynamic-count ETB-counters replacement.
///
/// ## Implemented (v1)
/// - 3/2 Creature — Avatar at {G}{G}, green (color from the {G} pips per
///   CR 202.2c), owner / controller stamped.
/// - <b>Reach (CR 702.17)</b> — attached as a <see cref="KeywordAbility"/>
///   marker, same shape as <see cref="CanopySpiderFactory"/>. CombatAbilities
///   consumes the marker for can-block-fliers determination.
/// - <b>Trample (CR 702.19)</b> — attached as a <see cref="KeywordAbility"/>
///   marker, same shape as <see cref="PrimevalTitanFactory"/>. CombatDamage
///   consumes the marker for excess-damage trampling.
/// - <b>Enters with +1/+1 counters (CR 122.6, 614.1c; #4050)</b> — an
///   <see cref="EntersWithCountersReplacement"/> registered on the game's bus
///   (<see cref="Create(CardBuildContext)"/>). Its count is the number of
///   <b>other</b> creatures the controller controls with at least one +1/+1
///   counter, read as it would enter; it enters with them, so no player gets
///   priority while it has none.
///
///   "other" excludes this creature itself (CR 109.2-style self-reference): it
///   enters with no counters of its own, so even reflexively it would never
///   contribute to its own count, but the explicit reference-equality guard
///   keeps intent obvious.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — shape only: the keyword markers.
/// - <see cref="Create(CardBuildContext)"/> — the real game's build; the
///   replacement goes on the game's bus.
/// - <see cref="Create(Player, ReplacementBus?)"/> — the replacement on a
///   supplied bus.
/// </summary>
[CardName("Avatar of the Resolute")]
public static class AvatarOfTheResoluteFactory
{
    public const string CardName = "Avatar of the Resolute";
    public const string Slug = "avatar-of-the-resolute";

    /// <summary>Intrinsic keyword — CR 702.17 Reach.</summary>
    public const string ReachKeyword = "Reach";

    /// <summary>Intrinsic keyword — CR 702.19 Trample.</summary>
    public const string TrampleKeyword = "Trample";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>
    /// Construct Avatar of the Resolute with no live wiring: the Reach / Trample
    /// markers. Its enters-with-counters replacement is registered only on a
    /// supplied bus. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner) => Create(owner, replacements: null);

    /// <summary>The real game's build: the counters it enters with are a
    /// replacement on the game's bus (CR 614.1c, #4050).</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsForTheGame(bus => Create(ctx.Owner, bus));
    }

    /// <summary>
    /// Construct Avatar of the Resolute. When <paramref name="replacements"/>
    /// is supplied, "This creature enters with a +1/+1 counter on it for each
    /// other creature you control with a +1/+1 counter on it" is registered as
    /// an <see cref="EntersWithCountersReplacement"/> whose count is read as it
    /// would enter (CR 614.1c, 614.12).
    /// </summary>
    internal static Creature Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        Permanent source = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.17 — Reach. CombatAbilities reads this marker for the
        // can-block-creatures-with-flying determination.
        card.AddAbility(new KeywordAbility(ReachKeyword, card, owner));

        // CR 702.19 — Trample. CombatDamage reads this marker for assigning
        // excess combat damage to the defending player / planeswalker.
        card.AddAbility(new KeywordAbility(TrampleKeyword, card, owner));

        // ----------------------------------------------------------------
        // #4050 — "This creature enters with a +1/+1 counter on it for each
        // other creature you control with a +1/+1 counter on it." A
        // replacement (CR 122.6, 614.1c): the count is read as it would enter,
        // from the creatures its controller then controls, and it enters with
        // the counters — no trigger, no window in which it has none.
        // ----------------------------------------------------------------
        replacements?.Register<ZoneMoveIntent>(new EntersWithCountersReplacement(
            card,
            CounterType.PlusOnePlusOne,
            () => (source.Controller ?? owner).Zones.Battlefield.GetCards()
                .Creatures()
                .Count(c => !ReferenceEquals(c, source) && c.Counters.Count(CounterType.PlusOnePlusOne) > 0)));

        return card;
    }
}
