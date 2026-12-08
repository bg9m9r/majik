using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3708 — an activated ability's mana (CR 601.2g-h, 602.2b) in real games
/// through <see cref="GameFacade"/>: restricted mana (CR 106.4), answers that
/// cannot pay, and reversing an activation that fails after its mana was made
/// (CR 732.1). Also {X} abilities and life, sacrifice or discard costs paid
/// with mana from untapped sources.
/// </summary>
public sealed class ActivationManaSpendInAGameTests
{
    private static readonly string[] None = Array.Empty<string>();

    private static IActivatedAbility NonManaAbility(ICard card) =>
        card.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);

    private static bool Offered(Majik.Core.Api.Dtos.PromptDto p, ICard card, IActivatedAbility ability) =>
        p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id) == true;

    [Fact]
    public async Task RestrictedManaOnly_TheAbilityIsNotOffered_AndSentAnywayTapsNothing()
    {
        // Ancient Ziggurat: "{T}: Add one mana of any color. Spend this mana
        // only to cast a creature spell." It cannot pay Grim Lavamancer's {R}
        // (CR 106.4), so the ability is not offered; sent anyway, nothing is
        // tapped and nothing happens.
        var t = LiveTable.Create(
            new Seat(Hand: None, Battlefield: new[] { "Grim Lavamancer" }, Graveyard: new[] { "Lightning Bolt", "Lightning Bolt" }),
            new Seat());
        var ziggurat = AncientZigguratFactory.Create(t.Alice);
        t.PlaceBuilt(t.Alice, ziggurat);
        var lavamancer = t.In(t.Alice, ZoneType.Battlefield, "Grim Lavamancer");
        var ability = NonManaAbility(lavamancer);
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        bool? zigguratTappedAfter = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (offered is null) offered = Offered(p, lavamancer, ability);
            if (!sent) { sent = true; return new ActivateAbilityCommand(lavamancer.InstanceId, ability.Id); }
            zigguratTappedAfter ??= ((Permanent)ziggurat).IsTapped;
            return null;
        });

        offered.Should().BeFalse("the Ziggurat's mana may be spent only on creature spells");
        zigguratTappedAfter.Should().BeFalse("an activation that cannot be paid taps nothing (CR 732.1)");
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task AManaAnswerThatCannotPay_IsRefusedWithAReason_AndThePromptStaysOpen()
    {
        // Lavamancer's {R} with a Mountain and a Ziggurat: the answer "the
        // Ziggurat" cannot pay (CR 106.4). It is refused with the reason, the
        // prompt stays open, and the next answer (auto-pay) taps the Mountain.
        var t = LiveTable.Create(
            new Seat(Hand: None, Battlefield: new[] { "Grim Lavamancer", "Mountain" }, Graveyard: new[] { "Lightning Bolt", "Lightning Bolt" }),
            new Seat());
        var ziggurat = AncientZigguratFactory.Create(t.Alice);
        t.PlaceBuilt(t.Alice, ziggurat);
        var lavamancer = t.In(t.Alice, ZoneType.Battlefield, "Grim Lavamancer");
        var mountain = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var ability = NonManaAbility(lavamancer);
        t.PreferTargets.Add(t.Bob.Id);
        var asked = 0;
        t.ManaAnswer = _ => asked++ == 0 ? new ChooseManaCommand(new[] { ziggurat.InstanceId }) : null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            return Offered(p, lavamancer, ability) ? new ActivateAbilityCommand(lavamancer.InstanceId, ability.Id) : null;
        });

        sent.Should().BeTrue();
        t.Problems.Should().ContainSingle(s => s.StartsWith("ChooseManaCommand rejected") && s.Contains("Ancient Ziggurat's mana can be spent only on a creature spell"));
        ((Permanent)ziggurat).IsTapped.Should().BeFalse("the refused answer tapped nothing");
        mountain.IsTapped.Should().BeTrue("auto-pay paid {R} with the Mountain");
        t.Bob.LifeTotal.Should().Be(18, "Lavamancer deals 2 damage to Bob");
    }

    [Fact]
    public async Task AManaAnswerNamingTheSourceTheCostTaps_IsRefused()
    {
        // Castle Ardenvale: "{2}{W}{W}, {T}: Create a 1/1 white Human creature
        // token." The Castle's own {T} is part of the cost, so it cannot also
        // be tapped for mana (CR 602.2b).
        var t = LiveTable.Create(
            new Seat(Hand: None, Battlefield: new[] { "Castle Ardenvale", "Plains", "Plains", "Plains", "Plains" }),
            new Seat());
        var castle = t.In(t.Alice, ZoneType.Battlefield, "Castle Ardenvale");
        var plains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Plains").ToList();
        var ability = NonManaAbility(castle);
        var asked = 0;
        t.ManaAnswer = _ => asked++ == 0
            ? new ChooseManaCommand(new[] { castle.InstanceId, plains[0].InstanceId, plains[1].InstanceId, plains[2].InstanceId })
            : null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            return Offered(p, castle, ability) ? new ActivateAbilityCommand(castle.InstanceId, ability.Id) : null;
        });

        sent.Should().BeTrue();
        t.Problems.Should().ContainSingle(s => s.StartsWith("ChooseManaCommand rejected") && s.Contains("Castle Ardenvale is tapped or sacrificed by this ability's own cost"));
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name != "Castle Ardenvale" && c.HasType(Majik.Core.Cards.Types.CardType.Creature))
            .Should().Be(1, "after auto-pay the Castle makes its Human");
    }

    /// <summary>A cost that can be paid only while <paramref name="untapped"/>
    /// is untapped: it becomes unpayable once that permanent is tapped for
    /// mana, so the activation fails after its mana was made.</summary>
    private sealed class WhileUntappedCost(Permanent untapped) : ICost
    {
        public string Description => "while the Mountain is untapped";
        public bool CanPay(Player player) => !untapped.IsTapped;
        public void Pay(Player player) { }
    }

    private sealed class ProbeEffect(Action onResolve) : IEffect
    {
        public string Description => "probe";
        public ValueTask ExecuteAsync(ResolutionContext ctx) { onResolve(); return ValueTask.CompletedTask; }
    }

    [Fact]
    public async Task AnActivationThatFailsAfterItsManaIsMade_IsReversed_NothingStaysTapped()
    {
        // CR 732.1 — the activation is illegal once its mana is made (its other
        // cost can no longer be paid). It is reversed with the mana ability
        // activated for it: the Mountain untaps and its {R} leaves the pool.
        var t = LiveTable.Create(new Seat(Hand: None, Battlefield: new[] { "Grizzly Bears", "Mountain" }), new Seat());
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var mountain = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mountain");
        var resolved = false;
        var ability = new ActivatedAbility(bears, t.Alice, costs: new ICost[]
        {
            new ManaCostCost(ValueObjects.ManaCost.Parse("{R}")),
            new WhileUntappedCost(mountain),
        }, effects: new IEffect[] { new ProbeEffect(() => resolved = true) });
        bears.AddAbility(ability);
        var sent = false;
        bool? offered = null;
        bool? tappedAfter = null;
        var poolAfter = -1;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (!sent)
            {
                sent = true;
                offered = Offered(p, bears, ability);
                return offered == true ? new ActivateAbilityCommand(bears.InstanceId, ability.Id) : null;
            }
            if (tappedAfter is null) { tappedAfter = mountain.IsTapped; poolAfter = t.Alice.ManaPool.Total; }
            return null;
        });

        offered.Should().BeTrue("the Mountain can pay {R} and the other cost is payable");
        resolved.Should().BeFalse("the activation failed");
        tappedAfter.Should().BeFalse("the Mountain tapped for it is untapped again (CR 732.1)");
        poolAfter.Should().Be(0, "its {R} left the pool");
    }

    [Fact]
    public async Task AnXAbility_IsPaidFromUntappedSources()
    {
        // Tameshi, Reality Architect: "{X}{W}, Return a land you control to its
        // owner's hand: Return target artifact or enchantment card with mana
        // value X or less from your graveyard to the battlefield." X = 1 returns
        // Pithing Needle (mana value 1); {1}{W} is paid from two Plains.
        var t = LiveTable.Create(
            new Seat(Hand: None, Battlefield: new[] { "Tameshi, Reality Architect", "Plains", "Plains", "Plains" }, Graveyard: new[] { "Pithing Needle" }),
            new Seat());
        var tameshi = t.In(t.Alice, ZoneType.Battlefield, "Tameshi, Reality Architect");
        var needle = t.In(t.Alice, ZoneType.Graveyard, "Pithing Needle");
        var ability = NonManaAbility(tameshi);
        t.PreferTargets.Add(needle.InstanceId);
        t.PreferNames.Add("Mishra's Bauble"); // Pithing Needle's name choice, if asked
        var sent = false;
        bool? offered = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = Offered(p, tameshi, ability);
            return offered == true ? new ActivateAbilityCommand(tameshi.InstanceId, ability.Id) : null;
        });

        offered.Should().BeTrue("{X}{W} is payable from the Plains with an empty pool");
        needle.Zone.Should().Be(ZoneType.Battlefield, "X = 1 returns a mana value 1 artifact");
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task ManaPlusLifeAndSacrifice_IsPaidFromUntappedSources()
    {
        // Priest of Fell Rites: "{T}, Pay 3 life, Sacrifice this creature:
        // Return target creature card from your graveyard to the battlefield.
        // Activate only as a sorcery." (printed {3}{W}{B} is its mana cost; the
        // ability's mana is paid from five lands with an empty pool).
        var t = LiveTable.Create(
            new Seat(Hand: None,
                Battlefield: new[] { "Priest of Fell Rites", "Plains", "Plains", "Swamp", "Swamp", "Plains" },
                Graveyard: new[] { "Grizzly Bears" }),
            new Seat());
        var priest = t.In(t.Alice, ZoneType.Battlefield, "Priest of Fell Rites");
        var bears = t.In(t.Alice, ZoneType.Graveyard, "Grizzly Bears");
        var ability = NonManaAbility(priest);
        t.PreferTargets.Add(bears.InstanceId);
        var sent = false;
        bool? offered = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = Offered(p, priest, ability);
            return offered == true ? new ActivateAbilityCommand(priest.InstanceId, ability.Id) : null;
        });

        offered.Should().BeTrue();
        bears.Zone.Should().Be(ZoneType.Battlefield);
        priest.Zone.Should().Be(ZoneType.Graveyard, "the Priest is sacrificed as a cost");
        t.Alice.LifeTotal.Should().Be(17, "3 life is paid");
        t.Problems.Should().BeEmpty();
    }

    [Fact]
    public async Task ManaPlusDiscard_IsPaidFromUntappedSources()
    {
        // Hazoret the Fervent: "{2}{R}, Discard a card: Hazoret deals 2 damage
        // to each opponent." Paid from three Mountains with an empty pool; the
        // only card in hand is discarded.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Grizzly Bears" }, Battlefield: new[] { "Hazoret the Fervent", "Mountain", "Mountain", "Mountain" }),
            new Seat());
        var hazoret = t.In(t.Alice, ZoneType.Battlefield, "Hazoret the Fervent");
        var discarded = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var ability = NonManaAbility(hazoret);
        var sent = false;
        bool? offered = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = Offered(p, hazoret, ability);
            return offered == true ? new ActivateAbilityCommand(hazoret.InstanceId, ability.Id) : null;
        });

        offered.Should().BeTrue();
        t.Bob.LifeTotal.Should().Be(18);
        discarded.Zone.Should().Be(ZoneType.Graveyard);
        t.Problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Ancient Ziggurat")]
    [InlineData("Cavern of Souls")]
    public async Task DeckBuiltRestrictedLand_CannotPayAnAbility(string land)
    {
        // Built through the deck path, as in a real game. Ancient Ziggurat's
        // mana is for creature spells only; Cavern of Souls' coloured mana is
        // for creature spells of the chosen type (its {C} cannot pay {R})
        // (CR 106.4). Neither pays Grim Lavamancer's {R}.
        var t = LiveTable.Create(
            new Seat(Hand: None, Battlefield: new[] { "Grim Lavamancer", land }, Graveyard: new[] { "Lightning Bolt", "Lightning Bolt" }),
            new Seat());
        var lavamancer = t.In(t.Alice, ZoneType.Battlefield, "Grim Lavamancer");
        var source = (Permanent)t.In(t.Alice, ZoneType.Battlefield, land);
        var ability = NonManaAbility(lavamancer);
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            offered = Offered(p, lavamancer, ability);
            sent = true;
            return new ActivateAbilityCommand(lavamancer.InstanceId, ability.Id);
        });

        offered.Should().BeFalse($"{land}'s mana cannot be spent on an ability");
        source.IsTapped.Should().BeFalse();
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Theory]
    [InlineData("Ancient Ziggurat", "Grizzly Bears", true)]
    [InlineData("Ancient Ziggurat", "Shock", false)]
    [InlineData("Cavern of Souls", "Grizzly Bears", true)]
    public async Task DeckBuiltRestrictedLand_PaysOnlyCreatureSpells(string land, string spell, bool castable)
    {
        // The other side of CR 106.4: the restricted mana still pays a creature
        // spell ({1}{G} from the land plus Wastes), and not a noncreature one.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { spell }, Battlefield: new[] { land, "Wastes" }),
            new Seat());
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(card.InstanceId) == true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null);
        });

        offered.Should().Be(castable, "the cast offer reads spend restrictions (#3726)");
        t.Problems.Should().NotContain(s => s.Contains("did not finish"));
        if (castable)
        {
            card.Zone.Should().Be(ZoneType.Battlefield);
        }
        else
        {
            card.Zone.Should().Be(ZoneType.Hand);
            ((Permanent)t.In(t.Alice, ZoneType.Battlefield, land)).IsTapped.Should().BeFalse();
            t.Bob.LifeTotal.Should().Be(20);
        }
        if (land == "Cavern of Souls")
            ((Permanent)t.In(t.Alice, ZoneType.Battlefield, land)).Abilities.OfType<IManaAbility>()
                .Should().Contain(a => a.ManaGenerated.Colorless == 1, "Cavern keeps its unrestricted {C}");
    }

    [Fact]
    public async Task DeckBuiltCavern_CreatureSpellPaidWithItsColouredMana_CannotBeCountered()
    {
        // Cavern of Souls: "...and that spell can't be countered" (CR 101.2,
        // 106.4). Bob pays Grizzly Bears' {G} with the Cavern's coloured mana;
        // Alice's Counterspell resolves and does nothing to it.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Counterspell" }, Battlefield: new[] { "Island", "Island" }),
            new Seat(Hand: new[] { "Grizzly Bears" }, Battlefield: new[] { "Cavern of Souls", "Wastes" }));
        var bears = t.In(t.Bob, ZoneType.Hand, "Grizzly Bears");
        var counter = t.In(t.Alice, ZoneType.Hand, "Counterspell");
        var bobCast = false;
        var aliceCast = false;

        await t.RunAsync(
            alice: p =>
            {
                if (aliceCast || t.AliceTurn || t.StackCount == 0 || bears.Zone != ZoneType.Stack) return null;
                aliceCast = true;
                return new CastSpellCommand(counter.InstanceId, Array.Empty<Guid>(), null, null);
            },
            bob: p =>
            {
                if (bobCast || t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                bobCast = true;
                return new CastSpellCommand(bears.InstanceId, Array.Empty<Guid>(), null, null);
            },
            maxTurns: 2);

        aliceCast.Should().BeTrue("Alice cast Counterspell at the Bears");
        counter.Zone.Should().Be(ZoneType.Graveyard);
        bears.Zone.Should().Be(ZoneType.Battlefield, "a creature spell paid with Cavern mana can't be countered");
    }

    /// <summary>A cost payable only while <paramref name="probe"/> is untapped
    /// and on the battlefield: tapping or sacrificing it for mana makes the
    /// activation illegal after its mana was made.</summary>
    private sealed class WhileReadyCost(Permanent probe) : ICost
    {
        public string Description => "while the source is untapped and on the battlefield";
        public bool CanPay(Player player) => !probe.IsTapped && probe.Zone == ZoneType.Battlefield;
        public void Pay(Player player) { }
    }

    private static async Task<(LiveTable Table, bool Offered, bool Resolved, int PoolAfter)> ActivateWhileReady(
        string[] battlefield, string source, string mana, bool nameSource = false)
    {
        var t = LiveTable.Create(new Seat(Hand: None, Battlefield: battlefield), new Seat());
        var host = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var src = (Permanent)t.In(t.Alice, ZoneType.Battlefield, source);
        if (nameSource) t.ManaAnswer = _ => new ChooseManaCommand(new[] { src.InstanceId });
        var resolved = false;
        var ability = new ActivatedAbility(host, t.Alice, costs: new ICost[]
        {
            new ManaCostCost(ValueObjects.ManaCost.Parse(mana)),
            new WhileReadyCost(src),
        }, effects: new IEffect[] { new ProbeEffect(() => resolved = true) });
        host.AddAbility(ability);
        var sent = false;
        var offered = false;
        var poolAfter = -1;
        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (sent)
            {
                // The next prompt in the same step, before the pool empties (CR 500.4).
                if (poolAfter < 0) poolAfter = t.Alice.ManaPool.Total;
                return null;
            }
            sent = true;
            offered = Offered(p, host, ability);
            return offered ? new ActivateAbilityCommand(host.InstanceId, ability.Id) : null;
        });
        return (t, offered, resolved, poolAfter);
    }

    [Fact]
    public async Task Reversal_UntapsTheCreatureSpringleafDrumTapped()
    {
        // Springleaf Drum: "{T}, Tap an untapped creature you control: Add one
        // mana of any color." Its own cost taps Grizzly Bears; when the
        // activation is reversed (CR 732.1) the Drum and the Bears both untap.
        var (t, offered, resolved, poolAfter) = await ActivateWhileReady(new[] { "Grizzly Bears", "Springleaf Drum" }, "Springleaf Drum", "{G}");

        offered.Should().BeTrue();
        resolved.Should().BeFalse();
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Springleaf Drum")).IsTapped.Should().BeFalse();
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears")).IsTapped.Should().BeFalse("the creature the Drum's cost tapped is untapped too");
        poolAfter.Should().Be(0);
    }

    [Fact]
    public async Task Reversal_Gap_ASourceSacrificedForManaIsNotRestored()
    {
        // Wild Cantor: "Sacrifice this creature: Add one mana of any color."
        // Not reversed today (#3759): the Cantor stays in the graveyard and its
        // mana stays in the pool. The seat names the Cantor: auto-pay never
        // sacrifices it (#3683).
        var (t, offered, resolved, poolAfter) = await ActivateWhileReady(new[] { "Grizzly Bears", "Wild Cantor" }, "Wild Cantor", "{G}", nameSource: true);

        offered.Should().BeTrue();
        resolved.Should().BeFalse();
        t.Alice.Zones.Graveyard.GetCards().Should().Contain(c => c.Name == "Wild Cantor");
        poolAfter.Should().Be(1, "the Cantor's mana stays floating (#3759)");
    }

    [Fact]
    public async Task Reversal_AManaAbilityThatCostLife_StaysWhole()
    {
        // Fiery Islet: "{T}, Pay 1 life: Add {U} or {R}." An ability whose cost
        // did more than tap is not taken back in part (CR 732.1): the land stays
        // tapped and its mana floats, as the life stays paid (#3759).
        var (t, offered, resolved, poolAfter) = await ActivateWhileReady(new[] { "Grizzly Bears", "Fiery Islet" }, "Fiery Islet", "{R}");

        offered.Should().BeTrue();
        resolved.Should().BeFalse();
        ((Permanent)t.In(t.Alice, ZoneType.Battlefield, "Fiery Islet")).IsTapped.Should().BeTrue();
        poolAfter.Should().Be(1);
        t.Alice.LifeTotal.Should().Be(19, "the life paid stays paid (#3759)");
    }}
