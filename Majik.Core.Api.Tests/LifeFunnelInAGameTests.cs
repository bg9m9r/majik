using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4617: every life change in a game goes through one funnel (Fx.GainLife,
/// Fx.LoseLife, Fx.PayLife and the damage funnel): replacements are offered it
/// (CR 614), "can't" effects stop it (CR 119.7, 119.8) and it is announced once
/// (CR 119.9). No <see cref="LifeChangedEvent"/> was published in a game before,
/// so no "whenever you gain or lose life" ability triggered.
/// </summary>
public sealed class LifeFunnelInAGameTests
{
    private readonly TestGame _game = new();

    private Player Alice => _game.Alice;
    private Player Bob => _game.Bob;

    private async Task CastAndResolve(Player player, string name, string mana, params object[] targets)
    {
        var card = _game.Place(player, name, ZoneType.Hand);
        _game.AddMana(player, mana);
        (await _game.CastAsync(player, card, targets)).Should().BeTrue(
            $"{name} is castable: {string.Join("; ", _game.Script(player).ActionsReversed)}");
        await _game.ResolveAsync();
    }

    /// <summary>A spell that does <paramref name="what"/> on resolution.</summary>
    private async Task Resolve(Player controller, Action what)
    {
        _game.PushSpell(controller, new Majik.Core.Cards.Sorcery("Probe", "{0}"), new Effect("probe", what));
        await _game.ResolveAsync();
    }

    private static int PlusOneCounters(Card card) => ((Permanent)card).Counters.Count(CounterType.PlusOnePlusOne);

    /// <summary>Nobody can lose life (Platinum Emperion's shape; no card in the
    /// pool prints it as an implemented one).</summary>
    private void NobodyCanLoseLife() => _game.Services.Replacements.Register<LifeLossIntent>(
        new LambdaReplacement<LifeLossIntent>((_, _) => true, (_, _) => null, prohibition: true));

    // ── Gain: announced once, and gain abilities trigger (CR 119.3, 119.9) ──

    [Fact]
    public async Task AGain_IsAnnouncedOnce_AndAGainAbilityTriggers()
    {
        _game.Place(Alice, "Soul Warden");
        var pridemate = _game.Place(Alice, "Ajani's Pridemate");
        var changes = _game.Record<LifeChangedEvent>();

        _game.Enter(Alice, "Child of Night");
        await _game.ResolveAsync();

        changes.Should().ContainSingle().Which.Should().Match<LifeChangedEvent>(
            e => e.Player == Alice && e.PreviousLife == 20 && e.NewLife == 21);
        PlusOneCounters(pridemate).Should().Be(1);
    }

    [Theory]
    [InlineData("Marauding Blight-Priest")]
    [InlineData("Cliffhaven Vampire")]
    public async Task WheneverYouGainLife_EachOpponentLosesOne(string watcher)
    {
        _game.Place(Alice, watcher);

        await Resolve(Alice, () => Fx.GainLife(Alice, 4));

        Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task VoiceOfTheBlessed_GetsACounterPerGain()
    {
        var voice = _game.Place(Alice, "Voice of the Blessed");

        await Resolve(Alice, () => { Fx.GainLife(Alice, 4); Fx.GainLife(Alice, 1); });

        PlusOneCounters(voice).Should().Be(2);
    }

    /// <summary>"That much" is each firing's own amount: two gains waiting at
    /// once drain 3 and 5, not the later amount twice or once.</summary>
    [Theory]
    [InlineData("Sanguine Bond")]
    [InlineData("Vito, Thorn of the Dusk Rose")]
    [InlineData("Enduring Tenacity")]
    public async Task TwoGainsAtOnce_EachDrainsItsOwnAmount(string watcher)
    {
        _game.Place(Alice, watcher);
        _game.Script(Alice).QueueTargets([Bob]); // Sanguine Bond asks, once per firing
        _game.Script(Alice).QueueTargets([Bob]);

        await Resolve(Alice, () => { Fx.GainLife(Alice, 3); Fx.GainLife(Alice, 5); });

        Bob.LifeTotal.Should().Be(12);
    }

    [Fact]
    public async Task KavuPredator_GetsThatManyCounters_WhenAnOpponentGainsLife()
    {
        var kavu = _game.Place(Alice, "Kavu Predator");

        await Resolve(Bob, () => { Fx.GainLife(Bob, 2); Fx.GainLife(Bob, 3); });

        PlusOneCounters(kavu).Should().Be(5);
    }

    /// <summary>Placed attached: casting an Aura of this kind is refused (#4191).</summary>
    [Fact]
    public async Task Sunbond_PutsThatManyCountersOnTheEnchantedCreature()
    {
        var creature = (Permanent)_game.Place(Alice, "Child of Night");
        ((Enchantment)_game.Place(Alice, "Sunbond")).AttachTo(creature);

        await Resolve(Alice, () => Fx.GainLife(Alice, 3));

        creature.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(3);
    }

    [Fact]
    public async Task Lifelink_IsOneGain_AnnouncedAfterTheDamage()
    {
        var game = new TestGame(alice: new(Deck: ["Swamp"]));
        var alice = game.Alice;
        var child = (Creature)game.Place(alice, "Child of Night");
        var pridemate = game.Place(alice, "Ajani's Pridemate");
        var seen = new List<GameEvent>();
        game.Services.EventBus.Subscribe<CombatDamageDealtEvent>(seen.Add);
        game.Services.EventBus.Subscribe<LifeChangedEvent>(seen.Add);
        game.Script(alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(child, game.Bob)]));

        await game.RunTurnAsync(alice);

        game.Bob.LifeTotal.Should().Be(18);
        alice.LifeTotal.Should().Be(22);
        seen.OfType<LifeChangedEvent>().Select(e => (e.Player, e.NewLife))
            .Should().BeEquivalentTo(new[] { (game.Bob, 18), (alice, 22) });
        seen[0].Should().BeOfType<CombatDamageDealtEvent>("the client's recap reads the damage, then the life change");
        PlusOneCounters(pridemate).Should().Be(1);
    }

    // ── Loss: damage and life loss are announced, and loss abilities trigger ──

    [Fact]
    public async Task DamageToAPlayer_IsOneLifeLoss_AnnouncedAfterTheDamage()
    {
        var seen = new List<GameEvent>();
        _game.Services.EventBus.Subscribe<DamageDealtEvent>(seen.Add);
        _game.Services.EventBus.Subscribe<LifeChangedEvent>(seen.Add);

        await CastAndResolve(Alice, "Lightning Strike", "1R", Bob);

        seen.Select(e => e.GetType()).Should().Equal(typeof(DamageDealtEvent), typeof(LifeChangedEvent));
        ((LifeChangedEvent)seen[1]).Should().Match<LifeChangedEvent>(e => e.PreviousLife == 20 && e.NewLife == 17);
    }

    [Theory]
    [InlineData("Exquisite Blood")]
    [InlineData("Bloodthirsty Conqueror")]
    public async Task WheneverAnOpponentLosesLife_YouGainThatMuch(string watcher)
    {
        _game.Place(Alice, watcher);

        await CastAndResolve(Alice, "Lightning Strike", "1R", Bob);

        Alice.LifeTotal.Should().Be(23);
    }

    [Fact]
    public async Task Mindcrank_MillsThatMany()
    {
        var game = new TestGame(bob: new(Deck: ["Swamp", "Swamp", "Swamp", "Swamp", "Swamp"]));
        game.Place(game.Alice, "Mindcrank");
        var strike = game.Place(game.Alice, "Lightning Strike", ZoneType.Hand);
        game.AddMana(game.Alice, "1R");

        await game.CastAsync(game.Alice, strike, game.Bob);
        await game.ResolveAsync();

        game.Bob.Zones.Graveyard.GetCards().Should().HaveCount(3);
    }

    [Fact]
    public void DeathsShadow_FollowsTheLifeTotal()
    {
        var shadow = (Creature)_game.Place(Alice, "Death's Shadow");
        using var scope = _game.Game.EnterScope();
        shadow.Power.Should().Be(-7);

        Fx.LoseLife(Alice, 12);

        shadow.Power.Should().Be(5);
    }

    // ── "Can't gain life" (CR 119.7) ────────────────────────────────────────

    [Fact]
    public async Task Skullcrack_StopsTheGain_SoNothingTriggers()
    {
        _game.Place(Alice, "Soul Warden");
        var pridemate = _game.Place(Alice, "Ajani's Pridemate");
        await CastAndResolve(Alice, "Skullcrack", "1R", Bob);
        var changes = _game.Record<LifeChangedEvent>();

        _game.Enter(Alice, "Child of Night");
        await _game.ResolveAsync();

        Alice.LifeTotal.Should().Be(20);
        changes.Should().BeEmpty();
        PlusOneCounters(pridemate).Should().Be(0);
    }

    [Fact]
    public async Task SulfuricVortex_DamagesAtUpkeep_AndStopsTheGain()
    {
        var game = new TestGame(bob: new(Deck: ["Swamp"]));
        game.Place(game.Alice, SulfuricVortexFactory.Create(
            game.Alice, game.Services.Triggers, game.Services.Replacements));
        var changes = game.Record<LifeChangedEvent>();

        await game.RunTurnAsync(game.Bob);
        game.PushSpell(game.Bob, new Majik.Core.Cards.Sorcery("Probe", "{0}"),
            new Effect("gain", () => Fx.GainLife(game.Bob, 5)));
        await game.ResolveAsync();

        game.Bob.LifeTotal.Should().Be(18);
        changes.Should().ContainSingle();
    }

    // ── "Can't lose life" (CR 119.8, 119.4) ─────────────────────────────────

    [Fact]
    public async Task CantLoseLife_DamageIsStillDealt_ButNoLifeIsLost()
    {
        _game.Place(Alice, "Exquisite Blood");
        NobodyCanLoseLife();
        var damage = _game.Record<DamageDealtEvent>();
        var changes = _game.Record<LifeChangedEvent>();

        await CastAndResolve(Alice, "Lightning Strike", "1R", Bob);

        Bob.LifeTotal.Should().Be(20);
        damage.Should().ContainSingle();
        changes.Should().BeEmpty();
        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task CantLoseLife_LifeCannotBePaid()
    {
        NobodyCanLoseLife();
        var mire = (Permanent)_game.Place(Alice, "Bloodstained Mire");
        var fetch = mire.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        var paid = _game.Record<LifePaidEvent>();

        (await _game.ActivateAsync(Alice, fetch)).Should().BeFalse("a player who can't lose life can't pay it");

        mire.Zone.Should().Be(ZoneType.Battlefield);
        mire.IsTapped.Should().BeFalse();
        paid.Should().BeEmpty();
        Alice.LifeTotal.Should().Be(20);
    }

    [Fact]
    public void CantLoseLife_AManaAbilityThatCostsLife_CannotBeActivated()
    {
        var confluence = (Permanent)_game.Place(Alice, "Mana Confluence");
        using var scope = _game.Game.EnterScope();
        var mana = confluence.Abilities.OfType<IManaAbility>().First();
        mana.CanActivate().Should().BeTrue();

        NobodyCanLoseLife();

        mana.CanActivate().Should().BeFalse();
    }

    // ── Replaced gains ──────────────────────────────────────────────────────

    [Fact]
    public async Task BoonReflection_DoublesTheGain_AndThatMuchIsTheDoubledAmount()
    {
        _game.Place(Alice, "Boon Reflection");
        _game.Place(Alice, "Sanguine Bond");
        _game.Script(Alice).QueueTargets([Bob]);

        await Resolve(Alice, () => Fx.GainLife(Alice, 3));

        Alice.LifeTotal.Should().Be(26);
        Bob.LifeTotal.Should().Be(14);
    }

    /// <summary>Tainted Remedy's shape (not an implemented card): a gain
    /// replaced by a loss triggers no gain ability, and paying life is not a
    /// gain, so it costs what it says (CR 119.4).</summary>
    [Fact]
    public async Task GainReplacedByLoss_NoGainTriggers_AndPayingLifeIsUnchanged()
    {
        _game.Services.Replacements.Register<LifeGainIntent>(new LambdaReplacement<LifeGainIntent>(
            (intent, _) => intent.Target == Alice,
            (intent, _) =>
            {
                Fx.LoseLife(intent.Target, intent.Amount);
                return null;
            }));
        var pridemate = _game.Place(Alice, "Ajani's Pridemate");
        var mire = (Permanent)_game.Place(Alice, "Bloodstained Mire");
        var fetch = mire.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);

        await Resolve(Alice, () => Fx.GainLife(Alice, 4));
        (await _game.ActivateAsync(Alice, fetch)).Should().BeTrue();
        await _game.ResolveAsync();

        Alice.LifeTotal.Should().Be(15);
        PlusOneCounters(pridemate).Should().Be(0);
    }

    // ── Paying life (CR 119.4) ──────────────────────────────────────────────

    /// <summary>The client's log folds a cracked fetch land into one line: the
    /// life change and the payment come before the sacrifice.</summary>
    [Fact]
    public async Task AFetchLand_PaysLife_ThenIsSacrificed()
    {
        var mire = (Permanent)_game.Place(Alice, "Bloodstained Mire");
        var fetch = mire.Abilities.OfType<IActivatedAbility>().Single(a => a is not IManaAbility);
        var seen = new List<GameEvent>();
        _game.Services.EventBus.Subscribe<LifeChangedEvent>(seen.Add);
        _game.Services.EventBus.Subscribe<LifePaidEvent>(seen.Add);
        _game.Services.EventBus.Subscribe<PermanentSacrificedEvent>(seen.Add);

        (await _game.ActivateAsync(Alice, fetch)).Should().BeTrue();

        seen.Select(e => e.GetType()).Should().Equal(
            typeof(LifeChangedEvent), typeof(LifePaidEvent), typeof(PermanentSacrificedEvent));
    }

    [Fact]
    public async Task PhyrexianMana_PaidWithLife_IsAPayment()
    {
        var creature = _game.Place(Bob, "Child of Night");
        var dismember = _game.Place(Alice, "Dismember", ZoneType.Hand);
        _game.AddMana(Alice, "1");
        var paid = _game.Record<LifePaidEvent>();
        var changes = _game.Record<LifeChangedEvent>();

        (await _game.CastAsync(Alice, dismember, creature)).Should().BeTrue();

        Alice.LifeTotal.Should().Be(16);
        paid.Sum(e => e.Amount).Should().Be(4);
        changes.Sum(e => e.PreviousLife - e.NewLife).Should().Be(4);
    }

    // ── Printed damage is damage (CR 120.3a) ────────────────────────────────

    [Fact]
    public async Task ManaCrypt_DealsDamage()
    {
        var game = new TestGame(alice: new(Deck: ["Swamp"]));
        game.Place(game.Alice, ManaCryptFactory.Create(game.Alice, game.Services.Triggers, coinLoses: () => true));
        var damage = game.Record<DamageDealtEvent>();

        await game.RunTurnAsync(game.Alice);

        game.Alice.LifeTotal.Should().Be(17);
        damage.Should().ContainSingle();
    }
}
