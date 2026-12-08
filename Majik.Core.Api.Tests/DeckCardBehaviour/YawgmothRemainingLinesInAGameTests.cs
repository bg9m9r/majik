using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Players;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3825: the Yawgmoth deck's remaining printed lines proved in real games with
/// the deck-built cards (LiveTable, a scripted seat answered as a client).
/// Line 0 of Badgermole Cub and Grist is claimed only by the characteristics
/// proof (<c>CharacteristicsInAGameTests</c>), not here: both are listed there
/// with their items (#4128, #4171).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class YawgmothRemainingLinesInAGameTests
{
    private static readonly string[] Forests = ["Forest", "Forest", "Forest"];

    private static CardSnapshotDto OnBattlefield(LiveTable t, ICard card) =>
        t.Facade.GetStateFor(t.Alice.Id)!.Players.Single(p => p.Id == t.Alice.Id)
            .Battlefield.Cards.Single(c => c.InstanceId == card.InstanceId);

    private static ActivateAbilityCommand ActivateNonMana(ICard card)
    {
        var ability = ((Permanent)card).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        return new ActivateAbilityCommand(card.InstanceId, ability.Id);
    }

    /// <summary>Put the named cards on top of the player's library, in order.</summary>
    private static void OnTop(Player p, params string[] names)
    {
        for (var i = 0; i < names.Length; i++)
        {
            var c = p.Zones.Library.GetCards().First(x => x.Name == names[i]);
            p.Zones.Library.RemoveCard(c);
            p.Zones.Library.InsertCardAt(i, c);
        }
    }

    // ── Badgermole Cub ──────────────────────────────────────────────────

    [Fact]
    [Validates("Badgermole Cub", 1)]
    public async Task BadgermoleCub_Enters_EarthbendOne_TheChosenLandIsAOneOneHasteCreatureLand_TheOthersAreNot()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Badgermole Cub"], Battlefield: Forests), new Seat());
        var cub = t.In(t.Alice, ZoneType.Hand, "Badgermole Cub");
        var forests = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Forest").ToList();
        var target = forests[2];
        t.PreferTargets.Add(target.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cub)));

        t.Problems.Should().BeEmpty();
        cub.Zone.Should().Be(ZoneType.Battlefield);
        var animated = OnBattlefield(t, target);
        animated.Types.Should().Contain(["Land", "Creature"], "earthbend: the land becomes a creature, and is still a land (CR 701.59a)");
        animated.Power.Should().Be(1, "a 0/0 creature with a +1/+1 counter on it");
        animated.Toughness.Should().Be(1);
        ((Permanent)target).Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "earthbend 1 puts one +1/+1 counter on the land");
        OnBattlefield(t, forests[0]).Types.Should().NotContain("Creature", "only the target land is animated");
        OnBattlefield(t, forests[1]).Types.Should().NotContain("Creature");
    }

    [Fact]
    [Validates("Badgermole Cub", 2)]
    public async Task BadgermoleCub_TappingACreatureForMana_AddsAnAdditionalG_TappingALandDoesNot()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Badgermole Cub", "Llanowar Elves", "Forest"]), new Seat());
        var elves = t.In(t.Alice, ZoneType.Battlefield, "Llanowar Elves");
        var forest = t.In(t.Alice, ZoneType.Battlefield, "Forest");
        int? afterForest = null, afterElves = null;
        var stage = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (stage++)
            {
                case 0: return new ActivateManaAbilityCommand(forest.InstanceId, "G");
                case 1:
                    afterForest = t.Alice.ManaPool.Green;
                    return new ActivateManaAbilityCommand(elves.InstanceId, "G");
                case 2:
                    afterElves = t.Alice.ManaPool.Green;
                    return null;
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        afterForest.Should().Be(1, "a land is not a creature: tapping the Forest adds only its own {G}");
        afterElves.Should().Be(1 + 2, "tapping a creature for mana adds an additional {G} (CR 605.1b): the Elves' {G} and the Cub's");
    }

    // ── Delighted Halfling ──────────────────────────────────────────────

    [Fact]
    [Validates("Delighted Halfling", 1)]
    public async Task DelightedHalfling_TapForC_AddsOneColourlessMana_AnySpellMayBePaidWithIt()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Mind Stone"], Battlefield: ["Delighted Halfling", "Wastes"]), new Seat());
        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        int? colourless = null;
        var stage = 0;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            switch (stage++)
            {
                case 0: return new ActivateManaAbilityCommand(halfling.InstanceId, "C");
                case 1:
                    colourless = t.Alice.ManaPool.Colorless;
                    return LiveTable.Cast(stone);
                default: return null;
            }
        });

        t.Problems.Should().BeEmpty();
        colourless.Should().Be(1, "{T}: Add {C}");
        stone.Zone.Should().Be(ZoneType.Battlefield, "the unrestricted {C} and a Wastes paid for a non-legendary spell");
    }

    [Fact]
    public async Task DelightedHalfling_AnyColourMana_PaysALegendarySpell_NotANonLegendaryOne()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Isamaru, Hound of Konda", "Shock"], Battlefield: ["Delighted Halfling"]), new Seat());
        var isamaru = t.In(t.Alice, ZoneType.Hand, "Isamaru, Hound of Konda");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        IReadOnlyCollection<Guid>? castable = null;
        var sent = false;
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            castable = p.LegalActions?.CastableCardIds.ToList();
            return LiveTable.Cast(isamaru);
        });

        t.Problems.Should().BeEmpty();
        castable.Should().NotBeNull();
        castable!.Should().Contain(isamaru.InstanceId, "the Halfling's {W} pays for a legendary spell (CR 106.4)");
        castable.Should().NotContain(shock.InstanceId, "its restricted {R} may not be spent on a non-legendary spell (CR 106.6)");
        isamaru.Zone.Should().Be(ZoneType.Battlefield);
        shock.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task DelightedHalfling_ALegendarySpellPaidWithOtherMana_CanBeCountered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Isamaru, Hound of Konda"], Battlefield: ["Plains"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var isamaru = t.In(t.Alice, ZoneType.Hand, "Isamaru, Hound of Konda");
        var counter = t.In(t.Bob, ZoneType.Hand, "Counterspell");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(isamaru)),
            p => counter.Zone == ZoneType.Hand && isamaru.Zone == ZoneType.Stack ? LiveTable.Cast(counter) : null);

        isamaru.Zone.Should().Be(ZoneType.Graveyard, "control: paid with a Plains, the same spell is countered");
    }

    [Fact]
    [Validates("Delighted Halfling", 2)]
    public async Task DelightedHalfling_ALegendarySpellPaidWithItsMana_CantBeCountered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Isamaru, Hound of Konda"], Battlefield: ["Delighted Halfling"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var isamaru = t.In(t.Alice, ZoneType.Hand, "Isamaru, Hound of Konda");
        var counter = t.In(t.Bob, ZoneType.Hand, "Counterspell");
        var countered = false;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(isamaru)),
            p =>
            {
                if (counter.Zone != ZoneType.Hand || isamaru.Zone != ZoneType.Stack) return null;
                countered = true;
                return LiveTable.Cast(counter);
            });

        t.Problems.Should().BeEmpty();
        countered.Should().BeTrue("the opponent did get to cast Counterspell on it");
        isamaru.Zone.Should().Be(ZoneType.Battlefield, "paid with the Halfling's mana, the legendary spell can't be countered (CR 701.5b)");
    }

    [Fact]
    public async Task DelightedHalfling_PartOfALegendarySpellsCostPaidWithItsMana_CantBeCountered()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thalia, Guardian of Thraben"], Battlefield: ["Delighted Halfling", "Plains"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var thalia = t.In(t.Alice, ZoneType.Hand, "Thalia, Guardian of Thraben");
        var counter = t.In(t.Bob, ZoneType.Hand, "Counterspell");

        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        var stage = 0;

        // The Halfling's {C} is unrestricted: tap it for its coloured mana first, so the Plains pays only the rest.
        await t.RunAsync(p =>
            {
                if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                return stage++ switch
                {
                    0 => new ActivateManaAbilityCommand(halfling.InstanceId, "W"),
                    1 => LiveTable.Cast(thalia),
                    _ => null,
                };
            },
            p => counter.Zone == ZoneType.Hand && thalia.Zone == ZoneType.Stack ? LiveTable.Cast(counter) : null);

        t.Problems.Should().BeEmpty();
        thalia.Zone.Should().Be(ZoneType.Battlefield, "one of the mana spent on it was the Halfling's: that spell can't be countered");
    }

    [Fact]
    public async Task DelightedHalfling_AnUnrestrictedColourlessManaPayingAPartOfALegendarySpell_LeavesItCounterable()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Thalia, Guardian of Thraben"], Battlefield: ["Delighted Halfling", "Plains"]),
            new Seat(Hand: ["Counterspell"], Battlefield: ["Island", "Island"]));
        var thalia = t.In(t.Alice, ZoneType.Hand, "Thalia, Guardian of Thraben");
        var counter = t.In(t.Bob, ZoneType.Hand, "Counterspell");
        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");
        var stage = 0;

        await t.RunAsync(p =>
            {
                if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                return stage++ switch
                {
                    0 => new ActivateManaAbilityCommand(halfling.InstanceId, "C"),
                    1 => LiveTable.Cast(thalia),
                    _ => null,
                };
            },
            p => counter.Zone == ZoneType.Hand && thalia.Zone == ZoneType.Stack ? LiveTable.Cast(counter) : null);

        t.Problems.Should().BeEmpty();
        thalia.Zone.Should().Be(ZoneType.Graveyard, "the Halfling's {C} is unrestricted and carries no rider: the spell is countered");
    }

    // ── Dredger's Insight ───────────────────────────────────────────────

    [Fact]
    [Validates("Dredger's Insight", 2)]
    public async Task DredgersInsight_Enters_MillsFour_AndMayTakeAnArtifactCreatureOrLand_NotAnInstantOrSorcery()
    {
        // Top four: an instant, a creature, a sorcery and a land (a "may" answered yes).
        var t = LiveTable.Create(
            new Seat(Hand: ["Dredger's Insight"], Battlefield: ["Forest", "Forest"],
                Library: ["Shock", "Grizzly Bears", "Pyroclasm", "Mountain", "Memnite"]),
            new Seat());
        var insight = t.In(t.Alice, ZoneType.Hand, "Dredger's Insight");
        var bears = t.In(t.Alice, ZoneType.Library, "Grizzly Bears");
        var mountain = t.In(t.Alice, ZoneType.Library, "Mountain");
        var shock = t.In(t.Alice, ZoneType.Library, "Shock");
        var pyroclasm = t.In(t.Alice, ZoneType.Library, "Pyroclasm");
        var memnite = t.In(t.Alice, ZoneType.Library, "Memnite");
        t.PreferTargets.Add(bears.InstanceId);

        // The library is shuffled at the start of the game: set the top four once the game is running.
        await t.RunAsync(t.InMain(() =>
        {
            OnTop(t.Alice, "Shock", "Grizzly Bears", "Pyroclasm", "Mountain", "Memnite");
            return LiveTable.Cast(insight);
        }));

        t.Problems.Should().BeEmpty();
        insight.Zone.Should().Be(ZoneType.Battlefield);
        var eligible = t.Prompts.Where(p => p.RevealView is not null).SelectMany(p => p.RevealView!.EligibleInstanceIds).ToList();
        eligible.Should().Contain([bears.InstanceId, mountain.InstanceId], "a creature and a land among the milled cards may be taken");
        eligible.Should().NotContain([shock.InstanceId, pyroclasm.InstanceId], "an instant and a sorcery are not artifact, creature or land cards");
        bears.Zone.Should().Be(ZoneType.Hand, "the chosen creature card is put into hand");
        new[] { shock, mountain, pyroclasm }.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard, "the other milled cards stay in the graveyard");
        memnite.Zone.Should().Be(ZoneType.Library, "exactly four cards are milled");
    }

    [Fact]
    public async Task DredgersInsight_ACreatureCardLeaving_GainsOneLife()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bojuka Bog"], Battlefield: ["Dredger's Insight"], Graveyard: ["Grizzly Bears"]),
            new Seat());
        var bog = t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");
        t.PreferTargets.Add(t.Alice.Id);

        await t.RunAsync(t.InMain(() => new PlayLandCommand(bog.InstanceId)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(21, "a creature card left the graveyard: gain 1 life");
    }

    [Fact]
    [Validates("Dredger's Insight", 1)]
    public async Task DredgersInsight_SeveralCardsLeavingAtOnce_GainOneLifeNotOnePerCard()
    {
        // CR 603.2c: "one or more ... leave" is one trigger for one event.
        // Bojuka Bog exiles a creature, an artifact creature and an instant together: 20 + 1, not 20 + 2.
        var t = LiveTable.Create(
            new Seat(Hand: ["Bojuka Bog"], Battlefield: ["Dredger's Insight"], Graveyard: ["Grizzly Bears", "Memnite", "Shock"]),
            new Seat());
        var bog = t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");
        t.PreferTargets.Add(t.Alice.Id);

        await t.RunAsync(t.InMain(() => new PlayLandCommand(bog.InstanceId)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(21, "one event, one trigger: one life however many cards left");
    }

    [Fact]
    public async Task DredgersInsight_TwoSeparateEvents_GainOneLifeEach()
    {
        // Event 1: Tormod's Crypt exiles a creature card; it resolves. Event 2, later: a creature card is
        // put into the graveyard and Bojuka Bog exiles it. Two events, two triggers.
        var t = LiveTable.Create(
            new Seat(Hand: ["Bojuka Bog"], Battlefield: ["Dredger's Insight", "Tormod's Crypt"],
                Library: ["Memnite"], Graveyard: ["Grizzly Bears"]),
            new Seat());
        var crypt = t.In(t.Alice, ZoneType.Battlefield, "Tormod's Crypt");
        var bog = t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");
        var memnite = t.In(t.Alice, ZoneType.Library, "Memnite");
        t.PreferTargets.Add(t.Alice.Id);

        await t.RunAsync(t.InMain(
            () => ActivateNonMana(crypt),
            () =>
            {
                t.Alice.Zones.Library.RemoveCard(memnite);
                t.Alice.Zones.Graveyard.AddCard(memnite);
                return new PlayLandCommand(bog.InstanceId);
            }));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(22, "two separate events: one life each");
    }

    [Fact]
    public async Task DredgersInsight_OnlyInstantsAndSorceriesLeaving_GainNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Bojuka Bog"], Battlefield: ["Dredger's Insight"], Graveyard: ["Shock", "Pyroclasm"]),
            new Seat());
        var bog = t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");
        t.PreferTargets.Add(t.Alice.Id);

        await t.RunAsync(t.InMain(() => new PlayLandCommand(bog.InstanceId)));

        t.Problems.Should().BeEmpty();
        t.Alice.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(20, "an instant and a sorcery are not artifact or creature cards");
    }

    [Fact]
    public async Task DredgersInsight_AnOpponentsGraveyardCardLeaving_GainsNothing()
    {
        // "Leave YOUR graveyard": the Bog aimed at Bob exiles his graveyard, not Alice's.
        var t = LiveTable.Create(
            new Seat(Hand: ["Bojuka Bog"], Battlefield: ["Dredger's Insight"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var bog = t.In(t.Alice, ZoneType.Hand, "Bojuka Bog");
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(() => new PlayLandCommand(bog.InstanceId)));

        t.Problems.Should().BeEmpty();
        t.Bob.Zones.Graveyard.Count.Should().Be(0);
        t.Alice.LifeTotal.Should().Be(20, "the card left Bob's graveyard, not Alice's");
    }

    // ── Endurance ───────────────────────────────────────────────────────

    [Fact]
    [Validates("Endurance", 4)]
    public async Task Endurance_EvokedByExilingAGreenCardFromHand_PaysNoMana_AndIsSacrificed()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Endurance", "Llanowar Elves", "Shock"]), new Seat(Graveyard: ["Grizzly Bears"]));
        var endurance = t.In(t.Alice, ZoneType.Hand, "Endurance");
        var elves = t.In(t.Alice, ZoneType.Hand, "Llanowar Elves");
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        t.PreferTargets.Add(t.Bob.Id);
        t.PreferTargets.Add(elves.InstanceId);
        string? optionId = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            optionId = p.LegalActions?.CastOptions?.FirstOrDefault(o => o.CardInstanceId == endurance.InstanceId && o.Kind == "Evoke")?.Id;
            return optionId is null ? null : new CastSpellCommand(endurance.InstanceId, Array.Empty<Guid>(), null, null, optionId);
        });

        t.Problems.Should().BeEmpty();
        optionId.Should().NotBeNull("Evoke is offered with no mana and a green card in hand (CR 702.74a)");
        t.Alice.Zones.Exile.GetCards().Should().Contain(c => c.InstanceId == elves.InstanceId, "the green card is exiled as the evoke cost");
        shock.Zone.Should().Be(ZoneType.Hand, "only a green card can be exiled");
        endurance.Zone.Should().Be(ZoneType.Graveyard, "when it enters its evoke cost was paid: it is sacrificed (CR 702.74a)");
        t.Bob.Zones.Graveyard.Count.Should().Be(0, "it still entered: its enters trigger put Bob's graveyard on the bottom of his library");
    }

    [Fact]
    [Validates("Endurance", 4)]
    public async Task Endurance_NoGreenCardInHand_EvokeIsNotOffered()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Endurance", "Shock"]), new Seat());
        var endurance = t.In(t.Alice, ZoneType.Hand, "Endurance");
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (sent || !t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            sent = true;
            offered = p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == endurance.InstanceId && o.Kind == "Evoke") == true;
            return new CastSpellCommand(endurance.InstanceId, Array.Empty<Guid>(), null, null, "Evoke");
        });

        offered.Should().BeFalse("Endurance itself is not another green card in hand, and Shock is red");
        endurance.Zone.Should().Be(ZoneType.Hand, "the evoke cast is refused");
    }

    // ── Agatha's Soul Cauldron ──────────────────────────────────────────

    [Fact]
    [Validates("Agatha's Soul Cauldron", 3)]
    public async Task Cauldron_Tap_ExilesACreatureCard_AndPutsAPlusOneCounterOnATargetCreatureYouControl()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant", "Grizzly Bears"]),
            new Seat(Graveyard: ["Grizzly Bears"]));
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var bobBears = t.In(t.Bob, ZoneType.Graveyard, "Grizzly Bears");
        // The card from the graveyard is chosen first, then the creature that gets the counter.
        t.TargetOrder.Enqueue(bobBears.InstanceId);
        t.TargetOrder.Enqueue(giant.InstanceId);

        await t.RunAsync(t.InMain(() => ActivateNonMana(cauldron)));

        t.Problems.Should().BeEmpty();
        ((Permanent)cauldron).IsTapped.Should().BeTrue("{T} is part of the cost");
        bobBears.Zone.Should().Be(ZoneType.Exile, "a card from any graveyard is exiled");
        giant.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1, "a creature card was exiled this way: a counter on the target creature (CR 603.12)");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "only the target creature gets it");
    }

    [Fact]
    [Validates("Agatha's Soul Cauldron", 3)]
    public async Task Cauldron_Tap_ExilingANonCreatureCard_PutsNoCounter()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant"], Graveyard: ["Shock"]), new Seat());
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var shock = t.In(t.Alice, ZoneType.Graveyard, "Shock");
        t.TargetOrder.Enqueue(shock.InstanceId);
        t.PreferTargets.Add(giant.InstanceId);

        await t.RunAsync(t.InMain(() => ActivateNonMana(cauldron)));

        t.Problems.Should().BeEmpty();
        shock.Zone.Should().Be(ZoneType.Exile);
        giant.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0, "an instant card was exiled: no counter");
    }

    private static bool Offered(PromptDto p, ICard card, IActivatedAbility ability) =>
        p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id) == true;

    [Fact]
    [Validates("Agatha's Soul Cauldron", 1)]
    public async Task Cauldron_AForestPaysTheRedOfACreaturesAbility_OfferedAndPaid_ButNotASpellsRed()
    {
        // Grim Lavamancer: "{R}, {T}, Exile two cards from your graveyard: 2 damage."
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Grim Lavamancer", "Forest", "Shock"],
                Graveyard: ["Opt", "Opt"]),
            new Seat());
        var lavamancer = t.In(t.Alice, ZoneType.Battlefield, "Grim Lavamancer");
        var forest = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Forest");
        var ability = lavamancer.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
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

        t.Problems.Should().BeEmpty();
        offered.Should().BeTrue("the Forest's mana pays {R} for a creature's ability (CR 609.4b); listed equals accepted");
        forest.IsTapped.Should().BeTrue("the Forest paid");
        t.Bob.LifeTotal.Should().Be(18, "Lavamancer's 2 damage resolved");
    }

    [Fact]
    [Validates("Agatha's Soul Cauldron", 1)]
    public async Task Cauldron_AnyColourIsOnlyForCreatureAbilities_NotForSpellsOrOtherAbilities()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Shock"],
                Battlefield: ["Agatha's Soul Cauldron", "Castle Ardenvale", "Forest", "Forest", "Forest", "Forest"]),
            new Seat());
        var shock = t.In(t.Alice, ZoneType.Hand, "Shock");
        var castle = t.In(t.Alice, ZoneType.Battlefield, "Castle Ardenvale");
        var castleAbility = castle.Abilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
        bool? shockOffered = null, castleOffered = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || shockOffered is not null) return null;
            shockOffered = p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == shock.InstanceId) == true;
            castleOffered = Offered(p, castle, castleAbility);
            return null;
        });

        shockOffered.Should().BeFalse("the permission is for abilities, not spells: Shock's {R} needs red mana");
        castleOffered.Should().BeFalse("a land's ability is not an ability of a creature: {W}{W} needs white mana");
    }

    /// <summary>Exile <paramref name="card"/> with the Cauldron; the +1/+1 counter goes on <paramref name="bearer"/>.</summary>
    private static async Task ExileWithCauldron(LiveTable t, ICard cauldron, ICard card, ICard bearer)
    {
        t.TargetOrder.Enqueue(card.InstanceId);
        t.TargetOrder.Enqueue(bearer.InstanceId);
        await t.RunAsync(t.InMain(() => ActivateNonMana(cauldron)));
        t.Problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Grim Lavamancer", false)]
    [InlineData("Viscera Seer", false)]
    [InlineData("Llanowar Elves", true)]
    [Validates("Agatha's Soul Cauldron", 2)]
    public async Task Cauldron_ACreatureWithAPlusOneCounter_HasTheActivatedAbilitiesOfTheExiledCreatureCard_OneWithoutDoesNot(
        string exiled, bool isManaAbility)
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant", "Grizzly Bears"], Graveyard: [exiled]),
            new Seat());
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var card = t.In(t.Alice, ZoneType.Graveyard, exiled);

        await ExileWithCauldron(t, cauldron, card, giant);

        card.Zone.Should().Be(ZoneType.Exile);
        giant.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        var granted = giant.EffectiveAbilities.Where(a => isManaAbility ? a is IManaAbility : a is IActivatedAbility and not IManaAbility).ToList();
        granted.Should().NotBeEmpty("the Giant has a +1/+1 counter, so it has the exiled creature card's activated abilities (CR 613.1f)");
        granted.All(a => ReferenceEquals(a is IManaAbility m ? m.Source : ((IActivatedAbility)a).Source, giant))
            .Should().BeTrue("each granted ability is the bearer's own, not the exiled card's");
        bears.EffectiveAbilities.OfType<IActivatedAbility>().Should().BeEmpty("no +1/+1 counter, no grant");
    }

    [Fact]
    [Validates("Agatha's Soul Cauldron", 2)]
    public async Task Cauldron_CastInTheGame_GrantsTheSameWay()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Agatha's Soul Cauldron"], Battlefield: ["Forest", "Forest", "Hill Giant"], Graveyard: ["Llanowar Elves"]),
            new Seat());
        var cauldron = t.In(t.Alice, ZoneType.Hand, "Agatha's Soul Cauldron");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        t.TargetOrder.Enqueue(t.In(t.Alice, ZoneType.Graveyard, "Llanowar Elves").InstanceId);
        t.TargetOrder.Enqueue(giant.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cauldron), () => ActivateNonMana(cauldron)));

        t.Problems.Should().BeEmpty();
        giant.EffectiveAbilities.OfType<IManaAbility>().Should().NotBeEmpty("a Cauldron that entered in the game grants as one a game starts with does");
    }

    [Fact]
    [Validates("Agatha's Soul Cauldron", 2)]
    public async Task Cauldron_TheGrantIsLost_WhenTheCounterIsRemoved_OrTheCauldronLeaves()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant", "Grizzly Bears"], Graveyard: ["Llanowar Elves"]),
            new Seat());
        var cauldron = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var bears = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        await ExileWithCauldron(t, cauldron, t.In(t.Alice, ZoneType.Graveyard, "Llanowar Elves"), giant);
        giant.EffectiveAbilities.OfType<IManaAbility>().Should().NotBeEmpty();

        // A second creature gets a counter: it has the ability too.
        bears.Counters.Add(CounterType.PlusOnePlusOne, 1);
        t.Facade.ContinuousEffects.Compute(bears);
        bears.EffectiveAbilities.OfType<IManaAbility>().Should().NotBeEmpty("a +1/+1 counter puts a creature in the group (CR 611.2c)");

        bears.Counters.Remove(CounterType.PlusOnePlusOne, 1);
        t.Facade.ContinuousEffects.Compute(bears);
        bears.EffectiveAbilities.OfType<IManaAbility>().Should().BeEmpty("without its counter the creature no longer has it (CR 613.6e)");

        using (t.Facade.Game.EnterScope())
            t.Facade.Game.Services.Zones.MoveCard(cauldron, ZoneType.Battlefield, ZoneType.Graveyard);
        giant.EffectiveAbilities.OfType<IManaAbility>().Should().BeEmpty("the grant ends when the Cauldron leaves the battlefield");
    }

    [Fact]
    [Validates("Agatha's Soul Cauldron", 1)]
    [Validates("Agatha's Soul Cauldron", 2)]
    public async Task Cauldron_ACreatureWithACounterActivatesTheExiledLavamancersAbility_PayingWithAnyColour()
    {
        // #3825: the two lines together. The Forest pays {R} (line 1) for the
        // {R}, {T}, exile-two-cards ability the Giant has (line 2).
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Agatha's Soul Cauldron", "Hill Giant", "Forest"],
                Graveyard: ["Grim Lavamancer", "Opt", "Opt"]),
            new Seat());
        var cauldron = t.In(t.Alice, ZoneType.Battlefield, "Agatha's Soul Cauldron");
        var giant = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        var forest = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Forest");
        var lavamancer = t.In(t.Alice, ZoneType.Graveyard, "Grim Lavamancer");
        t.TargetOrder.Enqueue(lavamancer.InstanceId);
        t.TargetOrder.Enqueue(giant.InstanceId);
        t.PreferTargets.Add(t.Bob.Id);

        await t.RunAsync(t.InMain(
            () => ActivateNonMana(cauldron),
            () =>
            {
                var ping = giant.EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
                return new ActivateAbilityCommand(giant.InstanceId, ping.Id);
            }));

        t.Problems.Should().BeEmpty();
        forest.IsTapped.Should().BeTrue("the Forest's {G} paid the {R}");
        giant.IsTapped.Should().BeTrue("the granted ability's {T} taps the bearer");
        t.Bob.LifeTotal.Should().Be(18, "the granted ability resolved: 2 damage");
        t.Alice.Zones.Graveyard.GetCards().Should().BeEmpty("the two Opt were exiled as its cost");
    }
}
