namespace Majik.Core.CardData;

/// <summary>
/// #4156 — cards with printed text the engine does not run, outside the
/// spell lists (<see cref="SpellTemplates.PartialTemplateBinds"/>,
/// <see cref="UnsupportedSpells"/>). Read only through
/// <see cref="CardImplementation"/>. Every list is shrink-only and guarded
/// against the built-in decks: an entry leaves when its item is fixed.
/// </summary>
public static class UnimplementedCards
{
    /// <summary>A printed line the engine does not run, and the item that fixes it.</summary>
    public sealed record Gap(int Issue, string Text);

    /// <summary>#4895 — an Aura spell targets what its enchant ability allows and
    /// enters attached (#4191; CR 303.4a, 608.3), but each Aura's own text is
    /// proved one by one: an Aura not among the <see cref="ProvedAuras"/> is refused.</summary>
    public const int AurasNotProved = 4895;

    /// <summary>
    /// The Auras that are playable: every printed line of each is proved in a
    /// real game. Not a list kept by hand: the Auras whose done record leaves
    /// no line open (<see cref="CardRecords"/>, #4886).
    /// </summary>
    public static IReadOnlySet<string> ProvedAuras => ProvedAurasOfThePool.Value;

    private static readonly Lazy<IReadOnlySet<string>> ProvedAurasOfThePool = new(() =>
        CardRecords.All.Keys
            .Where(name => EmbeddedCardRepository.Shared.GetByName(name) is { } row
                && row.TypeLine.Contains("Aura", StringComparison.Ordinal) && CardRecords.UnprovedOf(name) is null)
            .ToHashSet(StringComparer.Ordinal),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Cards that are not playable: a printed line has no engine object, or
    /// runs wrong, in a real game (deck coverage table). One item per class.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Gap> Lines = new Dictionary<string, Gap>(StringComparer.Ordinal)
    {
        // #4912 — built with targets or effects the card does not print (CR 115.1), found by #4908's pool guard.
        ["Animation Module"] = new(4912, "{3}, {T}: Choose a counter on target permanent or player. Give that permanent or player another counter of that kind."),
        ["Bloodtithe Harvester"] = new(4912, "{T}, Sacrifice this creature: Target creature gets -X/-X until end of turn, where X is twice the number of Blood tokens you control. Activate only as a sorcery."),
        ["Deceiver Exarch"] = new(4912, "When this creature enters, choose one —"),
        ["Power Conduit"] = new(4912, "{T}, Remove a counter from a permanent you control: Choose one —"),
        ["Quirion Beastcaller"] = new(4912, "When this creature dies, distribute X +1/+1 counters among any number of target creatures you control, where X is the number of +1/+1 counters on this creature."),
        ["Fact or Fiction"] = new(4912, "Reveal the top five cards of your library. An opponent separates those cards into two piles. Put one pile into your hand and the other into your graveyard."),
        ["Glint Hawk"] = new(4912, "When this creature enters, sacrifice it unless you return an artifact you control to its owner's hand."),
        ["Kor Skyfisher"] = new(4912, "When this creature enters, return a permanent you control to its owner's hand."),
        // #4913 — built with an ability the card does not print (CR 115.1, 700.2), found by #4908's pool guard.
        // Cards of the built-in decks: refused all the same (owner decisions #4884, #4885, 2026-12-07).
        ["Subtlety"] = new(4913, "When this creature enters, choose up to one target creature spell or planeswalker spell. Its owner puts it on their choice of the top or bottom of their library."),
        ["Shadowspear"] = new(4913, "{1}: Permanents your opponents control lose hexproof and indestructible until end of turn."),
        ["Umezawa's Jitte"] = new(4913, "• Equipped creature gets +2/+2 until end of turn."),
        // #4695 — errata (#4633 refresh): no longer a mana ability (CR 605.1a); the factory still builds one.
        ["Chromatic Sphere"] = new(4695, "{1}, {T}, Sacrifice this artifact: Add one mana of any color. Draw a card. (Activate only as an instant.)"),
        // #4696 — errata (#4633 refresh): "is a Werewolf" replaces its creature types (CR 205.1a); the factory only removes Human.
        ["Werewolf Pack Leader"] = new(4696, "{3}{G}: Until end of turn, this creature has base power and toughness 5/3, gains trample, and is a Werewolf."),
        // #4731 — a text-built creature's "destroy target land" enters trigger does nothing, or is not built.
        ["Krenko's Buzzcrusher"] = new(4731, "When this creature enters, for each player, destroy up to one nonbasic land that player controls. For each land destroyed this way, its controller may search their library for a basic land card, put it onto the battlefield tapped, then shuffle."),
        ["Sandworm"] = new(4731, "When this creature enters, destroy target land. Its controller may search their library for a basic land card, put it onto the battlefield tapped, then shuffle."),
        ["White Orchid Phantom"] = new(4731, "When this creature enters, destroy up to one target nonbasic land. Its controller may search their library for a basic land card, put it onto the battlefield tapped, then shuffle."),
        // #4878 — text that depends on having escaped (CR 702.138c-d), beyond a fixed number of +1/+1 counters.
        ["Tizerus Charger"] = new(4878, "This creature escapes with your choice of a +1/+1 counter or a flying counter on it."),
        ["Pharika's Spawn"] = new(4878, "When it enters this way, each opponent sacrifices a non-Gorgon creature of their choice."),
        // #4873 — an escape cost other than "exile N other cards" (CR 702.138a) is never offered. Refused, not
        // listed in CastWays (as for #4804, owner decision, 2026-12-07).
        ["Nethergoyf"] = new(4873, "Escape—{2}{B}, Exile any number of other cards from your graveyard with four or more card types among them."),
        ["Lunar Hatchling"] = new(4873, "Escape—{4}{G}{U}, Exile a land you control, Exile five other cards from your graveyard."),
        // #4353 — the attack trigger's second mode is not built.
        ["Territorial Kavu"] = new(4353, "Exile up to one target card from a graveyard."),
        // #4354 — "has all activated abilities of" a changing card (CR 613.1f): the grant is not built.
        ["Conspicuous Snoop"] = new(4354, "As long as the top card of your library is a Goblin card, this creature has all activated abilities of that card."),
        // #4021 — a printed "Sacrifice a <kind>" activated ability is not built.
        ["World Breaker"] = new(4021, "{2}{C}, Sacrifice a land: Return this card from your graveyard to your hand."),
        // #4401 — no factory; its web-slinging keyword alone kept it out of the vanilla-shell refusal.
        ["Arachne, Psionic Weaver"] = new(4401, "As Arachne enters, look at an opponent's hand, then choose a card type other than creature."),
        // #4411 — "as it enters" exile and its counters run in an enters trigger (CR 614.1c, 614.12).
        ["Mimeoplasm, Revered One"] = new(4411, "As Mimeoplasm enters, exile up to X creature cards from your graveyard. It enters with three +1/+1 counters on it for each creature card exiled this way."),
        // #4424 — its enters counters come from a trigger and count every delved card; the leave-graveyard trigger is missing.
        ["Murktide Regent"] = new(4424, "This creature enters with a +1/+1 counter on it for each instant and sorcery card exiled with it."),
        // #4412 — the factory implements older wording (pay 3 life, sorcery timing, enters tapped).
        ["Wishclaw Talisman"] = new(4412, "{1}, {T}, Remove a wish counter from this artifact: Search your library for a card, put it into your hand, then shuffle. An opponent gains control of this artifact. Activate only during your turn."),
        // #3953 — "whenever you attack" is never published in a real game: the line that
        // puts tokens attacking does not run.
        ["Adeline, Resplendent Cathar"] = new(3953, "Whenever you attack, for each opponent, create a 1/1 white Human creature token that's tapped and attacking that player or a planeswalker they control."),
        ["Anim Pakal, Thousandth Moon"] = new(3953, "Whenever you attack with one or more non-Gnome creatures, put a +1/+1 counter on Anim Pakal, then create X 1/1 colorless Gnome artifact creature tokens that are tapped and attacking, where X is the number of +1/+1 counters on Anim Pakal."),
        ["Warren Warleader"] = new(3953, "Whenever you attack, choose one —"),
        // #3968 — the pay-to-return trigger is not built.
        ["Phoenix Chick"] = new(3968, "Whenever you attack with three or more creatures, you may pay {R}{R}. If you do, return this card from your graveyard to the battlefield tapped and attacking with a +1/+1 counter on it."),
        // #4446 — a line that puts a creature onto the battlefield attacking (CR 508.4), or
        // the other line of a Mobilize card, is not built (#4431 guard).
        ["Alesha, Who Smiles at Death"] = new(4446, "Whenever Alesha attacks, you may pay {W/B}{W/B}. If you do, return target creature card with power 2 or less from your graveyard to the battlefield tapped and attacking."),
        ["Altaïr Ibn-La'Ahad"] = new(4446, "Whenever Altaïr attacks, exile up to one target Assassin creature card from your graveyard with a memory counter on it. Then for each creature card you own in exile with a memory counter on it, create a tapped and attacking token that's a copy of it. Exile those tokens at end of combat."),
        ["Andúril, Flame of the West"] = new(4446, "Whenever equipped creature attacks, create two tapped 1/1 white Spirit creature tokens with flying. If that creature is legendary, instead create two of those tokens that are tapped and attacking."),
        ["Avenger of the Fallen"] = new(4446, "Mobilize X, where X is the number of creature cards in your graveyard."),
        ["Basri Ket"] = new(4446, "−2: Whenever one or more nontoken creatures attack this turn, create that many 1/1 white Soldier creature tokens that are tapped and attacking."),
        ["Bone-Cairn Butcher"] = new(4446, "Attacking tokens you control have deathtouch."),
        ["Calamity, Galloping Inferno"] = new(4446, "Whenever Calamity attacks while saddled, choose a nonlegendary creature that saddled it this turn and create a tapped and attacking token that's a copy of it. Sacrifice that token at the beginning of the next end step. Repeat this process once."),
        ["Captain's Claws"] = new(4446, "Whenever equipped creature attacks, create a 1/1 white Kor Ally creature token that's tapped and attacking."),
        ["Fire Navy Trebuchet"] = new(4446, "Whenever you attack, create a 2/1 colorless Construct artifact creature token with flying named Ballistic Boulder that's tapped and attacking. Sacrifice that token at the beginning of the next end step."),
        ["Flamerush Rider"] = new(4446, "Whenever this creature attacks, create a token that's a copy of another target attacking creature and that's tapped and attacking. Exile the token at end of combat."),
        ["Ghalta and Mavren"] = new(4446, "Create a tapped and attacking X/X green Dinosaur creature token with trample, where X is the greatest power among other attacking creatures."),
        ["Hanweir, the Writhing Township"] = new(4446, "Whenever Hanweir attacks, create two 3/2 colorless Eldrazi Horror creature tokens that are tapped and attacking."),
        ["Ilharg, the Raze-Boar"] = new(4446, "Whenever Ilharg attacks, you may put a creature card from your hand onto the battlefield tapped and attacking. Return that creature to your hand at the beginning of the next end step."),
        ["Kaalia of the Vast"] = new(4446, "Whenever Kaalia attacks an opponent, you may put an Angel, Demon, or Dragon creature card from your hand onto the battlefield tapped and attacking that opponent."),
        ["Kinscaer Sentry"] = new(4446, "Whenever this creature attacks, you may put a creature card with mana value X or less from your hand onto the battlefield tapped and attacking, where X is the number of attacking creatures you control."),
        ["Launch the Fleet"] = new(4446, "Until end of turn, any number of target creatures each gain \"Whenever this creature attacks, create a 1/1 white Soldier creature token that's tapped and attacking.\""),
        ["Maestros Diabolist"] = new(4446, "Whenever this creature attacks, if you don't control a Devil token, create a tapped and attacking 1/1 red Devil creature token with \"When this token dies, it deals 1 damage to any target.\""),
        ["Mardu Siegebreaker"] = new(4446, "Whenever this creature attacks, for each opponent, create a tapped token that's a copy of the exiled card attacking that opponent. At the beginning of your next end step, sacrifice those tokens."),
        ["Meandering Towershell"] = new(4446, "Whenever this creature attacks, exile it. Return it to the battlefield under your control tapped and attacking at the beginning of the declare attackers step on your next turn."),
        ["Minion of the Mighty"] = new(4446, "Pack tactics — Whenever this creature attacks, if you attacked with creatures with total power 6 or greater this combat, you may put a Dragon creature card from your hand onto the battlefield tapped and attacking."),
        ["Mordor Trebuchet"] = new(4446, "Whenever you attack with one or more Goblins and/or Orcs, create a 2/1 colorless Construct artifact creature token with flying named Ballistic Boulder that's tapped and attacking. Sacrifice that token at end of combat."),
        ["Olivia, Crimson Bride"] = new(4446, "Whenever Olivia attacks, return target creature card from your graveyard to the battlefield tapped and attacking. It gains \"When you don't control a legendary Vampire, exile this creature.\""),
        ["Parhelion II"] = new(4446, "Whenever Parhelion II attacks, create two 4/4 white Angel creature tokens with flying and vigilance that are attacking."),
        ["Preeminent Captain"] = new(4446, "Whenever this creature attacks, you may put a Soldier creature card from your hand onto the battlefield tapped and attacking."),
        ["Pugnacious Pugilist"] = new(4446, "Whenever this creature attacks, create a tapped and attacking 1/1 red Devil creature token with \"When this token dies, it deals 1 damage to any target.\""),
        ["Raph & Mikey, Troublemakers"] = new(4446, "Whenever Raph & Mikey attack, reveal cards from the top of your library until you reveal a creature card. Put that card onto the battlefield tapped and attacking and the rest on the bottom of your library in a random order."),
        ["Reigning Victor"] = new(4446, "When this creature enters, target creature gets +1/+0 and gains indestructible until end of turn."),
        ["Sauron, the Necromancer"] = new(4446, "Whenever Sauron attacks, exile target creature card from your graveyard. Create a tapped and attacking token that's a copy of that card, except it's a 3/3 black Wraith with menace. At the beginning of the next end step, exile that token unless Sauron is your Ring-bearer."),
        ["Senu, Keen-Eyed Protector"] = new(4446, "When a legendary creature you control attacks and isn't blocked, if this card is exiled, put it onto the battlefield attacking."),
        ["Shark Shredder, Killer Clone"] = new(4446, "Whenever Shark Shredder deals combat damage to a player, put up to one target creature card from that player's graveyard onto the battlefield under your control. It enters tapped and attacking that player."),
        ["Sigiled Sword of Valeron"] = new(4446, "Whenever equipped creature attacks, create a 2/2 white Knight creature token with vigilance that's attacking."),
        ["Skyknight Vanguard"] = new(4446, "Whenever this creature attacks, create a 1/1 white Soldier creature token that's tapped and attacking."),
        ["Stadium Headliner"] = new(4446, "{1}{R}, Sacrifice this creature: It deals damage equal to the number of creatures you control to target creature."),
        ["Summoner's Grimoire"] = new(4446, "Equipped creature is a Shaman in addition to its other types and has \"Whenever this creature attacks, you may put a creature card from your hand onto the battlefield. If that card is an enchantment card, it enters tapped and attacking.\""),
        ["The Neutrinos"] = new(4446, "Whenever The Neutrinos attack, exile up to one target creature you own, then return it to the battlefield under your control tapped and attacking."),
        ["Thunderkin Awakener"] = new(4446, "Whenever this creature attacks, choose target Elemental creature card in your graveyard with toughness less than this creature's toughness. Return that card to the battlefield tapped and attacking. Sacrifice it at the beginning of the next end step."),
        ["Tilonalli's Summoner"] = new(4446, "Whenever this creature attacks, you may pay {X}{R}. If you do, create X 1/1 red Elemental creature tokens that are tapped and attacking. At the beginning of the next end step, exile those tokens unless you have the city's blessing."),
        ["Venerated Stormsinger"] = new(4446, "Whenever this creature or another creature you control dies, each opponent loses 1 life and you gain 1 life."),
        ["Warcry Phoenix"] = new(4446, "Whenever you attack with three or more creatures, you may pay {2}{R}. If you do, return this card from your graveyard to the battlefield tapped and attacking."),
        ["Zareth San, the Trickster"] = new(4446, "{2}{U}{B}, Return an unblocked attacking Rogue you control to its owner's hand: Put this card from your hand onto the battlefield tapped and attacking."),
        ["Zurgo's Vanguard"] = new(4446, "Zurgo's Vanguard's power is equal to the number of creatures you control."),
        ["Zurgo, Thunder's Decree"] = new(4446, "During your end step, Warrior tokens you control have \"This token can't be sacrificed.\""),
        // #4858 — a ninjutsu card (CR 702.49) with another printed line that has no engine object, or runs
        // wrong; the bound keyword alone keeps it out of the vanilla-shell refusal (as #4401 did).
        ["Azra Smokeshaper"] = new(4858, "When this creature enters, target creature you control gains indestructible until end of turn."),
        ["Biting-Palm Ninja"] = new(4858, "This creature enters with a menace counter on it."),
        ["Coiling Stalker"] = new(4858, "Whenever this creature deals combat damage to a player, put a +1/+1 counter on target creature you control that doesn't have a +1/+1 counter on it."),
        ["Covert Technician"] = new(4858, "Whenever this creature deals combat damage to a player, you may put an artifact card with mana value less than or equal to that damage from your hand onto the battlefield."),
        ["Dokuchi Silencer"] = new(4858, "Whenever this creature deals combat damage to a player, you may discard a creature card. When you do, destroy target creature or planeswalker that player controls."),
        ["Higure, the Still Wind"] = new(4858, "Whenever Higure deals combat damage to a player, you may search your library for a Ninja card, reveal it, put it into your hand, then shuffle."),
        ["Ingenious Infiltrator"] = new(4858, "Whenever a Ninja you control deals combat damage to a player, draw a card."),
        ["Ink-Eyes, Servant of Oni"] = new(4858, "Whenever Ink-Eyes deals combat damage to a player, you may put target creature card from that player's graveyard onto the battlefield under your control."),
        ["Kappa Tech-Wrecker"] = new(4858, "This creature enters with a deathtouch counter on it."),
        ["Mist-Syndicate Naga"] = new(4858, "Whenever this creature deals combat damage to a player, create a token that's a copy of this creature."),
        ["Mistblade Shinobi"] = new(4858, "Whenever this creature deals combat damage to a player, you may return target creature that player controls to its owner's hand."),
        ["Moon-Circuit Hacker"] = new(4858, "If you do, discard a card unless this creature entered this turn."),
        ["Moonblade Shinobi"] = new(4858, "Whenever this creature deals combat damage to a player, create a 1/1 blue Illusion creature token with flying."),
        ["Moonsnare Specialist"] = new(4858, "When this creature enters, return up to one target creature to its owner's hand."),
        ["Nashi, Moon Sage's Scion"] = new(4858, "Whenever Nashi deals combat damage to a player, exile the top card of each player's library. Until end of turn, you may play one of those cards. If you cast a spell this way, pay life equal to its mana value rather than paying its mana cost."),
        ["Nezumi Prowler"] = new(4858, "When this creature enters, target creature you control gains deathtouch and lifelink until end of turn."),
        ["Okiba-Gang Shinobi"] = new(4858, "Whenever this creature deals combat damage to a player, that player discards two cards."),
        ["Prosperous Thief"] = new(4858, "Whenever one or more Ninja or Rogue creatures you control deal combat damage to a player, create a Treasure token."),
        ["Silver-Fur Master"] = new(4858, "Ninjutsu abilities you activate cost {1} less to activate."),
        ["Skullsnatcher"] = new(4858, "Whenever this creature deals combat damage to a player, exile up to two target cards from that player's graveyard."),
        ["Spring-Leaf Avenger"] = new(4858, "Whenever this creature deals combat damage to a player, return target permanent card from your graveyard to your hand."),
        ["Thousand-Faced Shadow"] = new(4858, "When this creature enters from your hand, if it's attacking, create a token that's a copy of another target attacking creature. The token enters tapped and attacking."),
        ["Throat Slitter"] = new(4858, "Whenever this creature deals combat damage to a player, destroy target nonblack creature that player controls."),
        ["Walker of Secret Ways"] = new(4858, "Whenever this creature deals combat damage to a player, look at that player's hand."),
        // #4495 — a card the player may play from an opponent's exile is never offered (ninjutsu itself runs).
        ["Fallen Shinobi"] = new(4495, "Until end of turn, you may play those cards without paying their mana costs."),
        // #3593 — storm reads no turn state in a real game.
        ["Brain Freeze"] = new(3593, "Storm"),
        ["Tendrils of Agony"] = new(3593, "Storm"),
        // #4796 — pool widening: text wired only in a Create overload no game calls (class of #4729).
        ["Conversion"] = new(4796, "All Mountains are Plains."),
        ["Golgari Grave-Troll"] = new(4796, "This creature enters with a +1/+1 counter on it for each creature card in your graveyard."),
        ["Hammer of Nazahn"] = new(4796, "Equipped creature gets +2/+0 and has indestructible."),
        ["Lurrus of the Dream-Den"] = new(4796, "Once during each of your turns, you may cast a permanent spell with mana value 2 or less from your graveyard."),
        ["Mana Vault"] = new(4796, "This artifact doesn't untap during your untap step."),
        ["Mox Diamond"] = new(4796, "If this artifact would enter, you may discard a land card instead."),
        ["Nadu, Winged Wisdom"] = new(4796, "This ability triggers only twice each turn."),
        ["Null Rod"] = new(4796, "Activated abilities of artifacts can't be activated."),
        ["Skullclamp"] = new(4796, "Equipped creature gets +1/-1."),
        ["Smoke"] = new(4796, "Players can't untap more than one creature during their untap steps."),
        ["Spiteful Prankster"] = new(4796, "During your turn, this creature has first strike."),
        ["Stasis"] = new(4796, "Players skip their untap steps."),
        ["Static Orb"] = new(4796, "players can't untap more than two permanents during their untap steps."),
        ["Sulfuric Vortex"] = new(4796, "If a player would gain life, that player gains no life instead."),
        ["Underworld Breach"] = new(4796, "Each nonland card in your graveyard has escape."),
        ["Winter Orb"] = new(4796, "players can't untap more than one land during their untap steps."),
        // #4797 — pool widening: a choice the player should get is made for them, or not offered.
        ["Amped Raptor"] = new(4797, "You may cast that card by paying an amount of {E} equal to its mana value rather than paying its mana cost."),
        ["Brago, King Eternal"] = new(4797, "exile any number of target nonland permanents you control"),
        ["Engineered Plague"] = new(4797, "As this enchantment enters, choose a creature type."),
        ["Goblin Lackey"] = new(4797, "you may put a Goblin permanent card from your hand onto the battlefield."),
        ["Goblin Recruiter"] = new(4797, "search your library for any number of Goblin cards"),
        ["Goblin Welder"] = new(4797, "Choose target artifact a player controls and target artifact card in that player's graveyard."),
        ["Grief"] = new(4797, "You choose a nonland card from it."),
        ["Misdirection"] = new(4797, "Change the target of target spell with a single target."),
        ["Mother of Runes"] = new(4797, "gains protection from the color of your choice"),
        ["Mizzix's Mastery"] = new(4797, "For each card exiled this way, copy it, and you may cast the copy without paying its mana cost."),
        ["Mystic Sanctuary"] = new(4797, "you may put target instant or sorcery card from your graveyard on top of your library."),
        ["Oko, Thief of Crowns"] = new(4797, "Target artifact or creature loses all abilities and becomes a green Elk creature with base power and toughness 3/3."),
        ["Pyrokinesis"] = new(4797, "deals 4 damage divided as you choose among any number of target creatures."),
        ["Uro, Titan of Nature's Wrath"] = new(4797, "then you may put a land card from your hand onto the battlefield."),
        ["Yorion, Sky Nomad"] = new(4797, "exile any number of other nonland permanents you own and control."),
        // #4798 — pool widening: a printed line is left out or changed.
        ["Aboleth Spawn"] = new(4798, "you may copy that ability."),
        ["Berserk"] = new(4798, "destroy that creature if it attacked this turn."),
        ["Muxus, Goblin Grandee"] = new(4798, "Whenever Muxus attacks, it gets +1/+1 until end of turn for each other Goblin you control."),
        ["Pernicious Deed"] = new(4798, "Destroy each artifact, creature, and enchantment with mana value X or less."),
        ["Phlage, Titan of Fire's Fury"] = new(4798, "When Phlage enters, sacrifice it unless it escaped."),
        ["Sensei's Divining Top"] = new(4798, "{1}: Look at the top three cards of your library, then put them back in any order."),
        ["Snap"] = new(4798, "Untap up to two lands."),
        ["Tibalt's Trickery"] = new(4798, "Choose 1, 2, or 3 at random."),
        ["Yawgmoth's Bargain"] = new(4798, "Skip your draw step."),
        ["Hogaak, Arisen Necropolis"] = new(4798, "You can't spend mana to cast this spell."),
        ["Mana Crypt"] = new(4798, "deals 3 damage to you."),
        ["Necropotence"] = new(4798, "Whenever you discard a card, exile that card from your graveyard."),
        ["Sai of the Shinobi"] = new(4798, "Whenever a creature you control enters, you may attach this Equipment to it."),
        ["The One Ring"] = new(4798, "you gain protection from everything until your next turn."),
        ["Urza's Bauble"] = new(4798, "Look at a card at random in target player's hand."),
        // #4863 — a template-bound spell is built without its printed cycling (CR 702.29a): nothing offers it.
        ["Wander in Death"] = new(4863, "Cycling {2}"),
        // #4905 — found by #4804's review: the static bonus is bound to nothing.
        ["Force of Virtue"] = new(4905, "Creatures you control get +1/+1."),
        // #4824 — a mana ability that works from the hand is never offered to a player.
        ["Simian Spirit Guide"] = new(4824, "Exile this card from your hand: Add {R}."),
    };

    /// <summary>The <see cref="Lines"/> entry for <paramref name="name"/>; a
    /// transforming card's "Front // Back" pool row is refused by its front
    /// face's name, the name it has outside the battlefield (CR 712.8a).</summary>
    public static bool TryGetLine(string name, out Gap gap) =>
        Lines.TryGetValue(name, out gap!)
        || (name.IndexOf(" // ", StringComparison.Ordinal) is var i and > 0
            && Lines.TryGetValue(name[..i], out gap!));

    /// <summary>#4859 — the cast keywords with no item of their own yet.</summary>
    public const int CastKeywordsNeverOffered = 4859;

    /// <summary>
    /// Keywords for a way to cast a card that a player is never offered, each
    /// with the item that builds it. Owner decision, 2026-12-07 (#4825 and #4847):
    /// a card that prints one is refused like every partly working card, by
    /// <see cref="CardImplementation.IsPlayable(string?, out string?)"/>; it
    /// is not playable for its mana cost with the keyword missing. The cards
    /// are not listed: <see cref="PrintedCastWays"/> reads the keyword lines
    /// of the card data (CR 702.1), so a new card with the keyword is refused
    /// without an entry anywhere. Shrink-only: a keyword leaves when a real
    /// game offers it, and every card that prints it is playable again.
    /// <para>What a player is offered is one cast option
    /// (<c>Majik.Core.Api.CastOptions</c>: the mana cost, flashback, a pitch
    /// cost, a cast from exile, a back face, kicker, evoke, spectacle,
    /// suspend, a split half, fuse, an adventure), what the cast itself asks
    /// (convoke, gift, escalate, modes, X) and what needs no choice
    /// (affinity). A keyword is listed when it is none of those:</para>
    /// <list type="bullet">
    /// <item>an alternative cost, or a cast from another zone, with no cast
    /// option (dash, CR 702.109; overload, CR 702.96; foretell, CR 702.143;
    /// morph, CR 702.37; aftermath, CR 702.127; plot, CR 702.170, a special
    /// action from hand);</item>
    /// <item>an optional additional cost no cast option carries (replicate,
    /// CR 702.56; multikicker, CR 702.33c; buyback, CR 702.27; offspring,
    /// CR 702.175), though a factory may build the cost and its effect for a
    /// caller that never adds it.</item>
    /// </list>
    /// Ninjutsu (CR 702.49) left the list when it was built (#4166, #4865).
    /// Splice (CR 702.47) is listed by the owner's decision of 2026-12-07
    /// (#4860): refused until it is built (#4868). Delve, improvise and
    /// escape are not listed, by the same decision: every seat is offered
    /// them (#4860, TotalCostPayments and the Escape cast option), so their
    /// cards stay playable.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> CastWayKeywords = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["Warp"] = 4162,
        ["Dash"] = 4163,
        ["Offspring"] = 4164,
        ["Impending"] = 4167,
        ["Replicate"] = 4168,
        ["Plot"] = 3606,
        ["Sneak"] = 4447,
        ["Splice"] = SpliceNeverOffered,
        // #4859 — alternative costs and casts from another zone.
        ["Aftermath"] = CastKeywordsNeverOffered,
        ["Awaken"] = CastKeywordsNeverOffered,
        ["Bestow"] = CastKeywordsNeverOffered,
        ["Blitz"] = CastKeywordsNeverOffered,
        ["Cleave"] = CastKeywordsNeverOffered,
        ["Disguise"] = CastKeywordsNeverOffered,
        ["Disturb"] = CastKeywordsNeverOffered,
        ["Emerge"] = CastKeywordsNeverOffered,
        ["Foretell"] = CastKeywordsNeverOffered,
        ["Freerunning"] = CastKeywordsNeverOffered,
        ["Harmonize"] = CastKeywordsNeverOffered,
        ["Jump-start"] = CastKeywordsNeverOffered,
        ["Mayhem"] = CastKeywordsNeverOffered,
        ["Megamorph"] = CastKeywordsNeverOffered,
        ["Miracle"] = CastKeywordsNeverOffered,
        ["Morph"] = CastKeywordsNeverOffered,
        ["Mutate"] = CastKeywordsNeverOffered,
        ["Overload"] = CastKeywordsNeverOffered,
        ["Prototype"] = CastKeywordsNeverOffered,
        ["Prowl"] = CastKeywordsNeverOffered,
        ["Retrace"] = CastKeywordsNeverOffered,
        ["Surge"] = CastKeywordsNeverOffered,
        ["Web-slinging"] = CastKeywordsNeverOffered,
        // #4859 — optional additional costs.
        ["Bargain"] = CastKeywordsNeverOffered,
        ["Buyback"] = CastKeywordsNeverOffered,
        ["Casualty"] = CastKeywordsNeverOffered,
        ["Conspire"] = CastKeywordsNeverOffered,
        ["Entwine"] = CastKeywordsNeverOffered,
        ["Multikicker"] = CastKeywordsNeverOffered,
    };

    /// <summary>#4868 — splice, refused until it is built (owner decision, 2026-12-07, #4860).</summary>
    public const int SpliceNeverOffered = 4868;

    /// <summary>#4863 — keyword abilities activated from the hand or the graveyard that no card is built with.</summary>
    public const int HandAndGraveyardAbilitiesNeverOffered = 4863;

    /// <summary>
    /// Keywords for an ability a card has in its owner's graveyard or hand
    /// (CR 113.6) that a player is never offered: unearth (CR 702.84),
    /// embalm (CR 702.128), eternalize (CR 702.129) and scavenge (CR 702.97)
    /// from the graveyard, reinforce (CR 702.77) from the hand. No card is
    /// built with the ability, so nothing offers it (the offer reads
    /// <c>ActivationZone</c>; cycling and channel are built and offered).
    /// The same decision and the same rule as <see cref="CastWayKeywords"/>:
    /// a card that prints one on a keyword line is refused, read from the
    /// card data by <see cref="PrintedCastWays"/>. Shrink-only.
    /// <para>Transmute (CR 702.53) is not listed: it is built and offered for
    /// some cards (Drift of Phantasms) and not others, which needs a rule
    /// finer than the keyword (#4863).</para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> AbilityKeywords = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["Unearth"] = HandAndGraveyardAbilitiesNeverOffered,
        ["Embalm"] = HandAndGraveyardAbilitiesNeverOffered,
        ["Eternalize"] = HandAndGraveyardAbilitiesNeverOffered,
        ["Scavenge"] = HandAndGraveyardAbilitiesNeverOffered,
        ["Reinforce"] = HandAndGraveyardAbilitiesNeverOffered,
    };

    /// <summary>Every keyword a card is refused for printing
    /// (<see cref="CastWayKeywords"/> and <see cref="AbilityKeywords"/>),
    /// with its item.</summary>
    public static IEnumerable<KeyValuePair<string, int>> NeverOfferedKeywords => CastWayKeywords.Concat(AbilityKeywords);

    /// <summary>The item of a keyword on <see cref="NeverOfferedKeywords"/>.</summary>
    public static bool TryGetKeywordItem(string keyword, out int issue) =>
        CastWayKeywords.TryGetValue(keyword, out issue) || AbilityKeywords.TryGetValue(keyword, out issue);

    /// <summary>The never-offered way to cast (or ability of
    /// <see cref="AbilityKeywords"/>) the card named
    /// <paramref name="name"/> prints: its keyword
    /// (<see cref="NeverOfferedKeywords"/>, read from the card data), else
    /// its entry on <see cref="CastWays"/>.</summary>
    public static bool TryGetCastWay(string name, out Gap way)
    {
        if (PrintedCastWays.Of(name) is { } keyword)
        {
            way = keyword;
            return true;
        }
        return CastWays.TryGetValue(name, out way!);
    }

    /// <summary>
    /// Cards that are not playable because a printed way to cast them that
    /// has no keyword is never offered (a keyword is on
    /// <see cref="CastWayKeywords"/>). Owner decision, 2026-12-07 (#4825):
    /// such a card is refused like every partly working card; it is no
    /// longer playable for its mana cost with a notice (the older #4156
    /// reading). Shrink-only: an entry leaves when its way to cast works in
    /// a real game.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, Gap> CastWays = new Dictionary<string, Gap>(StringComparer.Ordinal)
    {
    };
}
