namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Signatures whose cast or activation changed nothing in a gate game
/// (<see cref="NoChangeDetector"/>), each with a category and reason
/// (<see cref="NoChangeEntry"/>). The gate fails on a signature not listed here
/// (a new card that does nothing when the bot uses it) and on a listed one that
/// no longer occurs (remove it), so the list only shrinks on purpose.
///
/// <para>Regenerate it with one command (Release, as CI runs the gate):
/// <c>MAJIK_UPDATE_NOCHANGE_ALLOWLIST=1 dotnet test Majik.Bot.Tests -c Release --filter "Category=FullGameGate"</c>.
/// The gate then rewrites this file (<see cref="NoChangeAllowListFile"/>):
/// entries still seen keep their category and reason, new ones are written as
/// <c>Undiagnosed()</c> (#3661) and ones no longer seen are dropped. Edit the
/// category and reason of new entries by hand afterwards.</para>
/// </summary>
public static class NoChangeAllowList
{
    private static NoChangeEntry Defect(int issue, string reason) => new(NoChangeCategory.Defect, issue, reason);
    private static NoChangeEntry LegitimateNoOp(string reason) => new(NoChangeCategory.LegitimateNoOp, null, reason);
    private static NoChangeEntry Undiagnosed() => new(NoChangeCategory.Undiagnosed, 3661, "not yet diagnosed");

    public static readonly IReadOnlyDictionary<string, NoChangeEntry> Entries = new Dictionary<string, NoChangeEntry>(StringComparer.Ordinal)
    {
        ["NoChange|Activation|Aether Vial"] = Undiagnosed(),
        ["NoChange|Activation|Arcbound Ravager"] = Undiagnosed(),
        ["NoChange|Activation|Artist's Talent"] = Undiagnosed(),
        ["NoChange|Activation|Blade of the Bloodchief"] = Undiagnosed(),
        ["NoChange|Activation|Emry, Lurker of the Loch"] = Undiagnosed(),
        ["NoChange|Activation|Ghost Quarter"] = Defect(3699, "the bot aims it at itself (sacrificed as the cost) when the opponent has no land"),
        ["NoChange|Activation|Guide of Souls"] = Undiagnosed(),
        ["NoChange|Activation|Mishra's Bauble"] = Undiagnosed(),
        ["NoChange|Activation|Mutavault"] = Undiagnosed(),
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed(),
        ["NoChange|Activation|Ranger-Captain of Eos"] = Undiagnosed(),
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed(),
        ["NoChange|Activation|Soul-Guide Lantern"] = Undiagnosed(),
        ["NoChange|Activation|Tormod's Crypt"] = Undiagnosed(),
        ["NoChange|Activation|Welding Jar"] = Defect(3699, "the bot aims it at itself, sacrificed as the cost"),
        ["NoChange|Activation|World Breaker"] = Undiagnosed(),
        ["NoChange|Cast|Force of Despair"] = Undiagnosed(),
        ["NoChange|Cast|Force of Negation"] = Defect(3553, "the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)"),
        ["NoChange|Cast|Galvanic Discharge"] = LegitimateNoOp("its only target, an evoked Solitude, is sacrificed before it resolves, so it does not resolve (CR 608.2b)"),
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed(),
        ["NoChange|Cast|Kozilek's Command"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Kozilek's Return"] = Undiagnosed(),
        ["NoChange|Cast|March of Wretched Sorrow"] = Undiagnosed(),
        ["NoChange|Cast|Metallic Rebuke"] = LegitimateNoOp("aimed at a creature spell paid with Cavern of Souls mana, which can't be countered (CR 101.2, 106.4)"),
        ["NoChange|Cast|Nourishing Shoal"] = Undiagnosed(),
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed(),
        ["NoChange|Cast|Pyroclasm"] = Undiagnosed(),
        ["NoChange|Cast|Spell Pierce"] = Defect(3553, "the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)"),
        ["NoChange|Cast|Stubborn Denial"] = Defect(3553, "the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)"),
        ["NoChange|Cast|Supreme Verdict"] = Undiagnosed(),
        ["NoChange|Cast|Thraben Charm"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Tribal Flames"] = Defect(3698, "the template reads domain as {X}, so it deals 0 damage"),
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed(),
        ["NoChange|Cast|Violent Urge"] = Undiagnosed(),
        ["NoChange|Cast|Wish"] = Undiagnosed(),
        ["NoChange|Cast|Wrath of the Skies"] = Undiagnosed(),
        ["NoChange|Reversed|Agatha's Soul Cauldron"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Badgermole Cub"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Basking Broodscale"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Blade of the Bloodchief"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Delighted Halfling"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Dredger's Insight"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Green Sun's Zenith"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Grist, the Hunger Tide"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Kappa Cannoneer"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Malevolent Rumble"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Metallic Rebuke"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Ral, Monsoon Mage"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Springleaf Drum"] = Defect(3726, "cast offered on Cavern of Souls mana, which it may spend only on creature spells; payment refuses it (CR 106.4)"),
        ["NoChange|Reversed|Talisman of Impulse"] = Defect(3726, "cast offered on Cavern of Souls mana, which it may spend only on creature spells; payment refuses it (CR 106.4)"),
        ["NoChange|Reversed|Vexing Bauble"] = Defect(3726, "cast offered on Cavern of Souls mana, which it may spend only on creature spells; payment refuses it (CR 106.4)"),
        ["NoChange|Reversed|Yawgmoth, Thran Physician"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Young Wolf"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
    };
}
