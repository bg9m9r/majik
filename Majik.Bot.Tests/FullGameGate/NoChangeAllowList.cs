namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Card names whose cast or activation changed nothing in a gate game
/// (<see cref="NoChangeDetector"/>), each with the reason it is tolerated.
/// The gate fails on a signature not listed here (a new card that does nothing
/// when the bot uses it) and on a listed one that no longer occurs (remove it),
/// so the list only shrinks on purpose.
/// </summary>
public static class NoChangeAllowList
{
    // The initial list (#3662). Each entry is to be diagnosed under #3661: a
    // defect is fixed (and its entry removed), a legitimate no-op (a sweeper
    // with no creatures in play, a discard spell that finds nothing, a "you
    // may" the bot declines) gets its own reason.
    private const string Undiagnosed = "initial list, not yet diagnosed (#3661)";

    public static readonly IReadOnlyDictionary<string, string> Entries = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["NoChange|Activation|Aether Vial"] = Undiagnosed,
        ["NoChange|Activation|Arcbound Ravager"] = Undiagnosed,
        ["NoChange|Activation|Artist's Talent"] = Undiagnosed,
        ["NoChange|Activation|Blade of the Bloodchief"] = Undiagnosed,
        ["NoChange|Activation|Emry, Lurker of the Loch"] = Undiagnosed,
        ["NoChange|Activation|Ghost Quarter"] = "defect #3699: the bot aims it at itself (sacrificed as the cost) when the opponent has no land",
        ["NoChange|Activation|Guide of Souls"] = Undiagnosed,
        ["NoChange|Activation|Mishra's Bauble"] = Undiagnosed,
        ["NoChange|Activation|Mutavault"] = Undiagnosed,
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed,
        ["NoChange|Activation|Ranger-Captain of Eos"] = Undiagnosed,
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed,
        ["NoChange|Activation|Soul-Guide Lantern"] = Undiagnosed,
        ["NoChange|Activation|Tormod's Crypt"] = Undiagnosed,
        ["NoChange|Activation|Welding Jar"] = "defect #3699: the bot aims it at itself, sacrificed as the cost",
        ["NoChange|Activation|World Breaker"] = Undiagnosed,
        ["NoChange|Cast|Force of Despair"] = Undiagnosed,
        ["NoChange|Cast|Force of Negation"] = "defect #3553: the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)",
        ["NoChange|Cast|Galvanic Discharge"] = "legitimate: its only target, an evoked Solitude, is sacrificed before it resolves, so it does not resolve (CR 608.2b)",
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed,
        ["NoChange|Cast|Kozilek's Command"] = Undiagnosed,
        ["NoChange|Cast|Kozilek's Return"] = Undiagnosed,
        ["NoChange|Cast|March of Wretched Sorrow"] = Undiagnosed,
        ["NoChange|Cast|Nourishing Shoal"] = Undiagnosed,
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed,
        ["NoChange|Cast|Pyretic Ritual"] = Undiagnosed,
        ["NoChange|Cast|Pyroclasm"] = Undiagnosed,
        ["NoChange|Cast|Spell Pierce"] = "defect #3553: the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)",
        ["NoChange|Cast|Stubborn Denial"] = "defect #3553: the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)",
        ["NoChange|Cast|Supreme Verdict"] = Undiagnosed,
        ["NoChange|Cast|Thraben Charm"] = Undiagnosed,
        ["NoChange|Cast|Tribal Flames"] = "defect #3698: the template reads domain as {X}, so it deals 0 damage",
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed,
        ["NoChange|Cast|Violent Urge"] = Undiagnosed,
        ["NoChange|Cast|Wish"] = Undiagnosed,
        ["NoChange|Cast|Wrath of the Skies"] = Undiagnosed,
        ["NoChange|Reversed|Agatha's Soul Cauldron"] = Undiagnosed,
        ["NoChange|Reversed|Badgermole Cub"] = Undiagnosed,
        ["NoChange|Reversed|Basking Broodscale"] = Undiagnosed,
        ["NoChange|Reversed|Blade of the Bloodchief"] = Undiagnosed,
        ["NoChange|Reversed|Delighted Halfling"] = Undiagnosed,
        ["NoChange|Reversed|Dredger's Insight"] = Undiagnosed,
        ["NoChange|Reversed|Green Sun's Zenith"] = Undiagnosed,
        ["NoChange|Reversed|Grist, the Hunger Tide"] = Undiagnosed,
        ["NoChange|Reversed|Kappa Cannoneer"] = Undiagnosed,
        ["NoChange|Reversed|Malevolent Rumble"] = Undiagnosed,
        ["NoChange|Reversed|Metallic Rebuke"] = Undiagnosed,
        ["NoChange|Reversed|Ral, Monsoon Mage"] = Undiagnosed,
        ["NoChange|Reversed|Yawgmoth, Thran Physician"] = Undiagnosed,
        ["NoChange|Reversed|Young Wolf"] = Undiagnosed,
    };

}
