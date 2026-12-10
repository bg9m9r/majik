using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for the BACK face of the modal double-faced card
/// Fell the Profane // Fell Mire.
///
/// Land. Oracle text (back):
///   "As this land enters, you may pay 3 life. If you don't, it enters
///    tapped."
///   "{T}: Add {B}."
///
/// Front face — <see cref="FellTheProfaneFactory"/> (Instant {2}{B}{B}
/// — "Destroy target creature or planeswalker").
///
/// ## MDFC infra
/// See <see cref="FellTheProfaneFactory"/>'s class doc for the
/// cast-either-face design. This factory is the back-face dispatch arm:
/// when a player chooses to play the MDFC as a land, <see cref="NamedCardFactory"/>
/// resolves "Fell Mire" and lands here. The card is constructed with its
/// <see cref="MdfcState"/> pre-flipped to the back face.
///
/// ## Implemented (v1)
/// - Non-Basic <see cref="Land"/> with no printed subtype.
///   Owner / controller wired.
/// - <see cref="MdfcState"/> attached, pre-flipped to the back face
///   (mirrors <see cref="SoporificSpringsFactory"/>'s back-face posture).
/// - <b>{T}: Add {B}</b> — single <see cref="ManaAbility"/> producing one
///   black mana (CR 605.1 — mana ability, no stack).
/// - <b>ETB "you may pay 3 life; if you don't, it enters tapped"
///   (CR 614.1c)</b> — modelled via <see cref="ConditionalEntersTappedReplacement"/>
///   on the supplied <see cref="ReplacementBus"/>. Predicate:
///     <list type="bullet">
///       <item>CR 119.4 — "you can't pay life you don't have." Life total
///         below 3 → no prompt; land enters tapped.</item>
///       <item>Otherwise consult the registered <see cref="IPlayerAgent"/>
///         via <see cref="IPlayerAgent.ChooseYesNoAsync"/> with intent
///         <c>BotIntent.LoseLife | BotIntent.CostToDecline</c>. On "yes"
///         the controller's life is reduced by 3 via
///         <see cref="Player.LoseLife"/> (CR 118.8) and the land enters
///         untapped. On "no" / no-agent / agent-throw the land enters
///         tapped.</item>
///     </list>
/// - Single-arg dispatcher path: no <see cref="ReplacementBus"/> wired —
///   the ETB replacement is omitted (shape-only posture matching
///   <see cref="SoporificSpringsFactory"/>'s no-bus overload).
///
/// ## Design references
/// - MDFC back-face pattern: <see cref="SoporificSpringsFactory"/> (PR #969).
/// - 3-life painland ETB: same as Soporific Springs / Boggart Bog.
/// </summary>
[CardName("Fell Mire")]
public static class FellMireFactory
{
    public const string CardName = "Fell Mire";
    public const string FrontName = "Fell the Profane";

    /// <summary>
    /// Construct Fell Mire as a back-face Land with no live
    /// <see cref="ReplacementBus"/> wiring. The ETB "pay 3 life or enter
    /// tapped" replacement is omitted (shape-only); the {T}: Add {B} mana
    /// ability is still attached. Suitable for identity / shape /
    /// dispatcher tests.
    /// </summary>
    public static Land Create(Player owner) => Create(owner, replacements: null);

    /// <summary>
    /// Construct Fell Mire with an optional <see cref="ReplacementBus"/>
    /// for full ETB wiring.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="replacements">When supplied, the
    /// "you may pay 3 life; if you don't, it enters tapped" replacement is
    /// registered (CR 614.1c).</param>
    public static Land Create(Player owner, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Fell Mire is a vanilla nonbasic land — no basic land subtype,
        // no supertype.
        var land = new Land(CardName, supertypes: null, subtypes: null);
        land.SetOwner(owner);
        land.SetController(owner);

        // CR 711 / 712 — attach the MDFC face tracker pre-flipped to the
        // back face (Fell Mire is the back face that actually exists on the
        // battlefield). Mirrors SoporificSpringsFactory's back-face posture.
        var mdfc = new MdfcState(FrontName, CardName);
        mdfc.TurnBackFaceUpToEnter();
        land.MdfcState = mdfc;

        // ----------------------------------------------------------------
        // ETB: "As this land enters, you may pay 3 life. If you don't, it
        // enters tapped." (CR 614.1c)
        // ----------------------------------------------------------------
        if (replacements != null)
        {
            replacements.Register(new PayLifeOrEntersTappedReplacement(
                land,
                life: 3));
        }

        // ----------------------------------------------------------------
        // {T}: Add {B}  (CR 605.1 — mana ability, no stack)
        // ----------------------------------------------------------------
        land.AddAbility(new ManaAbility(land, owner, ManaCost.Parse("B")));

        return land;
    }
}
