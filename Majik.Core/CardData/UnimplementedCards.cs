namespace Majik.Core.CardData;

/// <summary>
/// #4156 — cards with printed text the engine does not run, outside the
/// spell lists (<see cref="SpellTemplates.PartialTemplateBinds"/>,
/// <see cref="UnsupportedSpells"/>). Read only through
/// <see cref="CardImplementation"/>. Both lists are shrink-only and guarded
/// against the built-in decks: an entry leaves when its item is fixed.
/// </summary>
public static class UnimplementedCards
{
    /// <summary>A printed line the engine does not run, and the item that fixes it.</summary>
    public sealed record Gap(int Issue, string Text);

    /// <summary>#4191 (was #3851) — an Aura cast in a real game gets no target and is not
    /// attached (CR 303.4a, 601.2c), so every Aura is refused until it is.</summary>
    public const int AurasAreNotAttached = 4191;

    /// <summary>
    /// Cards that are not playable: a printed line has no engine object, or
    /// runs wrong, in a real game (deck coverage table). One item per class.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Gap> Lines = new Dictionary<string, Gap>(StringComparer.Ordinal)
    {
        // #4161 — power/toughness abilities built by the factory never reach the game's layers.
        ["Krang, Master Mind"] = new(4161, "Krang gets +1/+0 for each other artifact you control."),
        // #4353 — the attack trigger's second mode is not built.
        ["Territorial Kavu"] = new(4353, "Exile up to one target card from a graveyard."),
        // #4354 — "has all activated abilities of" a changing card (CR 613.1f): the grant is not built.
        ["Conspicuous Snoop"] = new(4354, "As long as the top card of your library is a Goblin card, this creature has all activated abilities of that card."),
        // #4021 — a printed "Sacrifice a <kind>" activated ability is not built.
        ["World Breaker"] = new(4021, "{2}{C}, Sacrifice a land: Return this card from your graveyard to your hand."),
        // #4401 — no factory; its web-slinging keyword alone kept it out of the vanilla-shell refusal.
        ["Arachne, Psionic Weaver"] = new(4401, "As Arachne enters, look at an opponent's hand, then choose a card type other than creature."),
        // #4411 — "as it enters" exile and its counters run in an enters trigger (CR 614.1c, 614.12).
        ["Mimeoplasm, Revered One"] = new(4411, "As Mimeoplasm enters, exile up to X creature cards from your graveyard. It enters with three +1/+1 counters on it for each creature card exiled this way."),
        // #4424 — its enters counters come from a trigger and count every delved card; the leave-graveyard trigger is missing.
        ["Murktide Regent"] = new(4424, "This creature enters with a +1/+1 counter on it for each instant and sorcery card exiled with it."),
        // #4412 — the factory implements older wording (pay 3 life, sorcery timing, enters tapped).
        ["Wishclaw Talisman"] = new(4412, "{1}, {T}, Remove a wish counter from this artifact: Search your library for a card, put it into your hand, then shuffle. An opponent gains control of this artifact. Activate only during your turn."),
        // #3685 — neither printed trigger is built; nothing transforms it.
        ["Ajani, Nacatl Pariah"] = new(3685, "When Ajani enters, create a 2/1 white Cat Warrior creature token."),
        // #4461 — a transforming card's planeswalker back face has no loyalty abilities.
        ["Tamiyo, Inquisitive Student"] = new(4461, "+2: Until your next turn, whenever a creature attacks you or a planeswalker you control, it gets -1/-0 until end of turn."),
        ["Ral, Monsoon Mage"] = new(4461, "+1: Until your next turn, instant and sorcery spells you cast cost {1} less to cast."),
    };

    /// <summary>The <see cref="Lines"/> entry for <paramref name="name"/>; a
    /// transforming card's "Front // Back" pool row is refused by its front
    /// face's name, the name it has outside the battlefield (CR 712.8a).</summary>
    public static bool TryGetLine(string name, out Gap gap) =>
        Lines.TryGetValue(name, out gap!)
        || (name.IndexOf(" // ", StringComparison.Ordinal) is var i and > 0
            && Lines.TryGetValue(name[..i], out gap!));

    /// <summary>
    /// Ways to cast (or, for ninjutsu, to put onto the battlefield) that are
    /// never offered. The card itself stays playable for its mana cost; the
    /// reason is shown as information (<see cref="CardImplementation.MissingCastWay"/>),
    /// and <see cref="CardImplementation.RefusesCardsWithMissingCastWays"/>
    /// turns it into a refusal. One item per mechanism.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Gap> CastWays = new Dictionary<string, Gap>(StringComparer.Ordinal)
    {
        ["Pinnacle Emissary"] = new(4162, "Warp"),
        ["Quantum Riddler"] = new(4162, "Warp"),
        ["Ragavan, Nimble Pilferer"] = new(4163, "Dash"),
        ["Thundertrap Trainer"] = new(4164, "Offspring"),
        ["Kaito, Bane of Nightmares"] = new(4166, "Ninjutsu"),
        ["Overlord of the Balemurk"] = new(4167, "Impending"),
        ["Consign to Memory"] = new(4168, "Replicate"),
        ["Disrupting Shoal"] = new(4169, "Its alternative cost (exile a blue card with mana value X from your hand)"),
        ["Nourishing Shoal"] = new(4169, "Its alternative cost (exile a green card with mana value X from your hand)"),
        ["Allosaurus Rider"] = new(4169, "Its alternative cost (exile two green cards from your hand)"),
        ["Slickshot Show-Off"] = new(3606, "Plot"),
    };
}
