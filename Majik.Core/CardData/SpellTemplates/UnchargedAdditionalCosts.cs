namespace Majik.Core.CardData.SpellTemplates;

/// <summary>
/// #4014 — the cards whose "As an additional cost to cast this spell, …"
/// the engine cannot charge yet (<see cref="Majik.Core.Costs.AdditionalCostSentence"/>
/// does not model the wording). Nothing becomes uncastable without the owner:
/// they cast as before, without the cost, and are reported as "additional
/// cost not charged" (<see cref="Reason"/>). Whether they stay castable is the
/// owner's decision, #<see cref="DecisionIssue"/>. Shrink-only, guarded: every
/// card with an unmodelled sentence is listed, and a card leaves when its
/// wording is modelled.
/// </summary>
public static class UnchargedAdditionalCosts
{
    /// <summary>The owner's decision: castable without the cost, or uncastable.</summary>
    public const int DecisionIssue = 4147;

    /// <summary>A listed card's printed wording, why it is not modelled, and
    /// the item that decides its fate (<see cref="DecisionIssue"/>).</summary>
    public sealed record Uncharged(string Wording, string Why)
    {
        public int Issue => DecisionIssue;
    }

    /// <summary>The listed cards, by name.</summary>
    public static IReadOnlyDictionary<string, Uncharged> Cards => List;

    /// <summary>Why <paramref name="name"/> is a partial implementation, or null when it is not listed.</summary>
    public static string? Reason(string? name) =>
        name is not null && List.TryGetValue(name, out var u)
            ? $"additional cost not charged: \"{u.Wording}\" ({u.Why}; #{DecisionIssue})"
            : null;

    /// <summary>What a listed card is missing, in plain words for a player
    /// (<see cref="CardRefusal.Summary"/>); null when it is not listed.</summary>
    public static string? Summary(string? name) =>
        name is not null && List.TryGetValue(name, out var u)
            ? $"Its additional cost is not supported yet: \"{u.Wording}\"."
            : null;

    private static readonly Dictionary<string, Uncharged> List = new(StringComparer.Ordinal)
    {
        [@"Benevolent River Spirit"] = new(@"waterbend {5}", "waterbend (CR 701.67) is not modelled"),
        [@"Bogslither's Embrace"] = new(@"blight 1 or pay {3}", "blight is not modelled"),
        [@"Burn at the Stake"] = new(@"tap any number of untapped creatures you control", "a cost with a chosen number of objects is not modelled"),
        [@"Champion of the Clachan"] = new(@"behold a Kithkin and exile it", "champion: the beheld card is exiled until this leaves, a link not modelled"),
        [@"Champion of the Path"] = new(@"behold an Elemental and exile it", "champion: the beheld card is exiled until this leaves, a link not modelled"),
        [@"Champion of the Weird"] = new(@"behold a Goblin and exile it", "champion: the beheld card is exiled until this leaves, a link not modelled"),
        [@"Champions of the Perfect"] = new(@"behold an Elf and exile it", "champion: the beheld card is exiled until this leaves, a link not modelled"),
        [@"Champions of the Shoal"] = new(@"behold a Merfolk and exile it", "champion: the beheld card is exiled until this leaves, a link not modelled"),
        [@"Close Encounter"] = new(@"choose a creature you control or a warped creature card you own in exile", "a choice between a creature and a card in exile or hand that the effect reads, not modelled"),
        [@"Corpse Cobble"] = new(@"sacrifice any number of creatures", "a cost with a chosen number of objects is not modelled"),
        [@"Crashing Wave"] = new(@"waterbend {X}", "waterbend (CR 701.67) is not modelled"),
        [@"Devastating Summons"] = new(@"sacrifice X lands", "a cost of X objects is not modelled"),
        [@"Eliminate the Competition"] = new(@"sacrifice X creatures", "a cost of X objects is not modelled"),
        [@"Fear of Abduction"] = new(@"exile a creature you control", "the exiled creature must return when Fear of Abduction leaves; that link is not modelled"),
        [@"Feed the Cycle"] = new(@"forage or pay {B}", "forage is not modelled"),
        [@"Foggy Swamp Visions"] = new(@"waterbend {X}", "waterbend (CR 701.67) is not modelled"),
        [@"Harvest Pyre"] = new(@"exile X cards from your graveyard", "a cost of X objects is not modelled"),
        [@"Monstrous Emergence"] = new(@"choose a creature you control or reveal a creature card from your hand", "a choice between a creature and a card in exile or hand that the effect reads, not modelled"),
        [@"Nahiri's Sacrifice"] = new(@"sacrifice an artifact or creature with mana value X", "a sacrifice whose mana value sets X is not modelled"),
        [@"Necrotic Fumes"] = new(@"exile a creature you control", "exiling a creature you control as a cost is not modelled (its wording is shared with Fear of Abduction, which must return it)"),
        [@"Processor Assault"] = new(@"put a card an opponent owns from exile into that player's graveyard", "moving an opponent's exiled card is not modelled"),
        [@"Soul Immolation"] = new(@"blight X", "blight is not modelled"),
        [@"Soulblast"] = new(@"sacrifice all creatures you control", "sacrificing all creatures, which the effect counts, is not modelled"),
        [@"Treacherous Greed"] = new(@"sacrifice a creature that dealt damage this turn", "a creature that dealt damage this turn is not tracked for costs"),
        [@"Urgent Necropsy"] = new(@"collect evidence X, where X is the total mana value of the permanents this spell targets", "collect evidence X is not modelled"),
        [@"Vicious Betrayal"] = new(@"sacrifice any number of creatures", "a cost with a chosen number of objects is not modelled"),
        [@"Wild Unraveling"] = new(@"blight 2 or pay {1}", "blight is not modelled"),
    };
}
