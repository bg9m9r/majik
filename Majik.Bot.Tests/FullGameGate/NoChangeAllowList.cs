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
        ["NoChange|Activation|Agatha's Soul Cauldron"] = Defect(3918, "the detector resets a resolving ability's snapshot when its reflexive trigger is put on the stack"),
        ["NoChange|Activation|Dryad Arbor"] = Defect(3898, "a costless activation resolves with no change; to diagnose"),
        ["NoChange|Cast|Counterspell"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Cast|Flare of Denial"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Cast|Force of Negation"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Cast|Orim's Chant"] = Defect(3897, "a 'this turn' permission the gate does not see, or the engine does not register"),
        ["NoChange|Cast|Sink into Stupor"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Cast|Spell Snare"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Cast|Stubborn Denial"] = Defect(3899, "no target left at resolution; to diagnose"),
        ["NoChange|Reversed|Drown in the Loch"] = Defect(3900, "the bot chooses a mode or target the engine did not offer"),
        ["NoChange|Reversed|Krang, Master Mind"] = Defect(3902, "a cost reducer that counts artifacts with a source that also pays the mana"),
        ["NoChange|Activation|Aether Vial"] = Undiagnosed(),
        ["NoChange|Activation|Arcbound Ravager"] = Undiagnosed(),
        ["NoChange|Activation|Artist's Talent"] = Undiagnosed(),
        ["NoChange|Activation|Blade of the Bloodchief"] = Undiagnosed(),
        ["NoChange|Activation|Emry, Lurker of the Loch"] = Undiagnosed(),
        ["NoChange|Activation|Guide of Souls"] = Undiagnosed(),
        ["NoChange|Activation|Mishra's Bauble"] = Undiagnosed(),
        ["NoChange|Activation|Mutavault"] = Undiagnosed(),
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed(),
        ["NoChange|Activation|Ranger-Captain of Eos"] = Undiagnosed(),
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed(),
        ["NoChange|Activation|Soul-Guide Lantern"] = Undiagnosed(),
        ["NoChange|Activation|Tormod's Crypt"] = Undiagnosed(),
        ["NoChange|Activation|World Breaker"] = Undiagnosed(),
        ["NoChange|Cast|Force of Despair"] = Undiagnosed(),
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed(),
        ["NoChange|Cast|Kozilek's Command"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Kozilek's Return"] = Undiagnosed(),
        ["NoChange|Cast|March of Wretched Sorrow"] = Undiagnosed(),
        ["NoChange|Cast|Metallic Rebuke"] = LegitimateNoOp("aimed at a creature spell paid with Cavern of Souls mana, which can't be countered (CR 101.2, 106.4)"),
        ["NoChange|Cast|Nourishing Shoal"] = Undiagnosed(),
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed(),
        ["NoChange|Cast|Pyroclasm"] = Undiagnosed(),
        ["NoChange|Cast|Supreme Verdict"] = Undiagnosed(),
        ["NoChange|Cast|Thraben Charm"] = Defect(3656, "modal spell bound with no effects"),
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed(),
        ["NoChange|Cast|Violent Urge"] = Undiagnosed(),
        ["NoChange|Cast|Wish"] = Undiagnosed(),
        ["NoChange|Cast|Wrath of the Skies"] = Undiagnosed(),
    };
}
