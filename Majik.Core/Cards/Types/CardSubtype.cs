namespace Majik.Core.Cards.Types;

/// <summary>
/// Common card subtypes as defined in Magic: The Gathering rules (Rule 205.3).
/// Subtypes are type-specific (e.g., Creature subtypes, Land subtypes).
/// This is a simplified list; full implementation would have separate enums per type.
/// </summary>
public enum CardSubtype
{
    // Creature subtypes (examples)
    Human,
    Dryad,
    Dwarf,
    Phyrexian,
    /// <summary>Mite creature subtype — the Phyrexian Mite tokens minted by
    /// Mirrex / Tarsus Mite (Phyrexia: All Will Be One). CR 205.3m.</summary>
    Mite,
    /// <summary>Gremlin creature subtype — Flensermite (New Phyrexia),
    /// Mossfire Egg-adjacent / Kaladesh Gremlins (Aether Chaser, Ravenous
    /// Intruder). CR 205.3m.</summary>
    Gremlin,
    Germ,
    Elf,
    Goblin,
    Dragon,
    /// <summary>Drake creature subtype (Wind Drake, Skywinder Drake). CR 205.3m.</summary>
    Drake,
    Angel,
    Demon,
    /// <summary>Devil creature subtype — Mayhem Devil (War of the Spark),
    /// Hellrider, Devil Token (Bedevil / Maelstrom Pulse adjacent printings).
    /// CR 205.3m.</summary>
    Devil,
    Zombie,
    Skeleton,
    Beast,
    /// <summary>Armadillo creature subtype — Spinewoods Armadillo (Bloomburrow).
    /// CR 205.3m.</summary>
    Armadillo,
    /// <summary>Sloth creature subtype — Arboreal Grazer (Ravnica Allegiance).
    /// CR 205.3m.</summary>
    Sloth,
    /// <summary>Bat creature subtype — Deep-Cavern Bat (Lost Caverns of
    /// Ixalan), Vampire Bats, Chittering Host adjacent printings. CR 205.3m.</summary>
    Bat,
    Bird,
    Cat,
    Dog,
    /// <summary>Fox creature subtype — Filigree Familiar (Kaladesh),
    /// Pious Evangel adjacent printings. CR 205.3m.</summary>
    Fox,
    Elemental,
    Bear,
    Insect,
    /// <summary>Badger creature subtype — Hugs, Grisly Guardian
    /// (Bloomburrow Commander). CR 205.3m.</summary>
    Badger,
    /// <summary>Atog creature subtype — Atog (Antiquities), the artifact-eating
    /// "Atog" sacrifice-payoff family. CR 205.3m.</summary>
    Atog,
    Spirit,
    Warrior,
    /// <summary>Warlock creature subtype — Witch Enchanter (Wilds of
    /// Eldraine, front face), Withengar Unbound. CR 205.3m.</summary>
    Warlock,
    Wizard,
    /// <summary>Moonfolk creature subtype — Tamiyo, Inquisitive Student
    /// (front face), Soratami creatures of Kamigawa. CR 205.3m.</summary>
    Moonfolk,
    Cleric,
    Rogue,
    /// <summary>Hyena creature subtype — Cackling Prowler (Tarkir: Dragonstorm),
    /// Pack of Wild Hyenas, Painted Bluffs-adjacent gnoll/hyena cards.
    /// CR 205.3m.</summary>
    Hyena,
    Knight,
    Soldier,
    Shaman,
    Halfling,
    Citizen,
    Orc,
    Archer,
    Army,
    Advisor,
    /// <summary>Noble creature subtype — Muxus, Goblin Grandee, Goblin
    /// Trashmaster. CR 205.3m. Added to support Muxus's "Goblin Noble"
    /// printed line; pairs naturally with the Goblin subtype.</summary>
    Noble,
    /// <summary>Modern Horizons 2 incarnation cycle (Solitude, Endurance,
    /// Fury, Grief, Subtlety). CR 205.3m — creature subtype.</summary>
    Incarnation,
    /// <summary>Lhurgoyf creature subtype — Tarmogoyf, Mortivore. CR 205.3m.</summary>
    Lhurgoyf,
    /// <summary>Kor creature subtype — Stoneforge Mystic, Kor Outfitter. CR 205.3m.</summary>
    Kor,
    /// <summary>Artificer creature subtype — Stoneforge Mystic, Goblin Engineer. CR 205.3m.</summary>
    Artificer,
    /// <summary>Ooze creature subtype — Scavenging Ooze, Acidic Slime. CR 205.3m.</summary>
    Ooze,
    /// <summary>Avatar creature subtype — Death's Shadow, Akroma. CR 205.3m.</summary>
    Avatar,
    /// <summary>Wurm creature subtype — Wurmcoil Engine, Penumbra Wurm. CR 205.3m.</summary>
    Wurm,
    /// <summary>Nightmare creature subtype — Lurrus of the Dream-Den, Nightmare Lash. CR 205.3m.</summary>
    Nightmare,
    /// <summary>Rhino creature subtype — Crashing Footfalls Rhino tokens, Siege Rhino. CR 205.3m.</summary>
    Rhino,
    /// <summary>Dinosaur creature subtype — Amped Raptor, Ripjaw Raptor,
    /// Ghalta, Primal Hunger. Introduced in Ixalan; renamed from "Lizard"
    /// for the original tribal cycle. CR 205.3m.</summary>
    Dinosaur,
    /// <summary>Giant creature subtype — Primeval Titan, Hill Giant. CR 205.3m.</summary>
    Giant,
    /// <summary>Gorgon creature subtype — Gorgon Recluse, Pharika's Mender,
    /// Vraska, Golgari Queen's lineage. CR 205.3m.</summary>
    Gorgon,
    /// <summary>Dauthi creature subtype — Tempest shadow creatures (Dauthi
    /// Voidwalker, Dauthi Slayer, Dauthi Horror). CR 205.3m.</summary>
    Dauthi,
    /// <summary>Monkey creature subtype — Ragavan, Nimble Pilferer. CR 205.3m.</summary>
    Monkey,
    /// <summary>Pirate creature subtype — Ragavan, Nimble Pilferer; Captain Lannery Storm. CR 205.3m.</summary>
    Pirate,
    /// <summary>Siren creature subtype — Spyglass Siren, Siren Stormtamer,
    /// Siren of the Fanged Coast. CR 205.3m.</summary>
    Siren,
    /// <summary>Scout creature subtype — Tireless Tracker, Joraga Treespeaker. CR 205.3m.</summary>
    Scout,
    /// <summary>Illusion creature subtype — Phantasmal Image, Phantasmal Bear,
    /// Lord of the Unreal. CR 205.3m.</summary>
    Illusion,
    /// <summary>Nymph creature subtype — Sythis, Harvest's Hand; Theros Beyond
    /// Death constellation cycle. CR 205.3m.</summary>
    Nymph,
    /// <summary>Minotaur creature subtype — Boros Reckoner. CR 205.3m.</summary>
    Minotaur,
    /// <summary>Manticore creature subtype — Conquering Manticore (Born of the
    /// Gods). CR 205.3m.</summary>
    Manticore,
    /// <summary>Praetor creature subtype — Sheoldred, the Apocalypse; the New
    /// Phyrexia / Phyrexia: All Will Be One praetor cycles. CR 205.3m.</summary>
    Praetor,
    /// <summary>Elk creature subtype — Oko, Thief of Crowns' +1 token target
    /// type and the Elk creature tokens it implies. CR 205.3m.</summary>
    Elk,
    /// <summary>Bard creature subtype — Nadu, Winged Wisdom; Adventures in
    /// the Forgotten Realms Bard cycle. CR 205.3m.</summary>
    Bard,
    /// <summary>Frog creature subtype — Psychic Frog, Sakura-Tribe Scout's
    /// sibling cycle. CR 205.3m.</summary>
    Frog,
    /// <summary>Lizard creature subtype — Rapid Hybridization's 3/3 Frog
    /// Lizard token (Gatecrash). CR 205.3m.</summary>
    Lizard,
    /// <summary>Llama creature subtype — Restless Prairie's animated 3/3
    /// green and white Llama body (Murders at Karlov Manor). CR 205.3m.</summary>
    Llama,
    /// <summary>Mutant creature subtype — Psychic Frog, Mutavault's
    /// changeling base type. CR 205.3m.</summary>
    Mutant,
    /// <summary>Horror creature subtype — Spellskite (New Phyrexia),
    /// Phyrexian Obliterator. CR 205.3m.</summary>
    Horror,
    /// <summary>Kraken creature subtype — Awoken Horror (the transformed back
    /// face of Thing in the Ice). CR 205.3m.</summary>
    Kraken,
    /// <summary>Phoenix creature subtype — Arclight Phoenix, Rekindling
    /// Phoenix, Skarrgan Pit-Skulk-adjacent. CR 205.3m.</summary>
    Phoenix,
    /// <summary>Hydra creature subtype — Lair of the Hydra (the X/X animated
    /// body of the Modern Horizons 2 creature land), Managorger Hydra,
    /// Hydra Broodmaster. CR 205.3m.</summary>
    Hydra,
    /// <summary>Fish creature subtype — Gurmag Angler, Tatsumasa, the Dragon's Fang's
    /// Dragon Fish token. CR 205.3m.</summary>
    Fish,
    /// <summary>Merfolk creature subtype — Lord of Atlantis, Master of the Pearl Trident,
    /// Harbinger of the Seas, Silvergill Adept. CR 205.3m.</summary>
    Merfolk,
    /// <summary>Kavu creature subtype — Territorial Kavu, Shivan Wurm's body type.
    /// CR 205.3m.</summary>
    Kavu,
    /// <summary>Druid creature subtype — Noble Hierarch, Fyndhorn Elder,
    /// Devoted Druid. CR 205.3m.</summary>
    Druid,
    /// <summary>Possum creature subtype — Tender Wildguide (Bloomburrow).
    /// CR 205.3m.</summary>
    Possum,
    /// <summary>Ally creature subtype — Sylvan Advocate, Kalastria Healer,
    /// the Battle for Zendikar Ally tribe. CR 205.3m — flavour subtype with
    /// no inherent rules meaning (Ally-matters cards reference it by name).</summary>
    Ally,
    /// <summary>Ouphe creature subtype — Kitchen Finks (Shadowmoor / Modern
    /// Horizons 2), Witchstalker. CR 205.3m.</summary>
    Ouphe,
    /// <summary>Monk creature subtype — Mantis Rider (Khans of Tarkir),
    /// Monastery Swiftspear. CR 205.3m.</summary>
    Monk,
    /// <summary>Vampire creature subtype — Bloodghast (Zendikar), Vampire Nighthawk,
    /// Olivia Voldaren. CR 205.3m.</summary>
    Vampire,
    /// <summary>Aetherborn creature subtype — Gifted Aetherborn (Aether Revolt),
    /// Gonti, Lord of Luxury, Yahenni, Undying Partisan. CR 205.3m.</summary>
    Aetherborn,
    /// <summary>Plant creature subtype — Wall of Roots (Mirrodin / many
    /// reprints), Sakura-Tribe Elder's adjacent flora cycle, Dryad cousins.
    /// CR 205.3m.</summary>
    Plant,
    /// <summary>Wall creature subtype — Wall of Roots (Mirrodin), Wall of
    /// Omens, Wall of Blossoms. Walls historically carry the Defender
    /// keyword but the subtype itself is mechanically inert; the Defender
    /// keyword is what blocks combat (CR 702.3). CR 205.3m.</summary>
    Wall,
    /// <summary>Snake creature subtype — Sakura-Tribe Scout (Champions of
    /// Kamigawa), Sakura-Tribe Elder, Lotus Cobra. CR 205.3m.</summary>
    Snake,
    /// <summary>Wolf creature subtype — Young Wolf (Innistrad), Strangleroot Geist,
    /// Master of the Wild Hunt. CR 205.3m.</summary>
    Wolf,
    /// <summary>Werewolf creature subtype (Victim of Night, Mayor of Avabruck,
    /// Huntmaster of the Fells). Innistrad's day/night transform lineage. CR 205.3m.</summary>
    Werewolf,
    /// <summary>Mercenary creature subtype — Slickshot Show-Off (Outlaws of
    /// Thunder Junction), Stormchaser's Talent's 1/1 U/R Mercenary token
    /// (Modern Horizons 3), and the Mercadian Masques cycle. CR 205.3m.</summary>
    Mercenary,
    /// <summary>Jock creature subtype — Slickshot Show-Off (Outlaws of Thunder
    /// Junction). One of the OTJ "outlaw" character class subtypes. CR 205.3m.</summary>
    Jock,
    /// <summary>Mouse creature subtype — Emberheart Challenger (Bloomburrow),
    /// and the rest of the Bloomburrow Mouse "Valiant" lineage. CR 205.3m.</summary>
    Mouse,
    /// <summary>Rabbit creature subtype — Pawpatch Recruit (Bloomburrow) and the
    /// rest of the Bloomburrow Rabbit lineage. CR 205.3m.</summary>
    Rabbit,
    /// <summary>Raccoon creature subtype — Valley Mightcaller (Bloomburrow) and the
    /// rest of the Bloomburrow Raccoon lineage. CR 205.3m.</summary>
    Raccoon,
    /// <summary>Squirrel creature subtype — Valley Mightcaller (Bloomburrow), the
    /// Squirrel "go-wide" lineage, Earthcraft + Squirrel Nest. CR 205.3m.</summary>
    Squirrel,
    /// <summary>Faerie creature subtype — Sprite Dragon (Ikoria), Spellstutter Sprite,
    /// Bitterblossom tokens. CR 205.3m.</summary>
    Faerie,
    /// <summary>Eye creature subtype — Abhorrent Oculus (Duskmourn: House of Horror).
    /// CR 205.3m.</summary>
    Eye,
    /// <summary>Turtle creature subtype — Kappa Cannoneer (Commander Legends:
    /// Battle for Baldur's Gate), Cosima, God of the Voyage's adjacent
    /// shellfolk. CR 205.3m.</summary>
    Turtle,
    /// <summary>Beholder creature subtype — Hive of the Eye Tyrant (Adventures
    /// in the Forgotten Realms manland cycle). CR 205.3m.</summary>
    Beholder,
    /// <summary>Shark creature subtype — Restless Reef (Outlaws of Thunder
    /// Junction restless-land cycle), Shark Typhoon tokens. CR 205.3m.</summary>
    Shark,
    /// <summary>Robot creature subtype — Pinnacle Emissary (Edge of Eternities)
    /// and the EOE robot lineage. CR 205.3m.</summary>
    Robot,
    /// <summary>God creature subtype — Heliod, Sun-Crowned (Theros Beyond
    /// Death) and the rest of the Theros / Amonkhet / Kaldheim God cycles.
    /// CR 205.3m.</summary>
    God,
    /// <summary>Ranger creature subtype — Ranger-Captain of Eos (Modern
    /// Horizons), Ranger of Eos (Shards of Alara). CR 205.3m.</summary>
    Ranger,
    /// <summary>Drone creature subtype — Pinnacle Emissary's 1/1 colorless
    /// Drone artifact creature tokens (Edge of Eternities). CR 205.3m.</summary>
    Drone,
    /// <summary>Sphinx creature subtype — Quantum Riddler (Edge of
    /// Eternities) and the broader blue Sphinx tribe (Sphinx of the Steel
    /// Wind, Consecrated Sphinx, Sphinx of Foresight). CR 205.3m.</summary>
    Sphinx,
    /// <summary>Assassin creature subtype — Murderous Redcap (Shadowmoor),
    /// Royal Assassin, Garna, Bloodfist of Keral. CR 205.3m.</summary>
    Assassin,
    /// <summary>Rebel creature subtype — Big Game Hunter (Time Spiral),
    /// Lin Sivvi, Defiant Hero, and the Masques-block Rebel searcher chain.
    /// CR 205.3m.</summary>
    Rebel,
    /// <summary>Homunculus creature subtype — Fblthp, the Lost (War of the
    /// Spark), and the broader homunculus lineage. CR 205.3m.</summary>
    Homunculus,
    /// <summary>Berserker creature subtype — Bloodbraid Elf (Alara Reborn /
    /// Modern Horizons 2), Goblin Berserker, Lovisa Coldeyes. CR 205.3m.</summary>
    Berserker,
    /// <summary>Clown creature subtype — Razorkin Hordecaller (Duskmourn:
    /// House of Horror) and the Razorkin / circus lineage. CR 205.3m.</summary>
    Clown,
    /// <summary>Kithkin creature subtype — Burrenton Forge-Tender (Lorwyn),
    /// Goldmeadow Stalwart, Wizened Cenn. The Lorwyn / Shadowmoor halfling-
    /// adjacent white lineage. CR 205.3m.</summary>
    Kithkin,
    /// <summary>Ape creature subtype — Treetop Village (Urza's Legacy) animated
    /// form, Kird Ape (Arabian Nights / many reprints). CR 205.3m.</summary>
    Ape,
    /// <summary>Boar creature subtype — Flinthoof Boar (Magic 2013 / Modern),
    /// classic green/red beater lineage. CR 205.3m.</summary>
    Boar,
    /// <summary>Serpent creature subtype — Striped Riverwinder (Hour of
    /// Devastation), Lorthos, the Tidemaker, Quest for Ula's Temple
    /// payoffs. CR 205.3m.</summary>
    Serpent,
    /// <summary>Whale creature subtype — Waker of Waves (Magic 2021 / Modern
    /// Horizons 2), Ula's Temple creature type payoff. CR 205.3m.</summary>
    Whale,
    /// <summary>Imp creature subtype — Vault Skirge (New Phyrexia), Ravenous Rats'
    /// adjacent imp lineage (Hypnotic Specter / Mind Twist-adjacent). CR 205.3m.</summary>
    Imp,
    /// <summary>Troll creature subtype — Golgari Grave-Troll (Ravnica: City
    /// of Guilds), Trygon Predator-adjacent Golgari lineage, Phyrexian
    /// Obliterator-pair Phyrexian Troll synergies. CR 205.3m.</summary>
    Troll,
    /// <summary>Thopter artifact-creature subtype — Ornithopter (Antiquities),
    /// Sai, Master Thopterist, Thopter Foundry / Sword of the Meek, Whirler
    /// Rogue tokens. CR 205.3m.</summary>
    Thopter,
    /// <summary>Treefolk creature subtype — Generous Ent (The Lord of the
    /// Rings: Tales of Middle-earth), Treefolk Harbinger, Doran, the
    /// Siege Tower. Historically paired with Forestcycling and
    /// toughness-matters payoffs. CR 205.3m.</summary>
    Treefolk,
    /// <summary>Naga creature subtype — Ramunap Excavator (Hour of Devastation),
    /// Hapatra, Vizier of Poisons, the Amonkhet snake-people lineage. CR 205.3m.</summary>
    Naga,
    /// <summary>Vedalken creature subtype — Master of Etherium (Shards of
    /// Alara), Vedalken Shackles, Trinket Mage's adjacent Mirrodin /
    /// Alara blue-aligned artificer lineage. CR 205.3m.</summary>
    Vedalken,
    /// <summary>Elder creature subtype — Atarka, World Render and the rest
    /// of the Dragons of Tarkir Elder Dragon cycle, Etali, Primal Storm
    /// (Elder Dinosaur), Nicol Bolas's pre-planeswalker printings. CR 205.3m.</summary>
    Elder,
    /// <summary>Salamander creature subtype — Pteramander (Ravnica Allegiance),
    /// the broader Simic / Izzet salamander lineage. CR 205.3m.</summary>
    Salamander,
    /// <summary>Arcane spell subtype — Champions of Kamigawa block (Desperate
    /// Ritual, Goryo's Vengeance, Through the Breach, Glacial Ray, …). The
    /// only subtype that exists for instant / sorcery spells in the engine;
    /// gates <see cref="Majik.Core.Costs.SpliceOntoArcaneCost"/> (CR 702.46 —
    /// splice rider may only attach to spells with the Arcane subtype).
    /// CR 205.3k.</summary>
    Arcane,

    // Land subtypes (examples)
    Forest,
    Island,
    Mountain,
    Plains,
    Swamp,
    Wastes,
    Desert,
    Gate,
    Lair,
    Locus,
    Mine,
    PowerPlant,
    Tower,
    Urzas,
    /// <summary>Sphere land subtype — Mirrex (Phyrexia: All Will Be One).
    /// CR 205.3i. The only land in the Sphere cycle.</summary>
    Sphere,
    /// <summary>Cave land subtype — the Cave cycle from Lost Caverns of Ixalan
    /// (Hidden Cataract, Sunken Citadel, etc.) that Spelunking's "if you put a
    /// Cave onto the battlefield this way, you gain 4 life" rider keys off.
    /// CR 205.3i.</summary>
    Cave,
    /// <summary>Town land subtype — Treno, Dark City (Final Fantasy) and
    /// Gohn, Town of Ruin (Edge of Eternities). The printed land subtype on
    /// the FF "city" dual taplands and the EOE "Town" land cycle. No rules
    /// reference the Town subtype yet; it is purely a printed characteristic.
    /// CR 205.3i.</summary>
    Town,

    // Enchantment subtypes (examples)
    Aura,
    Saga,
    Shrine,
    /// <summary>Curse enchantment subtype — CR 205.3h. Aura subtype shared
    /// by the Innistrad/Shadows-over-Innistrad Curse cycle (Trespasser's
    /// Curse, Curse of Misfortunes, ...). Always paired with the
    /// Enchantment type + Aura subtype.</summary>
    Curse,
    /// <summary>Class enchantment subtype — CR 716. Multi-level enchantment
    /// shape (Stormchaser's Talent, Modern Horizons 3 and the Adventures in
    /// the Forgotten Realms cycle). CR 205.3h.</summary>
    Class,
    /// <summary>Cartouche enchantment subtype — CR 205.3h. Aura subtype
    /// shared by the Amonkhet Cartouche cycle (Cartouche of Solidarity,
    /// Cartouche of Zeal, ...). Always paired with the Enchantment type +
    /// Aura subtype.</summary>
    Cartouche,

    // Artifact subtypes (examples)
    Equipment,
    Vehicle,
    Food,
    Treasure,
    Clue,
    Construct,
    /// <summary>Assembly-Worker creature subtype — Mishra's Factory and the
    /// Antiquities Assembly-Worker cycle. CR 205.3m. Engine spelling uses
    /// the unhyphenated identifier; observable card text still reads
    /// "Assembly-Worker".</summary>
    AssemblyWorker,
    /// <summary>Golem creature/artifact subtype — Sundering Titan, Wurmcoil
    /// Engine, Triskelion. Almost always paired with the Artifact type.
    /// CR 205.3g + CR 205.3m.</summary>
    Golem,
    /// <summary>Juggernaut creature/artifact subtype — Juggernaut (Antiquities
    /// and reprints). Paired with the Artifact type. CR 205.3g + CR 205.3m.</summary>
    Juggernaut,
    /// <summary>Gnome creature/artifact subtype — Bottle Gnomes, Clockwork
    /// Gnomes. Usually paired with the Artifact type. CR 205.3g + CR 205.3m.</summary>
    Gnome,
    Blood,
    Powerstone,
    /// <summary>Map artifact-token subtype — the Lost Caverns of Ixalan
    /// explore-payload token ("{1}, {T}, Sacrifice this token: Target creature
    /// you control explores. Activate only as a sorcery."). Always an artifact
    /// token. CR 111.10 / CR 701.40.</summary>
    Map,
    /// <summary>Myr creature/artifact subtype — Myr Enforcer, Myr Retriever,
    /// the Mirrodin Myr cycle. Always paired with the Artifact type.
    /// CR 205.3g + CR 205.3m.</summary>
    Myr,
    /// <summary>Servo creature/artifact subtype — Kaladesh Servo tokens
    /// (Animation Module, Whirlermaker, Visionary Augmenter). Always paired
    /// with the Artifact type. CR 205.3g + CR 205.3m.</summary>
    Servo,
    /// <summary>Pest creature subtype — Mirrodin Besieged's Signal Pest,
    /// Strixhaven's Pest tokens. CR 205.3m.</summary>
    Pest,
    /// <summary>Scarecrow creature/artifact subtype — Wildfire Wickerfolk,
    /// Reaper King, the Shadowmoor Scarecrow cycle. Usually paired with the
    /// Artifact type. CR 205.3g + CR 205.3m.</summary>
    Scarecrow,

    // Eldrazi creature subtypes (CR 205.3m)
    Eldrazi,
    Spawn,
    Scion,

    /// <summary>Fungus creature subtype — Sporecrown Thallid, Sowing
    /// Mycospawn (an Eldrazi Fungus from MH3), Thelon of Havenwood,
    /// the Saproling-producing Thallid cycle from Fallen Empires /
    /// Time Spiral. CR 205.3m.</summary>
    Fungus,

    /// <summary>Spike creature subtype — Urza's Saga / Exodus cycle of
    /// counter-shifting creatures (Spike Feeder, Spike Weaver, Spike
    /// Tiller). CR 205.3m.</summary>
    Spike,

    /// <summary>Snail creature subtype — Skullcap Snail (Modern Horizons 3),
    /// Snail of Reasonable Value, Quagnoth-adjacent gastropods. CR 205.3m.</summary>
    Snail,

    // Planeswalker subtypes (examples)
    Ajani,
    Ashiok,
    /// <summary>Saheeli planeswalker subtype — Saheeli, Sublime Artificer
    /// (War of the Spark) and the rest of the Saheeli lineage. CR 205.3m.</summary>
    Saheeli,
    Chandra,
    Grist,
    Jace,
    Liliana,
    /// <summary>Sorin planeswalker subtype — Sorin, Imperious Bloodlord;
    /// Sorin, Lord of Innistrad. CR 205.3m.</summary>
    Sorin,
    Nahiri,
    Narset,
    Garruk,
    Nissa,
    Teferi,
    Karn,
    Ugin,
    Bolas,
    Wrenn,
    Oko,
    /// <summary>Tamiyo planeswalker subtype — Tamiyo, Seasoned Scholar
    /// (back face of Tamiyo, Inquisitive Student). CR 205.3m.</summary>
    Tamiyo,

    /// <summary>Kaito planeswalker subtype — Kaito, Bane of Nightmares
    /// (Murders at Karlov Manor / Modern Horizons line). CR 205.3m.</summary>
    Kaito,

    /// <summary>Ral planeswalker subtype — Ral, Leyline Prodigy (back face of
    /// Ral, Monsoon Mage). CR 205.3m.</summary>
    Ral,

    /// <summary>Tezzeret planeswalker subtype — Tezzeret, Agent of Bolas
    /// (Mirrodin Besieged) and the rest of the Tezzeret lineage. CR 205.3m.</summary>
    Tezzeret,

    /// <summary>Vivien planeswalker subtype — Vivien Reid (Core Set 2019)
    /// and the rest of the Vivien lineage. CR 205.3m.</summary>
    Vivien,

    /// <summary>Koth planeswalker subtype — Koth of the Hammer (Scars of
    /// Mirrodin). CR 205.3m.</summary>
    Koth,

    /// <summary>Samurai creature subtype — Kamigawa-block warriors plus the
    /// 2/2 white Samurai token created by The Wandering Emperor's −1.
    /// CR 205.3m.</summary>
    Samurai,

    /// <summary>Ninja creature subtype — the Ninjutsu mechanic's body type
    /// (Kamigawa block onward). Kaito, Bane of Nightmares becomes a 3/4
    /// Ninja creature during its controller's turn, and the emblem from his
    /// +1 ("Ninjas you control get +1/+1") keys off this subtype.
    /// CR 205.3m.</summary>
    Ninja,

    /// <summary>Homarid creature subtype — Hedron Crab, Homarid. CR 205.3m.
    /// Crustacean-flavoured creature type that originated in Fallen Empires
    /// and was reused by Zendikar's Hedron Crab.</summary>
    Homarid,

    /// <summary>Crab creature subtype — Ancient Crab (Amonkhet), Horseshoe
    /// Crab (Tempest), Returned Pastcaller (adjacent Theros crustacean flavour).
    /// CR 205.3m.</summary>
    Crab,

    /// <summary>Centaur creature subtype — Loxodon Smiter (Return to Ravnica),
    /// Territorial Centaur, Centaur Courser. CR 205.3m.</summary>
    Centaur,
    /// <summary>Djinn creature subtype — Mahamoti Djinn (Alpha/Beta/many reprints),
    /// Serendib Djinn, Dungeon Geists. CR 205.3m.</summary>
    Djinn,
    /// <summary>Elephant creature subtype — Elephant token (from Creeping
    /// Renaissance, Trumpet Blast), Trained Armodon. CR 205.3m.</summary>
    Elephant,
    /// <summary>Griffin creature subtype — Griffin Sentinel (Magic 2012),
    /// Numot, the Devastator, Pride of the Clouds. CR 205.3m.</summary>
    Griffin,
    /// <summary>Ogre creature subtype — Marauding Ogre (Core sets), Hellhole
    /// Flailer (Return to Ravnica), Shattergang Brothers. CR 205.3m.</summary>
    Ogre,
    /// <summary>Ox creature subtype — Ox of Agonas (Theros Beyond Death),
    /// Yoked Ox (Theros). CR 205.3m.</summary>
    Ox,
    /// <summary>Rat creature subtype — Pack Rat (Return to Ravnica), Rat Colony
    /// (Dominaria), Swarm of Rats. CR 205.3m.</summary>
    Rat,
    /// <summary>Spider creature subtype — Giant Spider (Core sets), Sentinel
    /// Spider (Magic 2013), Ishkanah, Grafwidow. CR 205.3m.</summary>
    Spider,

    /// <summary>Archon creature subtype — Archon of Cruelty (Modern Horizons 2),
    /// Archon of Justice, Archon of the Triumvirate. CR 205.3m.</summary>
    Archon,

    /// <summary>Utrom creature subtype — Krang, Master Mind (Universes Beyond:
    /// Teenage Mutant Ninja Turtles). The Utroms are an alien brain-shaped
    /// species from the TMNT universe; Krang is the most prominent. CR 205.3m.</summary>
    Utrom,

    /// <summary>Shapeshifter creature subtype — Mutable Explorer, Cryptoplasm,
    /// Mirror Entity. The flavour-canonical home of the Changeling keyword
    /// (CR 702.73) and Mutavault's "every creature type" animate. CR 205.3m.</summary>
    Shapeshifter,

    /// <summary>Blinkmoth creature subtype — Blinkmoth Nexus (Darksteel /
    /// Modern Masters) animates into a "1/1 Blinkmoth artifact creature",
    /// and its third ability pumps "target Blinkmoth creature" (so the
    /// subtype is that ability's target filter). Also Blinkmoth Well,
    /// Blinkmoth token producers in the Mirrodin lineage. CR 205.3m.</summary>
    Blinkmoth,

    /// <summary>Sliver creature subtype — Striking Sliver (M14 / many
    /// reprints), Galerider Sliver, Sliver Hivelord, the Tempest-onward
    /// Sliver tribal lineage whose lords each grant a keyword/anthem to
    /// "Sliver creatures you control". The Slivercycling keyword
    /// (see <see cref="Majik.Core.Keywords.TypedCyclingFactory"/>) also
    /// keys off this subtype. CR 205.3m.</summary>
    Sliver,

    /// <summary>Weird creature subtype — Spellgorger Weird (Guilds of
    /// Ravnica), Nivix Cyclops, Wee Dragonauts. Izzet-flavoured
    /// spellslinger creatures whose payoffs key off casting noncreature
    /// (instant/sorcery) spells. CR 205.3m.</summary>
    Weird,

    /// <summary>Peasant creature subtype — Samwise Gamgee (The Lord of the
    /// Rings: Tales of Middle-earth, "Halfling Peasant"), and the broader
    /// LTR Peasant lineage. CR 205.3m — flavour subtype with no inherent
    /// rules meaning.</summary>
    Peasant,

    /// <summary>Jackal creature subtype — Flameblade Adept (Amonkhet, the
    /// "Jackal Warrior" cycling payoff), Anointer Priest-adjacent Amonkhet
    /// jackal lineage. CR 205.3m — flavour subtype with no inherent rules
    /// meaning.</summary>
    Jackal,

    /// <summary>Satyr creature subtype — Satyr Wayfinder (Journey into Nyx)
    /// and the broader Theros-block green/red Satyr lineage. CR 205.3m —
    /// flavour subtype with no inherent rules meaning.</summary>
    Satyr,

    /// <summary>Otter creature subtype — Valley Floodcaller (Bloomburrow),
    /// Mabel, Heir to Cragflame-adjacent Bloomburrow Otter lineage. CR
    /// 205.3m — flavour subtype, but referenced by Bloomburrow
    /// "Birds, Frogs, Otters, and Rats" tribal payoffs.</summary>
    Otter,

    /// <summary>Detective creature subtype — Novice Inspector (Murders at
    /// Karlov Manor) and the broader MKM Detective lineage. CR 205.3m —
    /// flavour subtype with no inherent rules meaning (the MKM "Collect
    /// evidence" payoffs reference it, but the subtype itself is inert).</summary>
    Detective,

    /// <summary>Glimmer creature subtype — the Foundations "Enduring" cycle of
    /// Enchantment Creatures (Enduring Curiosity "Cat Glimmer", Enduring
    /// Vitality, Enduring Innocence, Enduring Tenacity, Enduring Courage).
    /// CR 205.3m — flavour subtype with no inherent rules meaning.</summary>
    Glimmer,

    /// <summary>Pilot creature subtype — Ovalchase Daredevil ("Human Pilot",
    /// Kaladesh) and the broader Kaladesh/Aether Revolt Pilot lineage that
    /// crews Vehicles. CR 205.3m — flavour subtype with no inherent rules
    /// meaning (the Crew keyword references creatures generally, not the
    /// Pilot subtype itself).</summary>
    Pilot,

    /// <summary>Cyclops creature subtype — Borborygmos Enraged (Gatecrash)
    /// and the broader one-eyed-giant Cyclops lineage. CR 205.3m — flavour
    /// subtype with no inherent rules meaning.</summary>
    Cyclops,

    /// <summary>Pegasus creature subtype — Vryn Wingmare (Magic Origins),
    /// Pegasus Charger, Cloudfin Raptor-adjacent winged-horse lineage.
    /// CR 205.3m — flavour subtype with no inherent rules meaning.</summary>
    Pegasus,

    /// <summary>Jellyfish creature subtype — Man-o'-War (Visions / many
    /// reprints), Lu Su, Wu Advisor-adjacent blue tempo lineage. CR 205.3m —
    /// flavour subtype with no inherent rules meaning.</summary>
    Jellyfish,

    /// <summary>Villain creature subtype — Mob Lookout (Marvel's Spider-Man)
    /// and the broader Villain lineage. CR 205.3m — flavour subtype with no
    /// inherent rules meaning of its own (referenced by other cards' "another
    /// Villain you control" triggers).</summary>
    Villain,

    /// <summary>Sheep creature subtype — Enduring Innocence "Sheep Glimmer"
    /// (Duskmourn) and the broader Sheep lineage. CR 205.3m — flavour subtype
    /// with no inherent rules meaning.</summary>
    Sheep,

    /// <summary>Hero creature subtype — Superior Spider-Man (Marvel's
    /// Spider-Man) is a "Spider Human Hero"; the broader Hero lineage. CR
    /// 205.3m — flavour subtype with no inherent rules meaning of its own.</summary>
    Hero,

    /// <summary>Starfish creature subtype — Sinister Starfish (Outlaws of Thunder
    /// Junction). CR 205.3m — flavour subtype with no inherent rules meaning of
    /// its own.</summary>
    Starfish,

    /// <summary>Survivor creature subtype — Aetherdrift's "Survival" cards
    /// (Cynical Loner and the broader Survivor lineage). CR 205.3m — flavour
    /// subtype with no inherent rules meaning of its own (the "Survival"
    /// second-main-phase abilities key off the creature being tapped, not the
    /// Survivor subtype).</summary>
    Survivor,

    /// <summary>Kirin creature subtype — Sunpearl Kirin (Bloomburrow) and the
    /// broader white/multicolour Kirin lineage (Kamigawa Spirit-dragons). CR
    /// 205.3m — flavour subtype with no inherent rules meaning of its own.</summary>
    Kirin,

    /// <summary>Toy creature subtype — Twitching Doll (Duskmourn: "Spider Toy")
    /// and the broader Duskmourn Toy lineage. CR 205.3m — flavour subtype with
    /// no inherent rules meaning of its own.</summary>
    Toy,

    /// <summary>Weasel creature subtype — Brightblade Stoat (Bloomburrow) and
    /// the broader Bloomburrow Weasel lineage. CR 205.3m — flavour subtype with
    /// no inherent rules meaning of its own.</summary>
    Weasel,

    /// <summary>Wolverine creature subtype — Hivespine Wolverine (Bloomburrow)
    /// and the broader Bloomburrow Wolverine lineage. CR 205.3m — flavour
    /// subtype with no inherent rules meaning of its own.</summary>
    Wolverine,

    /// <summary>Horse creature subtype — Diamond Mare (Core Set 2019) and the
    /// broader Horse lineage (Crimson Mare, Pegasus-adjacent Horses). CR 205.3m
    /// — flavour subtype with no inherent rules meaning of its own.</summary>
    Horse,

    /// <summary>Specter creature subtype — Hypnotic Specter, Hollow Marauder
    /// (Edge of Eternities) and the broader evasive hand-attack Specter lineage.
    /// CR 205.3m — flavour subtype with no inherent rules meaning of its own.</summary>
    Specter,

    /// <summary>Wraith creature subtype — Street Wraith. CR 205.3m.</summary>
    Wraith,

    /// <summary>Carrier creature subtype — Plague Engineer. CR 205.3m.</summary>
    Carrier,

    // #4128 — every printed subtype word in the embedded card pool that had no value.
    // Appended (never reordered); CR 205.3 lists. Creature types (205.3m), artifact (205.3g),
    // enchantment (205.3h), instant/sorcery (205.3k), planeswalker (205.3j), battle (205.3r).
    Adventure,
    Alien,
    Angrath,
    Antelope,
    Arlinn,
    Aurochs,
    Azra,
    Bahamut,
    Barbarian,
    Basilisk,
    Basri,
    Beaver,
    Bison,
    Book,
    Bringer,
    Brushwagg,
    Calix,
    Camel,
    Capybara,
    Case,
    Chimera,
    Cockatrice,
    Coward,
    Coyote,
    Crocodile,
    Dakkon,
    Davriel,
    Dellian,
    Demigod,
    Dihada,
    Doctor,
    Domri,
    Dovin,
    Dreadnought,
    Drix,
    Efreet,
    Egg,
    Ellywick,
    Elspeth,
    Eternal,
    Fortification,
    Fractal,
    Gamma,
    Gargoyle,
    Gideon,
    Giraffe,
    Gnoll,
    Goat,
    Hag,
    Hamster,
    Harpy,
    Hellion,
    Hippo,
    Hippogriff,
    Huatli,
    Infinity,
    Inhuman,
    Inkling,
    Jaya,
    Kangaroo,
    Kasmina,
    Kaya,
    Kiora,
    Kobold,
    Kree,
    Lamia,
    Lammasu,
    Leech,
    Lemur,
    Lesson,
    Leviathan,
    Lobster,
    Lolth,
    Lukka,
    Masticore,
    Metathran,
    Minion,
    Mole,
    Mongoose,
    Moogle,
    Mordenkainen,
    Mount,
    Mystic,
    Nautilus,
    Nephilim,
    Niko,
    Nixilis,
    Noggle,
    Nomad,
    Octopus,
    Omen,
    Orgg,
    Oyster,
    Pangolin,
    Performer,
    Plan,
    Planet,
    Platypus,
    Porcupine,
    Processor,
    Qu,
    Quintorius,
    Reflection,
    Rigger,
    Room,
    Rowan,
    Rune,
    Sable,
    Samut,
    Sand,
    Sarkhan,
    Scientist,
    Scorpion,
    Seal,
    Serra,
    Shade,
    Siege,
    Skrull,
    Skunk,
    Slith,
    Slug,
    Soltari,
    Sorcerer,
    Spacecraft,
    Spellshaper,
    Spy,
    Squid,
    Stone,
    Surrakar,
    Symbiote,
    Teyo,
    Thrull,
    Tibalt,
    Tiefling,
    Trap,
    Trilobite,
    Tyvar,
    Unicorn,
    Urza,
    Varmint,
    Venser,
    Vraska,
    Will,
    Wombat,
    Worm,
    Xenagos,
    Yanggu,
    Yanling,
    Yeti,
    Zariel,
    Zubera,

    // Star Trek (#4633).
    Aenar,
    Android,
    Bajoran,
    Betazoid,
    Bolian,
    Borg,
    Brikar,
    Cardassian,
    Communicator,
    Denobulan,
    ElAurian,
    Excalbian,
    Ferengi,
    Gorn,
    Hirogen,
    Illyrian,
    JemHadar,
    Kelpien,
    Klingon,
    Kwejian,
    Medusan,
    Melkotian,
    Nakuhl,
    Officer,
    Orion,
    Q,
    Romulan,
    Talaxian,
    Talosian,
    Tamarian,
    Tellarite,
    Tholian,
    Tribble,
    Trill,
    VauNAkat,
    Vorta,
    Vulcan,
    Xindi,

    // Legacy and Vintage pool (#4700).
    Aminatou,
    Andorian,
    Astartes,
    Background,
    Beeble,
    Bobblehead,
    Caitian,
    Child,
    Comet,
    Ctan,
    Custodes,
    Cyberman,
    Dack,
    Dalek,
    Daretti,
    Echidna,
    Edosian,
    Elminster,
    Employee,
    Estrid,
    Ferret,
    Flagbearer,
    Freyalise,
    Gamer,
    Gith,
    Guest,
    Guff,
    Hedgehog,
    Inquisitor,
    Jared,
    Jeska,
    Lanthanite,
    Licid,
    Minsc,
    Monger,
    Necron,
    Nightstalker,
    Ocampa,
    Phelddagrif,
    Primarch,
    Saproling,
    Shiar,
    Sivitri,
    Sponge,
    Synth,
    Szat,
    Tasha,
    Thalakos,
    TimeLord,
    Tosk,
    Tyranid,
    Volver,
    Vronos,
    Walrus,
    Windgrace,

    // The cards only Commander has (#4882). Attraction is an artifact subtype (CR 717.1).
    Arzakon,
    Attraction,
    Dyfed,
    Feroz,
    Greensleeves,
    Sifa,
    Thomil,
    Worzel,

    /// <summary>Shard enchantment subtype — the predefined Shard token
    /// (CR 111.10e, 205.3h).</summary>
    Shard,

    /// <summary>Gold artifact subtype — the predefined Gold token
    /// (CR 111.10c, 205.3g).</summary>
    Gold,
    /// <summary>Junk artifact subtype — the predefined Junk token
    /// (CR 111.10t, 205.3g).</summary>
    Junk,
    /// <summary>Lander artifact subtype — the predefined Lander token
    /// (CR 111.10u, 205.3g).</summary>
    Lander,
    /// <summary>Incubator artifact subtype — the predefined Incubator token
    /// (CR 111.10i, 205.3g).</summary>
    Incubator,
    /// <summary>Role enchantment subtype — the predefined Role tokens, each
    /// an Aura (CR 111.10j to 111.10r, 205.3h, 303.7).</summary>
    Role,
}
