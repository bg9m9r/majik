using Majik.Core.Effects;
using Majik.Core.Api.Tests.DeckValidation;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using StackSpell = Majik.Core.Spells.Spell;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

public sealed class AnnouncedXInAGameTests
{
    private static ActivatedAbility Ability(ICard card) =>
        card.Abilities.OfType<ActivatedAbility>().Single(a => a is not IManaAbility);

    [Fact]
    [Validates("Kessig Wolf Run", 2)]
    public async Task WolfRun_PaysX_AndGrantsPowerAndTrampleUntilCleanup()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Forest"]));
        var land = (Permanent)game.Place(game.Alice, "Kessig Wolf Run");
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.AddMana(game.Alice, "2RG");
        game.Script(game.Alice).QueueX(2);

        (await game.ActivateAsync(game.Alice, Ability(land), bear)).Should().BeTrue();
        game.Alice.ManaPool.Total.Should().Be(0);
        land.IsTapped.Should().BeTrue();
        await game.ResolveAsync();

        ((CreatureCharacteristics)game.Services.Effects.Compute(bear)).Power.Should().Be(4);
        ((CreatureCharacteristics)game.Services.Effects.Compute(bear)).Toughness.Should().Be(2);
        Majik.Core.Combat.CombatAbilities.HasKeyword(bear, "Trample").Should().BeTrue();

        await game.RunTurnAsync(game.Alice);
        ((CreatureCharacteristics)game.Services.Effects.Compute(bear)).Power.Should().Be(2);
        Majik.Core.Combat.CombatAbilities.HasKeyword(bear, "Trample").Should().BeFalse();
    }

    [Fact]
    [Validates("The Mycosynth Gardens", 3)]
    public async Task Gardens_OffersWithOnlyPositiveX_AndUsesXInTheTargetFilter()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "The Mycosynth Gardens");
        var ring = game.Place(game.Alice, "Mind Stone");
        var token = new Artifact("Decoy", "{2}");
        token.MarkAsToken();
        game.Place(game.Alice, token);
        var opposing = game.Place(game.Bob, "Mind Stone");
        var ability = Ability(land);
        game.AddMana(game.Alice, "2");

        game.Script(game.Alice).QueueX(0);
        (await game.ActivateAsync(game.Alice, ability)).Should().BeFalse("there is no legal mana-value-zero target");
        land.IsTapped.Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(2);

        var zero = game.Place(game.Alice, "Ornithopter");
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, ability, ring)).Should().BeTrue();
        var offered = game.Script(game.Alice).TargetRequestsSeen.Last().LegalCandidates;
        offered.Should().Contain(ring).And.NotContain(new[] { zero, token, opposing });
        land.IsTapped.Should().BeTrue();
        await game.ResolveAsync();

        CardNames.Of(land).Should().Contain("Mind Stone");
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    public async Task Gardens_UsesTheSameXWhenRecheckingTheTarget()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "The Mycosynth Gardens");
        var ring = game.Place(game.Alice, "Mind Stone");
        game.AddMana(game.Alice, "2");
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, Ability(land), ring)).Should().BeTrue();

        game.Services.Zones.MoveCard(ring, ZoneType.Battlefield, ZoneType.Hand);
        await game.ResolveAsync();

        CardNames.Of(land).Should().Contain("The Mycosynth Gardens");
    }

    [Fact]
    [Validates("Lair of the Hydra", 3)]
    public async Task Lair_RejectsZero_AndBecomesAnXByXCreature()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Lair of the Hydra");
        game.AddMana(game.Alice, "2G");
        game.Script(game.Alice).QueueX(0);
        (await game.ActivateAsync(game.Alice, Ability(land))).Should().BeFalse();
        game.Alice.ManaPool.Total.Should().Be(3);

        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, Ability(land))).Should().BeTrue();
        await game.ResolveAsync();

        game.Alice.ManaPool.Total.Should().Be(0);
        land.IsEffectivelyCreature().Should().BeTrue();
        ((CreatureCharacteristics)game.Services.Effects.Compute(land)).Power.Should().Be(2);
        ((CreatureCharacteristics)game.Services.Effects.Compute(land)).Toughness.Should().Be(2);
    }

    [Fact]
    [Validates("Lavaclaw Reaches", 3)]
    public async Task Lavaclaw_AnimatesThenPaysSeparatelyForItsXPump()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "Lavaclaw Reaches");
        game.AddMana(game.Alice, "3BR");
        (await game.ActivateAsync(game.Alice, Ability(land))).Should().BeTrue();
        await game.ResolveAsync();

        ((CreatureCharacteristics)game.Services.Effects.Compute(land)).Power.Should().Be(2);
        ((CreatureCharacteristics)game.Services.Effects.Compute(land)).Toughness.Should().Be(2);
        var pump = land.EffectiveAbilities.OfType<ActivatedAbility>()
            .Single(a => Majik.Core.Costs.VariableXCostExpansion.HasVariableX(a.Costs));
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, pump)).Should().BeTrue();
        await game.ResolveAsync();
        ((CreatureCharacteristics)game.Services.Effects.Compute(land)).Power.Should().Be(4);
        ((CreatureCharacteristics)game.Services.Effects.Compute(land)).Toughness.Should().Be(2);
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    [Validates("Pernicious Deed", 1)]
    public async Task Deed_DestroysThePrintedTypesThroughXIncludingBothSides()
    {
        using var game = new TestGame();
        var deed = game.Place(game.Alice, "Pernicious Deed", ZoneType.Hand);
        var bear = game.Place(game.Alice, "Grizzly Bears");
        var stone = game.Place(game.Bob, "Mind Stone");
        var enchantment = game.Place(game.Bob, "Seal of Fire");
        var giant = game.Place(game.Bob, "Hill Giant");
        var land = game.Place(game.Bob, "Forest");
        game.AddMana(game.Alice, "3BG");

        (await game.CastAsync(game.Alice, deed)).Should().BeTrue();
        await game.ResolveAsync();
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, Ability(deed))).Should().BeTrue();
        deed.Zone.Should().Be(ZoneType.Graveyard);
        await game.ResolveAsync();

        new[] { bear.Zone, stone.Zone, enchantment.Zone }.Should().OnlyContain(z => z == ZoneType.Graveyard);
        new[] { giant.Zone, land.Zone }.Should().OnlyContain(z => z == ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Sigil of Distinction", 1)]
    public async Task Sigil_EntersWithTwoChargeCountersForXTwo()
    {
        using var game = new TestGame();
        var sigil = (Permanent)game.Place(game.Alice, "Sigil of Distinction", ZoneType.Hand);
        game.AddMana(game.Alice, "2");
        game.Script(game.Alice).QueueX(2);
        (await game.CastAsync(game.Alice, sigil)).Should().BeTrue();
        ((StackSpell)game.Services.Stack.Top!).ChosenX.Should().Be(2);
        await game.ResolveAsync();

        sigil.Zone.Should().Be(ZoneType.Battlefield);
        sigil.Counters.Count(CounterType.Charge).Should().Be(2);
        game.Alice.ManaPool.Total.Should().Be(0);
    }

    [Fact]
    [Validates("Engineered Explosives", 1)]
    [Validates("Engineered Explosives", 2)]
    public async Task Explosives_CountsColorsAndDestroysNonlandsAtThatManaValue()
    {
        using var game = new TestGame();
        var explosives = (Permanent)game.Place(game.Alice, "Engineered Explosives", ZoneType.Hand);
        var bear = game.Place(game.Bob, "Grizzly Bears");
        var elf = game.Place(game.Bob, "Llanowar Elves");
        var land = game.Place(game.Bob, "Forest");
        game.AddMana(game.Alice, "RG");
        game.Script(game.Alice).QueueX(2);
        (await game.CastAsync(game.Alice, explosives)).Should().BeTrue();
        await game.ResolveAsync();
        explosives.Counters.Count(CounterType.Charge).Should().Be(2);

        game.AddMana(game.Alice, "2");
        (await game.ActivateAsync(game.Alice, Ability(explosives))).Should().BeTrue();
        await game.ResolveAsync();
        explosives.Zone.Should().Be(ZoneType.Graveyard);
        bear.Zone.Should().Be(ZoneType.Graveyard);
        new[] { elf.Zone, land.Zone }.Should().OnlyContain(z => z == ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Steel Hellkite", 3)]
    public async Task Hellkite_UsesXAndOnlyHitsPlayersItDamaged()
    {
        using var game = new TestGame(new TestSeat(Deck: ["Forest"]), carol: new TestSeat());
        var dragon = (Permanent)game.Place(game.Alice, "Steel Hellkite");
        var destroyed = game.Place(game.Bob, "Grizzly Bears");
        var smaller = game.Place(game.Bob, "Llanowar Elves");
        var matchingButUndamaged = game.Place(game.Carol!, "Mind Stone");
        game.Place(game.Alice, "Wastes");
        game.Place(game.Alice, "Wastes");
        game.SetTurn(game.Alice, turn: 2);
        game.Script(game.Alice).QueueAttackers(new CombatPlan([new AttackerDeclaration(dragon, game.Bob)]));
        game.Script(game.Alice).QueueX(2);
        var sweep = dragon.Abilities.OfType<ActivatedAbility>().Single(a => a.OnceEachTurn);
        game.Script(game.Alice).QueuePriorityAt(StepStateType.PostCombatMain,
            _ => new PriorityAction.ActivateAbility(sweep, []));

        await game.RunTurnAsync(game.Alice, turn: 2);

        game.Bob.LifeTotal.Should().BeLessThan(20);
        destroyed.Zone.Should().Be(ZoneType.Graveyard);
        smaller.Zone.Should().Be(ZoneType.Battlefield);
        matchingButUndamaged.Zone.Should().Be(ZoneType.Battlefield);
    }

    [Fact]
    [Validates("Treasure Vault", 2)]
    public async Task TreasureVault_PaysForBothXSymbols()
    {
        using var game = new TestGame();
        var vault = game.Place(game.Alice, "Treasure Vault");
        game.AddMana(game.Alice, "4");
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, Ability(vault))).Should().BeTrue();
        vault.Zone.Should().Be(ZoneType.Graveyard);
        game.Alice.ManaPool.Total.Should().Be(0);
        await game.ResolveAsync();
        game.Alice.Zones.Battlefield.GetCards().Should().HaveCount(2).And.OnlyContain(c => c.Name == "Treasure");
    }

    [Fact]
    public async Task ACopyOfAPermanentSpellUsesItsX_ButReanimationDoesNot()
    {
        using var game = new TestGame();
        var sigil = (Permanent)game.Place(game.Alice, "Sigil of Distinction", ZoneType.Hand);
        game.AddMana(game.Alice, "2");
        game.Script(game.Alice).QueueX(2);
        (await game.CastAsync(game.Alice, sigil)).Should().BeTrue();

        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, game.Services.Stack.Top!);
        await game.ResolveAsync();
        foreach (var equipment in game.Alice.Zones.Battlefield.GetCards().OfType<Permanent>())
            equipment.Counters.Count(CounterType.Charge).Should().Be(2);
        game.Alice.Zones.Battlefield.GetCards().Should().HaveCount(2);

        game.Services.Zones.MoveCard(sigil, ZoneType.Battlefield, ZoneType.Graveyard);
        game.Services.Zones.MoveCard(sigil, ZoneType.Graveyard, ZoneType.Battlefield);
        sigil.Counters.Count(CounterType.Charge).Should().Be(0);
    }

    [Fact]
    public async Task PermanentSpellCopyKeepsXThroughAnEntryReplacementUnderAnotherController()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Authority of the Consuls");
        var walker = game.Place(game.Alice, "Hangarback Walker", ZoneType.Hand);
        game.AddMana(game.Alice, "4");
        game.Script(game.Alice).QueueX(2);
        (await game.CastAsync(game.Alice, walker)).Should().BeTrue();

        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, game.Services.Stack.Top!, game.Bob);
        await game.ResolveAsync();

        var token = game.Bob.Zones.Battlefield.GetCards().OfType<Permanent>().Should().ContainSingle().Subject;
        token.IsToken.Should().BeTrue();
        token.Controller.Should().BeSameAs(game.Bob);
        token.IsTapped.Should().BeTrue();
        token.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(2);
    }

    [Fact]
    public async Task QuicksandOffersOnlyGroundAttackers()
    {
        using var game = new TestGame();
        var sand = game.Place(game.Alice, "Quicksand");
        var ground = game.Place(game.Bob, "Hill Giant");
        var flying = (Permanent)game.Place(game.Bob, "Birds of Paradise");
        var bystander = game.Place(game.Bob, "Grizzly Bears");
        game.SetTurn(game.Bob, StepStateType.DeclareAttackers, turn: 2);
        LiveAttack.Declare(game.Bob, game.Alice, (Permanent)ground, flying);

        (await game.ActivateAsync(game.Alice, Ability(sand), ground)).Should().BeTrue();
        var offered = game.Script(game.Alice).TargetRequestsSeen.Last().LegalCandidates;
        offered.Should().Contain(ground).And.NotContain(new[] { flying, bystander });
        await game.ResolveAsync();

        var stats = (CreatureCharacteristics)game.Services.Effects.Compute((Permanent)ground);
        stats.Power.Should().Be(2);
        stats.Toughness.Should().Be(1);
    }

    [Fact]
    public async Task BotPicksThePayableTargetValueForGardens()
    {
        using var game = new TestGame();
        var land = (Permanent)game.Place(game.Alice, "The Mycosynth Gardens");
        game.Place(game.Alice, "Mind Stone");
        game.Place(game.Alice, "Ichor Wellspring");
        game.AddMana(game.Alice, "2");
        game.SetAgent(game.Alice, new HeuristicBotAgent());

        (await game.ActivateAsync(game.Alice, Ability(land))).Should().BeTrue();
        ((StackActivation)game.Services.Stack.Top!).ChosenX.Should().Be(2);
        await game.ResolveAsync();

        CardNames.Of(land).Should().NotContain("The Mycosynth Gardens");
    }

    [Fact]
    public async Task BeingCastShowsAnnouncedManaValueAtTargetAndPaymentPrompts()
    {
        var table = LiveTable.Create(
            new Seat(Hand: ["Repeal"], Battlefield: ["Island", "Island", "Island"]),
            new Seat(Battlefield: ["Grizzly Bears"]));
        table.XAnswer = 2;
        var repeal = table.In(table.Alice, ZoneType.Hand, "Repeal");
        table.PreferTargets.Add(table.In(table.Bob, ZoneType.Battlefield, "Grizzly Bears").InstanceId);
        var seen = new Dictionary<string, int?>();
        table.Observe = prompt =>
        {
            foreach (var kind in prompt.ExpectedKinds.Where(k => k is "ChooseTargetsCommand" or "ChooseManaCommand"))
                if (table.Facade.GetStateFor(table.Alice.Id)!.Stack.LastOrDefault() is { IsBeingCast: true } entry)
                    seen[kind] = entry.Card?.ManaValue;
        };
        await table.RunAsync(table.InMain(() => LiveTable.Cast(repeal)), maxTurns: 1);
        table.Problems.Should().BeEmpty();
        seen.Should().BeEquivalentTo(new Dictionary<string, int?> { ["ChooseTargetsCommand"] = 3, ["ChooseManaCommand"] = 3 });
    }

    [Theory]
    [InlineData("Crime // Punishment", Definitions.FaceSelection.Back, 2, 4)]
    [InlineData("Brazen Borrower", Definitions.FaceSelection.Back, null, 2)]
    [InlineData("Valki, God of Lies", Definitions.FaceSelection.Back, null, 7)]
    [InlineData("Wear // Tear", Definitions.FaceSelection.Both, null, 3)]
    public void CopiedManaValueKeepsTheSelectedFaces(string name, Definitions.FaceSelection selection, int? x, int expected)
    {
        using var game = new TestGame();
        game.Game.ObserveCard = (c, zone) => CardObservation.Capture(game.Game, c, zone);
        var card = game.Place(game.Alice, name, ZoneType.Stack);
        var faces = new Definitions.SelectedFaces(card.PrintedDefinition!, selection);
        card.SetCastFace(faces.AsSpellFace());
        var original = new StackSpell(card, game.Alice) { ChosenX = x };
        Rules.SpellManaValue.Of(original).Should().Be(expected);
        var stack = game.Services.Stack;
        SpellCopier.PushCopyOfTopSpell(stack, original);
        var copy = (StackSpell)stack.Top!;

        game.Services.Zones.MoveCard(card, ZoneType.Stack, ZoneType.Graveyard);
        // A fused card outside the stack also has both halves. Recast one half
        // to distinguish the copy's two halves from its source card's new face.
        if (selection == Definitions.FaceSelection.Both)
        {
            game.Services.Zones.MoveCard(card, ZoneType.Graveyard, ZoneType.Stack);
            card.SetCastFace((faces with { Selection = Definitions.FaceSelection.Front }).AsSpellFace());
        }

        SpellCopier.PushCopyOfTopSpell(stack, copy);
        foreach (var spell in stack.GetAll().Cast<StackSpell>())
        {
            spell.ChosenX.Should().Be(x);
            Rules.SpellManaValue.Of(spell).Should().Be(expected);
            var snapshot = StateSnapshotter.SnapshotStackObjectCore(spell, game.Alice);
            snapshot.Card!.ManaValue.Should().Be(expected);
            snapshot.Description.Should().Be(faces.AsSpellFace().Name);
        }
        var simulated = Majik.Core.Simulation.GameStateCloner.Clone(game.Players, stack);
        var simulatedCopy = (StackSpell)simulated.Stack!.Top!;
        simulatedCopy.ChosenX.Should().Be(x);
        Rules.SpellManaValue.Of(simulatedCopy).Should().Be(expected);
    }

    [Fact]
    public async Task EarthquakeBuildsEffectsFromTheSpellWhoseTargetsAreBeingBuilt()
    {
        using var game = new TestGame();
        var quake = game.Place(game.Alice, "Earthquake", ZoneType.Hand);
        game.AddMana(game.Alice, "2R");
        game.Script(game.Alice).QueueX(2);
        (await game.CastAsync(game.Alice, quake)).Should().BeTrue();
        var original = (StackSpell)game.Services.Stack.Top!;
        original.ChosenX.Should().Be(2);
        // Exercise the rebuild with a different owner's X so the two inputs are distinguishable.
        var rebuilt = new StackSpell(quake, game.Alice) { ChosenX = 4, IsCopy = true };
        rebuilt.CopyTargetsFrom(original);
        await rebuilt.ResolveAsync(game.Script(game.Alice), game.Context());
        game.Alice.LifeTotal.Should().Be(16);
        game.Bob.LifeTotal.Should().Be(16);
    }

    [Fact]
    public async Task TheBotCanChooseALegalXUnderLurrus()
    {
        using var game = new TestGame();
        game.Place(game.Alice, "Lurrus of the Dream-Den");
        var ballista = game.Place(game.Alice, "Walking Ballista", ZoneType.Graveyard);
        game.SetTurn(game.Alice);
        for (int i = 0; i < 4; ++i) game.Place(game.Alice, "Wastes");
        var way = Rules.PlayPermissions.Casts(game.Alice, game.Players, game.Alice, game.Context().TurnNumber)
            .Single(option => ReferenceEquals(option.Card, ballista));
        game.SetAgent(game.Alice, new Majik.Bot.BotPlayerAgent(game.Alice, new Majik.Bot.BotConfig("Default")));
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(ballista, [], AlternativeCost: way.Cost)))
            .Should().BeTrue();
        ((StackSpell)game.Services.Stack.Top!).ChosenX.Should().Be(1);
    }

    [Fact]
    public async Task AMadnessSpellAndItsRetargetedCopyEachUseTheirOwnAnnouncement()
    {
        using var game = new TestGame();
        var card = game.Place(game.Alice, "Welcome to the Fold", ZoneType.Exile);
        var first = game.Place(game.Bob, "Hill Giant");
        var second = game.Place(game.Bob, "Hill Giant");
        var cost = ValueObjects.ManaCost.Parse("{X}{U}{U}");
        card.GrantRuntimeExileCast(game.Alice, cost, isMadness: true);
        game.AddMana(game.Alice, "3UU");
        game.Script(game.Alice).QueueX(3);
        game.Script(game.Alice).QueueTargets([first]);
        var way = new Costs.ExileCastAlternativeCost("Madness", cost);
        (await game.ActAsync(game.Alice, new PriorityAction.CastSpell(card, [], AlternativeCost: way)))
            .Should().BeTrue(string.Join(", ", game.Script(game.Alice).ActionsReversed));
        var stack = game.Services.Stack;
        var original = (StackSpell)stack.Top!;
        original.ChosenX.Should().Be(3);
        SpellCopier.PushCopyOfTopSpell(stack, original);
        new Majik.Core.Targeting.TargetChange((StackSpell)stack.Top!, game.Context()).TryApply([second]).Should().BeTrue();
        await game.ResolveAsync();
        game.Services.Effects.EffectiveController((Permanent)second).Should().BeSameAs(game.Alice);
        game.Services.Effects.EffectiveController((Permanent)first).Should().BeSameAs(game.Alice);
    }

    [Fact]
    public async Task SimulationOmitsActivationsEvenWhenTheyAnnouncedX()
    {
        using var game = new TestGame();
        var land = game.Place(game.Alice, "Treasure Vault");
        game.AddMana(game.Alice, "4");
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, Ability(land))).Should().BeTrue();
        var simulation = Majik.Core.Simulation.GameStateCloner.Clone(game.Players, game.Services.Stack);
        simulation.Stack!.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task ACopyOfAnActivationKeepsItsOwnX()
    {
        using var game = new TestGame();
        var land = game.Place(game.Alice, "Kessig Wolf Run");
        var bear = (Permanent)game.Place(game.Alice, "Grizzly Bears");
        game.AddMana(game.Alice, "2RG");
        game.Script(game.Alice).QueueX(2);
        (await game.ActivateAsync(game.Alice, Ability(land), bear)).Should().BeTrue();
        var activation = (StackActivation)game.Services.Stack.Top!;
        var snapshot = StateSnapshotter.SnapshotStackObjectCore(activation, game.Alice);
        snapshot.ChosenX.Should().Be(2);

        var copy = Majik.Core.Stack.OntoTheStack.CopyActivation(game.Services.Stack, activation, game.Alice, game.Services.EventBus);
        copy.ChosenX.Should().Be(2);
        await game.ResolveAsync();
        ((CreatureCharacteristics)game.Services.Effects.Compute(bear)).Power.Should().Be(6);
    }
}
