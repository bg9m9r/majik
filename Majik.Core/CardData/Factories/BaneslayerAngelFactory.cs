using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Baneslayer Angel (Magic 2010, {3}{W}{W}).
/// Creature — Angel 5/5. Oracle text (verified against Scryfall):
///   "Flying, first strike, lifelink, protection from Demons and from Dragons"
///
/// The base shape (name, Creature, Angel subtype, {3}{W}{W}, 5/5) is
/// materialised from the embedded JSON definition (<c>baneslayer-angel.json</c>)
/// via <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The three printed static keyword
/// riders (Flying, First strike, Lifelink) are layered on top here — the JSON
/// <c>AbilityDefinition</c> schema doesn't express keyword markers, so they
/// live in the factory (same posture as <see cref="MirranCrusaderFactory"/> and
/// the other JSON-backed creatures whose behaviour outgrows the schema). The
/// two subtype protections are bound from the card data by
/// <see cref="Majik.Core.CardData.KeywordBinder"/> (#3892).
///
/// ## Implemented (v1)
/// - <b>Flying / First strike / Lifelink (CR 702.9 / 702.7 / 702.15)</b> —
///   <see cref="KeywordAbility"/> markers; the
///   <see cref="Majik.Core.Combat.CombatAbilities"/> helpers surface the
///   combat properties.
/// - <b>Protection from Demons and from Dragons (CR 702.16 / 205.3)</b> — bound
///   from the card data by <see cref="Majik.Core.CardData.KeywordBinder"/>
///   (#3892) and read by
///   <see cref="Majik.Core.Rules.Protection.IsProtectedFrom"/> for targeting,
///   blocking, attachment and damage prevention. This factory adds nothing.
///
/// ## Deferred (v1 gaps)
/// - None for Baneslayer Angel itself — every clause is a static evergreen
///   rider the engine models. The single-arg dispatcher path is fully wired
///   (no service-dependent behaviour).
/// </summary>
[CardName("Baneslayer Angel")]
public static class BaneslayerAngelFactory
{
    public const string CardName = "Baneslayer Angel";
    public const string Slug = "baneslayer-angel";

    /// <summary>CR 702.16 quality names for the two subtype protections, as
    /// printed in the plural. The protections themselves are bound from the
    /// card data by <see cref="Majik.Core.CardData.KeywordBinder"/>
    /// (#3892).</summary>
    public const string DemonProtectionQuality = "demons";
    public const string DragonProtectionQuality = "dragons";

    /// <summary>
    /// Construct Baneslayer Angel. Fully wired — Flying, First strike
    /// and Lifelink are static markers with no service dependency, so this single overload is also the
    /// <see cref="NamedCardFactory"/> dispatch target.
    /// </summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.9 / 702.7 / 702.15 — evergreen combat keyword riders.
        card.AddAbility(new KeywordAbility("Flying", card, owner));
        card.AddAbility(new KeywordAbility("First strike", card, owner));
        card.AddAbility(new KeywordAbility("Lifelink", card, owner));

        // CR 702.16 / 205.3 — protection from Demons and from Dragons is bound
        // from the card data by KeywordBinder (#3892); nothing to add here.

        return card;
    }
}
