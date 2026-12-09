using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for the FRONT face of the modal double-faced card
/// Glasspool Mimic // Glasspool Shore (Zendikar Rising, {2}{U}).
///
/// Creature — Shapeshifter Rogue 0/0. Oracle text (front, verified against
/// Scryfall):
///   "You may have this creature enter as a copy of a creature you control,
///    except it's a Shapeshifter Rogue in addition to its other types."
///
/// Back face — <see cref="GlasspoolShoreFactory"/> (Land — "This land enters
/// tapped." / "{T}: Add {U}.").
///
/// ## MDFC infra (CR 712.3 / 712.4 / 712.6)
///
/// Cast-either-face is modelled by two independent <c>[CardName]</c>-dispatched
/// factories — the same architecture as
/// <see cref="AkoumWarriorFactory"/> / <see cref="AkoumTeethFactory"/> (ZNR
/// creature-front + tapland-back MDFC). The front-face card carries a castable
/// <see cref="MdfcFace.Land"/> back-face descriptor on its
/// <see cref="MdfcState"/> so <see cref="Majik.Core.Game.MdfcCastFlow"/> can
/// offer the controller a face choice at play time and materialize a fresh
/// back-face land instance (Glasspool Shore) when chosen. No transform happens
/// — only the chosen face exists (CR 712.4).
///
/// ## Card identity comes from JSON
///
/// Name / type / Shapeshifter Rogue subtypes / printed cost {2}{U} / printed
/// 0/0 P/T are loaded from the embedded JSON definition
/// (<c>glasspool-mimic.json</c>). The <see cref="MdfcState"/> face tracker is
/// attached in code. The front face's "enter as a copy" line is read from the
/// card's text by <see cref="EntersAsCopyBinder"/>.
/// </summary>
[CardName("Glasspool Mimic")]
public static class GlasspoolMimicFactory
{
    public const string CardName = "Glasspool Mimic";
    public const string BackName = "Glasspool Shore";
    public const string Slug = "glasspool-mimic";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Shapeshifter Rogue subtypes, {2}{U}, printed 0/0). The JSON carries
        // no abilities — the MDFC face tracker is layered on in code.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 712.3 / 712.4 — attach the MDFC face tracker WITH a castable
        // back-face descriptor (real cast-either-face). The back face is the
        // LAND back face played with no stack; MdfcCastFlow offers the
        // controller a face choice at play time and materializes a fresh
        // back-face land instance (wired to its ETB "enters tapped"
        // replacement via the supplied ReplacementBus) when chosen. No
        // transform happens.
        var backFace = MdfcFace.Land(
            BackName,
            (landOwner, landReplacements) =>
                GlasspoolShoreFactory.Create(landOwner, landReplacements));
        card.MdfcState = new MdfcState(CardName, BackName, backFace);

        return card;
    }
}
