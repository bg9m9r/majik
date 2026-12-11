using FluentAssertions;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Rules;

/// <summary>CR 310, 506 to 510. Combat against a Siege, and the card type Battle where types are counted or named.</summary>
public sealed class SiegeCombatTests
{
    private const string Gobakhan = "Invasion of Gobakhan // Lightshield Array";

    // CR 702.19b, 120.3f, 120.3h: the excess goes to the Battle, not to its protector, and all of it gains life.
    [Fact]
    public async Task TrampleAndLifelinkOverABlocker_RemoveDefenseAndGainLife()
    {
        using var game = new TestGame(alice: new(Deck: ["Plains"]));
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var attacker = game.Place(game.Alice, new Creature("Trampler", "", 4, 4));
        attacker.AddAbility(new Majik.Core.Abilities.KeywordAbility("Trample", attacker, game.Alice));
        attacker.AddAbility(new Majik.Core.Abilities.KeywordAbility("Lifelink", attacker, game.Alice));
        var blocker = game.Place(game.Bob, new Creature("Blocker", "", 0, 2));
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new(attacker, siege)]));
        game.Script(game.Bob).QueueBlockers(new BlockPlan([new(blocker, attacker)]));
        var (alice, bob) = (game.Alice.LifeTotal, game.Bob.LifeTotal);

        await game.RunTurnAsync(game.Alice);

        blocker.Zone.Should().Be(ZoneType.Graveyard);
        siege.Counters.Count(CounterType.Defense).Should().Be(1);
        game.Bob.LifeTotal.Should().Be(bob);
        game.Alice.LifeTotal.Should().Be(alice + 4);
    }

    // CR 506.4, 704.5x: the Siege leaves combat with its controller, its new protector doesn't join it.
    [Fact]
    public async Task AControlChangeDuringCombatEndsTheAttack_AndTheNewProtectorIsNoDefendingPlayer()
    {
        using var game = new TestGame(carol: new(), dave: new());
        game.Script(game.Alice).QueueChoice(_ => [game.Bob]);
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var attacker = game.Place(game.Alice, new Creature("Attacker", "", 2, 2));
        var combat = game.Game.BeginCombat(game.Alice);
        combat.DeclareAttackers([new(attacker, siege)]);

        siege.ChangeController(game.Bob);
        game.Script(game.Bob).QueueChoice(_ => [game.Carol]);
        game.CheckStateBasedActions();

        siege.BattleProtectorId.Should().Be(game.Carol.Id);
        combat.IsAttacking(attacker).Should().BeTrue();
        combat.DefenderOf(attacker).Should().BeNull();
        combat.DefendingPlayerOf(attacker).Should().BeSameAs(game.Bob);
    }

    // CR 205.2a: battle is a card type, so Emrakul counts it.
    [Fact]
    public void ASiegeInTheGraveyardCountsAsACardType()
    {
        using var game = new TestGame();
        var emrakul = EmrakulThePromisedEndFactory.Create(game.Alice);
        game.Place(game.Alice, Gobakhan, ZoneType.Graveyard);
        game.Place(game.Alice, "Grizzly Bears", ZoneType.Graveyard);

        CostReduction.GetEffectiveCost(emrakul, game.Alice).Generic.Should().Be(11);
    }

    // CR 702.16a: Serra's Emissary can name battle.
    [Fact]
    public void ProtectionFromBattlesIsProtectionFromABattle()
    {
        using var game = new TestGame();
        var siege = game.Place(game.Alice, Gobakhan, ZoneType.Graveyard);
        var creature = game.Place(game.Bob, new Creature("Protected", "", 1, 1));
        creature.AddAbility(new Majik.Core.Abilities.ProtectionAbility(
            SerrasEmissaryFactory.PluralQuality(CardType.Battle)));

        Protection.HasProtectionFromCardType(creature, CardType.Battle).Should().BeTrue();
        Protection.IsProtectedFrom(creature, siege).Should().BeTrue();
        Protection.IsProtectedFrom(creature, game.Place(game.Alice, "Grizzly Bears")).Should().BeFalse();
    }

    // CR 115.4: "any target" includes a Battle, when the target is chosen and when the spell resolves.
    [Theory]
    [InlineData("Electrolyze", "1UR", 1)]
    [InlineData("Lightning Helix", "RW", 0)]
    [InlineData("Shock", "R", 1)]
    [InlineData("Fire // Ice", "1R", 1)]
    [InlineData("Prismari Charm", "UR", 2)]
    public async Task AnyTargetDamageSpellsHitASiege(string spell, string mana, int defense)
    {
        using var game = new TestGame(bob: new(Deck: ["Plains", "Plains"]));
        var siege = (Battle)await game.EnterAsync(game.Alice, Gobakhan);
        var card = game.Place(game.Bob, spell, ZoneType.Hand);
        game.AddMana(game.Bob, mana);
        if (spell == "Prismari Charm") game.Script(game.Bob).QueueMode(1);
        // CR 310.11b: Helix removes the last counter, and the offer that follows is declined.
        if (defense == 0) game.Script(game.Alice).QueueYesNo(false);

        (await game.CastAsync(game.Bob, card, siege)).Should().BeTrue();
        await game.ResolveAsync();

        siege.Counters.Count(CounterType.Defense).Should().Be(defense);
    }

    [Theory]
    [InlineData("Phlage, Titan of Fire's Fury")]
    [InlineData("Ugin, the Spirit Dragon")]
    [InlineData("Blighted Gorge")]
    [InlineData("Walking Ballista")]
    [InlineData("Inferno Titan")]
    public async Task AnyTargetAbilitiesOfferASiege(string source)
    {
        using var game = new TestGame();
        var siege = await game.EnterAsync(game.Alice, Gobakhan);
        var card = game.Place(game.Bob, source);

        var requests = card.Abilities.OfType<Majik.Core.Abilities.TriggeredAbility>().SelectMany(a => a.TargetRequests ?? [])
            .Concat(card.Abilities.OfType<Majik.Core.Abilities.ActivatedAbility>().SelectMany(a => a.TargetRequests ?? []))
            .Concat(card.Abilities.OfType<Majik.Core.Abilities.LoyaltyAbility>().SelectMany(a => a.TargetRequests ?? []))
            .Where(r => r.Description.Contains("any target")).ToList();

        requests.Should().NotBeEmpty();
        foreach (var request in requests) Majik.Core.Targeting.TargetEvaluator.Candidates(request.Spec, game.Context(),
                new Majik.Core.Targeting.TargetChooser(game.Bob, card)).Should().Contain(siege);
    }
}
