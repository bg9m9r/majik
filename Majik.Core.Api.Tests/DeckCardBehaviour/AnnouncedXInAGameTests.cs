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
    [Validates("Pernicious Deed", 0)]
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
    [Validates("Sigil of Distinction", 0)]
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
    [Validates("Engineered Explosives", 0)]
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
        ((ActivatedAbility)game.Services.Stack.Top!).ChosenX.Should().Be(2);
        await game.ResolveAsync();

        CardNames.Of(land).Should().NotContain("The Mycosynth Gardens");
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
        var activation = (ActivatedAbility)game.Services.Stack.Top!;
        var simulation = Majik.Core.Simulation.GameStateCloner.Clone(game.Players, game.Services.Stack);
        ((ActivatedAbility)simulation.Stack!.Top!).ChosenX.Should().Be(2);

        var copy = Majik.Core.Stack.OntoTheStack.CopyActivation(game.Services.Stack, activation, game.Alice, game.Services.EventBus);
        copy.ChosenX.Should().Be(2);
        await game.ResolveAsync();
        ((CreatureCharacteristics)game.Services.Effects.Compute(bear)).Power.Should().Be(6);
    }
}
