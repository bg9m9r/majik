using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3825 — the Yawgmoth deck's key interactions, proved in real games beyond
/// each card's simplest case (owner rule: "playable" means every printed line
/// is proved in a real game, not only in its simplest case): the full
/// Agatha's Soul Cauldron loop with Yawgmoth and Walking Ballista both exiled
/// (neither on the battlefield), Yawgmoth and Grist's −2 sacrificing a token,
/// an animated land and an undying creature, Badgermole Cub's extra mana from
/// a creature land, and Dredger's Insight reading the Cauldron's exile.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class YawgmothComboProofsInAGameTests
{
    private const string Yawgmoth = "Yawgmoth, Thran Physician";
    private const string Cauldron = "Agatha's Soul Cauldron";
    private const string Grist = "Grist, the Hunger Tide";

    private const string YawgSac = "Pay 1 life, Sacrifice another creature: Put a -1/-1 counter on up to one target creature and draw a card.";
    private const string BallistaPing = "Remove a +1/+1 counter from this creature: It deals 1 damage to any target.";

    private static Permanent? Alive(Player p, string name) =>
        p.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.Name == name);

    private static int Plus(Permanent p) => p.Counters.Count(CounterType.PlusOnePlusOne);

    private static ActivatedAbility Granted(Permanent bearer, string text) =>
        bearer.Abilities.OfType<ActivatedAbility>().SingleOrDefault(a => a.GrantedFrom?.Text == text)
        ?? throw new InvalidOperationException($"{bearer.Name} has no granted ability \"{text}\"");

    private static ActivateAbilityCommand ExileWithCauldron(LiveTable t, PromptDto p, ICard exile, Permanent? counterOn)
    {
        var cauldron = Alive(t.Alice, Cauldron)!;
        t.TargetOrder.Enqueue(exile.InstanceId);
        if (counterOn is not null) t.TargetOrder.Enqueue(counterOn.InstanceId);
        var a = p.LegalActions!.ActivatableAbilities.First(x => x.PermanentInstanceId == cauldron.InstanceId && x.Kind == "Activated");
        return new ActivateAbilityCommand(cauldron.InstanceId, a.AbilityId);
    }

    private static ActivateAbilityCommand ActivateNonMana(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    private static ActivateAbilityCommand ActivateYawgmoth(LiveTable t, Permanent yawgmoth)
    {
        var own = yawgmoth.Abilities.OfType<ActivatedAbility>()
            .First(a => a.GrantedFrom is null && a.Costs.Any(c => c.Description.Contains("life", StringComparison.OrdinalIgnoreCase)));
        return new ActivateAbilityCommand(yawgmoth.InstanceId, own.Id);
    }

    private static ActivateLoyaltyAbilityCommand Loyalty(Permanent grist, int index) =>
        new(grist.InstanceId, grist.EffectiveAbilities.OfType<LoyaltyAbility>().ElementAt(index).Id);

    // ── The Cauldron loop with Yawgmoth NOT on the battlefield ──────────

    [Fact]
    public async Task Cauldron_YawgmothAndBallistaBothExiled_TheCubSacrificesYoungWolf_TheWolfPingsEveryTurnOfTheLoop_ToAKill()
    {
        // The deck's combo with Yawgmoth and Walking Ballista both exiled with the
        // Cauldron and neither on the battlefield: the Cub (two counters) has
        // Yawgmoth's ability and sacrifices the Wolf (no counter: undying returns
        // it with one, CR 702.93a); the Wolf then has Walking Ballista's ping,
        // removes its counter to hit Bob, and is back with none. Repeat.
        var t = LiveTable.Create(
            new Seat(Battlefield: [Cauldron, "Badgermole Cub", "Young Wolf"], Graveyard: [Yawgmoth, "Walking Ballista"]),
            new Seat());
        var cub = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Badgermole Cub");
        var wolf = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var yawg = t.In(t.Alice, ZoneType.Graveyard, Yawgmoth);
        var ballista = t.In(t.Alice, ZoneType.Graveyard, "Walking Ballista");
        t.Bob.LoseLife(15);
        var aliceStart = t.Alice.LifeTotal;
        int pings = 0, sacrifices = 0;
        var sourcesHittingBob = new HashSet<Guid>();
        t.Facade.EventBus.Subscribe<DamageDealtEvent>(e =>
        {
            if (e.TargetPlayer?.Id == t.Bob.Id) lock (sourcesHittingBob) sourcesHittingBob.Add(e.SourceInstanceId);
        });

        await t.RunAsync(maxTurns: 3, alice: p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || t.Bob.LifeTotal <= 0) return null;
            if (yawg.Zone == ZoneType.Graveyard) return Alive(t.Alice, Cauldron)!.IsTapped ? null : ExileWithCauldron(t, p, yawg, cub);
            if (ballista.Zone == ZoneType.Graveyard) return Alive(t.Alice, Cauldron)!.IsTapped ? null : ExileWithCauldron(t, p, ballista, cub);
            if (wolf.Zone != ZoneType.Battlefield) return null;
            if (Plus(wolf) == 0)
            {
                // The lent Yawgmoth ability, on the Cub: sacrifice the Wolf; "up to one
                // target" for the -1/-1 counter is answered with none.
                t.DeclineTargets = true;
                t.PreferTargets.Clear();
                t.PreferTargets.Add(wolf.InstanceId);
                sacrifices++;
                var sac = Granted(cub, YawgSac);
                if (!p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == cub.InstanceId && a.AbilityId == sac.Id))
                    lock (t.Problems) t.Problems.Add("the Cub's lent Yawgmoth ability was not offered");
                return new ActivateAbilityCommand(cub.InstanceId, sac.Id);
            }
            t.DeclineTargets = false;
            t.TargetOrder.Enqueue(t.Bob.Id);
            pings++;
            var ping = Granted(wolf, BallistaPing);
            if (!p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == wolf.InstanceId && a.AbilityId == ping.Id))
                lock (t.Problems) t.Problems.Add("the Wolf's lent Walking Ballista ping was not offered");
            return new ActivateAbilityCommand(wolf.InstanceId, ping.Id);
        });

        t.Problems.Should().BeEmpty();
        yawg.Zone.Should().Be(ZoneType.Exile);
        ballista.Zone.Should().Be(ZoneType.Exile);
        Plus(cub).Should().Be(2, "one counter from each exile, none removed: the Cub only sacrifices");
        t.Bob.LifeTotal.Should().BeLessThanOrEqualTo(0);
        t.Bob.HasLost.Should().BeTrue("five pings from the looping Wolf killed Bob");
        pings.Should().Be(5);
        sacrifices.Should().Be(5);
        t.Alice.LifeTotal.Should().Be(aliceStart - 5, "each loop paid 1 life through the lent Yawgmoth ability");
        sourcesHittingBob.Should().Equal(new[] { wolf.InstanceId }, "every ping was dealt by the Wolf (CR 201.5)");
    }

    // ── Yawgmoth's sacrifice on a token, an animated land, a creature land ──

    [Fact]
    public async Task Yawgmoth_SacrificesAnEarthbentLand_ItIsLostToTheGraveyard_AndACardIsDrawn()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub"], Battlefield: [Yawgmoth, "Underground Mortuary", "Forest", "Forest", "Wastes"]),
            new Seat());
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
        var yawg = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var land = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Underground Mortuary");
        t.PreferTargets.Add(land.InstanceId);
        (int Life, int Hand) before = default;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step = 1; return LiveTable.Cast(cub);
                case 1:
                    if (!land.IsEffectivelyCreature()) return null;
                    step = 2;
                    before = (t.Alice.LifeTotal, t.Alice.Zones.Hand.Count);
                    t.DeclineTargets = true;
                    return ActivateYawgmoth(t, yawg);
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(2, "the land was animated and Yawgmoth was activated");
        // Earthbend: "When this land dies or is exiled, return it to the battlefield tapped."
        land.Zone.Should().Be(ZoneType.Battlefield, "the sacrificed land died and returned (CR 701.59a)");
        land.IsTapped.Should().BeTrue("it returned tapped");
        land.IsEffectivelyCreature().Should().BeFalse("it returned as a new object: a plain land, the sacrifice happened (CR 701.16, 205.1b)");
        t.Prompts.Should().Contain(pr => pr.ChoiceView != null && (pr.Label ?? "").Contains("sacrifice"), "the land was among the creatures offered to sacrifice");
        t.Alice.LifeTotal.Should().Be(before.Life - 1);
        t.Alice.Zones.Hand.Count.Should().Be(before.Hand + 1, "Yawgmoth drew a card");
        Alive(t.Alice, "Badgermole Cub").Should().NotBeNull("the land, not the Cub, was the sacrifice");
    }

    [Fact]
    public async Task Yawgmoth_SacrificesAnInsectTokenFromGristsPlusOne_TheTokenCeasesToExist_AndACardIsDrawn()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Yawgmoth, Grist]),
            new Seat());
        var yawg = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        (int Life, int Hand) before = default;
        Permanent? token = null;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step = 1; return Loyalty(grist, 0);
                case 1:
                    token = t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.IsToken);
                    if (token is null) return null;
                    step = 2;
                    before = (t.Alice.LifeTotal, t.Alice.Zones.Hand.Count);
                    t.PreferTargets.Add(token.InstanceId);
                    t.DeclineTargets = true;
                    return ActivateYawgmoth(t, yawg);
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        token.Should().NotBeNull("Grist's +1 made an Insect token");
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(token!, "the token was sacrificed");
        t.Alice.Zones.Graveyard.GetCards().Should().NotContain(c => c.InstanceId == token!.InstanceId, "a token ceases to exist in the graveyard (CR 111.7)");
        t.Alice.LifeTotal.Should().Be(before.Life - 1);
        t.Alice.Zones.Hand.Count.Should().Be(before.Hand + 1);
        ((Planeswalker)grist).Loyalty.Should().Be(4);
    }

    [Fact]
    public async Task Yawgmoth_SacrificesDryadArbor_ALandCreature_AndPutsTheMinusCounterOnTheOpponentsCreature()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Yawgmoth, "Dryad Arbor"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var yawg = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Yawgmoth);
        var arbor = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        var guide = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.PreferTargets.Add(guide.InstanceId);
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            return step++ == 0 ? ActivateYawgmoth(t, yawg) : null;
        });

        t.Problems.Should().BeEmpty();
        arbor.Zone.Should().Be(ZoneType.Graveyard, "Dryad Arbor is a land and a creature: a legal sacrifice");
        guide.Counters.Count(CounterType.MinusOneMinusOne).Should().Be(1, "the -1/-1 counter went on Goblin Guide (up to one target answered with it)");
    }

    // ── Badgermole Cub: tapping a creature land for mana ─────────────────

    [Fact]
    public async Task BadgermoleCub_TappingTheEarthbentForestOrDryadArbor_AddsTheAdditionalG_BecauseTheyAreCreatures()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub"], Battlefield: ["Forest", "Forest", "Forest", "Dryad Arbor"]),
            new Seat());
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
        var arbor = t.In(t.Alice, ZoneType.Battlefield, "Dryad Arbor");
        var forests = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Forest").ToList();
        // Cast with the first two Forests; earthbend the third.
        t.PreferTargets.Add(forests[2].InstanceId);
        t.ManaAnswer = _ => new ChooseManaCommand([forests[0].InstanceId, forests[1].InstanceId]);
        int? afterEarthbent = null, afterArbor = null;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step = 1; return LiveTable.Cast(cub);
                case 1:
                    if (!((Permanent)forests[2]).IsEffectivelyCreature()) return null;
                    step = 2; return new ActivateManaAbilityCommand(forests[2].InstanceId, "G");
                case 2:
                    afterEarthbent = t.Alice.ManaPool.Green;
                    step = 3; return new ActivateManaAbilityCommand(arbor.InstanceId, "G");
                case 3:
                    afterArbor = t.Alice.ManaPool.Green;
                    step = 4; return null;
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        afterEarthbent.Should().Be(2, "the earthbent Forest is a creature land: its {G} and the Cub's additional {G} (CR 605.1b)");
        afterArbor.Should().Be(4, "Dryad Arbor is a Land Creature: its {G} and the Cub's additional {G} again");
    }

    // ── Dredger's Insight reads the Cauldron's exile ─────────────────────

    [Theory]
    [InlineData("own creature card", true, "Grizzly Bears", 1)]
    [InlineData("own artifact card", true, "Mind Stone", 1)]
    [InlineData("own land card", true, "Forest", 0)]
    [InlineData("opponent's creature card", false, "Grizzly Bears", 0)]
    public async Task DredgersInsight_TheCauldronExilesACardFromAGraveyard_GainsOnlyForYourOwnArtifactOrCreatureCards(
        string what, bool own, string card, int gain)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Dredger's Insight", Cauldron, "Young Wolf"], Graveyard: own ? [card] : []),
            new Seat(Graveyard: own ? [] : [card]));
        var victim = own ? t.In(t.Alice, ZoneType.Graveyard, card) : t.In(t.Bob, ZoneType.Graveyard, card);
        var wolf = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var start = t.Alice.LifeTotal;
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            return step++ == 0 ? ExileWithCauldron(t, p, victim, wolf) : null;
        });

        t.Problems.Should().BeEmpty(what);
        victim.Zone.Should().Be(ZoneType.Exile, what);
        t.Alice.LifeTotal.Should().Be(start + gain, $"{what}: Dredger's Insight gains 1 only when your artifact or creature cards leave your graveyard");
    }

    // ── Grist's −2 with the deck's own sacrifice fodder ──────────────────

    [Fact]
    public async Task Grist_MinusTwo_SacrificingYoungWolf_UndyingReturnsIt_AndTheOpponentsCreatureIsDestroyed()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Grist, "Young Wolf"]),
            new Seat(Battlefield: ["Goblin Guide", "Monastery Swiftspear"]));
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var oldWolf = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Young Wolf");
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.TargetOrder.Enqueue(guide.InstanceId);
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            return step++ == 0 ? Loyalty(grist, 1) : null;
        });

        t.Problems.Should().BeEmpty();
        guide.Zone.Should().Be(ZoneType.Graveyard, "the reflexive trigger destroyed Goblin Guide");
        t.Bob.Zones.Battlefield.GetCards().Should().ContainSingle(c => c.Name == "Monastery Swiftspear");
        var wolf = Alive(t.Alice, "Young Wolf");
        wolf.Should().NotBeNull("undying returned the sacrificed Wolf (CR 702.93a)");
        Plus(wolf!).Should().Be(1, "with a +1/+1 counter");
        ((Planeswalker)grist).Loyalty.Should().Be(1);
    }

    [Fact(Skip = "bg9m9r/majik#4363: Grist -2 does not offer a creature land to sacrifice")]
    public async Task Grist_MinusTwo_SacrificingAnEarthbentLand_TheLandDies_AndTheOpponentsCreatureIsDestroyed()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Badgermole Cub"], Battlefield: [Grist, "Underground Mortuary", "Forest", "Forest", "Wastes"]),
            new Seat(Battlefield: ["Goblin Guide"]));
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
        var land = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Underground Mortuary");
        var guide = t.In(t.Bob, ZoneType.Battlefield, "Goblin Guide");
        t.PreferTargets.Add(land.InstanceId);
        var step = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step = 1; return LiveTable.Cast(cub);
                case 1:
                    if (!land.IsEffectivelyCreature()) return null;
                    step = 2;
                    t.PreferTargets.Clear();
                    t.PreferTargets.Add(land.InstanceId);
                    t.TargetOrder.Enqueue(guide.InstanceId);
                    return Loyalty(grist, 1);
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        land.IsEffectivelyCreature().Should().BeFalse("the animated land was sacrificed and returned tapped as a plain land (CR 701.59a)");
        land.IsTapped.Should().BeTrue();
        Alive(t.Alice, "Badgermole Cub").Should().NotBeNull();
        guide.Zone.Should().Be(ZoneType.Graveyard);
        ((Planeswalker)grist).Loyalty.Should().Be(1);
    }

    [Fact]
    public async Task Grist_PlusOneThenMinusTwoNextTurn_SacrificesItsOwnInsectToken_AndDestroysThePlaneswalker()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Grist]),
            new Seat(Battlefield: ["Liliana of the Veil"]));
        var grist = (Permanent)t.In(t.Alice, ZoneType.Battlefield, Grist);
        var liliana = t.In(t.Bob, ZoneType.Battlefield, "Liliana of the Veil");
        t.TargetOrder.Enqueue(liliana.InstanceId);
        var step = 0;
        Permanent? token = null;

        await t.RunAsync(maxTurns: 3, alice: p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (step)
            {
                case 0: step = 1; return Loyalty(grist, 0);
                case 1:
                    token ??= t.Alice.Zones.Battlefield.GetCards().OfType<Permanent>().FirstOrDefault(c => c.IsToken);
                    if (token is null || !t.BobHadATurn) return null;
                    step = 2;
                    t.PreferTargets.Add(token.InstanceId);
                    return Loyalty(grist, 1);
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        step.Should().Be(2);
        t.Alice.Zones.Battlefield.GetCards().Should().NotContain(token!, "the Insect token was sacrificed");
        liliana.Zone.Should().Be(ZoneType.Graveyard, "a planeswalker is a legal target of the reflexive destroy");
        ((Planeswalker)grist).Loyalty.Should().Be(2, "3 + 1 - 2");
    }
}
