using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.CardText;
using Majik.Core.Rules;
using Majik.Core.Combat;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.ValueObjects;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using F = Majik.Core.Keywords.KeywordActionFamilies;

namespace Majik.Core.Api.Tests.Families;

public sealed class CopiedPermanentAbilitiesInAGameTests
{
    private static TestSeat Deck() => new(Deck: ["Lightning Bolt", "Island", "Forest", "Mountain"]);

    private static async Task<Creature> CastClone(TestGame game, Creature original)
    {
        var clone = (Creature)game.Place(game.Alice, "Clone", ZoneType.Hand);
        game.AddMana(game.Alice, "3U");
        game.Script(game.Alice).QueueFromPile(original);
        (await game.CastAsync(game.Alice, clone)).Should().BeTrue();
        await game.ResolveAsync();
        clone.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.Compute(clone).Name.Should().Be(original.Name);
        return clone;
    }

    // Rule 707.2: the actual frame supplies the costs, target and effect, including whose
    // creature can be targeted. Rule 113.7a: sacrificing the copy leaves its activation on the stack.
    [Theory]
    [InlineData("Clone", "Unregistered donor")]
    [InlineData("Clone", "Fiery Hellhound")]
    [InlineData("Rite of Replication", "Unregistered donor")]
    [InlineData("Rite of Replication", "Elvish Visionary")]
    [ExpectsRefusedAnswer(typeof(Decisions.ChooseTargets))]
    public async Task CopyPlaysTheDonorsActualDefinition(string copier, string name)
    {
        using var game = new TestGame(Deck(), Deck());
        var definition = CardDefinition.Creature(name, "{1}", 1, 3)
            .Activated(static c => c.SacrificeSelf(), static t => t.Target("target creature you control"),
                EffectDef.Pump(new Affected.Target(0), QuantityDef.Of(3), QuantityDef.Of(1))).Build();
        var donor = game.Place(game.Bob, (Creature)DefinitionBuild.Build(definition, game.Bob));
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        Creature copy;
        if (copier == "Clone")
        {
            copy = await CastClone(game, donor);
        }
        else
        {
            var rite = game.Place(game.Alice, copier, ZoneType.Hand);
            game.AddMana(game.Alice, "2UU");
            (await game.CastAsync(game.Alice, rite, donor)).Should().BeTrue();
            await game.ResolveAsync();
            copy = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        }

        game.Alice.Zones.Hand.GetCards().Should().BeEmpty("the in-memory donor has no enters trigger");
        var ability = copy.Abilities.OfType<ActivatedAbility>().Should().ContainSingle().Subject;
        ability.Definition.Should().BeSameAs(definition.Faces[0].Abilities.Single());
        ability.Source.Should().BeSameAs(copy);
        (await game.ActivateAsync(game.Alice, ability, donor)).Should().BeFalse();
        copy.Zone.Should().Be(ZoneType.Battlefield);
        (await game.ActivateAsync(game.Alice, ability, bears)).Should().BeTrue();
        copy.Zone.Should().NotBe(ZoneType.Battlefield);
        await game.ResolveAsync();
        (bears.Power, bears.Toughness).Should().Be((5, 3));
        donor.Zone.Should().Be(ZoneType.Battlefield);
        game.Services.Effects.ExpireEndOfTurn();
        (bears.Power, bears.Toughness).Should().Be((2, 2));
    }

    [Fact]
    public async Task ReplicatingTheFactoryBuiltVisionaryDrawsForTheTokenController()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = game.Place(game.Bob, "Elvish Visionary");
        var rite = game.Place(game.Alice, "Rite of Replication", ZoneType.Hand);
        var top = game.Alice.Zones.Library.GetCards().First();
        game.AddMana(game.Alice, "2UU");
        (await game.CastAsync(game.Alice, rite, original)).Should().BeTrue();
        await game.ResolveAsync();
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle().Which.Should().BeSameAs(top);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    [Theory]
    [Trait("Category", "Guard")]
    [InlineData("Glass Casket", "Sculpting Steel", "Grizzly Bears", "Runeclaw Bear")]
    [InlineData("Glass Casket", "Sculpting Steel", "Grizzly Bears", "Runeclaw Bear", true)]
    [InlineData("Brutal Cathar", "Clone", "Grizzly Bears", "Runeclaw Bear")]
    [InlineData("Leonin Relic-Warder", "Clone", "Darksteel Ingot", "Mind Stone")]
    public async Task EachPermanentReturnsOnlyWhatItExiled(string name, string copier, string firstName, string secondName, bool originalLeavesFirst = false)
    {
        using var game = new TestGame(Deck(), Deck());
        var first = game.Place(game.Alice, firstName);
        var second = game.Place(game.Bob, secondName);
        game.Script(game.Bob).QueueTargets([first]);
        game.Script(game.Bob).QueueYesNo(true);
        var original = await game.EnterAsync(game.Bob, name);
        await game.ResolveAsync();
        first.Zone.Should().Be(ZoneType.Exile);

        game.Script(game.Alice).QueueFromPile(original);
        game.Script(game.Alice).QueueTargets([second]);
        game.Script(game.Alice).QueueYesNo(true);
        var copy = await game.EnterAsync(game.Alice, copier);
        await game.ResolveAsync();
        second.Zone.Should().Be(ZoneType.Exile);

        var (leaver, staying) = originalLeavesFirst ? (original, copy) : (copy, original);
        var (returning, held) = originalLeavesFirst ? (first, second) : (second, first);
        game.Services.Zones.MoveCard(leaver, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        (returning.Zone, held.Zone).Should().Be((ZoneType.Battlefield, ZoneType.Exile));
        game.Services.Zones.MoveCard(staying, ZoneType.Battlefield, ZoneType.Graveyard);
        await game.ResolveAsync();
        held.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public async Task EachNeedleRestrictsItsOwnChosenName()
    {
        using var game = new TestGame(Deck(), Deck());
        game.Script(game.Bob).QueueCardName("Mind Stone");
        var needle = await game.EnterAsync(game.Bob, "Pithing Needle");
        ActivatedAbilityRestrictions.IsNameRestricted("Mind Stone").Should().BeTrue();

        game.Script(game.Alice).QueueFromPile(needle);
        game.Script(game.Alice).QueueCardName("Expedition Map");
        var steel = await game.EnterAsync(game.Alice, "Sculpting Steel");
        ActivatedAbilityRestrictions.IsNameRestricted("Expedition Map").Should().BeTrue();
        ActivatedAbilityRestrictions.IsNameRestricted("Mind Stone").Should().BeTrue();

        game.Services.Zones.MoveCard(steel, ZoneType.Battlefield, ZoneType.Graveyard);
        ActivatedAbilityRestrictions.IsNameRestricted("Expedition Map").Should().BeFalse();
        ActivatedAbilityRestrictions.IsNameRestricted("Mind Stone").Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Guard")]
    public async Task EachEngineerWeakensOnlyItsControllersChosenType()
    {
        using var game = new TestGame(Deck(), Deck());
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var elf = game.Place(game.Bob, "Llanowar Elves");
        game.Script(game.Bob).QueueChoice(c => [c.OfType<CreatureTypeOption>().Single(x => x.Name == "Bear")]);
        var engineer = await game.EnterAsync(game.Bob, "Plague Engineer");
        bears.GetToughness().Should().Be(1);

        game.Script(game.Alice).QueueFromPile(engineer);
        game.Script(game.Alice).QueueChoice(c => [c.OfType<CreatureTypeOption>().Single(x => x.Name == "Elf")]);
        var clone = await game.EnterAsync(game.Alice, "Clone");
        await game.ResolveAsync();
        elf.Zone.Should().Be(ZoneType.Graveyard);
        bears.GetToughness().Should().Be(1);
        game.Services.Zones.MoveCard(engineer, ZoneType.Battlefield, ZoneType.Graveyard);
        bears.GetToughness().Should().Be(2);
        clone.Zone.Should().Be(ZoneType.Battlefield);
    }

    private sealed class ChooseRed : StubAgent, IPlayerAgent
    {
        public Task<ManaColor> ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback, CancellationToken ct) =>
            Task.FromResult(ManaColor.Red);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public async Task CopiedManaAbilityReadsTheColorItsOwnReplacementChose()
    {
        using var game = new TestGame(Deck(), Deck());
        game.SetAgent(game.Bob, new ChooseRed());
        var heart = await game.EnterAsync(game.Bob, "Coldsteel Heart");
        game.Script(game.Alice).QueueFromPile(heart);
        var steel = await game.EnterAsync(game.Alice, "Sculpting Steel");

        heart.Abilities.OfType<ManaAbility>().Single().ManaGenerated.Should().Be(ManaCost.Parse("R"));
        steel.Abilities.OfType<ManaAbility>().Single().ManaGenerated.Should().Be(ManaCost.Parse("W"));
    }

    [Theory]
    [InlineData("Clever Impersonator", "Ichor Wellspring")]
    [InlineData("Copy Artifact", "Ichor Wellspring")]
    [InlineData("Mirrormade", "Ichor Wellspring")]
    [InlineData("Phyrexian Metamorph", "Ichor Wellspring")]
    [InlineData("Waxen Shapethief", "Ichor Wellspring")]
    [InlineData("Copy Artifact", "Skyscanner")]
    [InlineData("Imposter Mech", "Skyscanner")]
    [InlineData("Machine God's Effigy", "Skyscanner")]
    [InlineData("Mirrormade", "Skyscanner")]
    [InlineData("Sculpting Steel", "Skyscanner")]
    public async Task CopiedDrawTriggerWorksAcrossPermanentClasses(string copier, string name)
    {
        using var game = new TestGame(Deck(), Deck());
        var original = await game.EnterAsync(game.Bob, name);
        await game.ResolveAsync();
        game.Bob.Zones.Hand.GetCards().Should().ContainSingle();
        // Waxen Shapethief can copy only an artifact or creature its controller controls.
        if (copier == "Waxen Shapethief") original.ChangeController(game.Alice);
        game.Script(game.Alice).QueueFromPile(original);
        var copy = await game.EnterAsync(game.Alice, copier);
        await game.ResolveAsync();
        game.Alice.Zones.Hand.GetCards().Should().ContainSingle();
        if (name == "Ichor Wellspring")
        {
            game.Services.Zones.MoveCard(copy, ZoneType.Battlefield, ZoneType.Graveyard);
            await game.ResolveAsync();
            game.Alice.Zones.Hand.GetCards().Should().HaveCount(2);
        }
        game.Bob.Zones.Hand.GetCards().Should().ContainSingle();
    }

    [Fact]
    [ProvesFamily("line." + F.Explore, Scenario.Copy)]
    public async Task CloneExploresOnceForItsOwnController()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        var events = game.Record<KeywordActionEvent>();

        var clone = await CastClone(game, original);

        clone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        original.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Explore && e.Player == game.Alice && e.Objects.Single() == clone);
    }

    [Fact]
    [ProvesFamily("line." + F.Connive, Scenario.Copy)]
    public async Task CloneHasItsControllersTargetConnive()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Mob Lookout");
        var bears = (Creature)game.Place(game.Alice, "Grizzly Bears");
        var events = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueTargets([bears]);
        game.Script(game.Alice).QueueFromHand(hand => hand.Single());

        await CastClone(game, original);

        game.Alice.Zones.Graveyard.GetCards().Should().ContainSingle().Which.Name.Should().Be("Lightning Bolt");
        bears.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Connive && e.Player == game.Alice && e.Objects.Single() == bears);
    }

    [Fact]
    [ProvesFamily("line." + F.Exert, Scenario.Copy)]
    public async Task CloneCanExertAsItAttacksAndDealsTheLinkedDamage()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Glorybringer");
        var target = game.Place(game.Bob, "Hill Giant");
        var clone = await CastClone(game, original);
        var events = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(clone, game.Bob)]));
        game.Script(game.Alice).QueueYesNo(true);
        game.Script(game.Alice).QueueTargets([target]);

        await game.RunTurnAsync(game.Alice, turn: 2);

        target.Zone.Should().Be(ZoneType.Graveyard);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Exert && e.Player == game.Alice && e.Objects.Single() == clone);
        original.ExertedThisTurn.Should().BeFalse();
    }

    [Theory]
    [InlineData("Elvish Visionary", 1)]
    [InlineData("Mulldrifter", 2)]
    public async Task TheCopiedEntryTriggerDrawsForTheClonesController(string name, int count)
    {
        using var game = new TestGame(Deck(), Deck());
        var donor = (Creature)game.Place(game.Bob, name);
        var expected = game.Alice.Zones.Library.GetCards().Take(count).ToList();

        await CastClone(game, donor);

        game.Alice.Zones.Hand.GetCards().Should().BeEquivalentTo(expected);
        game.Bob.Zones.Hand.GetCards().Should().BeEmpty();
    }

    [Fact]
    public async Task CloneOfRumblingSentryScriesItsControllersLibrary()
    {
        using var game = new TestGame(Deck(), Deck());
        var donor = (Creature)game.Place(game.Bob, "Rumbling Sentry");
        var card = game.Alice.Zones.Library.GetCards().First();
        var events = game.Record<KeywordActionEvent>();
        game.Script(game.Alice).QueueScryDecision(new ScryAction.ScryDecision([card], []));

        await CastClone(game, donor);

        game.Alice.Zones.Library.GetCards().Last().Should().BeSameAs(card);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e => e.Action == F.Scry && e.Player == game.Alice);
    }

    [Fact]
    [Trait("Category", "Guard")]
    public async Task SuppressingCreatureEntryTriggersSuppressesBothKindsOfCopy()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        var events = game.Record<KeywordActionEvent>();
        // CR 603.6a — the trigger manager checks both kinds of entrant.
        game.Services.Triggers.CreatureEtbTriggerSuppressionCount = 1;
        var clone = await CastClone(game, original);
        var rite = game.Place(game.Alice, "Rite of Replication", ZoneType.Hand);
        game.AddMana(game.Alice, "2UU");
        (await game.CastAsync(game.Alice, rite, original)).Should().BeTrue();
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c.IsToken);
        clone.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        token.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        events.Should().BeEmpty();
    }

    [Fact]
    public async Task ACopyGetsThePrintedTriggerWithoutAGrantedDiesAbility()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        var malice = game.Place(game.Bob, "Undying Malice", ZoneType.Hand);
        game.AddMana(game.Bob, "B");
        (await game.CastAsync(game.Bob, malice, original)).Should().BeTrue();
        await game.ResolveAsync();

        var clone = await CastClone(game, original);
        var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
        game.AddMana(game.Alice, "R");
        (await game.CastAsync(game.Alice, bolt, clone)).Should().BeTrue();
        await game.ResolveAsync();

        clone.Zone.Should().Be(ZoneType.Graveyard, "CR 707.2 excludes the temporary dies ability");
        original.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    public async Task ATokenCopyExploresOnceOnEntry()
    {
        using var game = new TestGame(Deck(), Deck());
        var original = (Creature)game.Place(game.Bob, "Merfolk Branchwalker");
        // CR 707.9b — the first copy's 7/7 exception is copiable, its counter is not.
        game.Script(game.Bob).QueueFromPile(original);
        var giant = (Creature)await game.EnterAsync(game.Bob, "Quicksilver Gargantuan");
        await game.ResolveAsync();
        var entryPowers = new List<int>();
        game.Services.EventBus.Subscribe<CardMovedEvent>(move =>
        {
            if (move is { ToZone: ZoneType.Battlefield, Card: Creature { IsToken: true } token })
                entryPowers.Add(token.Power);
        });
        var events = game.Record<KeywordActionEvent>();
        var rite = game.Place(game.Alice, "Rite of Replication", ZoneType.Hand);
        game.AddMana(game.Alice, "2UU");

        (await game.CastAsync(game.Alice, rite, giant)).Should().BeTrue();
        await game.ResolveAsync();

        var token = game.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Should().ContainSingle().Subject;
        token.IsToken.Should().BeTrue();
        entryPowers.Should().Equal(7);
        token.Power.Should().Be(8);
        token.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        original.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(0);
        events.Should().ContainSingle().Which.Should().Match<KeywordActionEvent>(e =>
            e.Action == F.Explore && e.Player == game.Alice && e.Objects.Single() == token);
    }
}
