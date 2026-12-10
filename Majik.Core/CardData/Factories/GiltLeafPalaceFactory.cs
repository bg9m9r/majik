using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Gilt-Leaf Palace (Lorwyn) — the B/G member of the
/// Lorwyn "reveal-tribal" land cycle (Ancient Amphitheater, Auntie's Hovel,
/// Secluded Glen, Wanderwine Hub). Oracle text (verified against Scryfall
/// 2026-06-14):
///   "As this land enters, you may reveal an Elf card from your hand. If you
///    don't, this land enters tapped.
///    {T}: Add {B} or {G}."
///
/// <para>
/// The Land shell — both mana abilities {B}/{G} (CR 605.1 — mana abilities
/// don't use the stack) — is declared declaratively in
/// <c>Majik.Core/CardData/Cards/gilt-leaf-palace.json</c> and materialized via
/// <see cref="CardDefinitionFactory"/>, the same posture as
/// <see cref="AuntiesHovelFactory"/>. Gilt-Leaf Palace is a nonbasic, non-typed
/// land (no printed land subtype), so the def carries only the two mana
/// abilities.
/// </para>
///
/// <para>
/// "As this land enters, you may reveal an Elf card from your hand. If you
/// don't, this land enters tapped." (CR 614.1c — a replacement effect modifying
/// how the permanent enters) is wired as a
/// <see cref="ConditionalEntersTappedReplacement"/> when a
/// <see cref="ReplacementBus"/> is supplied. The reveal is the controller's choice, asked of
/// their seat (<see cref="RevealOrEntersTapped"/>, CR 614.10; the #4006 review
/// found it decided for them): the land enters untapped only when they reveal
/// a matching card from their hand, and they are asked only when they hold
/// one.
///
/// <para>
/// This mirrors <see cref="AuntiesHovelFactory"/>'s scaffold, swapping the
/// "a Goblin card in hand" reveal predicate for the "an Elf card in hand"
/// predicate, and {B}/{R} mana for the {B}/{G} produced here.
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
[CardName("Gilt-Leaf Palace")]
public static class GiltLeafPalaceFactory
{
    public const string Slug = "gilt-leaf-palace";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>Construct Gilt-Leaf Palace owned and controlled by
    /// <paramref name="owner"/> (shape-only path — no ETB-tapped replacement
    /// wired). This is the overload <see cref="NamedCardFactory"/> dispatches
    /// to.</summary>
    public static Land Create(Player owner) => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): how this land enters (CR 614.1c, 614.12) is registered on the game's bus when the card is built; the binders do not read this wording, so before this it entered untapped in a game.</summary>
    public static Land Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsForTheGame(bus => Create(ctx.Owner, bus));
    }

    /// <summary>Construct Gilt-Leaf Palace with an optional
    /// <see cref="ReplacementBus"/> for full "you may reveal an Elf card from
    /// your hand; if you don't, it enters tapped" wiring (CR 614.1c).</summary>
    internal static Land Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);

        // "As this land enters, you may reveal an Elf card from your hand. If you
        // don't, this land enters tapped." (CR 614.1c, 614.10). The reveal is
        // the controller's choice, asked of their seat (#4006 review: it was
        // decided for them).
        if (replacements != null)
            RevealOrEntersTapped.Register(replacements, land, "an Elf card", CardSubtype.Elf);

        return land;
    }
}
