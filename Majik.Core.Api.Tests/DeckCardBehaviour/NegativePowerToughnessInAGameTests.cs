using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4697 — power and toughness may be negative (CR 107.1b, 208). Such a card
/// builds with its printed values, deals no combat damage while its power is
/// zero or less (CR 510.1a) and goes to the graveyard while its toughness is
/// (CR 704.5f).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class NegativePowerToughnessInAGameTests
{
    /// <summary>Char-Rumbler (-1/3, double strike) attacks. At -1 power it
    /// deals nothing; boosted to 1 after blocks by Bull Rush ("+2/+0") it
    /// deals 1 in each of the two combat damage steps. (Its own "{R}: +1/+0"
    /// is not built from its text yet.)</summary>
    [Theory]
    [InlineData(false, -1)]
    [InlineData(true, 1)]
    public async Task CharRumbler_DealsItsPower_AndNothingWhileItIsNotPositive(bool boosted, int power)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Bull Rush" }, Battlefield: new[] { "Char-Rumbler", "Mountain" }), new Seat());
        var rumbler = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Char-Rumbler");
        var bullRush = t.In(t.Alice, ZoneType.Hand, "Bull Rush");
        t.PreferTargets.Add(rumbler.InstanceId);

        var (atDamage, dealt) = await Attack(t, rumbler, boosted ? () => LiveTable.Cast(bullRush) : null);

        atDamage.Should().Be(power);
        dealt.Should().Equal(boosted ? new[] { 1, 1 } : Array.Empty<int>());
        t.Bob.LifeTotal.Should().Be(boosted ? 18 : 20);
    }

    /// <summary>Doubling keeps the sign (CR 107.1b): Legion Leadership on a
    /// -1 power Char-Rumbler leaves it at -2.</summary>
    [Fact]
    public async Task DoublingANegativePower_LowersIt()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Legion Leadership" },
            Battlefield: new[] { "Char-Rumbler", "Mountain", "Plains", "Wastes" }), new Seat());
        var rumbler = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Char-Rumbler");
        var leadership = t.In(t.Alice, ZoneType.Hand, "Legion Leadership");
        t.PreferTargets.Add(rumbler.InstanceId);

        var (atDamage, dealt) = await Attack(t, rumbler, () => LiveTable.Cast(leadership));

        leadership.Zone.Should().Be(ZoneType.Graveyard);
        atDamage.Should().Be(-2);
        dealt.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>"+X/+X, where X is this creature's power" is +0/+0 while that
    /// power is negative (CR 107.1b): Wildwood Mentor at -2 power attacks
    /// beside Grizzly Bears.</summary>
    [Fact]
    public async Task APowerUsedAsAnAmount_IsZeroWhileNegative()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Wildwood Mentor", "Grizzly Bears" }), new Seat());
        var mentor = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Wildwood Mentor");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        mentor.ActiveEffects!.Register(Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn(mentor, -3, 0));
        t.Attack.Add(bears.InstanceId);
        t.PreferTargets.Add(bears.InstanceId);

        var (atDamage, _) = await Attack(t, mentor);

        atDamage.Should().Be(-2);
        t.Bob.LifeTotal.Should().Be(18, "the Bears still have 2 power");
    }

    // Attacks with the creature, sends the command once after blocks, and
    // answers with its power as the damage steps begin and the damage it dealt.
    private static async Task<(int Power, List<int> Dealt)> Attack(LiveTable t, Creature attacker, Func<GameCommand>? afterBlocks = null)
    {
        t.Attack.Add(attacker.InstanceId);
        var dealt = new List<int>();
        t.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
        {
            if (ReferenceEquals(e.SourceCard, attacker) && e.Amount > 0) lock (dealt) dealt.Add(e.Amount);
        });
        var power = int.MinValue;
        var sent = afterBlocks is null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || t.Facade.CurrentPhase != StepStateType.DeclareBlockers || t.StackCount > 0
                || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
            if (!sent)
            {
                sent = true;
                return afterBlocks!();
            }
            power = attacker.Power;
            return null;
        });

        t.Problems.Should().BeEmpty();
        lock (dealt) return (power, dealt.ToList());
    }

    /// <summary>Spinal Parasite (-1/-1, sunburst) has toughness -1 or 0 after
    /// one color of mana or none, and dies; two colors make it a 1/1.</summary>
    [Theory]
    [InlineData(new[] { "Wastes", "Wastes", "Wastes", "Wastes", "Wastes" }, ZoneType.Graveyard)]
    [InlineData(new[] { "Mountain", "Wastes", "Wastes", "Wastes", "Wastes" }, ZoneType.Graveyard)]
    [InlineData(new[] { "Mountain", "Forest", "Wastes", "Wastes", "Wastes" }, ZoneType.Battlefield)]
    public async Task SpinalParasite_DiesWhileItsToughnessIsNotPositive(string[] lands, ZoneType ends)
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Spinal Parasite" }, Battlefield: lands), new Seat());
        var parasite = (Creature)t.In(t.Alice, ZoneType.Hand, "Spinal Parasite");
        (parasite.Power, parasite.Toughness).Should().Be((-1, -1));

        await t.RunAsync(t.InMain(() => LiveTable.Cast(parasite)));

        t.Problems.Should().BeEmpty();
        lands.Should().HaveCount(5);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped, "it was cast with all five");
        parasite.Zone.Should().Be(ends);
        if (ends == ZoneType.Battlefield) (parasite.Power, parasite.Toughness).Should().Be((1, 1));
    }

    /// <summary>The deck check gives each of these a verdict: the refusal of a
    /// card not yet proved or not yet defined, never an exception.</summary>
    [Theory]
    [InlineData("Char-Rumbler")]
    [InlineData("Spinal Parasite")]
    [InlineData("Loot, the Anomaly")]
    public void TheDeckCheck_JudgesACardWithNegativePrintedNumbers(string name)
    {
        var refused = CardPlayability.RefusedIn(new[] { name }, EmbeddedCardRepository.Shared);

        refused.Should().ContainSingle().Which.Reason.Should().Be(CardImplementation.RefusalOf(name)!.Reason);
    }

    /// <summary>Guard: every card of the pool builds, with the numbers it
    /// prints; the negative ones through the bot sampler's factory too.</summary>
    [Fact]
    public void EveryCardOfThePool_BuildsWithItsPrintedPowerAndToughness()
    {
        using var g = new TestGame();
        var sampler = new ScryfallCardFactory(EmbeddedCardRepository.Shared);
        var wrong = new List<string>();
        var negative = new List<string>();
        foreach (var row in EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue))
        {
            var card = DeckCardShellBuilder.Build(row);
            if (!int.TryParse(row.Power, out var power) || !int.TryParse(row.Toughness, out var toughness)) continue;
            var cards = new List<ICard> { card };
            if (power < 0 || toughness < 0)
            {
                negative.Add(row.Name);
                cards.Add(sampler.Create(row.Name, g.Alice));
            }
            foreach (var built in cards)
            {
                var printed = (built as Permanent)?.PrintedPowerToughness;
                if (printed != (power, toughness)) wrong.Add($"{row.Name}: {printed} is not ({power}, {toughness})");
            }
        }

        wrong.Should().BeEmpty();
        negative.Should().Contain(new[] { "Char-Rumbler", "Spinal Parasite", "Loot, the Anomaly" });
    }
}
