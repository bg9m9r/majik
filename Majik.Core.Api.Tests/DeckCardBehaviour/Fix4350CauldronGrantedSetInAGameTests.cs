using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4350 — Agatha's Soul Cauldron: "Creatures you control with +1/+1 counters
/// on them have all activated abilities of all creature cards exiled with
/// Agatha's Soul Cauldron." With two creature cards exiled with it, a creature
/// with a counter has every activated ability of both (CR 613.1f, 607.2a), each
/// offered at priority, labelled in the snapshot, and doing what its card says
/// as the creature that has it (CR 201.5). Real games through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class Fix4350CauldronGrantedSetInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";
    private const string Cauldron = "Agatha's Soul Cauldron";

    private const string YawgSac = "Pay 1 life, Sacrifice another creature: Put a -1/-1 counter on up to one target creature and draw a card.";
    private const string YawgProliferate = "{B}{B}, Discard a card: Proliferate.";

    // The card's current oracle text says "this creature"; on the creature that
    // has the ability that is that creature (CR 201.5).
    private const string BallistaPump = "{4}: Put a +1/+1 counter on this creature.";
    private const string BallistaPing = "Remove a +1/+1 counter from this creature: It deals 1 damage to any target.";

    private static Permanent? Alive(Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == name);

    private static int Plus(Permanent p) => p.Counters.Count(CounterType.PlusOnePlusOne);

    private static ActivatedAbility Granted(Permanent bearer, string text) =>
        bearer.Abilities.OfType<ActivatedAbility>().SingleOrDefault(a => a.GrantedFrom?.Text == text) ?? throw new InvalidOperationException($"{bearer.Name} has no granted ability \"{text}\"; it has: " + string.Join(" | ", bearer.Abilities.OfType<ActivatedAbility>().Select(a => a.GrantedFrom?.Text ?? "(own)")));

    private static ActivateAbilityCommand ExileWithCauldron(LiveTable t, PromptDto p, ICard exile, Permanent counterOn)
    {
        var cauldron = Alive(t.Alice, Cauldron)!;
        t.TargetOrder.Enqueue(exile.InstanceId);
        t.TargetOrder.Enqueue(counterOn.InstanceId);
        var a = p.LegalActions!.ActivatableAbilities.First(x => x.PermanentInstanceId == cauldron.InstanceId && x.Kind == "Activated");
        return new ActivateAbilityCommand(cauldron.InstanceId, a.AbilityId);
    }

    private static IReadOnlyList<AbilityDto> Snapshot(LiveTable t, Permanent p) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.SelectMany(pl => pl.Battlefield.Cards)
            .First(c => c.InstanceId == p.InstanceId).Abilities;

    [Fact]
    [Validates("Agatha's Soul Cauldron", 2)]
    public async Task TwoCreatureCardsExiled_ACreatureWithACounterIsOfferedAllFourAbilities_LabelledInTheSnapshot_AndEachDoesWhatItsCardSays()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Cauldron, "Badgermole Cub", "Young Wolf", "Swamp", "Swamp", "Wastes", "Wastes", "Wastes", "Wastes"],
                Graveyard: [Yawgmoth, "Walking Ballista"]),
            new Seat(Battlefield: ["Craw Wurm"]));
        var cub = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Badgermole Cub");
        var wolf = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var wurm = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Craw Wurm");
        var yawg = t.In(t.Alice, ZoneType.Graveyard, Yawgmoth);
        var ballista = t.In(t.Alice, ZoneType.Graveyard, "Walking Ballista");
        var cauldron = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Cauldron);
        var damage = new List<(Guid Source, Guid? Target, int Amount)>();
        t.Facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            lock (damage) damage.Add((e.SourceInstanceId, e.TargetPlayer?.Id, e.Amount));
        });

        IReadOnlyList<string>? offeredOnCub = null, labelsOnCub = null, offeredOnWolf = null, labelsOnWolf = null;
        AbilityDto? pingDto = null;
        var cubWithOnlyYawgmoth = -1;
        (int Life, int Hand, int WurmMinus, int WolfPlus, ZoneType WolfZone)? afterSac = null;
        int? afterProliferate = null, afterPump = null;
        var step = 0;
        var start = (Life: 0, Hand: 0);

        await t.RunAsync(maxTurns: 3, alice: p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (yawg.Zone == ZoneType.Graveyard) return cauldron.IsTapped ? null : ExileWithCauldron(t, p, yawg, cub);
            if (ballista.Zone == ZoneType.Graveyard)
            {
                if (cauldron.IsTapped) return null;
                cubWithOnlyYawgmoth = cub.Abilities.OfType<ActivatedAbility>().Count(a => a.GrantedFrom is not null);
                return ExileWithCauldron(t, p, ballista, cub);
            }
            IReadOnlyList<string> Offered(Permanent who) =>
                p.LegalActions!.ActivatableAbilities.Where(a => a.PermanentInstanceId == who.InstanceId && a.Kind == "Activated")
                    .Select(a => who.Abilities.OfType<ActivatedAbility>().Single(x => x.Id == a.AbilityId).GrantedFrom?.Text ?? "?")
                    .ToList();
            switch (step++)
            {
                case 0:
                    offeredOnCub = Offered(cub);
                    var dtos = Snapshot(t, cub).Where(a => a.Kind == "Activated").ToList();
                    labelsOnCub = dtos.Select(a => a.Description).ToList();
                    pingDto = dtos.FirstOrDefault(a => a.Text == BallistaPing);
                    start = (t.Alice.LifeTotal, t.Alice.Zones.Hand.Count);
                    // Yawgmoth's first ability: sacrifice the Wolf (undying), -1/-1 on the Wurm.
                    t.PreferTargets.Clear();
                    t.PreferTargets.Add(wolf.InstanceId);
                    t.TargetOrder.Enqueue(wurm.InstanceId);
                    return new ActivateAbilityCommand(cub.InstanceId, Granted(cub, YawgSac).Id);
                case 1:
                    afterSac = (t.Alice.LifeTotal, t.Alice.Zones.Hand.Count, wurm.Counters.Count(CounterType.MinusOneMinusOne), Plus(wolf), wolf.Zone);
                    offeredOnWolf = Offered(wolf);
                    labelsOnWolf = Snapshot(t, wolf).Where(a => a.Kind == "Activated").Select(a => a.Description).ToList();
                    // Yawgmoth's second ability: discard a card, proliferate the Cub.
                    t.PreferTargets.Clear();
                    t.PreferTargets.Add(cub.InstanceId);
                    return new ActivateAbilityCommand(cub.InstanceId, Granted(cub, YawgProliferate).Id);
                case 2:
                    afterProliferate = Plus(cub);
                    // Walking Ballista's first ability, as the Cub.
                    return new ActivateAbilityCommand(cub.InstanceId, Granted(cub, BallistaPump).Id);
                case 3:
                    afterPump = Plus(cub);
                    lock (damage) damage.Clear();
                    // Walking Ballista's second ability, as the Cub, at Bob.
                    t.TargetOrder.Enqueue(t.Bob.Id);
                    return new ActivateAbilityCommand(cub.InstanceId, Granted(cub, BallistaPing).Id);
                default:
                    return null;
            }
        });

        t.Problems.Should().BeEmpty();
        cubWithOnlyYawgmoth.Should().Be(2, "with Yawgmoth alone exiled the Cub had Yawgmoth's two activated abilities");
        offeredOnCub.Should().BeEquivalentTo(
            [YawgSac, YawgProliferate, BallistaPump, BallistaPing],
            "with Yawgmoth and Walking Ballista exiled, the Cub has all four activated abilities and each is offered (CR 613.1f, 607.2a)");
        labelsOnCub.Should().BeEquivalentTo(
        [
            YawgSac + " (from Yawgmoth, Thran Physician)",
            YawgProliferate + " (from Yawgmoth, Thran Physician)",
            BallistaPump + " (from Walking Ballista)",
            BallistaPing + " (from Walking Ballista)",
        ], "the snapshot labels each granted ability with its text and the card it came from");
        pingDto.Should().NotBeNull();
        pingDto!.Cost.Should().Be("Remove a +1/+1 counter from this creature");
        pingDto.GrantedFromCardName.Should().Be("Walking Ballista");
        pingDto.GrantedFromCardId.Should().Be(ballista.InstanceId);
        pingDto.GrantedByCardId.Should().Be(cauldron.InstanceId);

        afterSac.Should().Be((start.Life - 1, start.Hand + 1, 1, 1, ZoneType.Battlefield),
            "Yawgmoth's ability: 1 life paid, the Wolf sacrificed, -1/-1 on the Wurm, a card drawn; undying returned the Wolf with a +1/+1 counter");
        offeredOnWolf.Should().BeEquivalentTo(
            [YawgSac, YawgProliferate, BallistaPump, BallistaPing],
            "the Wolf that undying returned is a new object with a +1/+1 counter: it has all four (CR 400.7)");
        labelsOnWolf.Should().Contain(BallistaPing + " (from Walking Ballista)");

        afterProliferate.Should().Be(3, "proliferate added a +1/+1 counter to the Cub (2 -> 3)");
        afterPump.Should().Be(4, "Walking Ballista's {4} ability put a +1/+1 counter on the Cub, the creature using it (CR 201.5)");
        Plus(cub).Should().Be(3, "the ping's cost removed a counter from the Cub");
        t.Bob.LifeTotal.Should().Be(19);
        damage.Should().ContainSingle().Which.Should().Be((cub.InstanceId, (Guid?)t.Bob.Id, 1),
            "the Cub, not the exiled Walking Ballista, deals the damage (CR 201.5)");
    }

    [Fact]
    [Validates("Agatha's Soul Cauldron", 2)]
    public async Task YawgmothYoungWolfAndWalkingBallistaUnderTheCauldron_LoopToAKill()
    {
        // The Yawgmoth deck's loop: Yawgmoth sacrifices Young Wolf (no counter:
        // undying returns it with a +1/+1 counter, CR 702.93a); with the counter
        // it has Walking Ballista's ability through the Cauldron; removing the
        // counter pings Bob and leaves a 1/1 Wolf with no counter. Repeat.
        var t = LiveTable.Create(
            new Seat(Battlefield: [Cauldron, Yawgmoth, "Young Wolf"], Graveyard: ["Walking Ballista"]),
            new Seat());
        var yawgmoth = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var wolf = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var ballista = t.In(t.Alice, ZoneType.Graveyard, "Walking Ballista");
        t.Bob.LoseLife(15);
        var bobStart = t.Bob.LifeTotal;
        var aliceStart = t.Alice.LifeTotal;
        var pings = 0;
        var sacrifices = 0;
        var sourcesHittingBob = new HashSet<Guid>();
        t.Facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            if (e.TargetPlayer?.Id == t.Bob.Id) lock (sourcesHittingBob) sourcesHittingBob.Add(e.SourceInstanceId);
        });

        await t.RunAsync(maxTurns: 1, alice: p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || t.Bob.LifeTotal <= 0) return null;
            // The Cauldron exiles Walking Ballista and puts its counter on Yawgmoth.
            if (ballista.Zone == ZoneType.Graveyard) return ExileWithCauldron(t, p, ballista, yawgmoth);
            if (wolf.Zone != ZoneType.Battlefield) return null;
            if (Plus(wolf) == 0)
            {
                // Yawgmoth: pay 1 life, sacrifice the Wolf; no target for the -1/-1 counter.
                t.DeclineTargets = true;
                t.PreferTargets.Clear();
                t.PreferTargets.Add(wolf.InstanceId);
                sacrifices++;
                var own = yawgmoth.Abilities.OfType<ActivatedAbility>()
                    .First(a => a.GrantedFrom is null && a.Costs.Any(c => c.Description.Contains("life", StringComparison.OrdinalIgnoreCase)));
                return new ActivateAbilityCommand(yawgmoth.InstanceId, own.Id);
            }
            // The returned Wolf has Walking Ballista's ability: ping Bob.
            t.DeclineTargets = false;
            t.TargetOrder.Enqueue(t.Bob.Id);
            pings++;
            var ping = Granted(wolf, BallistaPing);
            if (!p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == wolf.InstanceId && a.AbilityId == ping.Id))
                lock (t.Problems) t.Problems.Add("the Wolf's granted ping was not offered");
            return new ActivateAbilityCommand(wolf.InstanceId, ping.Id);
        });

        t.Problems.Should().BeEmpty();
        bobStart.Should().Be(5);
        t.Bob.LifeTotal.Should().BeLessThanOrEqualTo(0, "five pings from the looping Wolf killed Bob");
        t.Bob.HasLost.Should().BeTrue();
        pings.Should().Be(5);
        sacrifices.Should().Be(5);
        t.Alice.LifeTotal.Should().Be(aliceStart - 5, "each loop paid 1 life to Yawgmoth");
        sourcesHittingBob.Should().Equal(new[] { wolf.InstanceId }, "every ping was dealt by the Wolf (CR 201.5)");
    }
}
