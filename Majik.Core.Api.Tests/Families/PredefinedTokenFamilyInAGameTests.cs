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
/// #4889 — the mechanism proof of each predefined token (CR 111.10), one for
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
        foreach (var token in PredefinedToken.All) data.Add(token.Name);
        return data;
    }

    /// <summary>A card that makes the token, the lands that cast it and how
    /// many it makes. No card in the engine makes a Powerstone.</summary>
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
            var made = On(t.Alice, name);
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
        seen.Name.Should().Be(token.Name);
        seen.ManaCost.Should().BeEmpty("a token has no mana cost (CR 111.3)");
        seen.ManaValue.Should().Be(0);
        seen.Colors.Should().BeEmpty($"CR {token.Rule}: a {token.Name} token is colorless");
        seen.Supertypes.Should().BeEmpty();
        seen.Types.Should().Equal(token.Type.ToString());
        seen.Subtypes.Should().Equal(token.Subtype.ToString());
        seen.Power.Should().BeNull();
        if (token == PredefinedToken.Treasure)
            seen.ProducedManaColors.Should().Be("WUBRG");
        else if (token == PredefinedToken.Powerstone)
            seen.ProducedManaColors.Should().Be("C");
        else
            seen.Abilities.Should().ContainSingle().Which.Description.Should().Be(token.AbilityText);
    }

    // ── the ability ─────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tokens))]
    public async Task ItsAbility_ThroughTheFacade_PaysItsCostAndDoesItsEffect(string name)
    {
        var token = PredefinedToken.Named(name);
        var t = LiveTable.Create(
            new Seat(Hand: ["Mountain", "Plains"], Battlefield: ["Mayhem Devil", "Wastes", "Wastes"], Library: ["Forest"]),
            new Seat());
        var devilSeesIt = token != PredefinedToken.Powerstone;
        Permanent? made = null, creature = null;
        var hand = 0;
        var pool = "";

        await t.RunAsync(t.InMain(
            () =>
            {
                Make(t, token);
                if (token == PredefinedToken.Map)
                {
                    creature = MakeCreature(t, t.Alice);
                    PutOnTop(t.Alice, "Forest");
                }
                return PlayPlains(t);
            },
            () =>
            {
                made = On(t.Alice, name).Single();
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
        else
        {
            Anywhere(t, made!).Should().BeFalse("a sacrificed token ceases to exist (CR 111.7)");
        }
        t.Bob.LifeTotal.Should().Be(devilSeesIt ? 19 : 20, "Mayhem Devil sees a sacrifice paid as a cost (CR 701.21a)");
    }

    private static void AssertEffect(PredefinedToken token, Player you, int handBefore, string pool, Permanent? creature)
    {
        var hand = you.Zones.Hand.GetCards().ToList();
        if (token == PredefinedToken.Treasure) pool.Should().Contain("G", "one mana of the colour chosen");
        else if (token == PredefinedToken.Powerstone) pool.Should().Contain("C", "one colorless mana (CR 106.1b)");
        else if (token == PredefinedToken.Food) you.LifeTotal.Should().Be(23);
        else if (token == PredefinedToken.Clue || token == PredefinedToken.Shard) hand.Should().HaveCount(handBefore + 1);
        else if (token == PredefinedToken.Blood)
        {
            hand.Should().HaveCount(handBefore, "one card discarded as a cost, one drawn");
            you.Zones.Graveyard.GetCards().Should().ContainSingle(c => c.Name == "Mountain");
        }
        else
        {
            hand.Should().Contain(c => c.Name == "Forest", "a land revealed by explore goes to hand (CR 701.44a)");
            creature!.Zone.Should().Be(ZoneType.Battlefield);
        }
    }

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
        On(t.Alice, name).Should().HaveCount(2 * (maker?.Count ?? 1), "twice that many tokens are created (CR 614.1a)");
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
        On(t.Bob, "Map").Should().HaveCount(maps);
        On(t.Alice, "Map").Should().BeEmpty();
    }

    // ── copies ──────────────────────────────────────────────────────────

    public static TheoryData<string> ArtifactTokens()
    {
        var data = new TheoryData<string>();
        foreach (var token in PredefinedToken.All.Where(p => p.Type == CardType.Artifact)) data.Add(token.Name);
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
                if (token == PredefinedToken.Map)
                {
                    creature = MakeCreature(t, t.Alice);
                    PutOnTop(t.Alice, "Forest");
                }
                original = On(t.Alice, name).Single();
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
        copiedName.Should().Be(name);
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
                original = On(t.Alice, token.Name).Single();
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
                made = On(t.Alice, name).Single();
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
                made = On(t.Alice, name).Single();
                t.PreferTargets.Add(made.InstanceId);
                return LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Felidar Guardian"));
            }));

        t.Problems.Should().BeEmpty();
        Anywhere(t, made!).Should().BeFalse("a token that has left the battlefield can't come back (CR 111.8)");
        On(t.Alice, name).Should().BeEmpty();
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
        var made = TokenFactory.CreatePredefined(token, carol, zones: game.Services.Zones).Single();
        made.Controller.Should().Be(carol);
        made.Owner.Should().Be(carol, "the player who creates a token is its owner (CR 111.2)");
        var creature = TokenFactory.CreateOnBattlefield(
            new TokenFactory.TokenSpec("Bear", 2, 2, Colors: [ManaColor.Green]), carol, game.Services.Zones);
        game.AddMana(carol, "2");
        var card = game.Place(carol, "Mountain", ZoneType.Hand);
        var hand = carol.Zones.Hand.GetCards().Count();

        var activated = made.Abilities.OfType<IManaAbility>().FirstOrDefault() is { } mana
            ? await game.ActAsync(carol, new Majik.Core.Players.Agents.PriorityAction.ActivateManaAbility(made,
                made.Abilities.OfType<IManaAbility>().Last()))
            : await ActivateAsync(game, carol, made, creature, card);
        activated.Should().BeTrue();
        var pool = carol.ManaPool.ToString();
        await game.ResolveAsync();
        game.CheckStateBasedActions();

        if (token == PredefinedToken.Treasure) pool.Should().Contain("G");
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

    // ── Powerstone's restriction (CR 111.10h) ───────────────────────────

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
            () => new ActivateManaAbilityCommand(On(t.Alice, "Powerstone").Single().InstanceId, "C"),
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
            () => new ActivateManaAbilityCommand(On(t.Alice, "Powerstone").Single().InstanceId, "C"),
            () =>
            {
                hand = t.Alice.Zones.Hand.GetCards().Count();
                return Activate(On(t.Alice, "Clue").Single());
            }));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Hand.GetCards().Should().HaveCount(hand + 1, "an ability may be paid with it");
    }

    // ── the harness ─────────────────────────────────────────────────────

    /// <summary>Creates the token through the family's one creator: the
    /// position a card's "create a … token" leaves.</summary>
    private static void Make(LiveTable t, PredefinedToken token) =>
        TokenFactory.CreatePredefined(token, t.Alice, zones: t.Facade.Zones);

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

    private static List<Permanent> On(Player player, string name) =>
        player.Zones.Battlefield.GetCards().OfType<Permanent>().Where(c => c.Name == name).ToList();

    private static bool Anywhere(LiveTable t, ICard card) =>
        new[] { t.Alice, t.Bob }.Any(p => new[]
        {
            ZoneType.Battlefield, ZoneType.Graveyard, ZoneType.Hand, ZoneType.Library, ZoneType.Exile,
        }.Any(z => p.Zones.GetZone(z).GetCards().Contains(card)));

    private static CardSnapshotDto Snapshot(LiveTable t, ICard card) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(p => p.Battlefield.Cards)
            .Single(c => c.InstanceId == card.InstanceId);
}
