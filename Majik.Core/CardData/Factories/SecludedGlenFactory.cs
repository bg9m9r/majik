using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Secluded Glen (Lorwyn) — a "tribal reveal" dual
/// land. Oracle text (verified Scryfall 2026-06-23):
///   "As this land enters, you may reveal a Faerie card from your hand. If you
///    don't, this land enters tapped.
///    {T}: Add {U} or {B}."
///
/// <para>
/// The Land shell — both mana abilities {U}/{B} (CR 605.1 — mana abilities
/// don't use the stack) — is declared declaratively in
/// <c>Majik.Core/CardData/Cards/secluded-glen.json</c> and materialized via
/// <see cref="CardDefinitionFactory"/>, the same posture as
/// <see cref="AncientAmphitheaterFactory"/>. Secluded Glen is a nonbasic,
/// non-typed land (no printed land subtype), so the def carries only the two
/// mana abilities.
/// </para>
///
/// <para>
/// "As this land enters, you may reveal a Faerie card from your hand. If you
/// don't, this land enters tapped." (CR 614.1c — a replacement effect
/// modifying how the permanent enters) is wired as a
/// <see cref="ConditionalEntersTappedReplacement"/> when a
/// <see cref="ReplacementBus"/> is supplied. The reveal is the controller's choice, asked of
/// their seat (<see cref="RevealOrEntersTapped"/>, CR 614.10; the #4006 review
/// found it decided for them): the land enters untapped only when they reveal
/// a matching card from their hand, and they are asked only when they hold
/// one.
///
/// <para>
/// This mirrors <see cref="AncientAmphitheaterFactory"/>'s scaffold, swapping
/// the tribal-reveal "a Giant card in hand" predicate for the "a Faerie card
/// in hand" predicate, and {R}/{W} mana for {U}/{B}.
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
[CardName("Secluded Glen")]
public static class SecludedGlenFactory
{
    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("secluded-glen");

    /// <summary>Construct Secluded Glen owned and controlled by
    /// <paramref name="owner"/> (shape-only path — no ETB-tapped replacement
    /// wired).</summary>
    public static Land Create(Player owner) => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): how this land enters (CR 614.1c, 614.12) is registered on the game's bus when the card is built; the binders do not read this wording, so before this it entered untapped in a game.</summary>
    public static Land Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsForTheGame(bus => Create(ctx.Owner, bus));
    }

    /// <summary>Construct Secluded Glen with an optional
    /// <see cref="ReplacementBus"/> for full "you may reveal a Faerie card from
    /// your hand; if you don't, it enters tapped" wiring (CR 614.1c).</summary>
    internal static Land Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);

        // "As this land enters, you may reveal a Faerie card from your hand. If you
        // don't, this land enters tapped." (CR 614.1c, 614.10). The reveal is
        // the controller's choice, asked of their seat (#4006 review: it was
        // decided for them).
        if (replacements != null)
            RevealOrEntersTapped.Register(replacements, land, "a Faerie card", CardSubtype.Faerie);

        return land;
    }
}
