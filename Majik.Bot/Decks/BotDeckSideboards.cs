namespace Majik.Bot.Decks;

/// <summary>
/// 15-card Modern sideboards, one per bot archetype, keyed by the same
/// archetype id <see cref="BotDeckCatalog"/> uses for the mainboards.
///
/// <para>Each list is a realistic, on-color current-Modern sideboard
/// (graveyard hate, board wipes, free interaction, artifact/enchantment
/// answers, hate bears, wish targets, etc.). <b>Every name resolves in the
/// embedded card seed</b> — enforced by <c>DeckBindingAuditTests</c>, which
/// audits sideboards alongside mainboards.</para>
///
/// <para>Two roles are served by the sideboard zone in the engine:</para>
/// <list type="bullet">
///   <item><b>Sideboarding</b> (between games) — not modeled in v1 single-game
///   matches, but the list is the source of truth when it lands.</item>
///   <item><b>Wishboard / companion</b> — wish-tutor effects ("a card you own
///   from outside the game": Wish, Burning Wish, Karn, the Great Creator's
///   -2, etc.) and nominated companions read from
///   <see cref="Majik.Core.Players.Player.Wishboard"/> (CR 408), which is
///   physically the sideboard zone. The wish targets in these lists (e.g.
///   RubyStorm's Grapeshot / Empty the Warrens for its two maindeck Wishes,
///   EldraziTron's Karn wishboard) are therefore live the moment the bot's
///   sideboard is populated at match start.</item>
/// </list>
///
/// <para>Coverage: all <c>~24</c> archetypes are filled.
/// <see cref="BotDeckCatalog.GetSideboard"/> returns
/// <see cref="System.Array.Empty{T}"/> for any archetype absent from this
/// map, so adding a new archetype without a sideboard is a clean empty
/// wishboard, never a crash.</para>
/// </summary>
internal static class BotDeckSideboards
{
    /// <summary>Archetype id → 15-card sideboard. Names are seed-verified.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ByArchetype =
        new Dictionary<string, IReadOnlyList<string>>
        {
            // Boros Burn — race-proofing + reach hate + creature answers.
            ["Burn"] = new[]
            {
                "Smash to Smithereens", "Smash to Smithereens",
                "Deflecting Palm", "Deflecting Palm",
                "Kor Firewalker", "Kor Firewalker",
                "Roiling Vortex", "Roiling Vortex",
                "Rest in Peace", "Rest in Peace",
                "Path to Exile", "Path to Exile",
                "Brotherhood's End",
                "Wear // Tear", "Wear // Tear",
            },

            // Izzet Prowess — counters, bounce, graveyard + artifact hate.
            ["Prowess"] = new[]
            {
                "Mystical Dispute", "Mystical Dispute",
                "Spell Pierce", "Spell Pierce",
                "Abrade", "Abrade",
                "Echoing Truth", "Echoing Truth",
                "Anger of the Gods", "Anger of the Gods",
                "Surgical Extraction", "Surgical Extraction",
                "Blood Moon",
                "Engineered Explosives", "Engineered Explosives",
            },

            // Boros Energy — sweepers, hate bears, graveyard + enchantment hate.
            ["BorosEnergy"] = new[]
            {
                "Path to Exile", "Path to Exile",
                "Wear // Tear", "Wear // Tear",
                "Rest in Peace", "Rest in Peace",
                "Kataki, War's Wage",
                "Deflecting Palm", "Deflecting Palm",
                "Brotherhood's End", "Brotherhood's End",
                "Pithing Needle", "Pithing Needle",
                "Sanctifier en-Vec", "Sanctifier en-Vec",
            },

            // Golgari Yawgmoth — discard, edicts, artifact/enchantment + GY hate.
            ["Yawg"] = new[]
            {
                "Thoughtseize", "Thoughtseize",
                "Fatal Push", "Fatal Push",
                "Sheoldred's Edict", "Sheoldred's Edict",
                "Nature's Claim", "Nature's Claim",
                "Endurance", "Endurance",
                "Plague Engineer", "Plague Engineer",
                "Pick Your Poison",
                "Toxic Deluge", "Toxic Deluge",
            },

            // Affinity (artifacts) — counters, bounce, artifact-mirror + GY hate.
            ["Affinity"] = new[]
            {
                "Galvanic Blast", "Galvanic Blast",
                "Metallic Rebuke", "Metallic Rebuke",
                "Hurkyl's Recall", "Hurkyl's Recall",
                "Ceremonious Rejection", "Ceremonious Rejection",
                "Soul-Guide Lantern", "Soul-Guide Lantern",
                "Welding Jar", "Welding Jar",
                "Spell Pierce", "Spell Pierce",
                "Dispel",
            },

            // Ruby Storm — Wish targets (CR 408 wishboard) + interaction.
            ["RubyStorm"] = new[]
            {
                "Grapeshot",
                "Empty the Warrens",
                "Pyromancer Ascension",
                "Goblin Bombardment",
                "Echoing Truth", "Echoing Truth",
                "Abrade", "Abrade",
                "Pyroclasm", "Pyroclasm",
                "Roiling Vortex", "Roiling Vortex",
                "Brotherhood's End",
                "Blood Moon", "Blood Moon",
            },

            // Belcher (Boros ritual combo) — protection + sweepers + hate answers.
            ["Belcher"] = new[]
            {
                "Pyroclasm", "Pyroclasm",
                "Abrade", "Abrade",
                "Smash to Smithereens", "Smash to Smithereens",
                "Roiling Vortex", "Roiling Vortex",
                "Deflecting Palm", "Deflecting Palm",
                "Wear // Tear", "Wear // Tear",
                "Rest in Peace", "Rest in Peace",
                "Brotherhood's End",
            },

            // Goryo's Vengeance (Esper reanimator) — counters, removal, GY hate.
            ["GoryoVengeance"] = new[]
            {
                "Force of Negation",
                "Prismatic Ending",
                "Plague Engineer", "Plague Engineer",
                "Sheoldred's Edict",
                "Get Lost",
                "Fatal Push", "Fatal Push",
                "Surgical Extraction", "Surgical Extraction",
                "Faerie Macabre", "Faerie Macabre",
                "Echoing Truth", "Echoing Truth",
                "Dispel",
            },

            // Living End (Temur cascade) — GY, artifact + creature answers. What is
            // added for #4982 is a land or has mana value 3 or more, so cascade passes it.
            ["LivingEnd"] = new[]
            {
                "Boseiju, Who Endures", "Boseiju, Who Endures",
                "Brotherhood's End", "Brotherhood's End",
                "Sentinel of the Nameless City", "Sentinel of the Nameless City",
                "Faerie Macabre", "Faerie Macabre",
                "Force of Vigor", "Force of Vigor",
                "Brazen Borrower", "Brazen Borrower",
                "Mystic Snake",
                "Anger of the Gods", "Anger of the Gods",
            },

            // Eldrazi Tron (colorless prison) — Karn wishboard toolbox.
            ["EldraziTron"] = new[]
            {
                "Walking Ballista",
                "Wurmcoil Engine",
                "Ratchet Bomb",
                "The Stone Brain",
                "Liquimetal Coating",
                "Pithing Needle",
                "Cursed Totem",
                "Ceremonious Rejection", "Ceremonious Rejection",
                "Warping Wail", "Warping Wail",
                "Dismember", "Dismember",
                "All Is Dust",
                "Soul-Guide Lantern",
            },

            // Grixis Reanimator — discard, counters, removal, GY hate.
            ["GrixisReanimator"] = new[]
            {
                "Thoughtseize",
                "Sheoldred's Edict", "Sheoldred's Edict",
                "Plague Engineer",
                "Counterspell", "Counterspell",
                "Surgical Extraction", "Surgical Extraction",
                "Abrade", "Abrade",
                "Brazen Borrower", "Brazen Borrower",
                "Anger of the Gods", "Anger of the Gods",
                "Blood Moon",
            },

            // Dimir Midrange — counters, removal, sweepers, GY hate.
            ["DimirMidrange"] = new[]
            {
                "Counterspell",
                "Mystical Dispute", "Mystical Dispute",
                "Sheoldred's Edict", "Sheoldred's Edict",
                "Go for the Throat", "Go for the Throat",
                "Plague Engineer", "Plague Engineer",
                "Surgical Extraction", "Surgical Extraction",
                "Damnation", "Damnation",
                "Toxic Deluge",
                "Dispel",
            },

            // Eldrazi Ramp (green splash) — colorless answers + GY hate.
            ["EldraziRamp"] = new[]
            {
                "Warping Wail", "Warping Wail",
                "Dismember", "Dismember",
                "Ceremonious Rejection", "Ceremonious Rejection",
                "Force of Vigor", "Force of Vigor",
                "Endurance", "Endurance",
                "Walking Ballista",
                "All Is Dust",
                "Boseiju, Who Endures",
                "Veil of Summer", "Veil of Summer",
            },

            // Neobrand (turn-1 combo) — free counters + protection + hate.
            ["Neobrand"] = new[]
            {
                "Force of Negation", "Force of Negation",
                "Veil of Summer", "Veil of Summer",
                "Endurance", "Endurance",
                "Force of Vigor", "Force of Vigor",
                "Subtlety", "Subtlety",
                "Faerie Macabre", "Faerie Macabre",
                "Mystic Snake",
                "Nature's Claim", "Nature's Claim",
            },

            // Esper Blink (UWB value) — free interaction, removal, answers.
            ["EsperBlink"] = new[]
            {
                "Plague Engineer", "Plague Engineer",
                "Subtlety", "Subtlety",
                "Sheoldred's Edict",
                "Get Lost",
                "Prismatic Ending", "Prismatic Ending",
                "Force of Negation", "Force of Negation",
                "Rest in Peace", "Rest in Peace",
                "Wrath of God",
                "Dovin's Veto", "Dovin's Veto",
            },

            // Sultai Midrange (BUG) — counters, removal, artifact/enchantment + GY hate.
            ["SultaiMidrange"] = new[]
            {
                "Force of Negation", "Force of Negation",
                "Nature's Claim", "Nature's Claim",
                "Endurance",
                "Plague Engineer",
                "Fatal Push", "Fatal Push",
                "Go for the Throat", "Go for the Throat",
                "Veil of Summer", "Veil of Summer",
                "Toxic Deluge", "Toxic Deluge",
                "Boseiju, Who Endures",
            },

            // Mono-Black Midrange (Necrodominance) — discard, edicts, GY hate.
            ["MonoBlackMidrange"] = new[]
            {
                "Plague Engineer", "Plague Engineer",
                "Duress", "Duress",
                "Sheoldred's Edict", "Sheoldred's Edict",
                "Pithing Needle", "Pithing Needle",
                "Go for the Throat", "Go for the Throat",
                "Toxic Deluge", "Toxic Deluge",
                "Leyline of the Void", "Leyline of the Void",
                "Damping Sphere",
            },

            // Azorius Blink (UW flicker) — counters, removal, sweepers, hate.
            ["AzoriusBlink"] = new[]
            {
                "Get Lost", "Get Lost",
                "Prismatic Ending", "Prismatic Ending",
                "Counterspell", "Counterspell",
                "Dovin's Veto", "Dovin's Veto",
                "Rest in Peace", "Rest in Peace",
                "Supreme Verdict", "Supreme Verdict",
                "Settle the Wreckage",
                "Disenchant", "Disenchant",
            },

            // Azorius Control (UW) — counters, sweepers, removal, hate.
            ["AzoriusControl"] = new[]
            {
                "Get Lost", "Get Lost",
                "Subtlety", "Subtlety",
                "Dovin's Veto", "Dovin's Veto",
                "Mystical Dispute", "Mystical Dispute",
                "Rest in Peace", "Rest in Peace",
                "Supreme Verdict",
                "Wrath of the Skies",
                "Celestial Purge", "Celestial Purge",
                "Disenchant",
            },

            // Boros Land Destruction (RW prison) — moon effects + answers.
            ["BorosLandDestruction"] = new[]
            {
                "Blood Moon",
                "Magus of the Moon", "Magus of the Moon",
                "Path to Exile", "Path to Exile",
                "Deflecting Palm", "Deflecting Palm",
                "Smash to Smithereens", "Smash to Smithereens",
                "Rest in Peace", "Rest in Peace",
                "Wear // Tear", "Wear // Tear",
                "Brotherhood's End", "Brotherhood's End",
            },

            // Rhinos (Temur cascade) — GY + artifact hate, sweepers. What is added
            // for #4982 is a land or has mana value 3 or more, so cascade passes it.
            ["Rhinos"] = new[]
            {
                "Endurance", "Endurance", "Endurance",
                "Brotherhood's End", "Brotherhood's End",
                "Force of Vigor", "Force of Vigor",
                "Mystic Snake", "Mystic Snake",
                "Brazen Borrower", "Brazen Borrower",
                "Veil of Summer", "Veil of Summer",
                "Boseiju, Who Endures", "Boseiju, Who Endures",
            },

            // Domain Zoo (5c aggro) — removal, hate, free pitch elementals.
            ["DomainZoo"] = new[]
            {
                "Wear // Tear", "Wear // Tear",
                "Path to Exile", "Path to Exile",
                "Solitude", "Solitude",
                "Endurance", "Endurance",
                "Force of Vigor", "Force of Vigor",
                "Veil of Summer", "Veil of Summer",
                "Get Lost", "Get Lost",
                "Tear Asunder",
            },

            // Azorius Lotus Belcher (WU artifact-combo control) — extra free /
            // cheap counters to protect the combo, plus sweepers, graveyard +
            // artifact hate, and a Boseiju for must-answer permanents.
            ["AzoriusLotusBelcher"] = new[]
            {
                "Dovin's Veto", "Dovin's Veto",
                "Mystical Dispute", "Mystical Dispute",
                "Flusterstorm",
                "Subtlety", "Subtlety",
                "Supreme Verdict", "Supreme Verdict",
                "Rest in Peace", "Rest in Peace",
                "Hurkyl's Recall", "Hurkyl's Recall",
                "Boseiju, Who Endures", "Boseiju, Who Endures",
            },
        };
}
