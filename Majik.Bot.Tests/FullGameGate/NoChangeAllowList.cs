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
        ["NoChange|Activation|Ghost Quarter"] = Undiagnosed,
        ["NoChange|Activation|Guide of Souls"] = Undiagnosed,
        ["NoChange|Activation|Mishra's Bauble"] = Undiagnosed,
        ["NoChange|Activation|Mutavault"] = Undiagnosed,
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed,
        ["NoChange|Activation|Ranger-Captain of Eos"] = Undiagnosed,
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed,
        ["NoChange|Activation|Soul-Guide Lantern"] = Undiagnosed,
        ["NoChange|Activation|Tormod's Crypt"] = Undiagnosed,
        ["NoChange|Activation|Welding Jar"] = Undiagnosed,
        ["NoChange|Activation|World Breaker"] = Undiagnosed,
        ["NoChange|Cast|Consign to Memory"] = Undiagnosed,
        ["NoChange|Cast|Counterspell"] = Undiagnosed,
        ["NoChange|Cast|Drown in the Loch"] = Undiagnosed,
        ["NoChange|Cast|Flashback"] = Undiagnosed,
        ["NoChange|Cast|Force of Despair"] = Undiagnosed,
        ["NoChange|Cast|Force of Negation"] = Undiagnosed,
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed,
        ["NoChange|Cast|Kozilek's Command"] = Undiagnosed,
        ["NoChange|Cast|Kozilek's Return"] = Undiagnosed,
        ["NoChange|Cast|Mana Tithe"] = Undiagnosed,
        ["NoChange|Cast|March of Otherworldly Light"] = Undiagnosed,
        ["NoChange|Cast|March of Wretched Sorrow"] = Undiagnosed,
        ["NoChange|Cast|Metallic Rebuke"] = Undiagnosed,
        ["NoChange|Cast|Molten Rain"] = Undiagnosed,
        ["NoChange|Cast|Nourishing Shoal"] = Undiagnosed,
        ["NoChange|Cast|Pact of Negation"] = Undiagnosed,
        ["NoChange|Cast|Pillage"] = Undiagnosed,
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed,
        ["NoChange|Cast|Pyretic Ritual"] = Undiagnosed,
        ["NoChange|Cast|Pyroclasm"] = Undiagnosed,
        ["NoChange|Cast|Spell Pierce"] = Undiagnosed,
        ["NoChange|Cast|Spell Snare"] = Undiagnosed,
        ["NoChange|Cast|Stone Rain"] = Undiagnosed,
        ["NoChange|Cast|Stubborn Denial"] = Undiagnosed,
        ["NoChange|Cast|Supreme Verdict"] = Undiagnosed,
        ["NoChange|Cast|Thraben Charm"] = Undiagnosed,
        ["NoChange|Cast|Tribal Flames"] = Undiagnosed,
        ["NoChange|Cast|Unearth"] = Undiagnosed,
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed,
        ["NoChange|Cast|Violent Urge"] = Undiagnosed,
        ["NoChange|Cast|Wish"] = Undiagnosed,
        ["NoChange|Cast|Wrath of the Skies"] = Undiagnosed,
        ["NoChange|Reversed|Agatha's Soul Cauldron"] = Undiagnosed,
        ["NoChange|Reversed|Badgermole Cub"] = Undiagnosed,
        ["NoChange|Reversed|Basking Broodscale"] = Undiagnosed,
        ["NoChange|Reversed|Bitter Triumph"] = Undiagnosed,
        ["NoChange|Reversed|Blade of the Bloodchief"] = Undiagnosed,
        ["NoChange|Reversed|Delighted Halfling"] = Undiagnosed,
        ["NoChange|Reversed|Dredger's Insight"] = Undiagnosed,
        ["NoChange|Reversed|Drown in the Loch"] = Undiagnosed,
        ["NoChange|Reversed|Endurance"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Ephemerate"] = Undiagnosed,
        ["NoChange|Reversed|Faithful Mending"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Fatal Push"] = Undiagnosed,
        ["NoChange|Reversed|Galvanic Discharge"] = Undiagnosed,
        ["NoChange|Reversed|Green Sun's Zenith"] = Undiagnosed,
        ["NoChange|Reversed|Grist, the Hunger Tide"] = Undiagnosed,
        ["NoChange|Reversed|Kappa Cannoneer"] = Undiagnosed,
        ["NoChange|Reversed|Malevolent Rumble"] = Undiagnosed,
        ["NoChange|Reversed|March of Wretched Sorrow"] = Undiagnosed,
        ["NoChange|Reversed|Matter Reshaper"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Metallic Rebuke"] = Undiagnosed,
        ["NoChange|Reversed|Path to Exile"] = Undiagnosed,
        ["NoChange|Reversed|Persist"] = Undiagnosed,
        ["NoChange|Reversed|Phelia, Exuberant Shepherd"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Pithing Needle"] = "defect #3673: cast reversed, mana payment failed after the cast was offered",
        ["NoChange|Reversed|Prismatic Ending"] = Undiagnosed,
        ["NoChange|Reversed|Psychic Frog"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Quantum Riddler"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Ral, Monsoon Mage"] = Undiagnosed,
        ["NoChange|Reversed|Sink into Stupor"] = Undiagnosed,
        ["NoChange|Reversed|Solitude"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Tainted Indulgence"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Teferi, Time Raveler"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Unearth"] = Undiagnosed,
        ["NoChange|Reversed|Violent Urge"] = Undiagnosed,
        ["NoChange|Reversed|Witherbloom Charm"] = "defect #3673: cast reversed; Blood Moon (CR 305.7) made the lands Mountains and the cast was proposed against colour-blind potential mana, then its payment failed",
        ["NoChange|Reversed|Yawgmoth, Thran Physician"] = Undiagnosed,
        ["NoChange|Reversed|Young Wolf"] = Undiagnosed,
    };

}
