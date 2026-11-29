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
        ["NoChange|Activation|Fulminator Mage"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Activation|Ghost Quarter"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Activation|Goblin Bombardment"] = Undiagnosed(),
        ["NoChange|Activation|Guide of Souls"] = Undiagnosed(),
        ["NoChange|Activation|Mishra's Bauble"] = Undiagnosed(),
        ["NoChange|Activation|Mutavault"] = Undiagnosed(),
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed(),
        ["NoChange|Activation|Ranger-Captain of Eos"] = Undiagnosed(),
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed(),
        ["NoChange|Activation|Soul-Guide Lantern"] = Undiagnosed(),
        ["NoChange|Activation|Tormod's Crypt"] = Undiagnosed(),
        ["NoChange|Activation|Welding Jar"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Activation|World Breaker"] = Undiagnosed(),
        ["NoChange|Cast|Consign to Memory"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Counterspell"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Drown in the Loch"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Flare of Denial"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Flashback"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Cast|Force of Despair"] = Undiagnosed(),
        ["NoChange|Cast|Force of Negation"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed(),
        ["NoChange|Cast|Kozilek's Command"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Kozilek's Return"] = Undiagnosed(),
        ["NoChange|Cast|Mana Tithe"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|March of Otherworldly Light"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Cast|March of Wretched Sorrow"] = Undiagnosed(),
        ["NoChange|Cast|Metallic Rebuke"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Molten Rain"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Cast|Nourishing Shoal"] = Undiagnosed(),
        ["NoChange|Cast|Pact of Negation"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Pillage"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed(),
        ["NoChange|Cast|Pyroclasm"] = Undiagnosed(),
        ["NoChange|Cast|Spell Pierce"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Spell Snare"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Stone Rain"] = Defect(3667, "a \"target land, artifact or card\" was resolved against a player: bot picks bypass the target pool and are not validated"),
        ["NoChange|Cast|Stubborn Denial"] = Defect(3667, "a \"target spell\" chose an ability or a spell its filter excludes"),
        ["NoChange|Cast|Supreme Verdict"] = Undiagnosed(),
        ["NoChange|Cast|Thraben Charm"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Tribal Flames"] = Undiagnosed(),
        ["NoChange|Cast|Unearth"] = Undiagnosed(),
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed(),
        ["NoChange|Cast|Violent Urge"] = Undiagnosed(),
        ["NoChange|Cast|Wish"] = Undiagnosed(),
        ["NoChange|Cast|Wrath of the Skies"] = Undiagnosed(),
        ["NoChange|Reversed|Agatha's Soul Cauldron"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Badgermole Cub"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Basking Broodscale"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Bitter Triumph"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Blade of the Bloodchief"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Delighted Halfling"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Dredger's Insight"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Drown in the Loch"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Ephemerate"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Fatal Push"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Galvanic Discharge"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Green Sun's Zenith"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Grist, the Hunger Tide"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Kappa Cannoneer"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Malevolent Rumble"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|March of Wretched Sorrow"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Metallic Rebuke"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Path to Exile"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Persist"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Prismatic Ending"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Ral, Monsoon Mage"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Sink into Stupor"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Unearth"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Violent Urge"] = Defect(3667, "cast reversed: the target request needs 1 target, the agent provided 0"),
        ["NoChange|Reversed|Yawgmoth, Thran Physician"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
        ["NoChange|Reversed|Young Wolf"] = Defect(3673, "cast reversed: mana payment failed after the cast was offered"),
    };
}
