using FluentAssertions;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #4927 — the lines printed beside an amass, adapt, populate or exert line a
/// family proves, on cards that are fully proved once these are: the keyword
/// of a creature that amasses or adapts, and the exert line with its linked
/// "When you do" (CR 701.43d, 607.2h), which is one printed line and not the
/// family's whole-line shape.
/// </summary>
public sealed class LinesBesideArmyTokenAndExertInAGameTests
{
    private static readonly string[] Library = Enumerable.Repeat("Wastes", 20).ToArray();

    private static TestGame Game() => new(new TestSeat(Deck: Library), new TestSeat(Deck: Library));

    private static int Printed(string? number) => int.Parse(number!, System.Globalization.CultureInfo.InvariantCulture);

    private static CardEntity Row(string name) => EmbeddedCardRepository.Shared.GetByName(name)!;

    private static void Attack(TestGame game, params Permanent[] attackers) =>
        game.Script(game.Alice).QueueAttackers(new CombatPlan(attackers.Select(a => new AttackerDeclaration(a, game.Bob)).ToList()));

    private static void Block(TestGame game, Permanent attacker, params Permanent[] blockers) =>
        game.Script(game.Bob).QueueBlockers(new BlockPlan(blockers.Select(b => new BlockerDeclaration(b, attacker)).ToList()));

    // ── Keywords beside a family line ───────────────────────────────────

    /// <summary>CR 702.9b — a creature with flying can't be blocked except by
    /// creatures with flying or reach.</summary>
    [Theory]
    [ExpectsContainedFault]
    [Validates("Aeromunculus", 1)]
    [Validates("Aven Eternal", 1)]
    [Validates("Dunland Crebain", 1)]
    [Validates("Tah-Crop Elite", 1)]
    [InlineData("Aeromunculus")]
    [InlineData("Aven Eternal")]
    [InlineData("Dunland Crebain")]
    [InlineData("Tah-Crop Elite")]
    public async Task AFlyer_IsBlockedByAFlyer_AndNotByACreatureWithout(string name)
    {
        var power = Printed(Row(name).Power);
        foreach (var blockerName in new[] { "Grizzly Bears", "Wind Drake" })
        {
            using var game = Game();
            var card = (Creature)game.Place(game.Alice, name);
            var blocker = (Creature)game.Place(game.Bob, blockerName);
            Attack(game, card);
            if (card.Abilities.OfType<Majik.Core.Keywords.ExertAsItAttacksAbility>().Any()) game.Script(game.Alice).QueueYesNo(false);
            Block(game, card, blocker);

            await game.RunTurnAsync(game.Alice, turn: 2);

            var flies = blockerName == "Wind Drake";
            game.Bob.LifeTotal.Should().Be(flies ? 20 : 20 - power,
                flies ? $"a creature with flying blocks {name}" : $"{name} has flying: a creature without flying or reach can't block it");
        }
    }

    /// <summary>CR 702.7b — a creature with first strike deals its combat
    /// damage before a creature without.</summary>
    [Fact]
    [Validates("Grim Initiate", 1)]
    public async Task GrimInitiate_FirstStrike_KillsItsBlockerBeforeItDealsDamage()
    {
        using var game = Game();
        var initiate = (Creature)game.Place(game.Alice, "Grim Initiate");
        var blocker = (Creature)game.Place(game.Bob, "Mons's Goblin Raiders");
        Attack(game, initiate);
        Block(game, initiate, blocker);

        await game.RunTurnAsync(game.Alice, turn: 2);

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        initiate.Zone.Should().Be(ZoneType.Battlefield, "the 1/1 blocker died in the first-strike damage step and dealt none");
    }

    /// <summary>CR 702.111b — a creature with menace can't be blocked except
    /// by two or more creatures.</summary>
    [Theory]
    [ExpectsContainedFault]
    [Validates("Khenra Scrapper", 1)]
    [InlineData("Khenra Scrapper")]
    public async Task ACreatureWithMenace_IsBlockedByTwo_AndNotByOne(string name)
    {
        var power = Printed(Row(name).Power);
        foreach (var two in new[] { false, true })
        {
            using var game = Game();
            var card = (Creature)game.Place(game.Alice, name);
            var first = (Creature)game.Place(game.Bob, "Grizzly Bears");
            var second = (Creature)game.Place(game.Bob, "Grizzly Bears");
            Attack(game, card);
            game.Script(game.Alice).QueueYesNo(false);
            if (two) Block(game, card, first, second); else Block(game, card, first);

            await game.RunTurnAsync(game.Alice, turn: 2);

            game.Bob.LifeTotal.Should().Be(two ? 20 : 20 - power,
                two ? $"two creatures block {name}" : $"{name} has menace: one creature can't block it");
        }
    }

    /// <summary>CR 702.19b — a creature with trample assigns the damage beyond
    /// lethal to the player it attacks.</summary>
    [Theory]
    [Validates("Nef-Crop Entangler", 1)]
    [InlineData("Nef-Crop Entangler")]
    public async Task ACreatureWithTrample_AssignsTheRestToThePlayer(string name)
    {
        var power = Printed(Row(name).Power);
        using var game = Game();
        var card = (Creature)game.Place(game.Alice, name);
        var blocker = (Creature)game.Place(game.Bob, "Mons's Goblin Raiders");
        Attack(game, card);
        game.Script(game.Alice).QueueYesNo(false);
        Block(game, card, blocker);

        await game.RunTurnAsync(game.Alice, turn: 2);

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        game.Bob.LifeTotal.Should().Be(20 - (power - 1), "lethal damage to the 1/1, the rest to the player");
    }

    // ── "You may exert this creature as it attacks. When you do, ..." ───

    /// <summary>What the creature is as it deals its combat damage.</summary>
    private sealed record AsItDealsDamage(int Power, int Toughness, bool HasKeyword);

    private static async Task<(TestGame Game, Creature Card, AsItDealsDamage? Seen, List<KeywordActionEvent> Actions)> AttackAlone(
        string name, bool exert, string? keyword)
    {
        var game = Game();
        var card = (Creature)game.Place(game.Alice, name);
        var actions = game.Record<KeywordActionEvent>();
        AsItDealsDamage? seen = null;
        game.Services.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
        {
            if (ReferenceEquals(e.SourceCard, card))
                seen = new(card.Power, card.Toughness, keyword is not null && Majik.Core.Combat.CombatAbilities.HasKeyword(card, keyword));
        });
        Attack(game, card);
        game.Script(game.Alice).QueueYesNo(exert);
        await game.RunTurnAsync(game.Alice, turn: 2);
        return (game, card, seen, actions);
    }

    /// <summary>CR 701.43d, 607.2h — the linked ability triggers only when the
    /// creature was exerted, and gives it the printed bonus until end of turn.</summary>
    [Theory]
    [Validates("Bitterblade Warrior", 1)]
    [Validates("Emberhorn Minotaur", 1)]
    [Validates("Glory-Bound Initiate", 1)]
    [Validates("Gust Walker", 1)]
    [Validates("Hooded Brawler", 1)]
    [Validates("Khenra Scrapper", 2)]
    [Validates("Nef-Crop Entangler", 2)]
    [Validates("Rhet-Crop Spearmaster", 1)]
    [InlineData("Bitterblade Warrior", 1, 0, "Deathtouch")]
    [InlineData("Emberhorn Minotaur", 1, 1, "Menace")]
    [InlineData("Glory-Bound Initiate", 1, 3, "Lifelink")]
    [InlineData("Gust Walker", 1, 1, "Flying")]
    [InlineData("Hooded Brawler", 2, 2, null)]
    [InlineData("Khenra Scrapper", 2, 0, null)]
    [InlineData("Nef-Crop Entangler", 1, 2, null)]
    [InlineData("Rhet-Crop Spearmaster", 1, 0, "First strike")]
    public async Task ExertedAsItAttacks_ItGetsThePrintedBonusUntilEndOfTurn(string name, int power, int toughness, string? keyword)
    {
        var (basePower, baseToughness) = (Printed(Row(name).Power), Printed(Row(name).Toughness));

        var (game, card, seen, actions) = await AttackAlone(name, exert: true, keyword);
        using (game)
        {
            actions.Select(e => (e.Action, e.Player, e.Objects.Single())).Should().Equal((F.Exert, game.Alice, (ICard)card));
            seen.Should().Be(new AsItDealsDamage(basePower + power, baseToughness + toughness, keyword is not null),
                $"{name} was exerted: it gets +{power}/+{toughness}{(keyword is null ? "" : " and gains " + keyword)}");
            game.Bob.LifeTotal.Should().Be(20 - basePower - power);
            if (keyword == "Lifelink") game.Alice.LifeTotal.Should().Be(20 + basePower + power);
            // "Until end of turn" (CR 514.2).
            (card.Power, card.Toughness).Should().Be((basePower, baseToughness));
            if (keyword is not null && !Row(name).ScryfallKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase))
                Majik.Core.Combat.CombatAbilities.HasKeyword(card, keyword).Should().BeFalse();
            // CR 701.43a — exerted: it stays tapped through her next untap step.
            await game.RunTurnAsync(game.Bob, turn: 3);
            await game.RunTurnAsync(game.Alice, turn: 4);
            card.IsTapped.Should().BeTrue();
        }

        (game, card, seen, actions) = await AttackAlone(name, exert: false, keyword);
        using (game)
        {
            actions.Should().BeEmpty();
            seen.Should().Be(new AsItDealsDamage(basePower, baseToughness,
                keyword is not null && Row(name).ScryfallKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase)),
                $"{name} was not exerted: the linked ability does not trigger");
            game.Bob.LifeTotal.Should().Be(20 - basePower);
            await game.RunTurnAsync(game.Bob, turn: 3);
            await game.RunTurnAsync(game.Alice, turn: 4);
            card.IsTapped.Should().BeFalse();
        }
    }

    /// <summary>Tah-Crop Elite: "When you do, creatures you control get +1/+1
    /// until end of turn" — the ones she controls as it resolves, itself too.</summary>
    [Fact]
    [Validates("Tah-Crop Elite", 2)]
    public async Task TahCropElite_Exerted_HerCreaturesGetPlusOnePlusOneUntilEndOfTurn()
    {
        foreach (var exert in new[] { true, false })
        {
            using var game = Game();
            var elite = (Creature)game.Place(game.Alice, "Tah-Crop Elite");
            var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
            var theirs = (Creature)game.Place(game.Bob, "Grizzly Bears");
            var actions = game.Record<KeywordActionEvent>();
            (int, int, int)? powers = null;
            game.Services.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
            {
                if (ReferenceEquals(e.SourceCard, elite)) powers = (elite.Power, bears.Power, theirs.Power);
            });
            Attack(game, elite, bears);
            game.Script(game.Alice).QueueYesNo(exert);

            await game.RunTurnAsync(game.Alice, turn: 2);

            actions.Count(e => e.Action == F.Exert).Should().Be(exert ? 1 : 0);
            powers.Should().Be(exert ? (3, 3, 2) : (2, 2, 2));
            game.Bob.LifeTotal.Should().Be(exert ? 14 : 16);
            (elite.Power, elite.Toughness, bears.Power, bears.Toughness).Should().Be((2, 2, 2, 2), "until end of turn");
        }
    }

    /// <summary>Watchful Naga: "When you do, draw a card."</summary>
    [Fact]
    [Validates("Watchful Naga", 1)]
    public async Task WatchfulNaga_Exerted_ItsControllerDrawsACard()
    {
        foreach (var exert in new[] { true, false })
        {
            var (game, naga, _, actions) = await AttackAlone("Watchful Naga", exert, keyword: null);
            using (game)
            {
                actions.Count(e => e.Action == F.Exert).Should().Be(exert ? 1 : 0);
                // Her turn's own draw, and the linked ability's.
                game.Alice.Zones.Hand.GetCards().Should().HaveCount(exert ? 2 : 1);
                game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
                game.Bob.LifeTotal.Should().Be(18);
                naga.IsTapped.Should().BeTrue();
            }
        }
    }

    /// <summary>Ahn-Crop Champion: "When you do, untap all other creatures you
    /// control" — the ones that attacked with it, and not itself.</summary>
    [Fact]
    [Validates("Ahn-Crop Champion", 1)]
    public async Task AhnCropChampion_Exerted_HerOtherCreaturesUntap()
    {
        foreach (var exert in new[] { true, false })
        {
            using var game = Game();
            var champion = (Creature)game.Place(game.Alice, "Ahn-Crop Champion");
            var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
            var theirs = (Creature)game.Place(game.Bob, "Grizzly Bears");
            using (game.Game.EnterScope()) Majik.Core.Primitives.Fx.Tap(theirs, game.Bob);
            var actions = game.Record<KeywordActionEvent>();
            Attack(game, champion, bears);
            game.Script(game.Alice).QueueYesNo(exert);

            await game.RunTurnAsync(game.Alice, turn: 2);

            actions.Count(e => e.Action == F.Exert).Should().Be(exert ? 1 : 0);
            game.Bob.LifeTotal.Should().Be(14, "both attacked");
            champion.IsTapped.Should().BeTrue("\"all other creatures\"");
            bears.IsTapped.Should().Be(!exert);
            theirs.IsTapped.Should().BeTrue("\"you control\"");
        }
    }

    // ── Glorybringer and Combat Celebrant ───────────────────────────────

    /// <summary>CR 702.9b, 702.10b — "Flying, haste".</summary>
    [Fact]
    [ExpectsContainedFault]
    [Validates("Glorybringer", 1)]
    public async Task Glorybringer_FliesAndAttacksTheTurnItEnters()
    {
        using var game = Game();
        var blocker = (Creature)game.Place(game.Bob, "Grizzly Bears");
        for (var i = 0; i < 5; i++) game.Place(game.Alice, "Mountain");
        var dragon = (Creature)game.Place(game.Alice, "Glorybringer", ZoneType.Hand);
        game.Script(game.Alice).QueuePriorityAt(Majik.Core.StateMachine.StepStateType.PreCombatMain,
            _ => new PriorityAction.CastSpell(dragon, []));
        Attack(game, dragon);
        game.Script(game.Alice).QueueYesNo(false);
        Block(game, dragon, blocker);

        await game.RunTurnAsync(game.Alice, turn: 2);

        dragon.Zone.Should().Be(ZoneType.Battlefield);
        game.Bob.LifeTotal.Should().Be(16, "haste: it attacked this turn; flying: the Bears can't block it");
    }

    /// <summary>CR 701.43d, 115.1 — Glorybringer: "When you do, it deals 4
    /// damage to target non-Dragon creature an opponent controls." A Dragon
    /// and her own creatures are no targets; the Dragon is the source.</summary>
    [Fact]
    [Validates("Glorybringer", 2)]
    public async Task Glorybringer_Exerted_DealsFourDamageToTargetNonDragonCreatureAnOpponentControls()
    {
        foreach (var exert in new[] { true, false })
        {
            using var game = Game();
            var dragon = (Creature)game.Place(game.Alice, "Glorybringer");
            var hers = (Creature)game.Place(game.Alice, "Hill Giant");
            var theirs = (Creature)game.Place(game.Bob, "Hill Giant");
            var theirDragon = (Creature)game.Place(game.Bob, "Shivan Dragon");
            var actions = game.Record<KeywordActionEvent>();
            var damage = game.Record<DamageDealtEvent>();
            Attack(game, dragon);
            game.Script(game.Alice).QueueYesNo(exert);
            if (exert) game.Script(game.Alice).QueueTargets([theirs]);

            await game.RunTurnAsync(game.Alice, turn: 2);

            actions.Count(e => e.Action == F.Exert).Should().Be(exert ? 1 : 0);
            theirs.Zone.Should().Be(exert ? ZoneType.Graveyard : ZoneType.Battlefield);
            damage.Where(e => e is not CombatDamageDealtEvent).Select(e => (e.SourceCard, e.TargetCard, e.Amount))
                .Should().Equal(exert ? [((ICard?)dragon, (ICard?)theirs, 4)] : []);
            game.Bob.LifeTotal.Should().Be(16, "it attacked and was not blocked");
            if (exert)
            {
                var asked = game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle().Subject;
                using var scope = game.Game.EnterScope();
                (asked.CandidateGatherer?.Invoke(game.Context(game.Alice)) ?? asked.LegalCandidates).Should().Equal(
                    [theirs], "\"non-Dragon creature an opponent controls\": not her Giant, not their Dragon");
            }
            _ = (hers, theirDragon);
        }
    }

    /// <summary>CR 701.43d, 506.1 — Combat Celebrant: exerted as it attacks,
    /// her other creatures untap and there is another combat phase, in which
    /// it is not offered again ("if this creature hasn't been exerted this
    /// turn").</summary>
    [Fact]
    [Validates("Combat Celebrant", 1)]
    public async Task CombatCelebrant_Exerted_UntapsTheOthers_AndThereIsAnotherCombat_OnceATurn()
    {
        using var game = Game();
        var celebrant = (Creature)game.Place(game.Alice, "Combat Celebrant");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var actions = game.Record<KeywordActionEvent>();
        // In the second combat it attacks again, untapped by hand between the
        // two, and she is not asked: only one answer is queued.
        var combats = 0;
        game.Services.EventBus.Subscribe<Majik.Core.Events.StepStartedEvent>(e =>
        {
            if (e.StepType != Majik.Core.StateMachine.StepStateType.BeginningOfCombat) return;
            if (++combats == 2) Majik.Core.Primitives.Fx.Untap(celebrant);
        });
        Attack(game, celebrant, bears);
        Attack(game, celebrant, bears);
        game.Script(game.Alice).QueueYesNo(true);

        await game.RunTurnAsync(game.Alice, turn: 2);

        combats.Should().Be(2, "after this phase, there is an additional combat phase");
        actions.Count(e => e.Action == F.Exert).Should().Be(1, "it was exerted this turn: not offered in the second combat");
        game.Bob.LifeTotal.Should().Be(20 - 2 * (4 + 2), "the Bears untapped and attacked in both combats");

        // Declined, nothing happens beyond the attack.
        using var declined = Game();
        var second = (Creature)declined.Place(declined.Alice, "Combat Celebrant");
        var others = (Creature)declined.Place(declined.Alice, "Grizzly Bears");
        Attack(declined, second, others);
        declined.Script(declined.Alice).QueueYesNo(false);
        await declined.RunTurnAsync(declined.Alice, turn: 2);
        declined.Bob.LifeTotal.Should().Be(14);
        others.IsTapped.Should().BeTrue();
    }

    // ── "Whenever you exert a creature, ..." (CR 603.2) ─────────────────

    /// <summary>Trueheart Twins: its own exert and another creature's, and
    /// nothing when no creature is exerted.</summary>
    [Theory]
    [Validates("Trueheart Twins", 2)]
    [InlineData(true, false, 20 - 5 - 4)]
    [InlineData(false, true, 20 - 5 - 6)]
    [InlineData(false, false, 20 - 4 - 3)]
    public async Task TruehartTwins_WheneverYouExertACreature_HerCreaturesGetPlusOnePlusZero(bool exertTwins, bool exertBrawler, int bobsLife)
    {
        using var game = Game();
        var twins = (Creature)game.Place(game.Alice, "Trueheart Twins");
        var brawler = (Creature)game.Place(game.Alice, "Hooded Brawler");
        Attack(game, twins, brawler);
        // Asked for each in the order they were declared.
        game.Script(game.Alice).QueueYesNo(exertTwins);
        game.Script(game.Alice).QueueYesNo(exertBrawler);

        await game.RunTurnAsync(game.Alice, turn: 2);

        game.Bob.LifeTotal.Should().Be(bobsLife, "4/4 Twins and 3/2 Brawler (+2/+2 exerted), +1/+0 each when a creature was exerted");
        (twins.Power, twins.Toughness).Should().Be((4, 4), "until end of turn");
    }

    /// <summary>Resolute Survivors: "this creature deals 1 damage to each
    /// opponent and you gain 1 life".</summary>
    [Fact]
    [Validates("Resolute Survivors", 2)]
    public async Task ResoluteSurvivors_WheneverYouExertACreature_DealOneToEachOpponent_AndYouGainOne()
    {
        foreach (var exert in new[] { true, false })
        {
            using var game = Game();
            var survivors = (Creature)game.Place(game.Alice, "Resolute Survivors");
            var damage = game.Record<DamageDealtEvent>();
            Attack(game, survivors);
            game.Script(game.Alice).QueueYesNo(exert);

            await game.RunTurnAsync(game.Alice, turn: 2);

            game.Bob.LifeTotal.Should().Be(exert ? 16 : 17, "3 combat damage, and 1 from the trigger when it was exerted");
            game.Alice.LifeTotal.Should().Be(exert ? 21 : 20);
            damage.Where(e => e is not CombatDamageDealtEvent).Select(e => (e.SourceCard, e.TargetPlayer, e.Amount))
                .Should().Equal(exert ? [((ICard?)survivors, (Player?)game.Bob, 1)] : [], "the creature is the source of the damage");
        }
    }

    /// <summary>Vizier of the True: "tap target creature an opponent
    /// controls" — hers is no legal target.</summary>
    [Fact]
    [Validates("Vizier of the True", 2)]
    public async Task VizierOfTheTrue_WheneverYouExertACreature_TapsTargetCreatureAnOpponentControls()
    {
        foreach (var exert in new[] { true, false })
        {
            using var game = Game();
            var vizier = (Creature)game.Place(game.Alice, "Vizier of the True");
            var hers = (Creature)game.Place(game.Alice, "Grizzly Bears");
            var theirs = (Creature)game.Place(game.Bob, "Grizzly Bears");
            Attack(game, vizier);
            game.Script(game.Alice).QueueYesNo(exert);
            if (exert) game.Script(game.Alice).QueueTargets([theirs]);

            await game.RunTurnAsync(game.Alice, turn: 2);

            theirs.IsTapped.Should().Be(exert);
            hers.IsTapped.Should().BeFalse();
            if (exert)
            {
                var asked = game.Script(game.Alice).TargetRequestsSeen.Should().ContainSingle().Subject;
                using var scope = game.Game.EnterScope();
                (asked.CandidateGatherer?.Invoke(game.Context(game.Alice)) ?? asked.LegalCandidates).Should().Equal([theirs], "\"an opponent controls\"");
            }
        }
    }

    /// <summary>Battlefield Scavenger: "you may discard a card. If you do,
    /// draw a card."</summary>
    [Theory]
    [Validates("Battlefield Scavenger", 2)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task BattlefieldScavenger_WheneverYouExertACreature_YouMayDiscardACard_AndThenDraw(bool exert, bool discard)
    {
        using var game = Game();
        var scavenger = (Creature)game.Place(game.Alice, "Battlefield Scavenger");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var drawn = game.Record<CardDrawnEvent>();
        Attack(game, scavenger);
        game.Script(game.Alice).QueueYesNo(exert);
        if (exert) game.Script(game.Alice).QueueYesNo(discard);
        if (discard) game.Script(game.Alice).QueueFromHand(bolt);

        await game.RunTurnAsync(game.Alice, turn: 2);

        bolt.Zone.Should().Be(discard ? ZoneType.Graveyard : ZoneType.Hand);
        // Her draw step's card, and the one drawn for the discard.
        drawn.Count(e => ReferenceEquals(e.Player, game.Alice)).Should().Be(discard ? 2 : 1);
        game.Alice.Zones.Hand.GetCards().Should().HaveCount(2);
    }

    // ── The other sentence of a two-sentence amass spell ────────────────

    /// <summary>Callous Dismissal: "Return target nonland permanent to its
    /// owner's hand."</summary>
    [Fact]
    [ExpectsContainedFault] // the land offered as a target is refused and reported
    [Validates("Callous Dismissal", 1)]
    public async Task CallousDismissal_ReturnsTargetNonlandPermanentToItsOwnersHand()
    {
        using var game = Game();
        var bears = game.Place(game.Bob, "Grizzly Bears");
        var land = game.Place(game.Bob, "Wastes");
        var spell = game.Place(game.Alice, "Callous Dismissal", ZoneType.Hand);
        game.AddMana(game.Alice, "1U");

        (await game.CastAsync(game.Alice, spell, land)).Should().BeFalse("\"nonland\"");
        (await game.CastAsync(game.Alice, spell, bears)).Should().BeTrue();
        await game.ResolveAsync();

        bears.Zone.Should().Be(ZoneType.Hand);
        game.Bob.Zones.Hand.GetCards().Should().Contain(bears);
        land.Zone.Should().Be(ZoneType.Battlefield);
    }

    /// <summary>Deceive the Messenger: "Target creature gets -3/-0 until end
    /// of turn."</summary>
    [Fact]
    [Validates("Deceive the Messenger", 1)]
    public async Task DeceiveTheMessenger_TargetCreatureGetsMinusThreeMinusZeroUntilEndOfTurn()
    {
        using var game = Game();
        var giant = (Creature)game.Place(game.Bob, "Hill Giant");
        var other = (Creature)game.Place(game.Bob, "Grizzly Bears");
        var spell = game.Place(game.Alice, "Deceive the Messenger", ZoneType.Hand);
        game.AddMana(game.Alice, "U");

        (await game.CastAsync(game.Alice, spell, giant)).Should().BeTrue();
        await game.ResolveAsync();

        (giant.Power, giant.Toughness).Should().Be((0, 3));
        (other.Power, other.Toughness).Should().Be((2, 2));
        await game.RunTurnAsync(game.Alice, turn: 2);
        (giant.Power, giant.Toughness).Should().Be((3, 3), "until end of turn");
    }

    /// <summary>CR 701.6a — "Counter target spell", and "unless its controller
    /// pays {2}" (CR 118.12): paid, the spell resolves.</summary>
    [Theory]
    [Validates("Saruman's Trickery", 1)]
    [Validates("Crush Dissent", 1)]
    [InlineData("Saruman's Trickery", "1UU", false)]
    [InlineData("Crush Dissent", "3U", false)]
    [InlineData("Crush Dissent", "3U", true)]
    public async Task TheCounterspell_CountersTargetSpell_UnlessItsControllerPays(string name, string mana, bool pays)
    {
        using var game = Game();
        var bears = game.Place(game.Bob, "Grizzly Bears", ZoneType.Hand);
        // CR 302.1 — Bob casts his creature on his own turn.
        game.SetTurn(game.Bob);
        game.AddMana(game.Bob, pays ? "1G2" : "1G");
        (await game.CastAsync(game.Bob, bears)).Should().BeTrue();
        var target = game.Services.Stack.GetAll().Single();
        var spell = game.Place(game.Alice, name, ZoneType.Hand);
        game.AddMana(game.Alice, mana);
        if (pays) game.Script(game.Bob).QueueYesNo(true);

        (await game.CastAsync(game.Alice, spell, target)).Should().BeTrue();
        await game.ResolveAsync();

        bears.Zone.Should().Be(pays ? ZoneType.Battlefield : ZoneType.Graveyard,
            pays ? "its controller paid {2}" : "a countered spell is put into its owner's graveyard (CR 701.6a)");
        if (name == "Crush Dissent") game.Bob.ManaPool.Total.Should().Be(0);
    }

    /// <summary>Swarming of Moria: "Create a Treasure token."</summary>
    [Fact]
    [Validates("Swarming of Moria", 1)]
    public async Task SwarmingOfMoria_CreatesATreasureToken()
    {
        using var game = Game();
        var spell = game.Place(game.Alice, "Swarming of Moria", ZoneType.Hand);
        game.AddMana(game.Alice, "2R");

        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        await game.ResolveAsync();

        var treasure = game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Should()
            .ContainSingle(p => p.IsToken && p.Name == "Treasure").Subject;
        game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
        // The predefined token (CR 111.10a): a Treasure artifact with
        // "{T}, Sacrifice this token: Add one mana of any color."
        CurrentTypes.HasType(treasure, Majik.Core.Cards.Types.CardType.Artifact).Should().BeTrue();
        CurrentTypes.HasSubtype(treasure, Majik.Core.Cards.Types.CardSubtype.Treasure).Should().BeTrue();
        treasure.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Should().NotBeEmpty()
            .And.OnlyContain(m => m.CostSacrificesOrDiscards);
    }

    /// <summary>Honor the God-Pharaoh: "As an additional cost to cast this
    /// spell, discard a card." (CR 601.2b, 601.2h) and "Draw two cards. Amass
    /// Zombies 1."</summary>
    [Fact]
    [Validates("Honor the God-Pharaoh", 1)]
    [Validates("Honor the God-Pharaoh", 2)]
    public async Task HonorTheGodPharaoh_CostsADiscard_ThenDrawsTwoAndAmassesZombiesOne()
    {
        using var game = Game();
        var spell = game.Place(game.Alice, "Honor the God-Pharaoh", ZoneType.Hand);
        var actions = game.Record<KeywordActionEvent>();
        game.AddMana(game.Alice, "2R");
        (await game.CastAsync(game.Alice, spell)).Should().BeFalse("with no other card in hand the additional cost can't be paid");
        spell.Zone.Should().Be(ZoneType.Hand);

        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.Script(game.Alice).QueueFromHand(bolt);
        (await game.CastAsync(game.Alice, spell)).Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Graveyard, "discarded as the spell was cast, not as it resolves");
        game.Alice.Zones.Hand.GetCards().Should().BeEmpty();
        await game.ResolveAsync();

        game.Alice.Zones.Hand.GetCards().Should().HaveCount(2);
        var done = actions.Should().ContainSingle(e => e.Action == F.Amass).Subject;
        (done.Player, done.Amount).Should().Be((game.Alice, 1));
        var army = (Permanent)done.Objects.Single();
        (army.Name, army.IsToken, army.Counters.Count(Majik.Core.Counters.CounterType.PlusOnePlusOne)).Should().Be(("Zombie Army", true, 1));
        game.Bob.Zones.Battlefield.GetCards().Should().BeEmpty();
    }

    // ── Arena of Glory ──────────────────────────────────────────────────

    /// <summary>CR 614.1c — "This land enters tapped unless you control a
    /// Mountain": hers, not another player's.</summary>
    [Theory]
    [Validates("Arena of Glory", 1)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task ArenaOfGlory_EntersTappedUnlessYouControlAMountain(bool herMountain, bool theirMountain, bool tapped)
    {
        using var game = Game();
        if (herMountain) game.Place(game.Alice, "Mountain");
        if (theirMountain) game.Place(game.Bob, "Mountain");
        var arena = (Permanent)game.Place(game.Alice, "Arena of Glory", ZoneType.Hand);

        (await game.ActAsync(game.Alice, new PriorityAction.PlayLand(arena))).Should().BeTrue();

        arena.Zone.Should().Be(ZoneType.Battlefield);
        arena.IsTapped.Should().Be(tapped);
    }

    /// <summary>CR 605.1a — "{T}: Add {R}."</summary>
    [Fact]
    [Validates("Arena of Glory", 2)]
    public async Task ArenaOfGlory_TapsForRed()
    {
        using var game = Game();
        var arena = (Permanent)game.Place(game.Alice, "Arena of Glory");
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var actions = game.Record<KeywordActionEvent>();

        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue("{T}: Add {R} pays for it");
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(17);
        arena.IsTapped.Should().BeTrue();
        actions.Should().BeEmpty("the plain ability does not exert it");
        await game.RunTurnAsync(game.Bob, turn: 3);
        await game.RunTurnAsync(game.Alice, turn: 4);
        arena.IsTapped.Should().BeFalse("it was not exerted");
    }

    /// <summary>CR 701.43a, 106.6 — "{R}, {T}, Exert this land: Add {R}{R}. If
    /// any of that mana is spent on a creature spell, it gains haste until end
    /// of turn." The land stays tapped through her next untap step.</summary>
    [Fact]
    [Validates("Arena of Glory", 3)]
    public async Task ArenaOfGlory_ExertedForTwoRed_GivesTheCreatureItPaysForHaste()
    {
        using var game = Game();
        var arena = (Permanent)game.Place(game.Alice, "Arena of Glory");
        var forest = (Permanent)game.Place(game.Alice, "Forest");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var actions = game.Record<KeywordActionEvent>();
        var exert = arena.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Single(a => a.ManaGenerated.TotalValue == 2);

        // The {R} of its cost must be paid (CR 602.2b): with no red mana in
        // her pool it is not activated.
        await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(arena, exert));
        (arena.IsTapped, game.Alice.ManaPool.Total).Should().Be((false, 0));
        actions.Should().BeEmpty();

        game.AddMana(game.Alice, "R");
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(arena, exert))).Should().BeTrue();
        (game.Alice.ManaPool.Red, game.Alice.ManaPool.Total).Should().Be((2, 2), "{R} paid, {R}{R} added");
        arena.IsTapped.Should().BeTrue();
        actions.Select(e => (e.Action, e.Player, e.Objects.Single())).Should().Equal((F.Exert, game.Alice, (ICard)arena));

        // One {R} of it pays the {1} of a creature spell (the Forest its {G}): that creature has haste.
        (await game.CastAsync(game.Alice, bears)).Should().BeTrue();
        await game.ResolveAsync();
        forest.IsTapped.Should().BeTrue();
        game.Alice.ManaPool.Red.Should().Be(1);
        Majik.Core.Combat.CombatAbilities.HasKeyword(bears, "Haste").Should().BeTrue();

        // Until end of turn; and the exerted land stays tapped through her next untap step.
        await game.RunTurnAsync(game.Bob, turn: 3);
        Majik.Core.Combat.CombatAbilities.HasKeyword(bears, "Haste").Should().BeFalse("until end of turn");
        await game.RunTurnAsync(game.Alice, turn: 4);
        arena.IsTapped.Should().BeTrue("an exerted permanent won't untap during your next untap step");
        forest.IsTapped.Should().BeFalse();
        await game.RunTurnAsync(game.Bob, turn: 5);
        await game.RunTurnAsync(game.Alice, turn: 6);
        arena.IsTapped.Should().BeFalse();
    }

    /// <summary>A creature spell paid for with other mana gets no haste, and a
    /// noncreature spell paid for with the exert mana gets nothing.</summary>
    [Fact]
    [Validates("Arena of Glory", 3)]
    public async Task ArenaOfGlory_OnlyTheCreatureItsManaPaysFor_GainsHaste()
    {
        using var game = Game();
        var arena = (Permanent)game.Place(game.Alice, "Arena of Glory");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears", ZoneType.Hand);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        var exert = arena.Abilities.OfType<Majik.Core.Abilities.IManaAbility>().Single(a => a.ManaGenerated.TotalValue == 2);

        // The creature is paid for with other mana before the land is exerted.
        game.AddMana(game.Alice, "1G");
        (await game.CastAsync(game.Alice, bears)).Should().BeTrue();
        await game.ResolveAsync();
        arena.IsTapped.Should().BeFalse();
        Majik.Core.Combat.CombatAbilities.HasKeyword(bears, "Haste").Should().BeFalse("no exert mana was spent on it");

        game.AddMana(game.Alice, "R");
        (await game.ActAsync(game.Alice, new PriorityAction.ActivateManaAbility(arena, exert))).Should().BeTrue();
        (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue();
        await game.ResolveAsync();
        game.Bob.LifeTotal.Should().Be(17);
        Majik.Core.Combat.CombatAbilities.HasKeyword(bears, "Haste").Should().BeFalse("the mana was spent on a noncreature spell");
    }

    // ── Populate on a trigger ───────────────────────────────────────────

    /// <summary>Growing Ranks: "At the beginning of your upkeep, populate."</summary>
    [Fact]
    [Validates("Growing Ranks", 1)]
    public async Task GrowingRanks_PopulatesAtTheBeginningOfItsControllersUpkeep()
    {
        using var game = Game();
        game.Place(game.Alice, "Growing Ranks");
        var alarm = game.Place(game.Alice, "Raise the Alarm", ZoneType.Hand);
        game.AddMana(game.Alice, "1W");
        (await game.CastAsync(game.Alice, alarm)).Should().BeTrue();
        await game.ResolveAsync();
        var actions = game.Record<KeywordActionEvent>();
        int Soldiers() => game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().Count(p => p.IsToken && p.Name == "Soldier");

        // Not in another player's upkeep.
        await game.RunTurnAsync(game.Bob, turn: 2);
        actions.Should().BeEmpty();
        Soldiers().Should().Be(2);

        game.Script(game.Alice).QueueFromBattlefield(tokens => tokens[0]);
        await game.RunTurnAsync(game.Alice, turn: 3);

        actions.Select(e => (e.Action, e.Player)).Should().Equal((F.Populate, game.Alice));
        Soldiers().Should().Be(3, "a copy of one of her creature tokens");
    }
}
