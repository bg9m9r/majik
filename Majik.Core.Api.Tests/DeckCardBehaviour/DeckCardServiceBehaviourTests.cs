using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3654 stage 0. Each built-in deck card whose factory has a <c>Create</c>
/// overload the generated dispatcher never calls is played in a real game
/// (deck-built, through <see cref="GameFacade"/>) and checked for the printed
/// behaviour that overload carries. A card whose check fails is listed in
/// <see cref="Broken"/> with what is wrong; the list is exact and may only
/// shrink, so a fix must remove its entry and a new failure fails the test.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class DeckCardServiceBehaviourTests(ITestOutputHelper output)
{
    /// <summary>Cards whose printed behaviour is missing in a real game.</summary>
    private static readonly IReadOnlyDictionary<string, string> Broken = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Allosaurus Rider"] = "did not reach the battlefield (Graveyard)",
        ["Cori-Steel Cutter"] = "the second spell of the turn made no Monk token (flurry)",
        ["Cursed Totem"] = "Walking Ballista can still be activated with Cursed Totem in play",
        ["Harbinger of the Seas"] = "not migrated to the build context, so the deck-built card wires no effect: Steam Vents keeps Mountain, taps for {R} and Mutavault keeps its ability (CR 305.7; the shared LandTypeSetting applies once migrated, #3654)",
        ["Karn, the Great Creator"] = "Bob can still activate Mishra's Bauble",
        ["Kataki, War's Wage"] = "Bob kept Mishra's Bauble through his upkeep without paying {1}",
        ["Krang, Master Mind"] = "is 1/4, should be 3/4",
        ["Laboratory Maniac"] = "Alice lost drawing from an empty library (CR 704.5b); the replacement should win the game",
        ["Leyline of the Guildpact"] = "Grizzly Bears has 1 colours, should be all five; Island has [Island], should have every basic land type",
        ["Magus of the Moon"] = "not migrated to the build context, so the deck-built card wires no effect: Steam Vents keeps Island, taps for {U} and Mutavault keeps its ability (CR 305.7; the shared LandTypeSetting applies once migrated, #3654)",
        ["Monumental Henge"] = "land, built by binders not its factory: has 0 activated abilities in play, prints 1",
        ["Nishoba Brawler"] = "is 0/3, should be 2/3",
        ["Ocelot Pride"] = "no Cat token at the end step after gaining life (life 23)",
        ["Orcish Bowmasters"] = "no Orc Army was amassed: the token dies as a 0/0; and the opponent-draw trigger never fires, because no CardDrawnEvent is published for a draw (#3695)",
        ["Pinnacle Monk"] = "after a noncreature spell it is 2/2, should be 3/3 (printed 2/2, prowess, CR 702.108)",
        ["Quantum Riddler"] = "its enters-draw with an empty hand left 1 cards in hand, should be 2 (one card, plus one more)",
        ["Rest in Peace"] = "graveyards hold [Lightning Bolt,Grizzly Bears]; its enters-trigger and replacement should leave none",
        ["Roiling Vortex"] = "Bob is at 20 after his upkeep, should be 19",
        ["Shifting Woodland"] = "land, built by binders not its factory: has 0 activated abilities in play, prints 1",
        ["Spymaster's Vault"] = "land, built by binders not its factory: has 0 activated abilities in play, prints 1",
        ["Static Prison"] = "Bob's Grizzly Bears is in Battlefield; its enters-trigger exiles it",
        ["Tameshi, Reality Architect"] = "its ability did not return Mishra's Bauble to the battlefield (Graveyard); Alice has 0 cards in hand after returning a land, should be 2 (the land and a draw); the activation is offered but does nothing",
        ["Territorial Kavu"] = "is 2/2, should be 3/3",
        ["Ugin's Labyrinth"] = "land, built by binders not its factory: imprint did not exile Ulamog's Crusher from the hand (Hand)",
        ["Voice of Victory"] = "Bob can still cast Lightning Bolt on Alice's turn",
    };

    [Fact]
    public void BrokenList_NamesOnlyCheckedCards() =>
        Broken.Keys.Where(k => !Checks.ContainsKey(k)).Should().BeEmpty("a broken entry must name a card that has a check");

    public static IEnumerable<object[]> Cards() => Checks.Keys.Order(StringComparer.Ordinal).Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task PrintedBehaviour_WorksInARealGame(string card)
    {
        string? failure;
        try { failure = await Checks[card](); }
        catch (Exception ex) { failure = $"threw {ex.GetType().Name}: {ex.Message}"; }
        output.WriteLine($"BEHAVIOUR {card}: {failure ?? "ok"}");
        if (Broken.ContainsKey(card))
            failure.Should().NotBeNull($"{card} is listed as broken but now works: remove it from the list");
        else
            failure.Should().BeNull($"{card} must keep its printed behaviour in a real game");
    }

    private static readonly string[] Basics2 =
        { "Plains", "Plains", "Island", "Island", "Swamp", "Swamp", "Mountain", "Mountain", "Forest", "Forest" };
    private static string[] W(int n) => Enumerable.Repeat("Wastes", n).ToArray();

    private static readonly Dictionary<string, Func<Task<string?>>> Checks = new(StringComparer.Ordinal)
    {
        // ---- lands: enters tapped (CR 614.1c) and their printed abilities ----
        ["Agna Qel'a"] = () => Both(EntersTapped("Agna Qel'a", Array.Empty<string>(), true), EntersTapped("Agna Qel'a", new[] { "Island" }, false)),
        ["Arena of Glory"] = () => Both(EntersTapped("Arena of Glory", Array.Empty<string>(), true), EntersTapped("Arena of Glory", new[] { "Mountain" }, false, anyAbilities: 2)),
        ["Mistrise Village"] = () => Both(EntersTapped("Mistrise Village", Array.Empty<string>(), true), EntersTapped("Mistrise Village", new[] { "Forest" }, false, activated: 1)),
        ["Monumental Henge"] = () => Both(EntersTapped("Monumental Henge", Array.Empty<string>(), true), EntersTapped("Monumental Henge", new[] { "Plains" }, false, activated: 1)),
        ["Shifting Woodland"] = () => Both(EntersTapped("Shifting Woodland", Array.Empty<string>(), true), EntersTapped("Shifting Woodland", new[] { "Forest" }, false, activated: 1)),
        ["Spymaster's Vault"] = () => Both(EntersTapped("Spymaster's Vault", Array.Empty<string>(), true), EntersTapped("Spymaster's Vault", new[] { "Swamp" }, false, activated: 1)),
        ["Copperline Gorge"] = () => FastLand("Copperline Gorge"),
        ["Darkslick Shores"] = () => FastLand("Darkslick Shores"),
        ["Inspiring Vantage"] = () => FastLand("Inspiring Vantage"),
        ["Seachrome Coast"] = () => FastLand("Seachrome Coast"),
        ["Spirebluff Canal"] = () => FastLand("Spirebluff Canal"),
        ["Hall of Storm Giants"] = () => Both(EntersTapped("Hall of Storm Giants", W(2), true), EntersTapped("Hall of Storm Giants", W(1), false)),
        ["Indatha Triome"] = () => Both(EntersTapped("Indatha Triome", Array.Empty<string>(), true), CyclingOffered("Indatha Triome")),
        ["Ketria Triome"] = () => Both(EntersTapped("Ketria Triome", Array.Empty<string>(), true), CyclingOffered("Ketria Triome")),
        ["Xander's Lounge"] = () => Both(EntersTapped("Xander's Lounge", Array.Empty<string>(), true), CyclingOffered("Xander's Lounge")),
        ["Bojuka Bog"] = BojukaBog,
        ["Ugin's Labyrinth"] = UginsLabyrinth,

        // ---- lands: ability present, not exercised (the check counts the
        //      printed ability; exercising it is a later item) ----
        ["Castle Locthwain"] = () => Both(EntersTapped("Castle Locthwain", Array.Empty<string>(), true), EntersTapped("Castle Locthwain", new[] { "Swamp" }, false, activated: 1)),
        ["Dalkovan Encampment"] = () => Both(EntersTapped("Dalkovan Encampment", Array.Empty<string>(), true), EntersTapped("Dalkovan Encampment", new[] { "Mountain" }, false, activated: 1)),
        ["Celestial Colonnade"] = () => EntersTapped("Celestial Colonnade", Array.Empty<string>(), true, activated: 1),
        ["Cavern of Souls"] = () => EntersTapped("Cavern of Souls", Array.Empty<string>(), false, manaAbilities: 2),

        // ---- characteristic-defining and static P/T (CR 604.3, 613.4) ----
        ["Wild Nacatl"] = () => CreatureSize("Wild Nacatl", new[] { "Mountain", "Plains", "Forest" }, 3, 3),
        ["Territorial Kavu"] = () => CreatureSize("Territorial Kavu", new[] { "Mountain", "Forest", "Plains" }, 3, 3),
        ["Nishoba Brawler"] = () => CreatureSize("Nishoba Brawler", new[] { "Mountain", "Forest" }, 2, 3),
        ["Allosaurus Rider"] = () => CreatureSize("Allosaurus Rider", new[] { "Forest", "Forest" }, 11, 11, wastes: 8),
        ["Krang, Master Mind"] = () => CreatureSize("Krang, Master Mind", new[] { "Island", "Island" }, 3, 4, extra: new[] { "Memnite", "Ornithopter" }, wastes: 8),
        ["Dragon's Rage Channeler"] = () => Both(
            CreatureSize("Dragon's Rage Channeler", new[] { "Mountain" }, 3, 3, graveyard: new[] { "Mountain", "Grizzly Bears", "Lightning Bolt", "Mishra's Bauble" }, keyword: "Flying"),
            DragonsRageChannelerSurveil()),
        ["Stormscale Scion"] = StormscaleScion,
        ["Kaito, Bane of Nightmares"] = Kaito,

        // ---- static effects on other objects (CR 613) ----
        ["Blood Moon"] = () => NonbasicBecomes("Blood Moon", CardSubtype.Mountain, CardSubtype.Island),
        ["Magus of the Moon"] = () => NonbasicBecomes("Magus of the Moon", CardSubtype.Mountain, CardSubtype.Island),
        ["Harbinger of the Seas"] = () => NonbasicBecomes("Harbinger of the Seas", CardSubtype.Island, CardSubtype.Mountain),
        ["Leyline of the Guildpact"] = LeylineOfTheGuildpact,

        // ---- replacement effects (CR 614) ----
        ["Leyline of the Void"] = LeylineOfTheVoid,
        ["Rest in Peace"] = RestInPeace,
        ["Sanctifier en-Vec"] = SanctifierEnVec,
        ["Laboratory Maniac"] = LaboratoryManiac,
        ["Quantum Riddler"] = QuantumRiddler,

        // ---- activation restrictions on the opponent (CR 101.2, 602.5) ----
        ["Cursed Totem"] = CursedTotem,
        ["Karn, the Great Creator"] = () => BobCannotActivateBauble("Karn, the Great Creator"),
        ["Pithing Needle"] = () => BobCannotActivateBauble("Pithing Needle"),

        // ---- casting restrictions on the opponent (CR 101.2, 601.3) ----
        ["Teferi, Time Raveler"] = () => Both(BobCannotCastBolt("Teferi, Time Raveler"), TeferiLeavesBobCastsAgain()),
        ["Voice of Victory"] = () => BobCannotCastBolt("Voice of Victory"),

        // ---- triggered abilities (CR 603) ----
        ["Monastery Swiftspear"] = () => Prowess("Monastery Swiftspear", 2, 3),
        ["Pinnacle Monk"] = () => Prowess("Pinnacle Monk", 3, 3, graveyard: new[] { "Opt" }),
        ["Orcish Bowmasters"] = () => Both(OrcishBowmasters(), BowmastersOpponentDraws()),
        ["Ocelot Pride"] = OcelotPride,
        ["Ajani, Nacatl Pariah"] = AjaniNacatlPariah,
        ["Ranger-Captain of Eos"] = RangerCaptain,
        ["Static Prison"] = StaticPrison,
        ["Skateboard"] = Skateboard,
        ["Cori-Steel Cutter"] = CoriSteelCutter,
        ["Kataki, War's Wage"] = Kataki,
        ["Roiling Vortex"] = RoilingVortex,

        // ---- activated abilities (CR 602) ----
        ["Arcbound Ravager"] = ArcboundRavager,
        ["Emperor of Bones"] = EmperorOfBones,
        ["Agatha's Soul Cauldron"] = AgathasSoulCauldron,
        ["Tameshi, Reality Architect"] = Tameshi,
    };

    // =====================================================================
    // shared shapes
    // =====================================================================

    private static async Task<string?> Both(Task<string?> a, Task<string?> b)
    {
        var x = await a;
        var y = await b;
        return x is null && y is null ? null : string.Join("; ", new[] { x, y }.Where(s => s is not null));
    }

    private static string Why(LiveTable t) => t.Problems.Count == 0 ? "" : $" ({string.Join("; ", t.Problems.Take(3))})";

    /// <summary>Play <paramref name="land"/> as Alice's land drop with
    /// <paramref name="others"/> in play; check whether it entered tapped and,
    /// once in play, the abilities it prints.</summary>
    private static async Task<string?> EntersTapped(string land, string[] others, bool tapped, int activated = 0, int manaAbilities = 0, int anyAbilities = 0)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { land }, Battlefield: others), new Seat());
        var card = (Permanent)t.In(t.Alice, ZoneType.Hand, land);
        bool? seen = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(card.InstanceId), () => { seen = card.IsTapped; return null; }));
        var with = others.Length == 0 ? "no other lands" : string.Join(", ", others);
        if (card.Zone != ZoneType.Battlefield) return $"was not played with {with}{Why(t)}";
        if (seen != tapped) return $"entered {(seen == true ? "tapped" : "untapped")} with {with}, should be {(tapped ? "tapped" : "untapped")}";
        var act = card.EffectiveAbilities.OfType<IActivatedAbility>().Count(a => a is not IManaAbility);
        if (act < activated) return $"has {act} activated abilities in play, prints {activated}";
        var mana = card.EffectiveAbilities.OfType<IManaAbility>().Count();
        if (mana < manaAbilities) return $"has {mana} mana abilities in play, prints {manaAbilities}";
        var any = card.EffectiveAbilities.Count(a => a is IActivatedAbility or IManaAbility);
        if (any < anyAbilities) return $"has {any} activated and mana abilities in play, prints {anyAbilities}";
        return null;
    }

    /// <summary>Fast lands: tapped with three other lands, untapped with two.</summary>
    private static Task<string?> FastLand(string land) =>
        Both(EntersTapped(land, W(3), true), EntersTapped(land, W(2), false));

    /// <summary>CR 702.29a: cycling is an activated ability of the card in
    /// the hand; Alice's priority prompt lists it for that card once she has
    /// floated the mana for it (#3652).</summary>
    private static async Task<string?> CyclingOffered(string land)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { land }, Battlefield: W(3)), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, land);
        var offered = false;
        var tapped = new HashSet<Guid>();
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || card.Zone != ZoneType.Hand) return null;
            offered |= p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.Kind == "Activated") == true;
            if (offered) return null;
            var w = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c is Permanent { IsTapped: false } && tapped.Add(c.InstanceId));
            return w is null ? null : new ActivateManaAbilityCommand(w.InstanceId, "");
        });
        return offered ? null : "cycling is not offered for it in the hand";
    }

    /// <summary>Cast <paramref name="name"/> from hand with <paramref name="lands"/>
    /// plus Wastes in play and compare its computed power and toughness.</summary>
    private static async Task<string?> CreatureSize(string name, string[] lands, int power, int toughness,
        string[]? extra = null, string[]? graveyard = null, string? keyword = null, int wastes = 6)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { name }, Battlefield: lands.Concat(W(wastes)).Concat(extra ?? []).ToArray(), Graveyard: graveyard), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, name);
        (int, int)? seen = null;
        var hasKeyword = keyword is null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(card), () =>
        {
            if (card is Creature c && card.Zone == ZoneType.Battlefield)
            {
                var cc = t.Facade.ContinuousEffects.Compute(c);
                seen = (cc.Power, cc.Toughness);
                if (keyword is not null) hasKeyword = t.Facade.ContinuousEffects.EffectiveKeywords(c).Contains(keyword);
            }
            return null;
        }));
        if (card.Zone != ZoneType.Battlefield) return $"did not reach the battlefield ({card.Zone}){Why(t)}";
        if (seen != (power, toughness)) return $"is {seen?.Item1}/{seen?.Item2}, should be {power}/{toughness}";
        return hasKeyword ? null : $"lacks {keyword}";
    }

    /// <summary>Cast the subject, then run the <paramref name="after"/> steps;
    /// the verdict reads the table once the game stops.</summary>
    private static async Task<string?> CastThen(Seat alice, Seat bob, string subject,
        Func<LiveTable, ICard, Func<GameCommand?>[]> after, Func<LiveTable, ICard, string?> verdict,
        int turns = 1, Action<LiveTable, ICard>? prepare = null)
    {
        var t = LiveTable.Create(alice, bob);
        var card = t.In(t.Alice, ZoneType.Hand, subject);
        prepare?.Invoke(t, card);
        // A Leyline may already be in play from the opening hand (CR 103.6a).
        var steps = new List<Func<GameCommand?>> { () => card.Zone == ZoneType.Hand ? LiveTable.Cast(card) : null };
        steps.AddRange(after(t, card));
        await t.RunAsync(t.InMain(steps.ToArray()), null, turns);
        if (card.Zone == ZoneType.Hand) return $"was not cast{Why(t)}";
        if (turns > 1 && !t.BobHadATurn) return $"control failed: Bob never had a turn{Why(t)}";
        return verdict(t, card) is { } v ? v + Why(t) : null;
    }

    private static Func<GameCommand?> Activate(LiveTable t, ICard card) => () =>
    {
        var a = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().FirstOrDefault(x => x is not IManaAbility);
        if (a is null) lock (t.Problems) t.Problems.Add("no activated ability in play");
        return a is null ? null : new ActivateAbilityCommand(card.InstanceId, a.Id);
    };

    private static Func<GameCommand?> CastNamed(LiveTable t, string name, Guid? target = null) => () =>
    {
        if (target is { } id) t.PreferTargets.Insert(0, id);
        var c = t.Alice.Zones.Hand.GetCards().FirstOrDefault(x => x.Name == name);
        return c is null ? null : LiveTable.Cast(c);
    };

    private static Func<GameCommand?> Look(Action look) => () => { look(); return null; };

    // =====================================================================
    // lands
    // =====================================================================

    private static async Task<string?> BojukaBog()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Bojuka Bog" }), new Seat(Graveyard: new[] { "Grizzly Bears", "Lightning Bolt" }));
        var bog = (Permanent)t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");
        t.PreferTargets.Add(t.Bob.Id);
        bool? tapped = null;
        await t.RunAsync(t.InMain(() => new PlayLandCommand(bog.InstanceId), () => { tapped = bog.IsTapped; return null; }));
        if (tapped != true) return $"entered untapped{Why(t)}";
        var left = t.Bob.Zones.Graveyard.GetCards().Count();
        return left == 0 ? null : $"Bob's graveyard still holds {left} cards; its enters-trigger exiles target player's graveyard";
    }

    private static async Task<string?> UginsLabyrinth()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Ugin's Labyrinth", "Ulamog's Crusher" }), new Seat());
        var lab = t.In(t.Alice, ZoneType.Hand, "Ugin's Labyrinth");
        var crusher = t.In(t.Alice, ZoneType.Hand, "Ulamog's Crusher");
        await t.RunAsync(t.InMain(() => new PlayLandCommand(lab.InstanceId)));
        if (lab.Zone != ZoneType.Battlefield) return $"was not played{Why(t)}";
        return crusher.Zone == ZoneType.Exile ? null : $"imprint did not exile Ulamog's Crusher from the hand ({crusher.Zone})";
    }

    // =====================================================================
    // P/T and statics
    // =====================================================================

    private static async Task<string?> DragonsRageChannelerSurveil()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Dragon's Rage Channeler", "Opt" }, Battlefield: Basics2), new Seat());
        var drc = t.In(t.Alice, ZoneType.Hand, "Dragon's Rage Channeler");
        var opt = t.In(t.Alice, ZoneType.Hand, "Opt");
        await t.RunAsync(t.InMain(() => LiveTable.Cast(drc), CastNamed(t, "Opt")));
        if (drc.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        if (opt.Zone == ZoneType.Hand) return $"control failed: Opt was not cast{Why(t)}";
        // Opt scries; the Channeler's surveil is a second look prompt.
        var looks = t.Prompts.Count(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChooseSurveilCommand)));
        return looks >= 1 ? null : "casting Opt did not surveil 1";
    }

    private static Task<string?> StormscaleScion() => CastThen(
        new Seat(Hand: new[] { "Stormscale Scion" }, Battlefield: Basics2.Concat(new[] { "Shivan Dragon" }).ToArray()), new Seat(),
        "Stormscale Scion", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            var shivan = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Shivan Dragon");
            var cc = t.Facade.ContinuousEffects.Compute(shivan);
            return cc.Power == 6 && cc.Toughness == 6 ? null : $"Shivan Dragon is {cc.Power}/{cc.Toughness}, should be 6/6 (other Dragons get +1/+1)";
        });

    private static async Task<string?> Kaito()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Kaito, Bane of Nightmares" }, Battlefield: Basics2), new Seat());
        var kaito = t.In(t.Alice, ZoneType.Hand, "Kaito, Bane of Nightmares");
        string? seen = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(kaito), Look(() =>
        {
            var cc = t.Facade.ContinuousEffects.Compute((Permanent)kaito);
            seen = $"[{string.Join(",", cc.Types)}]" + (cc is CreatureCharacteristics c ? $" {c.Power}/{c.Toughness}" : "");
        })));
        if (kaito.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        return seen is not null && seen.Contains("Creature") && seen.EndsWith(" 3/4") ? null
            : $"on its controller's turn it is {seen}, should be a 3/4 Ninja creature";
    }

    private static Task<string?> NonbasicBecomes(string subject, CardSubtype has, CardSubtype lost) => CastThen(
        new Seat(Hand: new[] { subject }, Battlefield: Basics2), new Seat(Battlefield: new[] { "Steam Vents", "Mutavault" }),
        subject, (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            // CR 305.7 — subtypes, mana and abilities: Steam Vents is only a
            // {has} and taps only for that colour; Mutavault loses its
            // activated ability (BloodMoonInAGameTests plays this out).
            var problems = new List<string>();
            var vents = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Steam Vents");
            var mutavault = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Mutavault");
            var cc = t.Facade.ContinuousEffects.Compute(vents);
            if (!cc.Subtypes.Contains(has) || cc.Subtypes.Contains(lost))
                problems.Add($"Bob's Steam Vents has subtypes [{string.Join(",", cc.Subtypes)}], should be only {has}");
            var mana = string.Join(",", EffectiveManaAbilities.For(vents, t.Facade.ContinuousEffects)
                .Select(a => a.ManaGenerated.ToString()).Distinct().Order());
            var expected = Majik.Core.ValueObjects.ManaCost.Parse(BasicLandManaColors.Map[has]).ToString();
            if (mana != expected) problems.Add($"Bob's Steam Vents taps for [{mana}], should be only {expected}");
            if (!t.Facade.ContinuousEffects.LosesRulesTextAbilities(mutavault))
                problems.Add("Bob's Mutavault keeps its activated ability");
            return problems.Count == 0 ? null : string.Join("; ", problems) + " (CR 305.7)";
        });

    private static Task<string?> LeylineOfTheGuildpact() => CastThen(
        new Seat(Hand: new[] { "Leyline of the Guildpact" }, Battlefield: Basics2.Concat(new[] { "Grizzly Bears" }).ToArray()), new Seat(),
        "Leyline of the Guildpact", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
            var island = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Island");
            var colours = t.Facade.ContinuousEffects.Compute(bears).Colors.Count;
            var types = t.Facade.ContinuousEffects.Compute(island).Subtypes;
            var problems = new List<string>();
            if (colours != 5) problems.Add($"Grizzly Bears has {colours} colours, should be all five");
            if (!types.Contains(CardSubtype.Forest) || !types.Contains(CardSubtype.Plains)) problems.Add($"Island has [{string.Join(",", types)}], should have every basic land type");
            return problems.Count == 0 ? null : string.Join("; ", problems);
        });

    // =====================================================================
    // replacement effects
    // =====================================================================

    private static Task<string?> LeylineOfTheVoid() => CastThen(
        new Seat(Hand: new[] { "Leyline of the Void", "Lightning Bolt" }, Battlefield: Basics2), new Seat(Battlefield: new[] { "Grizzly Bears" }),
        "Leyline of the Void", (t, _) => new[] { CastNamed(t, "Lightning Bolt", t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId) },
        (t, _) =>
        {
            var bears = t.Bob.Zones.Exile.GetCards().Concat(t.Bob.Zones.Graveyard.GetCards()).Concat(t.Bob.Zones.Battlefield.GetCards()).FirstOrDefault(c => c.Name == "Grizzly Bears");
            return bears?.Zone == ZoneType.Exile ? null : $"Bob's Grizzly Bears, bolted, is in {bears?.Zone.ToString() ?? "no zone"}, should be exile";
        });

    private static Task<string?> RestInPeace() => CastThen(
        new Seat(Hand: new[] { "Rest in Peace", "Lightning Bolt" }, Battlefield: Basics2, Graveyard: new[] { "Opt" }),
        new Seat(Battlefield: new[] { "Grizzly Bears" }, Graveyard: new[] { "Island", "Lightning Bolt" }),
        "Rest in Peace", (t, _) => new[] { CastNamed(t, "Lightning Bolt", t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId) },
        (t, _) =>
        {
            var left = t.Alice.Zones.Graveyard.GetCards().Select(c => c.Name).Concat(t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name)).ToList();
            return left.Count == 0 ? null : $"graveyards hold [{string.Join(",", left)}]; its enters-trigger and replacement should leave none";
        });

    private static Task<string?> SanctifierEnVec() => CastThen(
        new Seat(Hand: new[] { "Sanctifier en-Vec" }, Battlefield: Basics2), new Seat(Graveyard: new[] { "Island", "Lightning Bolt" }),
        "Sanctifier en-Vec", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            var names = t.Bob.Zones.Graveyard.GetCards().Select(c => c.Name).ToList();
            return names.SequenceEqual(new[] { "Island" }) ? null : $"Bob's graveyard is [{string.Join(",", names)}]; its enters-trigger exiles the red Lightning Bolt";
        });

    private static async Task<string?> LaboratoryManiac()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Laboratory Maniac", "Opt" }, Battlefield: Basics2, Wastes: 0), new Seat());
        var lab = t.In(t.Alice, ZoneType.Hand, "Laboratory Maniac");
        // Once the opening hand is back in the library, the library is emptied.
        await t.RunAsync(t.InMain(Look(() =>
        {
            foreach (var c in t.Alice.Zones.Library.GetCards().ToList())
            {
                t.Alice.Zones.Library.RemoveCard(c);
                t.Alice.Zones.Exile.AddCard(c);
                c.SetZone(ZoneType.Exile);
            }
        }), () => LiveTable.Cast(lab), CastNamed(t, "Opt")));
        if (lab.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        if (t.Alice.HasLost) return "Alice lost drawing from an empty library (CR 704.5b); the replacement should win the game";
        return t.Bob.HasLost ? null : $"drawing from an empty library did not win the game{Why(t)}";
    }

    private static Task<string?> QuantumRiddler() => CastThen(
        new Seat(Hand: new[] { "Quantum Riddler" }, Battlefield: Basics2), new Seat(),
        "Quantum Riddler", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            var hand = t.Alice.Zones.Hand.GetCards().Count();
            return hand == 2 ? null : $"its enters-draw with an empty hand left {hand} cards in hand, should be 2 (one card, plus one more)";
        });

    // =====================================================================
    // restrictions on the opponent
    // =====================================================================

    private static async Task<string?> CursedTotem()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Cursed Totem" }, Battlefield: Basics2.Concat(new[] { "Walking Ballista" }).ToArray()), new Seat());
        var totem = t.In(t.Alice, ZoneType.Hand, "Cursed Totem");
        var ballista = t.In(t.Alice, ZoneType.Battlefield, "Walking Ballista");
        ((Permanent)ballista).Counters.Add(CounterType.PlusOnePlusOne, 2);
        bool? before = null, after = null;
        bool Offered(PromptDto p) => p.LegalActions?.ActivatableAbilities.Any(r => r.PermanentInstanceId == ballista.InstanceId) == true;
        var cast = false;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || p.LegalActions is null) return null;
            if (!cast) { before = Offered(p); cast = true; return LiveTable.Cast(totem); }
            if (totem.Zone == ZoneType.Battlefield && after is null) after = Offered(p);
            return null;
        });
        if (before != true)
        {
            var offered = t.Prompts.Where(p => p.LegalActions is not null && p.PlayerId == t.Alice.Id)
                .SelectMany(p => p.LegalActions!.ActivatableAbilities).Select(r => t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.InstanceId == r.PermanentInstanceId)?.Name ?? r.PermanentInstanceId.ToString())
                .Distinct();
            return $"control failed: Walking Ballista was not offered before the Totem; offered [{string.Join(",", offered)}]{Why(t)}";
        }
        if (totem.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        return after == false ? null : "Walking Ballista can still be activated with Cursed Totem in play";
    }

    /// <summary>Bob's Mishra's Bauble is offered before the subject resolves and
    /// not after (CR 602.5).</summary>
    private static async Task<string?> BobCannotActivateBauble(string subject)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { subject }, Battlefield: Basics2), new Seat(Battlefield: new[] { "Mishra's Bauble" }));
        t.PreferNames.Add("Mishra's Bauble");
        var card = t.In(t.Alice, ZoneType.Hand, subject);
        var bauble = t.In(t.Bob, ZoneType.Battlefield, "Mishra's Bauble");
        bool before = false, after = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), p =>
        {
            var offered = p.LegalActions?.ActivatableAbilities.Any(r => r.PermanentInstanceId == bauble.InstanceId) == true;
            if (card.Zone == ZoneType.Battlefield) after |= offered; else before |= offered;
            return null;
        });
        if (card.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        if (!before) return "control failed: Bob's Mishra's Bauble was not offered before";
        return after ? "Bob can still activate Mishra's Bauble" : null;
    }

    /// <summary>Bob can cast Lightning Bolt on Alice's turn before the subject
    /// resolves and not after.</summary>
    private static async Task<string?> BobCannotCastBolt(string subject)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { subject }, Battlefield: Basics2), new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Mountain" }));
        var card = t.In(t.Alice, ZoneType.Hand, subject);
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        bool before = false, after = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), p =>
        {
            if (!t.AliceTurn) return null;
            var castable = p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true;
            if (card.Zone == ZoneType.Battlefield) after |= castable; else before |= castable;
            return null;
        });
        if (card.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        if (!before) return "control failed: Bob could not cast Lightning Bolt before";
        return after ? "Bob can still cast Lightning Bolt on Alice's turn" : null;
    }

    /// <summary>Teferi's restriction lasts only while he is on the battlefield
    /// (CR 611.3a): Bob's 6/4 kills him in combat and Bob can cast Bolt on
    /// Alice's turn again.</summary>
    private static async Task<string?> TeferiLeavesBobCastsAgain()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Teferi, Time Raveler" }, Battlefield: Basics2),
            new Seat(Hand: new[] { "Lightning Bolt" }, Battlefield: new[] { "Mountain", "Craw Wurm" }));
        var teferi = t.In(t.Alice, ZoneType.Hand, "Teferi, Time Raveler");
        var bolt = t.In(t.Bob, ZoneType.Hand, "Lightning Bolt");
        t.BobAttacks.Add((t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm").InstanceId, () => teferi.InstanceId));
        var after = false;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(teferi)), p =>
        {
            if (t.AliceTurn && teferi.Zone == ZoneType.Graveyard)
                after |= p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true;
            return null;
        }, maxTurns: 3);
        if (teferi.Zone != ZoneType.Graveyard) return $"control failed: Teferi did not die in combat (in {teferi.Zone}){Why(t)}";
        return after ? null : "after Teferi died, Bob still cannot cast Lightning Bolt on Alice's turn";
    }

    /// <summary>"Whenever an opponent draws a card except the first one they
    /// draw in each of their draw steps" — Bob's Opt on his turn draws a
    /// second card: 1 damage and an Orc Army (CR 603.2).</summary>
    private static async Task<string?> BowmastersOpponentDraws()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Orcish Bowmasters" }, Battlefield: Basics2),
            new Seat(Hand: new[] { "Opt" }, Battlefield: new[] { "Island" }));
        var bowmasters = t.In(t.Alice, ZoneType.Hand, "Orcish Bowmasters");
        var opt = t.In(t.Bob, ZoneType.Hand, "Opt");
        t.PreferTargets.Add(t.Bob.Id);
        var lifeBeforeOpt = -1;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(bowmasters)), p =>
        {
            if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || opt.Zone != ZoneType.Hand) return null;
            if (bowmasters.Zone != ZoneType.Battlefield) return null;
            lifeBeforeOpt = t.Bob.LifeTotal;
            return LiveTable.Cast(opt);
        }, maxTurns: 2);
        if (bowmasters.Zone != ZoneType.Battlefield) return $"control failed: Bowmasters was not on the battlefield{Why(t)}";
        if (opt.Zone == ZoneType.Hand || lifeBeforeOpt < 0) return $"control failed: Bob did not cast Opt{Why(t)}";
        return t.Bob.LifeTotal == lifeBeforeOpt - 1 ? null
            : $"Bob drew a second card on his turn (Opt) and is at {t.Bob.LifeTotal}, should be {lifeBeforeOpt - 1}: the draw trigger never fires (no CardDrawnEvent is published for a draw, #3695)";
    }
    // =====================================================================
    // triggered abilities
    // =====================================================================

    private static async Task<string?> Prowess(string subject, int power, int toughness, string[]? graveyard = null)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { subject, "Lightning Bolt" }, Battlefield: Basics2, Graveyard: graveyard), new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, subject);
        string? seen = null;
        await t.RunAsync(t.InMain(() => LiveTable.Cast(card), CastNamed(t, "Lightning Bolt", t.Bob.Id), Look(() =>
        {
            var cc = t.Facade.ContinuousEffects.Compute((Creature)card);
            seen = $"{cc.Power}/{cc.Toughness}";
        })));
        if (card.Zone != ZoneType.Battlefield) return $"was not cast{Why(t)}";
        return seen == $"{power}/{toughness}" ? null : $"after a noncreature spell it is {seen}, should be {power}/{toughness} (prowess, CR 702.108){Why(t)}";
    }

    private static Task<string?> OrcishBowmasters() => CastThen(
        new Seat(Hand: new[] { "Orcish Bowmasters" }, Battlefield: Basics2), new Seat(),
        "Orcish Bowmasters", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            var problems = new List<string>();
            if (t.Bob.LifeTotal != 19) problems.Add($"Bob is at {t.Bob.LifeTotal}; its enters-trigger deals 1");
            if (!t.Alice.Zones.Battlefield.GetCards().Any(c => c.HasSubtype(CardSubtype.Army))) problems.Add("no Orc Army was amassed");
            return problems.Count == 0 ? null : string.Join("; ", problems);
        },
        prepare: (t, _) => t.PreferTargets.Add(t.Bob.Id));

    private static Task<string?> OcelotPride() => CastThen(
        new Seat(Hand: new[] { "Ocelot Pride", "Healing Salve" }, Battlefield: Basics2), new Seat(),
        "Ocelot Pride", (t, _) => new[] { CastNamed(t, "Healing Salve", t.Alice.Id) },
        (t, ocelot) =>
        {
            if (!t.StepsSeen.Contains(StepStateType.End)) return "control failed: the end step was not reached";
            var cats = t.Alice.Zones.Battlefield.GetCards().Count(c => !ReferenceEquals(c, ocelot) && c.HasSubtype(CardSubtype.Cat));
            return cats >= 1 ? null : $"no Cat token at the end step after gaining life (life {t.Alice.LifeTotal})";
        });

    private static Task<string?> AjaniNacatlPariah() => CastThen(
        new Seat(Hand: new[] { "Ajani, Nacatl Pariah", "Lightning Bolt" }, Battlefield: Basics2), new Seat(),
        "Ajani, Nacatl Pariah", (t, ajani) => new Func<GameCommand?>[]
        {
            () =>
            {
                // Bolt Alice's own Cat Warrior token: one other Cat she controls dies.
                var token = t.Alice.Zones.Battlefield.GetCards().FirstOrDefault(c => c.Name == "Cat Warrior");
                if (token is null) return null;
                t.PreferTargets.Insert(0, token.InstanceId);
                var bolt = t.Alice.Zones.Hand.GetCards().FirstOrDefault(c => c.Name == "Lightning Bolt");
                return bolt is null ? null : LiveTable.Cast(bolt);
            },
        },
        (t, ajani) =>
        {
            if (t.Alice.Zones.Hand.GetCards().Any(c => c.Name == "Lightning Bolt")) return "control failed: Lightning Bolt was not cast (no Cat Warrior token to target?)";
            if (ajani.Zone != ZoneType.Battlefield) return $"Ajani is in {ajani.Zone}, should be back on the battlefield transformed";
            if (((Card)ajani).MdfcState is not { IsBackFace: true }) return "a Cat died but Ajani did not return transformed";
            var avenger = (Permanent)ajani;
            if (avenger.IsEffectivelyCreature()) return "returned transformed, but is still a creature";
            return avenger.GetEffectiveLoyalty() == 3 ? null : $"returned transformed with loyalty {avenger.GetEffectiveLoyalty()}, should be 3";
        });

    private static Task<string?> RangerCaptain() => CastThen(
        new Seat(Hand: new[] { "Ranger-Captain of Eos" }, Battlefield: Basics2, Library: new[] { "Memnite" }), new Seat(),
        "Ranger-Captain of Eos", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) => t.Alice.Zones.Hand.GetCards().Any(c => c.Name == "Memnite") ? null : "its enters-search did not put Memnite into the hand");

    private static Task<string?> StaticPrison() => CastThen(
        new Seat(Hand: new[] { "Static Prison" }, Battlefield: Basics2), new Seat(Battlefield: new[] { "Grizzly Bears" }),
        "Static Prison", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) =>
        {
            var bears = t.Bob.Zones.Battlefield.GetCards().Concat(t.Bob.Zones.Exile.GetCards()).FirstOrDefault(c => c.Name == "Grizzly Bears");
            return bears?.Zone == ZoneType.Exile ? null : $"Bob's Grizzly Bears is in {bears?.Zone}; its enters-trigger exiles it";
        },
        prepare: (t, _) => t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId));

    private static Task<string?> Skateboard() => CastThen(
        new Seat(Hand: new[] { "Skateboard" }, Battlefield: Basics2), new Seat(Battlefield: new[] { "Grizzly Bears" }),
        "Skateboard", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) => ((Permanent)t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears")).IsTapped ? null : "its enters-trigger did not tap Bob's Grizzly Bears",
        prepare: (t, _) => t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId));

    private static Task<string?> CoriSteelCutter() => CastThen(
        new Seat(Hand: new[] { "Cori-Steel Cutter", "Lightning Bolt" }, Battlefield: Basics2), new Seat(),
        "Cori-Steel Cutter", (t, _) => new[] { CastNamed(t, "Lightning Bolt", t.Bob.Id) },
        (t, _) => t.Alice.Zones.Battlefield.GetCards().Any(c => c.HasSubtype(CardSubtype.Monk)) ? null : "the second spell of the turn made no Monk token (flurry)");

    private static Task<string?> Kataki() => CastThen(
        new Seat(Hand: new[] { "Kataki, War's Wage" }, Battlefield: Basics2), new Seat(Battlefield: new[] { "Mishra's Bauble" }),
        "Kataki, War's Wage", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) => t.Bob.Zones.Graveyard.GetCards().Any(c => c.Name == "Mishra's Bauble") ? null
            : "Bob kept Mishra's Bauble through his upkeep without paying {1}",
        turns: 2);

    private static Task<string?> RoilingVortex() => CastThen(
        new Seat(Hand: new[] { "Roiling Vortex" }, Battlefield: Basics2), new Seat(),
        "Roiling Vortex", (_, _) => Array.Empty<Func<GameCommand?>>(),
        (t, _) => t.Bob.LifeTotal == 19 ? null : $"Bob is at {t.Bob.LifeTotal} after his upkeep, should be 19",
        turns: 2);

    // =====================================================================
    // activated abilities
    // =====================================================================

    private static Task<string?> ArcboundRavager() => CastThen(
        new Seat(Hand: new[] { "Arcbound Ravager" }, Battlefield: Basics2.Concat(new[] { "Memnite" }).ToArray()), new Seat(),
        "Arcbound Ravager", (t, c) => new[] { Activate(t, c) },
        (_, c) =>
        {
            var n = ((Permanent)c).Counters.Count(CounterType.PlusOnePlusOne);
            return n == 2 ? null : $"has {n} +1/+1 counters after modular 1 and one sacrifice, should be 2";
        },
        prepare: (t, _) => t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId));

    private static Task<string?> EmperorOfBones() => CastThen(
        new Seat(Hand: new[] { "Emperor of Bones" }, Battlefield: Basics2), new Seat(),
        "Emperor of Bones", (t, c) => new[] { Activate(t, c) },
        (t, c) =>
        {
            var n = ((Permanent)c).Counters.Count(CounterType.PlusOnePlusOne);
            return n == 2 ? null : $"has {n} +1/+1 counters after adapt 2, should be 2";
        });

    private static Task<string?> AgathasSoulCauldron() => CastThen(
        new Seat(Hand: new[] { "Agatha's Soul Cauldron" }, Battlefield: Basics2.Concat(new[] { "Memnite" }).ToArray()),
        new Seat(Graveyard: new[] { "Grizzly Bears" }),
        "Agatha's Soul Cauldron", (t, c) => new[] { Activate(t, c) },
        (t, _) =>
        {
            var exiled = t.Bob.Zones.Exile.GetCards().Any(c => c.Name == "Grizzly Bears");
            var n = ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Memnite")).Counters.Count(CounterType.PlusOnePlusOne);
            if (!exiled) return "did not exile Grizzly Bears from Bob's graveyard";
            return n == 1 ? null : $"exiling a creature card put {n} +1/+1 counters on Memnite, should be 1";
        },
        prepare: (t, _) =>
        {
            t.PreferTargets.Add(t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears").InstanceId);
            t.PreferTargets.Add(t.In(t.Alice, ZoneType.Battlefield, "Memnite").InstanceId);
        });

    private static Task<string?> Tameshi() => CastThen(
        new Seat(Hand: new[] { "Tameshi, Reality Architect" }, Battlefield: Basics2, Graveyard: new[] { "Mishra's Bauble" }), new Seat(),
        "Tameshi, Reality Architect", (t, c) => new[] { Activate(t, c) },
        (t, _) =>
        {
            // The cost returns a land, a noncreature permanent, to the hand:
            // the first ability draws a card (hand = that land + the draw).
            var bauble = t.Alice.Zones.Battlefield.GetCards().Concat(t.Alice.Zones.Graveyard.GetCards()).FirstOrDefault(c => c.Name == "Mishra's Bauble");
            var problems = new List<string>();
            if (bauble?.Zone != ZoneType.Battlefield) problems.Add($"its ability did not return Mishra's Bauble to the battlefield ({bauble?.Zone})");
            var hand = t.Alice.Zones.Hand.GetCards().Count();
            if (hand != 2) problems.Add($"Alice has {hand} cards in hand after returning a land, should be 2 (the land and a draw)");
            return problems.Count == 0 ? null : string.Join("; ", problems);
        },
        prepare: (t, _) => t.PreferTargets.Add(t.In(t.Alice, ZoneType.Graveyard, "Mishra's Bauble").InstanceId));
}
