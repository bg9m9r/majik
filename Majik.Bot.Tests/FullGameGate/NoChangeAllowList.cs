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
        ["NoChange|Activation|(face-down manifested creature)"] = Defect(3914, "turning face up uses the stack, so a second activation finds it face up; a special action (CR 116.2b)"),
        ["NoChange|Activation|Aether Vial"] = Undiagnosed(),
        ["NoChange|Activation|Arcbound Ravager"] = Undiagnosed(),
        ["NoChange|Activation|Artist's Talent"] = Undiagnosed(),
        ["NoChange|Activation|Basking Broodscale"] = Defect(3896, "the bot adapts a creature that already has +1/+1 counters (CR 701.46a)"),
        ["NoChange|Activation|Blade of the Bloodchief"] = Undiagnosed(),
        ["NoChange|Activation|Cori-Steel Cutter"] = Defect(3895, "the bot re-equips the Equipment to the creature already wearing it (CR 701.3b)"),
        ["NoChange|Activation|Dalkovan Encampment"] = Defect(3897, "a permission or 'this turn' trigger the gate does not see, or the engine does not register"),
        ["NoChange|Activation|Dryad Arbor"] = Defect(3898, "a loyalty or costless activation resolves with no change; to diagnose"),
        ["NoChange|Activation|Eldrazi Displacer"] = Defect(3860, "a flickered token comes back from exile (CR 111.8), so displacing an untapped token ends where it began"),
        ["NoChange|Activation|Emperor of Bones"] = Defect(3896, "the bot adapts a creature that already has +1/+1 counters (CR 701.46a)"),
        ["NoChange|Activation|Ghost Quarter"] = Defect(3899, "two Ghost Quarters target the same land; the second finds it gone at resolution (CR 608.2b)"),
        ["NoChange|Activation|Karn, the Great Creator"] = Defect(3898, "a loyalty or costless activation resolves with no change; to diagnose"),
        ["NoChange|Activation|Mistrise Village"] = Defect(3897, "a permission or 'this turn' trigger the gate does not see, or the engine does not register"),
        ["NoChange|Activation|Mutavault"] = Undiagnosed(),
        ["NoChange|Activation|Nahiri, the Harbinger"] = Defect(3898, "a loyalty or costless activation resolves with no change; to diagnose"),
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed(),
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed(),
        ["NoChange|Activation|Shadowspear"] = Defect(3895, "the bot re-equips the Equipment to the creature already wearing it (CR 701.3b)"),
        ["NoChange|Activation|Skateboard"] = Defect(3895, "the bot re-equips the Equipment to the creature already wearing it (CR 701.3b)"),
        ["NoChange|Activation|Teferi, Time Raveler"] = Defect(3898, "a loyalty or costless activation resolves with no change; to diagnose"),
        ["NoChange|Activation|Umezawa's Jitte"] = Defect(3895, "the bot re-equips the Equipment to the creature already wearing it (CR 701.3b)"),
        ["NoChange|Activation|Walking Ballista"] = Defect(4101, "Psychic Frog's exile-three-for-flying, granted by Agatha's Soul Cauldron, activated with an empty graveyard: the exile is not paid as a cost and the grant does not give its holder flying (CR 602.2b, 113.6)"),
        ["NoChange|Activation|World Breaker"] = Undiagnosed(),
        ["NoChange|Activation|Young Wolf"] = Defect(3898, "a loyalty or costless activation resolves with no change; to diagnose"),
        ["NoChange|Cast|Disrupting Shoal"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Fatal Push"] = Defect(3899, "the bot aims it at a creature with mana value above the limit (its own Archon of Cruelty), so it does nothing on resolution (CR 608.2b)"),
        ["NoChange|Cast|Flashback"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Force of Despair"] = Undiagnosed(),
        ["NoChange|Cast|Force of Negation"] = Defect(3553, "the spell template binds 'target spell' for 'target noncreature spell', so the bot aims it at a creature spell and the effect does nothing (the factory definition is unused, #3617)"),
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed(),
        ["NoChange|Cast|Kozilek's Command"] = Defect(3899, "X too small for the modes and targets the bot chooses, so they do nothing; to diagnose"),
        ["NoChange|Cast|Kozilek's Return"] = Undiagnosed(),
        ["NoChange|Cast|March of Otherworldly Light"] = Defect(3899, "X chosen below the target's mana value, so it does nothing on resolution (CR 608.2b)"),
        ["NoChange|Cast|March of Reckless Joy"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|March of Wretched Sorrow"] = Undiagnosed(),
        ["NoChange|Cast|Nourishing Shoal"] = Undiagnosed(),
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed(),
        ["NoChange|Cast|Pyroclasm"] = Undiagnosed(),
        ["NoChange|Cast|Shatterskull Smashing"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Spell Snare"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Cast|Stern Scolding"] = Defect(3899, "aimed at a creature spell with power and toughness above 2: the factory does not limit the target as it is cast (#4046)"),
        ["NoChange|Cast|Suppression Ray"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Supreme Verdict"] = Undiagnosed(),
        ["NoChange|Cast|Thraben Charm"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed(),
        ["NoChange|Cast|Wrath of the Skies"] = Undiagnosed(),
        ["NoChange|Reversed|Drown in the Loch"] = Defect(3900, "the bot chooses a mode with no legal target; the cast is reversed (CR 601.2c)"),
        ["NoChange|Reversed|Eldritch Evolution"] = Defect(3900, "the bot starts the cast without a sacrifice or a search it can complete; the cast is reversed; to diagnose"),
        ["NoChange|Reversed|Kappa Cannoneer"] = Defect(3902, "improvise taps a source that also pays the mana; reversed with 'Cannot activate mana ability'"),
        ["NoChange|Reversed|Kozilek's Command"] = Defect(3900, "the bot chooses a mode or target the engine did not offer"),
        ["NoChange|Reversed|Searing Blaze"] = Defect(3900, "the bot targets a player who controls no creature, so the second target can't be chosen and the cast is reversed (CR 601.2c)"),
        ["NoChange|Reversed|Witherbloom Charm"] = Defect(3900, "the bot chooses a mode or target the engine did not offer"),
    };
}
