using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4889, #4942 — the mechanism proof of each predefined token (CR 111.10), one for
/// every card that makes one: its characteristics, its ability activated
/// through the facade, the sacrifice seen by "whenever a player sacrifices",
/// a token doubler, a copy (CR 707), leaving the battlefield (CR 111.7,
/// 111.8) and a third player. Every theory runs over
/// <see cref="PredefinedToken.All"/>, so a token cannot be added without them.
/// </summary>
public sealed class PredefinedTokenFamilyInAGameTests
{
    public static TheoryData<string> Tokens()
    {
        var data = new TheoryData<string>();
        // A Role is created attached to a creature: RoleTokenFamilyInAGameTests.
        foreach (var token in PredefinedToken.All.Where(t => !t.IsAura)) data.Add(token.Name);
        return data;
    }

    /// <summary>The tokens with an ability to activate: every one but the
    /// Walker, which is a creature with none (CR 111.10d).</summary>
    public static TheoryData<string> TokensWithAnAbility()
    {
        var data = new TheoryData<string>();
        foreach (var token in PredefinedToken.All.Where(t => t.AbilityText.Length > 0 && !t.IsAura)) data.Add(token.Name);
        return data;
    }

    /// <summary>A card that makes the token, the lands that cast it and how
    /// many it makes; null where the token is made by the family's creator.</summary>
    private static (string Card, string[] Lands, int Count)? Maker(string token) => token switch
    {
        "Treasure" => ("Strike It Rich", ["Mountain"], 1),
        "Food" => ("Gilded Goose", ["Forest"], 1),
        "Clue" => ("Thraben Inspector", ["Plains"], 1),
        "Blood" => ("Voldaren Epicure", ["Mountain"], 1),
        "Map" => ("Spyglass Siren", ["Island"], 1),
        "Shard" => ("Niko, Light of Hope", ["Plains", "Island", "Wastes", "Wastes"], 2),
        _ => null,
    };

    // ── characteristics ─────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tokens))]
    public async Task ACardThatCreatesIt_MakesThePredefinedToken(string name)
    {
        var token = PredefinedToken.Named(name);
        var maker = Maker(name);
        var t = maker is { } m
            ? LiveTable.Create(new Seat(Hand: [m.Card], Battlefield: m.Lands), new Seat())
            : LiveTable.Create(new Seat(Hand: ["Plains"]), new Seat());
        CardSnapshotDto? seen = null;
        var count = 0;

        void Read()
        {
            var made = On(t.Alice, token);
            count = made.Count;
            if (made.Count > 0) seen = Snapshot(t, made[0]);
        }

        await t.RunAsync(t.InMain(
            () =>
            {
                if (maker is { } c) return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, c.Card));
                Make(t, token);
                return PlayPlains(t);
            },
            () =>
            {
                Read();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        count.Should().Be(maker?.Count ?? 1);
        HasTheCharacteristicsOf(seen!, token);
    }

    private static void HasTheCharacteristicsOf(CardSnapshotDto seen, PredefinedToken token)
    {
        seen.Name.Should().Be(token.TokenName);
        seen.ManaCost.Should().BeEmpty("a token has no mana cost (CR 111.3)");
        seen.ManaValue.Should().Be(0);
        seen.Colors.Should().Equal(token.Colors.Select(c => c.ToString()), $"CR {token.Rule}: the colors of a {token.Name} token");
        seen.Supertypes.Should().BeEmpty();
        seen.Types.Should().Equal(token.Type.ToString());
        seen.Subtypes.Should().Equal(token.Subtypes.Select(s => s.ToString()));
        seen.Power.Should().Be(token.Size?.Power);
        seen.Toughness.Should().Be(token.Size?.Toughness);
        if (token == PredefinedToken.Treasure || token == PredefinedToken.Gold)
            seen.ProducedManaColors.Should().Be("WUBRG");
        else if (token == PredefinedToken.Powerstone)
            seen.ProducedManaColors.Should().Be("C");
        else if (token.AbilityText.Length == 0)
            seen.Abilities.Should().BeEmpty($"CR {token.Rule}: a {token.Name} token has no ability");
        else
            seen.Abilities.Should().ContainSingle().Which.Description.Should().Be(token.AbilityText);
    }

    // ── the ability ─────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(TokensWithAnAbility))]
    public async Task ItsAbility_ThroughTheFacade_PaysItsCostAndDoesItsEffect(string name)
    {
        var token = PredefinedToken.Named(name);
        var t = LiveTable.Create(
            new Seat(Hand: ["Mountain", "Plains"], Battlefield: ["Mayhem Devil", "Wastes", "Wastes"], Library: ["Forest"]),
            new Seat());
        var devilSeesIt = token.SacrificesItself;
        Permanent? made = null, creature = null;
        var hand = 0;
        var pool = "";

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, token);
                if (token == PredefinedToken.Map) creature = MakeCreature(t, t.Alice);
                if (ReadsTheTopCard(token)) PutOnTop(t.Alice, "Forest");
                if (token == PredefinedToken.Lander) FindTheForest(t);
                return PlayPlains(t);
            },
            () =>
            {
                made = On(t.Alice, token).Single();
                hand = t.Alice.Zones.Hand.GetCards().Count();
                return Activate(made);
            },
            () =>
            {
                pool = t.Alice.ManaPool.ToString();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        AssertEffect(token, t.Alice, hand, pool, creature);
        if (token == PredefinedToken.Powerstone)
        {
            made!.Zone.Should().Be(ZoneType.Battlefield);
            made.IsTapped.Should().BeTrue();
        }
        else if (!token.SacrificesItself)
        {
            made!.Zone.Should().Be(ZoneType.Battlefield, "its cost sacrifices nothing");
            made.IsTapped.Should().BeFalse();
        }
        else
        {
            Anywhere(t, made!).Should().BeFalse("a sacrificed token ceases to exist (CR 111.7)");
        }
        t.Bob.LifeTotal.Should().Be(devilSeesIt ? 19 : 20, "Mayhem Devil sees a sacrifice paid as a cost (CR 701.21a)");
    }

    private static void AssertEffect(PredefinedToken token, Player you, int handBefore, string pool, Permanent? creature)
    {
        var hand = you.Zones.Hand.GetCards().ToList();
        if (token == PredefinedToken.Treasure || token == PredefinedToken.Gold) pool.Should().Contain("G", "one mana of the colour chosen");
        else if (token == PredefinedToken.Powerstone) pool.Should().Contain("C", "one colorless mana (CR 106.1b)");
        else if (token == PredefinedToken.Food) you.LifeTotal.Should().Be(23);
        else if (token == PredefinedToken.Clue || token == PredefinedToken.Shard) hand.Should().HaveCount(handBefore + 1);
        else if (token == PredefinedToken.Blood)
        {
            hand.Should().HaveCount(handBefore, "one card discarded as a cost, one drawn");
            you.Zones.Graveyard.GetCards().Should().ContainSingle(c => c.Name == "Mountain");
        }
        else if (token == PredefinedToken.Junk)
        {
            var exiled = you.Zones.Exile.GetCards().Should().ContainSingle("the top card of the library is exiled").Subject;
            exiled.Name.Should().BeOneOf("Forest", "Island");
            hand.Should().HaveCount(handBefore);
        }
        else if (token == PredefinedToken.Incubator)
        {
            // CR 111.10i, 701.27a, 712.8e — its back face is up: a Phyrexian artifact creature.
            var phyrexian = you.Zones.Battlefield.GetCards().OfType<Permanent>().Where(p => p.IsToken && p.UpBackFace is not null)
                .Should().ContainSingle("the Incubator transformed").Subject;
            phyrexian.Name.Should().Be("Phyrexian Token");
            phyrexian.CardTypes.Should().BeEquivalentTo([CardType.Artifact, CardType.Creature]);
            phyrexian.Subtypes.Should().Equal(CardSubtype.Phyrexian);
            (phyrexian.GetEffectivePower(), phyrexian.GetEffectiveToughness()).Should().Be((IncubatorCounters, IncubatorCounters),
                "a 0/0 with the +1/+1 counters it entered with (CR 701.53a, 122.1a)");
            hand.Should().HaveCount(handBefore);
        }
        else if (token == PredefinedToken.Lander)
        {
            var land = you.Zones.Battlefield.GetCards().OfType<Permanent>()
                .Where(c => c.Name is "Forest" or "Island").Should().ContainSingle("a basic land card is put onto the battlefield").Subject;
            land.IsTapped.Should().BeTrue("it is put onto the battlefield tapped");
            hand.Should().HaveCount(handBefore);
        }
        else
        {
            token.Should().Be(PredefinedToken.Map);
            hand.Should().Contain(c => c.Name == "Forest", "a land revealed by explore goes to hand (CR 701.44a)");
            creature!.Zone.Should().Be(ZoneType.Battlefield);
        }
    }

    /// <summary>The Lander's search has its player choose the Forest of the
    /// basic land cards in the library.</summary>
    private static void FindTheForest(LiveTable t)
    {
        t.PreferTargets.Add(t.In(t.Alice, ZoneType.Library, "Forest").InstanceId);
    }

    /// <summary>The Map's explore reveals the top card of the library and the
    /// Junk exiles it: the test puts a Forest there.</summary>
    private static bool ReadsTheTopCard(PredefinedToken token) => token == PredefinedToken.Map || token == PredefinedToken.Junk;

    // ── a token doubler ─────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tokens))]
    public async Task ATokenDoubler_MakesTwiceAsMany(string name)
    {
        var token = PredefinedToken.Named(name);
        var maker = Maker(name);
        string[] lands = maker?.Lands ?? [];
        var t = LiveTable.Create(
            new Seat(Hand: maker is { } h ? [h.Card] : ["Plains"], Battlefield: [.. lands, "Parallel Lives"]), new Seat());

        await t.RunAsync(t.InMain(() =>
        {
            if (maker is { } c) return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, c.Card));
            Make(t, token);
            return PlayPlains(t);
        }));

        t.Problems.Should().BeEmpty();
        On(t.Alice, token).Should().HaveCount(2 * (maker?.Count ?? 1), "twice that many tokens are created (CR 614.1a)");
    }

    /// <summary>Anointed Procession doubles the tokens its controller creates,
    /// and no one else's: Get Lost's Maps are its target's controller's.</summary>
    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 2)]
    public async Task AnointedProcession_DoublesOnlyItsControllersTokens(bool creatorHasIt, int maps)
    {
        string[] procession = ["Anointed Procession"];
        var t = LiveTable.Create(
            new Seat(Hand: ["Get Lost"], Battlefield: ["Plains", "Wastes", .. creatorHasIt ? [] : procession]),
            new Seat(Battlefield: ["Memnite", .. creatorHasIt ? procession : []]));
        t.PreferTargets.Add(t.In(t.Bob, ZoneType.Battlefield, "Memnite").InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Get Lost"))));

        t.Problems.Should().BeEmpty();
        On(t.Bob, PredefinedToken.Map).Should().HaveCount(maps);
        On(t.Alice, PredefinedToken.Map).Should().BeEmpty();
    }

    // ── copies ──────────────────────────────────────────────────────────

    public static TheoryData<string> ArtifactTokens()
    {
        var data = new TheoryData<string>();
        foreach (var token in PredefinedToken.All.Where(p => p.Type == CardType.Artifact && p.BackFace is null)) data.Add(token.Name);
        return data;
    }

    /// <summary>Saheeli's -2: an artifact becomes a copy of the token until
    /// end of turn (CR 707.2). The copy is a card, so it is sacrificed to the
    /// graveyard and the token it copied stays.</summary>
    [Theory]
    [MemberData(nameof(ArtifactTokens))]
    public async Task ACopyOfIt_HasItsCharacteristicsAndAbility_AndPaysWithItself(string name)
    {
        var token = PredefinedToken.Named(name);
        var t = LiveTable.Create(
            new Seat(Hand: ["Mountain"],
                Battlefield: ["Saheeli, Sublime Artificer", "Ornithopter", "Wastes", "Wastes"], Library: ["Forest"]),
            new Seat());
        Permanent? original = null, copy = null, creature = null;
        CardSnapshotDto? seen = null;
        var hand = 0;
        var pool = "";
        var copiedName = "";

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, token);
                if (token == PredefinedToken.Map) creature = MakeCreature(t, t.Alice);
                if (ReadsTheTopCard(token)) PutOnTop(t.Alice, "Forest");
                if (token == PredefinedToken.Lander) FindTheForest(t);
                original = On(t.Alice, token).Single();
                copy = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
                t.TargetOrder.Enqueue(copy.InstanceId);
                t.TargetOrder.Enqueue(original.InstanceId);
                // Pass: the next prompt is built with the token on the battlefield.
                return null;
            },
            () =>
            {
                var saheeli = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Saheeli, Sublime Artificer");
                return new ActivateLoyaltyAbilityCommand(saheeli.InstanceId,
                    saheeli.EffectiveAbilities.OfType<LoyaltyAbility>().Single(l => l.LoyaltyChange == -2).Id);
            },
            () =>
            {
                seen = Snapshot(t, copy!);
                copiedName = copy!.GetEffectiveName();
                hand = t.Alice.Zones.Hand.GetCards().Count();
                return Activate(copy!);
            },
            () =>
            {
                pool = t.Alice.ManaPool.ToString();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        // The name is read from the layers: the snapshot still shows a copy's
        // printed name (LayerIssues.CopyNameAndTypes).
        copiedName.Should().Be(token.TokenName);
        seen!.Subtypes.Should().Equal(token.Subtype.ToString());
        seen.Colors.Should().BeEmpty();
        seen.Types.Should().Equal("Artifact");
        AssertEffect(token, t.Alice, hand, pool, creature);
        original!.Zone.Should().Be(ZoneType.Battlefield, "the copy's ability pays with the copy, not the token it copies");
        original.IsTapped.Should().BeFalse();
        if (token == PredefinedToken.Powerstone) copy!.IsTapped.Should().BeTrue();
        else copy!.Zone.Should().Be(ZoneType.Graveyard, "the copy is a card: sacrificed, it stays in the graveyard");
    }

    /// <summary>The Shard is an enchantment and no card the engine plays in
    /// full copies one, so the engine's one copy effect is put on an
    /// enchantment here (CR 707.2).</summary>
    [Fact]
    public async Task ACopyOfAShard_HasItsAbility_AndPaysWithItself()
    {
        var token = PredefinedToken.Shard;
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Leyline of Sanctity", "Wastes", "Wastes", "Wastes"], Library: ["Forest"]), new Seat());
        Permanent? original = null, copy = null;
        var hand = 0;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, token);
                original = On(t.Alice, token).Single();
                copy = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Leyline of Sanctity");
                CopyCharacteristicsEffect.RegisterCopy(original.ActiveEffects!, copy, original,
                    abilityRebind: CopyCharacteristicsEffect.DefaultAbilityRebind);
                return new ActivateManaAbilityCommand(
                    t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Wastes").InstanceId, "C");
            },
            () =>
            {
                hand = t.Alice.Zones.Hand.GetCards().Count();
                return Activate(copy!);
            }));

        t.Problems.Should().BeEmpty();
        AssertEffect(token, t.Alice, hand, "", creature: null);
        copy!.Zone.Should().Be(ZoneType.Graveyard, "the copy is a card: sacrificed, it stays in the graveyard");
        original!.Zone.Should().Be(ZoneType.Battlefield);
    }

    // ── leaving the battlefield ─────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tokens))]
    public async Task Bounced_ItCeasesToExist(string name)
    {
        var token = PredefinedToken.Named(name);
        var t = LiveTable.Create(new Seat(Hand: ["Boomerang"], Battlefield: ["Island", "Island"]), new Seat());
        Permanent? made = null;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, token);
                made = On(t.Alice, token).Single();
                t.PreferTargets.Add(made.InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Boomerang"));
            }));

        t.Problems.Should().BeEmpty();
        Anywhere(t, made!).Should().BeFalse("a token in a zone other than the battlefield ceases to exist (CR 111.7)");
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public async Task ExiledToReturn_ItDoesNotComeBack(string name)
    {
        var token = PredefinedToken.Named(name);
        var t = LiveTable.Create(
            new Seat(Hand: ["Felidar Guardian"], Battlefield: ["Plains", "Wastes", "Wastes", "Wastes"]), new Seat());
        Permanent? made = null;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, token);
                made = On(t.Alice, token).Single();
                t.PreferTargets.Add(made.InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Felidar Guardian"));
            }));

        t.Problems.Should().BeEmpty();
        Anywhere(t, made!).Should().BeFalse("a token that has left the battlefield can't come back (CR 111.8)");
        On(t.Alice, token).Should().BeEmpty();
    }

    /// <summary>The same for a creature token that Eldrazi Displacer exiles and
    /// would return at once.</summary>
    [Fact]
    public async Task ACreatureTokenThatEldraziDisplacerExiles_DoesNotComeBack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Plains"], Battlefield: ["Eldrazi Displacer", "Wastes", "Wastes", "Wastes"]), new Seat());
        Permanent? made = null;

        await t.RunAsync(t.InMain(
            () =>
            {
                made = MakeCreature(t, t.Bob);
                t.PreferTargets.Add(made.InstanceId);
                return PlayPlains(t);
            },
            () => Activate((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Eldrazi Displacer"))));

        t.Problems.Should().BeEmpty();
        made.Should().NotBeNull();
        Anywhere(t, made!).Should().BeFalse("a token that has left the battlefield can't come back (CR 111.8)");
    }

    // ── a third player ──────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tokens))]
    public async Task AtThreeSeats_TheThirdPlayersTokenIsTheirs(string name)
    {
        var token = PredefinedToken.Named(name);
        using var game = new Majik.TestSupport.TestGame(carol: new(Deck: ["Forest", "Island"]));
        var carol = game.Carol;
        game.SetTurn(carol);
        var made = Create(token, carol, game.Services.Zones).Single();
        made.Controller.Should().Be(carol);
        made.Owner.Should().Be(carol, "the player who creates a token is its owner (CR 111.2)");
        var creature = TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec("Bear", 2, 2, Colors: [ManaColor.Green]), carol, game.Services.Zones);
        game.AddMana(carol, "2");
        var card = game.Place(carol, "Mountain", ZoneType.Hand);
        var hand = carol.Zones.Hand.GetCards().Count();
        if (token.AbilityText.Length == 0)
        {
            // CR 111.10d — a Walker has no ability: it is the third player's creature.
            game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty();
            game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
            return;
        }

        var activated = made.Abilities.OfType<IManaAbility>().FirstOrDefault() is { } mana
            ? await game.ActAsync(carol, new Majik.Core.Players.Agents.PriorityAction.ActivateManaAbility(made,
                made.Abilities.OfType<IManaAbility>().Last()))
            : await ActivateAsync(game, carol, made, creature, card);
        activated.Should().BeTrue();
        var pool = carol.ManaPool.ToString();
        await game.ResolveAsync();
        game.CheckStateBasedActions();

        if (token.MakesMana && token != PredefinedToken.Powerstone) pool.Should().Contain("G");
        else AssertEffect(token, carol, hand, pool.Length == 0 ? "1" : pool, creature);
        game.Alice.LifeTotal.Should().Be(20);
        game.Bob.LifeTotal.Should().Be(20);
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    private static Task<bool> ActivateAsync(
        Majik.TestSupport.TestGame game, Player carol, Permanent made, Permanent creature, ICard discard)
    {
        var ability = made.Abilities.OfType<ActivatedAbility>().Single();
        if (ability.Costs.OfType<Majik.Core.Costs.IChooseCardToDiscardCost>().FirstOrDefault() is { } cost)
            cost.Target = discard;
        return ability.TargetRequests.Count > 0
            ? game.ActivateAsync(carol, ability, creature)
            : game.ActivateAsync(carol, ability);
    }

    // ── a new controller (CR 602.2, 605.3a) ─────────────────────────────

    /// <summary>#4942 — the token's ability is activated by the player who
    /// controls the token now, not the one who created it: Zealous Conscripts
    /// takes Bob's token for the turn, and Alice pays with it and gets its
    /// effect (CR 602.2: only an object's controller can activate its
    /// ability; a control change is CR 613.1b).</summary>
    [Theory]
    [MemberData(nameof(TokensWithAnAbility))]
    public async Task UnderANewController_ItsAbilityIsTheirs(string name)
    {
        var token = PredefinedToken.Named(name);
        var t = LiveTable.Create(
            new Seat(Hand: ["Zealous Conscripts", "Mountain"],
                Battlefield: ["Mountain", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes", "Wastes"], Library: ["Forest"]),
            new Seat());
        Permanent? made = null, creature = null;
        Player? controller = null;
        var hand = 0;
        var pool = "";
        var bobsHand = t.Bob.Zones.Hand.GetCards().Count();

        await t.RunAsync(t.InMain(
            () =>
            {
                made = Create(token, t.Bob, t.Facade.Zones).Single();
                if (token == PredefinedToken.Map) creature = MakeCreature(t, t.Alice);
                if (ReadsTheTopCard(token)) PutOnTop(t.Alice, "Forest");
                if (token == PredefinedToken.Lander) FindTheForest(t);
                t.TargetOrder.Enqueue(made.InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Zealous Conscripts"));
            },
            () =>
            {
                controller = made!.Controller;
                hand = t.Alice.Zones.Hand.GetCards().Count();
                if (creature is not null) t.TargetOrder.Enqueue(creature.InstanceId);
                return Activate(made);
            },
            () =>
            {
                pool = t.Alice.ManaPool.ToString();
                return null;
            }));

        t.Problems.Should().BeEmpty();
        controller.Should().Be(t.Alice, "Zealous Conscripts gained control of it");
        // The Incubator is not sacrificed: transformed by Alice, it is Bob's again after her turn.
        if (token == PredefinedToken.Incubator) made!.UpBackFace.Should().NotBeNull("its new controller transformed it");
        else AssertEffect(token, t.Alice, hand, pool, creature);
        t.Bob.Zones.Hand.GetCards().Should().HaveCount(bobsHand, "its effect is not Bob's");
        t.Bob.Zones.Exile.GetCards().Should().BeEmpty();
        t.Bob.Zones.Battlefield.GetCards().Where(c => c != made).Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20);
        if (token == PredefinedToken.Powerstone) made!.IsTapped.Should().BeTrue();
        else if (!token.SacrificesItself) made!.Zone.Should().Be(ZoneType.Battlefield);
        else Anywhere(t, made!).Should().BeFalse("its new controller sacrificed it");
    }

    // ── a copy of a creature (CR 707.2) ─────────────────────────────────

    /// <summary>#4942 — a noncreature token that becomes a copy of a creature
    /// has that creature's power and toughness: Niko's Shard as a copy of
    /// Grizzly Bears is a 2/2 creature and does not die (CR 704.5f).</summary>
    [Fact]
    public async Task AShardThatBecomesACopyOfACreature_HasItsPowerAndToughness()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Niko, Light of Hope", "Grizzly Bears", "Wastes", "Wastes"]), new Seat());
        var niko = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Niko, Light of Hope");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        Permanent? shard = null;
        CardSnapshotDto? seen = null;
        var name = "";
        var zone = ZoneType.Library;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, PredefinedToken.Shard);
                shard = On(t.Alice, PredefinedToken.Shard).Single();
                t.PreferTargets.Add(bears.InstanceId);
                return new ActivateManaAbilityCommand(
                    t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Wastes").InstanceId, "C");
            },
            () => new ActivateAbilityCommand(niko.InstanceId, niko.EffectiveAbilities.OfType<ActivatedAbility>().Single().Id),
            () =>
            {
                zone = shard!.Zone;
                name = shard.GetEffectiveName();
                if (zone == ZoneType.Battlefield) seen = Snapshot(t, shard);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        zone.Should().Be(ZoneType.Battlefield, "a 2/2 is not put into the graveyard for 0 toughness");
        name.Should().Be("Grizzly Bears");
        seen!.Types.Should().Equal("Creature");
        seen.Subtypes.Should().Equal("Bear");
        (seen.Power, seen.Toughness).Should().Be((2, 2));
        shard!.IsToken.Should().BeTrue("a copy of a card is still a token (CR 707.2: that is not a copiable value)");
    }

    // ── Junk (CR 111.10t) ───────────────────────────────────────────────

    /// <summary>"You may play that card this turn": a land is played and a
    /// spell is cast from exile (CR 305.1, 601.2), through the facade.</summary>
    [Theory]
    [InlineData("Forest")]
    [InlineData("Grizzly Bears")]
    public async Task TheCardAJunkExiles_IsPlayedThatTurn(string name)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Forest", "Forest"], Library: [name]), new Seat());
        var top = t.In(t.Alice, ZoneType.Library, name);
        bool? offered = null;

        await t.RunAsync(t.InMain(
            () => MakeAJunk(t, name),
            () => Activate(On(t.Alice, PredefinedToken.Junk).Single()),
            () =>
            {
                offered = Offered(t, top);
                if (top is Land) return new PlayLandCommand(top.InstanceId);
                var exile = t.Prompts[^1].LegalActions!.CastOptions!.Single(o => o.CardInstanceId == top.InstanceId).Id;
                return new CastSpellCommand(top.InstanceId, [], null, null, exile);
            }));

        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("the facade offers the play from exile");
        top.Zone.Should().Be(ZoneType.Battlefield);
        top.Controller.Should().Be(t.Alice);
    }

    /// <summary>The permission ends with the turn (CR 514.2): on its player's
    /// next turn the card is still in exile and is not offered.</summary>
    [Theory]
    [InlineData("Forest")]
    [InlineData("Grizzly Bears")]
    public async Task TheCardAJunkExiles_IsNotOfferedOnALaterTurn(string name)
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Forest", "Forest"], Library: [name]), new Seat());
        var top = t.In(t.Alice, ZoneType.Library, name);
        bool? thatTurn = null, later = null;
        var first = t.InMain(
            () => MakeAJunk(t, name),
            () => Activate(On(t.Alice, PredefinedToken.Junk).Single()),
            () =>
            {
                thatTurn = Offered(t, top);
                return null;
            });
        var second = t.InMain(() =>
        {
            later = Offered(t, top);
            return null;
        });

        await t.RunAsync(p => t.Facade.CurrentTurn == 1 ? first(p) : second(p), maxTurns: 3);

        t.Problems.Should().BeEmpty();
        thatTurn.Should().BeTrue("the control: it is offered in the turn the Junk exiled it");
        later.Should().BeFalse();
        top.Zone.Should().Be(ZoneType.Exile);
    }

    /// <summary>A Junk, with the named card on top of the library. Tapping a
    /// Forest for mana keeps priority: the next prompt offers the Junk.</summary>
    private static GameCommand MakeAJunk(LiveTable t, string top)
    {
        Make(t, PredefinedToken.Junk);
        PutOnTop(t.Alice, top);
        return new ActivateManaAbilityCommand(t.In(t.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G");
    }

    private static bool Offered(LiveTable t, ICard card)
    {
        var legal = t.Prompts[^1].LegalActions!;
        return legal.PlayableLandIds.Contains(card.InstanceId) || legal.CastableCardIds.Contains(card.InstanceId);
    }

    /// <summary>"Activate only as a sorcery" (CR 307.5, 602.5d): in its
    /// controller's draw step the facade does not offer it and says why; in
    /// the main phase it does.</summary>
    [Fact]
    public async Task AJunk_IsOfferedOnlyAsASorcery()
    {
        var t = LiveTable.Create(new Seat(Library: ["Forest"]), new Seat());
        Permanent? junk = null;
        string? inTheDrawStep = null;
        bool? offeredInTheDrawStep = null, offeredInMain = null;
        var make = t.InStep(Majik.Core.StateMachine.StepStateType.Upkeep, () =>
        {
            Make(t, PredefinedToken.Junk);
            junk = On(t.Alice, PredefinedToken.Junk).Single();
            return null;
        });
        var read = t.InStep(Majik.Core.StateMachine.StepStateType.Draw, () =>
        {
            var legal = t.Prompts[^1].LegalActions!;
            offeredInTheDrawStep = legal.ActivatableAbilities.Any(a => a.PermanentInstanceId == junk!.InstanceId);
            inTheDrawStep = legal.UnavailableAbilities?.SingleOrDefault(u => u.PermanentInstanceId == junk!.InstanceId)?.Reason;
            return null;
        });
        var main = t.InMain(() =>
        {
            offeredInMain = t.Prompts[^1].LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == junk!.InstanceId);
            return null;
        });

        await t.RunAsync(p => make(p) ?? read(p) ?? main(p));

        t.Problems.Should().BeEmpty();
        offeredInTheDrawStep.Should().BeFalse();
        inTheDrawStep.Should().Be("Only as a sorcery");
        offeredInMain.Should().BeTrue();
    }

    // ── Lander (CR 111.10u) ─────────────────────────────────────────────

    /// <summary>Only a basic land card is found (CR 205.4a); with none, the
    /// library is still searched and nothing enters (CR 701.23b).</summary>
    [Theory]
    [InlineData("Grizzly Bears")]
    [InlineData("Steam Vents")]
    public async Task ALander_FindsNoCardThatIsNotABasicLand(string name)
    {
        using var game = new Majik.TestSupport.TestGame(new(Deck: [name, name, name]));
        game.SetTurn(game.Alice);
        var lander = TokenFactory.CreatePredefined(PredefinedToken.Lander, game.Alice, zones: game.Services.Zones).Single();
        game.AddMana(game.Alice, "2");

        (await game.ActivateAsync(game.Alice, lander.Abilities.OfType<ActivatedAbility>().Single())).Should().BeTrue();
        await game.ResolveAsync();

        game.Alice.Zones.Battlefield.GetCards().Should().BeEmpty("the Lander is sacrificed and no card is found");
        game.Alice.Zones.Library.GetCards().Should().HaveCount(3);
    }

    // ── Powerstone's restriction (CR 111.10h) ───────────────────────────

    // ── the Incubator (CR 111.10i, 701.53, 701.27) ──────────────────────

    /// <summary>Each face through the facade: an Incubator artifact with the
    /// counters it entered with and no power or toughness, then a colorless
    /// Phyrexian artifact creature named Phyrexian Token with no ability and
    /// mana value 0, the same object with the same counters (CR 712.18).</summary>
    [Fact]
    public async Task AnIncubator_HasOneFaceUp_ThenTheOther()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Plains"], Battlefield: ["Wastes", "Wastes"]), new Seat());
        Permanent? made = null;
        CardSnapshotDto? front = null, back = null;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, PredefinedToken.Incubator);
                return PlayPlains(t);
            },
            () =>
            {
                made = On(t.Alice, PredefinedToken.Incubator).Single();
                front = Snapshot(t, made);
                return Activate(made);
            },
            () =>
            {
                back = Snapshot(t, made!);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        HasTheCharacteristicsOf(front!, PredefinedToken.Incubator);
        front!.Counters.Should().Contain("+1/+1", IncubatorCounters);
        back!.InstanceId.Should().Be(front.InstanceId, "a permanent that transforms is the same object (CR 712.18)");
        back.Name.Should().Be("Phyrexian Token");
        back.Types.Should().BeEquivalentTo(["Artifact", "Creature"]);
        back.Subtypes.Should().Equal("Phyrexian");
        back.Colors.Should().BeEmpty();
        back.ManaCost.Should().BeEmpty();
        back.ManaValue.Should().Be(0);
        (back.Power, back.Toughness).Should().Be((IncubatorCounters, IncubatorCounters));
        back.Counters.Should().Contain("+1/+1", IncubatorCounters);
        back.Abilities.Should().BeEmpty("the transform ability is the front face's (CR 712.8e)");
    }

    /// <summary>CR 701.27f — activated twice, it transforms once: the second
    /// ability to resolve does nothing, because the token has transformed
    /// since that ability went on the stack.</summary>
    [Fact]
    public async Task AnIncubator_ActivatedTwiceInResponse_TransformsOnce()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Plains"], Battlefield: ["Wastes", "Wastes", "Wastes", "Wastes"]), new Seat());
        Permanent? made = null;
        var activations = 0;

        await t.RunAsync(_ =>
        {
            if (!t.AliceTurn || !t.IsMain) return null;
            if (made is null)
            {
                Make(t, PredefinedToken.Incubator);
                made = On(t.Alice, PredefinedToken.Incubator).Single();
                return PlayPlains(t);
            }
            // The second is activated with the first on the stack.
            if (activations < 2 && t.StackCount == activations && made.UpBackFace is null)
            {
                activations++;
                return Activate(made);
            }
            return null;
        });

        t.Problems.Should().BeEmpty();
        activations.Should().Be(2);
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsTapped && p.Name is "Wastes" or "Plains")
            .Should().Be(4, "both activations were paid for");
        made!.MdfcState!.TransformCount.Should().Be(1);
        made.UpBackFace.Should().NotBeNull("it is still a Phyrexian");
    }

    /// <summary>An Incubator with no counter transforms into a 0/0, which is
    /// put into its owner's graveyard and ceases to exist (CR 704.5f, 111.7).</summary>
    [Fact]
    public async Task AnIncubatorWithNoCounters_TransformsIntoACreatureThatDies()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Plains"], Battlefield: ["Wastes", "Wastes"]), new Seat());
        Permanent? made = null;

        await t.RunAsync(t.InMain(
            () =>
            {
                made = TokenFactory.CreatePredefined(PredefinedToken.Incubator, t.Alice, zones: t.Facade.Zones).Single();
                return PlayPlains(t);
            },
            () => Activate(made!)));

        t.Problems.Should().BeEmpty();
        Anywhere(t, made!).Should().BeFalse();
    }

    /// <summary>The Phyrexian is a creature its controller has controlled
    /// since the Incubator entered (CR 302.6): it attacks on their next turn
    /// and deals damage equal to its counters.</summary>
    [Fact]
    public async Task ThePhyrexianAnIncubatorBecomes_Attacks()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Plains"], Battlefield: ["Wastes", "Wastes"]), new Seat());
        Permanent? made = null;
        bool? sickTheTurnItEntered = null;
        var main = t.InMain(
            () =>
            {
                Make(t, PredefinedToken.Incubator);
                made = On(t.Alice, PredefinedToken.Incubator).Single();
                return PlayPlains(t);
            },
            () => Activate(made!),
            () =>
            {
                sickTheTurnItEntered = Snapshot(t, made!).SummoningSickness;
                return null;
            });

        await t.RunAsync(
            p =>
            {
                var command = main(p);
                if (sickTheTurnItEntered is not null && t.Attack.Count == 0 && !Snapshot(t, made!).SummoningSickness)
                    t.Attack.Add(made!.InstanceId);
                return command;
            },
            bob: null, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        sickTheTurnItEntered.Should().BeTrue("the token came under Alice's control this turn (CR 302.6)");
        t.Bob.LifeTotal.Should().Be(20 - IncubatorCounters);
        made!.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>A token doubler makes two Incubators, each with the counters
    /// (CR 614.1a, 701.53a).</summary>
    [Fact]
    public async Task ADoubledIncubate_GivesEachIncubatorItsCounters()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Plains"], Battlefield: ["Parallel Lives"]), new Seat());

        await t.RunAsync(t.InMain(() =>
        {
            Make(t, PredefinedToken.Incubator);
            return PlayPlains(t);
        }));

        t.Problems.Should().BeEmpty();
        On(t.Alice, PredefinedToken.Incubator).Should().HaveCount(2).And.OnlyContain(p =>
            p.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne) == IncubatorCounters);
    }

    /// <summary>A permanent that is not double-faced and becomes a copy of an
    /// Incubator has the front face's ability, and transforming it does
    /// nothing (CR 701.27c).</summary>
    [Fact]
    public async Task ACopyOfAnIncubator_DoesNotTransform()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Saheeli, Sublime Artificer", "Ornithopter", "Wastes", "Wastes"]), new Seat());
        Permanent? original = null, copy = null;
        var copiedName = "";

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, PredefinedToken.Incubator);
                original = On(t.Alice, PredefinedToken.Incubator).Single();
                copy = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Ornithopter");
                t.TargetOrder.Enqueue(copy.InstanceId);
                t.TargetOrder.Enqueue(original.InstanceId);
                return null;
            },
            () =>
            {
                var saheeli = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Saheeli, Sublime Artificer");
                return new ActivateLoyaltyAbilityCommand(saheeli.InstanceId,
                    saheeli.EffectiveAbilities.OfType<LoyaltyAbility>().Single(l => l.LoyaltyChange == -2).Id);
            },
            () =>
            {
                copiedName = copy!.GetEffectiveName();
                return Activate(copy!);
            }));

        t.Problems.Should().BeEmpty();
        copiedName.Should().Be("Incubator");
        t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.Name == "Wastes" && p.IsTapped)
            .Should().Be(2, "the copy's ability was activated and paid for");
        copy!.Zone.Should().Be(ZoneType.Battlefield);
        copy.UpBackFace.Should().BeNull();
        original!.UpBackFace.Should().BeNull("the copy's ability is the copy's, and the copy has one face");
        original.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task PowerstoneMana_CastsNoNonartifactSpell_ButPaysForAnArtifactAndAnAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Grizzly Bears", "Mind Stone"], Battlefield: ["Forest"]), new Seat());
        var bearsOffered = true;
        var stoneCast = false;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, PredefinedToken.Powerstone);
                return new ActivateManaAbilityCommand(t.In(t.Alice, ZoneType.Battlefield, "Forest").InstanceId, "G");
            },
            () => new ActivateManaAbilityCommand(On(t.Alice, PredefinedToken.Powerstone).Single().InstanceId, "C"),
            () =>
            {
                // {1}{G} with {G} and the Powerstone's {C} floating: not castable.
                bearsOffered = t.Prompts[^1].LegalActions?.CastableCardIds?
                    .Contains(t.In(t.Alice, ZoneType.Hand, "Grizzly Bears").InstanceId) == true;
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Mind Stone"));
            },
            () =>
            {
                stoneCast = t.Alice.Zones.Battlefield.GetCards().Any(c => c.Name == "Mind Stone");
                return null;
            }));

        t.Problems.Should().BeEmpty();
        bearsOffered.Should().BeFalse("Powerstone mana can't be spent to cast a nonartifact spell");
        stoneCast.Should().BeTrue("an artifact spell may be cast with it");
    }

    [Fact]
    public async Task PowerstoneMana_PaysForAnActivatedAbility()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Wastes"]), new Seat());
        var hand = 0;

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, PredefinedToken.Powerstone);
                Make(t, PredefinedToken.Clue);
                return new ActivateManaAbilityCommand(t.In(t.Alice, ZoneType.Battlefield, "Wastes").InstanceId, "C");
            },
            () => new ActivateManaAbilityCommand(On(t.Alice, PredefinedToken.Powerstone).Single().InstanceId, "C"),
            () =>
            {
                hand = t.Alice.Zones.Hand.GetCards().Count();
                return Activate(On(t.Alice, PredefinedToken.Clue).Single());
            }));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(hand + 1, "an ability may be paid with it");
    }

    // ── the harness ─────────────────────────────────────────────────────

    /// <summary>Creates the token through the family's one creator: the
    /// position a card's "create a … token" leaves.</summary>
    private static void Make(LiveTable t, PredefinedToken token) => Create(token, t.Alice, t.Facade.Zones);

    /// <summary>The +1/+1 counters the family's Incubator enters with: it is
    /// made by incubating (CR 701.53a).</summary>
    private const int IncubatorCounters = 3;

    private static IReadOnlyList<Permanent> Create(PredefinedToken token, Player player, Majik.Core.Services.ZoneService zones) =>
        TokenFactory.CreatePredefined(token, player, zones: zones,
            plusOneCounters: token == PredefinedToken.Incubator ? IncubatorCounters : 0);

    /// <summary>A land drop keeps priority and the next prompt offers what the
    /// token just made can do.</summary>
    private static GameCommand PlayPlains(LiveTable t) =>
        new PlayLandCommand(t.In(t.Alice, ZoneType.Hand, "Plains").InstanceId);

    private static Permanent MakeCreature(LiveTable t, Player player) =>
        TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec("Bear", 2, 2, Colors: [ManaColor.Green]), player, t.Facade.Zones);

    private static void PutOnTop(Player player, string name)
    {
        var card = player.Zones.Library.GetCards().First(c => c.Name == name);
        player.Zones.Library.RemoveCard(card);
        ((Zone)player.Zones.Library).InsertCardAt(0, card);
    }

    private static GameCommand Activate(Permanent permanent)
    {
        var mana = permanent.EffectiveAbilities.OfType<IManaAbility>().ToList();
        return mana.Count > 0
            ? new ActivateManaAbilityCommand(permanent.InstanceId,
                mana.Any(m => m.ManaGenerated.ToString().Contains('G')) ? "G" : "C")
            : new ActivateAbilityCommand(permanent.InstanceId,
                permanent.EffectiveAbilities.OfType<ActivatedAbility>().Single().Id);
    }

    private static List<Permanent> On(Player player, PredefinedToken token) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.IsToken && c.Name == token.TokenName).ToList();

    private static bool Anywhere(LiveTable t, ICard card) =>
        new[] { t.Alice, t.Bob }.Any(p => new[]
        {
            ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Hand, ZoneType.Library, ZoneType.Exile,
        }.Any(z => p.Zones.GetZone(z).GetCards().Contains(card)));

    private static CardSnapshotDto Snapshot(LiveTable t, ICard card) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == card.InstanceId);
}
