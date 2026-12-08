namespace Majik.Bot.Tests.FullGameGate;

/// <summary>
/// Signatures whose cast or activation changed nothing in a gate game
/// (<see cref="NoChangeDetector"/>), each with a category and reason
/// (<see cref="NoChangeEntry"/>). The gate fails on a signature not listed here
/// (a new card that does nothing when the bot uses it). A listed one that no
/// longer occurs warns while its item is open and fails as stale once it is
/// closed, locally and in CI alike; main pushes list it on one rolling item
/// (#4199, <see cref="GateAllowListPolicy"/>).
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
    private static NoChangeEntry Undiagnosed(string reason = "not yet diagnosed") => new(NoChangeCategory.Undiagnosed, 3661, reason);

    public static readonly IReadOnlyDictionary<string, NoChangeEntry> Entries = new Dictionary<string, NoChangeEntry>(StringComparer.Ordinal)
    {
        ["NoChange|Activation|Aether Vial"] = Undiagnosed(),
        ["NoChange|Activation|Artist's Talent"] = Undiagnosed(),
        ["NoChange|Activation|Dalkovan Encampment"] = Defect(3897, "a permission or 'this turn' trigger the gate does not see, or the engine does not register"),
        ["NoChange|Activation|Demolition Field"] = Defect(4292, "the bot aims a second Demolition Field at the land its first one already targets; the second has no legal target on resolution (CR 608.2b)"),
        ["NoChange|Activation|Eldrazi Displacer"] = Defect(3860, "a flickered token comes back from exile (CR 111.8), so displacing an untapped token ends where it began"),
        ["NoChange|Activation|Engineered Explosives"] = Defect(4036, "the bot activates it at 0 charge counters when no nonland permanent has mana value 0"),
        ["NoChange|Activation|Mistrise Village"] = Defect(3897, "a permission or 'this turn' trigger the gate does not see, or the engine does not register"),
        ["NoChange|Activation|Psychic Frog"] = Undiagnosed("not yet diagnosed; no gate game reached it on 2026-12-08"),
        ["NoChange|Activation|Relic of Progenitus"] = Undiagnosed(),
        ["NoChange|Activation|Shadowspear"] = Defect(3895, "the bot re-equips the Equipment to the creature already wearing it (CR 701.3b); no gate game reached it on 2026-12-08, Umezawa's Jitte still shows the defect"),
        ["NoChange|Activation|Umezawa's Jitte"] = Defect(3895, "the bot re-equips the Equipment to the creature already wearing it (CR 701.3b)"),
        ["NoChange|Cast|Fatal Push"] = Defect(3899, "the bot aims it at a creature with mana value above the limit (its own Archon of Cruelty), so it does nothing on resolution (CR 608.2b)"),
        ["NoChange|Cast|Flashback"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Force of Despair"] = Undiagnosed(),
        ["NoChange|Cast|Inquisition of Kozilek"] = Undiagnosed(),
        ["NoChange|Cast|Kozilek's Command"] = Defect(3899, "X too small for the modes and targets the bot chooses, so they do nothing; to diagnose"),
        ["NoChange|Cast|March of Otherworldly Light"] = Defect(3899, "X chosen below the target's mana value, so it does nothing on resolution (CR 608.2b); no gate game reached it on 2026-12-08, the target choice still ignores X"),
        ["NoChange|Cast|March of Reckless Joy"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Prismatic Ending"] = Undiagnosed(),
        ["NoChange|Cast|Pyroclasm"] = Defect(3899, "the bot casts it with no creature on the battlefield, so it deals no damage"),
        ["NoChange|Cast|Shatterskull Smashing"] = Defect(3899, "X is above 0 and a creature is on the board, but the bot's target pick for the 'up to two' request is empty (TargetPolicy picks nothing for a minimum of 0 over an empty candidate pool, #3900), so it does nothing"),
        ["NoChange|Cast|Suppression Ray"] = Defect(3899, "cast with X = 0 or no target, so it does nothing; to diagnose"),
        ["NoChange|Cast|Violent Outburst"] = Undiagnosed(),
        ["NoChange|Cast|Wrath of the Skies"] = Defect(3899, "its resolution-time 'pay any amount of energy' prompt is answered by the bot's spell X rule (0 once the mana is spent), so it destroys only mana value 0; no gate game reached it on 2026-12-08, the prompt is still the X prompt"),
        ["NoChange|Reversed|Kozilek's Command"] = Defect(3902, "paying with an Eldrazi Spawn sacrifice mana ability is reversed with 'Cannot activate mana ability'; the modes and targets it picks are the engine's (#3900); no gate game reached it on 2026-12-08, not shown fixed"),
    };
}
