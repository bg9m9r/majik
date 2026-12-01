using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Port Town (Shadows over Innistrad) — a member of the
/// SOI/EMN "slow land" / "buddy land" dual cycle. Oracle text:
///   "As this land enters, you may reveal a Plains or Island card from your
///    hand. If you don't, this land enters tapped.
///    {T}: Add {W} or {U}."
///
/// <para>
/// The Land shell — both mana abilities {W}/{U} (CR 605.1 — mana abilities
/// don't use the stack) — is declared declaratively in
/// <c>Majik.Core/CardData/Cards/port-town.json</c> and materialized via
/// <see cref="CardDefinitionFactory"/>, the same posture as
/// <see cref="CinderGladeFactory"/>. Port Town is a nonbasic, non-typed land
/// (no printed land subtype), so the def carries only the two mana abilities.
/// </para>
///
/// <para>
/// "As this land enters, you may reveal a Plains or Island card from your
/// hand. If you don't, this land enters tapped." (CR 614.1c — a replacement
/// effect modifying how the permanent enters) is wired as a
/// <see cref="ConditionalEntersTappedReplacement"/> when a
/// <see cref="ReplacementBus"/> is supplied. The reveal is the controller's choice, asked of
/// their seat (<see cref="RevealOrEntersTapped"/>, CR 614.10; the #4006 review
/// found it decided for them): the land enters untapped only when they reveal
/// a matching card from their hand, and they are asked only when they hold
/// one.
///
/// <para>
/// This mirrors <see cref="CinderGladeFactory"/>'s scaffold, swapping the
/// battle-land "two or more basic lands on the battlefield" predicate for the
/// buddy-land "a Plains-or-Island card in hand" predicate.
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
[CardName("Port Town")]
public static class PortTownFactory
{
    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("port-town");

    /// <summary>Construct Port Town owned and controlled by
    /// <paramref name="owner"/> (shape-only path — no ETB-tapped
    /// replacement wired).</summary>
    public static Land Create(Player owner) => Create(owner, replacements: null);

    /// <summary>The real game's build (#4006): how this land enters (CR 614.1c, 614.12) is registered on the game's bus when the card is built; the binders do not read this wording, so before this it entered untapped in a game.</summary>
    public static Land Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsForTheGame(bus => Create(ctx.Owner, bus));
    }

    /// <summary>Construct Port Town with an optional
    /// <see cref="ReplacementBus"/> for full "you may reveal a Plains or Island
    /// card from your hand; if you don't, it enters tapped" wiring
    /// (CR 614.1c).</summary>
    internal static Land Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);

        // "As this land enters, you may reveal a Plains or Island card from your hand. If you
        // don't, this land enters tapped." (CR 614.1c, 614.10). The reveal is
        // the controller's choice, asked of their seat (#4006 review: it was
        // decided for them).
        if (replacements != null)
            RevealOrEntersTapped.Register(replacements, land, "a Plains or Island card", CardSubtype.Plains, CardSubtype.Island);

        return land;
    }
}
