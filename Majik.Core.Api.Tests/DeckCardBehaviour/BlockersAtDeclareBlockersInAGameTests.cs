using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4499 — attackers and blockers are read from the game as it is when they are
/// declared: blockers at the start of the declare blockers step (CR 509.1),
/// after the declare attackers step's priority (CR 508.2); attackers at the
/// start of the declare attackers step (CR 508.1), after the beginning of
/// combat step's priority (CR 507.2). A creature removed from combat in a
/// priority window stays out of it (CR 506.4, 400.7). Every game here is played
/// through <see cref="GameFacade"/> with deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class BlockersAtDeclareBlockersInAGameTests
{
    private const string Bears = "Grizzly Bears";

    private static Permanent On(LiveTable t, Majik.Core.Players.Player p, string name) =>
        (Permanent)t.In(p, ZoneType.Battlefield, name);

    /// <summary>The first block prompt the table was sent, and the step it arrived in.</summary>
    private sealed class BlockAsk
    {
        public PromptDto? Prompt { get; private set; }
        public StepStateType? Step { get; private set; }

        public static BlockAsk Watch(LiveTable t, Action? onFirst = null)
        {
            var ask = new BlockAsk();
            t.Observe = p =>
            {
                if (ask.Prompt != null || !p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) return;
                ask.Prompt = p;
                ask.Step = t.Facade.CurrentPhase;
                onFirst?.Invoke();
            };
            return ask;
        }
    }

    /// <summary>Sends <paramref name="command"/> once, at the seat's first
    /// priority in <paramref name="step"/> of Alice's turn that offers it with
    /// an empty stack.</summary>
    private static Func<PromptDto, GameCommand?> Once(LiveTable t, StepStateType step, Func<GameCommand> command)
    {
        var sent = false;
        return _ =>
        {
            if (sent || !t.AliceTurn || t.Facade.CurrentPhase != step || t.StackCount > 0) return null;
            sent = true;
            return command();
        };
    }

    private static Func<PromptDto, GameCommand?> Animate(LiveTable t, Majik.Core.Players.Player p, StepStateType step)
    {
        var vault = On(t, p, "Mutavault");
        var ability = vault.Abilities.OfType<ActivatedAbility>()
            .Single(a => a.Effects.Any(e => (e.Description ?? "").Contains("creature", StringComparison.OrdinalIgnoreCase)));
        // Pay with the Wastes: auto-pay may tap Mutavault for its own {1}.
        var wastes = On(t, p, "Wastes");
        t.ManaAnswer = _ => new ChooseManaCommand(new[] { wastes.InstanceId });
        return Once(t, step, () => new ActivateAbilityCommand(vault.InstanceId, ability.Id));
    }

    // ---- blockers: what is true when the declare blockers step begins ----

    [Fact]
    public async Task ACreatureFlashedInDuringDeclareAttackers_CanBlock()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Bears]),
            new Seat(Hand: ["Ambush Viper"], Battlefield: ["Forest", "Forest"]));
        var attacker = On(t, t.Alice, Bears);
        var viper = t.In(t.Bob, ZoneType.Hand, "Ambush Viper");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((viper.InstanceId, attacker.InstanceId));
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(_ => null, Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(viper)));

        t.Problems.Should().BeEmpty();
        ask.Prompt!.EligibleBlockerIds.Should().Contain(viper.InstanceId);
        ask.Step.Should().Be(StepStateType.DeclareBlockers, "blockers are declared in the declare blockers step (CR 509.1)");
        attacker.Zone.Should().Be(ZoneType.Graveyard, "the flashed-in deathtouch creature blocked it");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ALandAnimatedDuringDeclareAttackers_CanBlock()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Bears]),
            new Seat(Battlefield: ["Mutavault", "Wastes"]));
        var attacker = On(t, t.Alice, Bears);
        var vault = On(t, t.Bob, "Mutavault");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((vault.InstanceId, attacker.InstanceId));
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(_ => null, Animate(t, t.Bob, StepStateType.DeclareAttackers));

        t.Problems.Should().BeEmpty();
        ask.Prompt!.EligibleBlockerIds.Should().Contain(vault.InstanceId);
        attacker.Zone.Should().Be(ZoneType.Graveyard, "the 2/2 Mutavault blocked it");
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task TokensCreatedDuringDeclareAttackers_CanBlock()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Bears]),
            new Seat(Hand: ["Raise the Alarm"], Battlefield: ["Plains", "Plains"]));
        var attacker = On(t, t.Alice, Bears);
        var spell = t.In(t.Bob, ZoneType.Hand, "Raise the Alarm");
        t.Attack.Add(attacker.InstanceId);
        var ask = BlockAsk.Watch(t, () => t.Blocks.AddRange(t.Bob.Zones.Battlefield.GetCards()
            .Where(c => c.Name.Contains("Soldier", StringComparison.Ordinal))
            .Select(c => (c.InstanceId, attacker.InstanceId))));

        await t.RunAsync(_ => null, Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(spell)));

        t.Problems.Should().BeEmpty();
        ask.Prompt!.EligibleBlockerIds.Should().HaveCount(2);
        attacker.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ACreatureTappedDuringDeclareAttackers_CannotBlock()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pestermite"], Battlefield: [Bears, "Island", "Island", "Island"]),
            new Seat(Battlefield: [Bears]));
        var attacker = On(t, t.Alice, Bears);
        var blocker = On(t, t.Bob, Bears);
        var mite = t.In(t.Alice, ZoneType.Hand, "Pestermite");
        t.Attack.Add(attacker.InstanceId);
        t.PreferTargets.Add(blocker.InstanceId);
        t.PreferNames.Add("Tap");
        var tappedAtBlocks = false;
        var ask = BlockAsk.Watch(t, () => tappedAtBlocks = blocker.IsTapped);

        await t.RunAsync(Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(mite)));

        t.Problems.Should().BeEmpty();
        tappedAtBlocks.Should().BeTrue("Pestermite tapped it in the declare attackers step");
        ask.Prompt!.EligibleBlockerIds.Should().NotContain(blocker.InstanceId, "only an untapped creature blocks (CR 509.1a)");
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task ACreatureUntappedDuringDeclareAttackers_CanBlock()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Bears]),
            new Seat(Hand: ["Pestermite"], Battlefield: [Bears, "Island", "Island", "Island"]));
        var attacker = On(t, t.Alice, Bears);
        var blocker = On(t, t.Bob, Bears);
        blocker.Tap();
        var mite = t.In(t.Bob, ZoneType.Hand, "Pestermite");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((blocker.InstanceId, attacker.InstanceId));
        t.PreferTargets.Add(blocker.InstanceId);
        t.PreferNames.Add("Untap");
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(_ => null, Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(mite)));

        ask.Prompt!.EligibleBlockerIds.Should().Contain(blocker.InstanceId);
        attacker.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ACreatureDestroyedDuringDeclareAttackers_CannotBlock()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Fatal Push"], Battlefield: [Bears, "Swamp"]),
            new Seat(Battlefield: [Bears]));
        var attacker = On(t, t.Alice, Bears);
        var blocker = On(t, t.Bob, Bears);
        var push = t.In(t.Alice, ZoneType.Hand, "Fatal Push");
        t.Attack.Add(attacker.InstanceId);
        t.PreferTargets.Add(blocker.InstanceId);
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(push)));

        t.Problems.Should().BeEmpty();
        blocker.Zone.Should().Be(ZoneType.Graveyard);
        ask.Prompt!.EligibleBlockerIds.Should().BeEmpty("a creature that left can't block (CR 506.4, 509.1a)");
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task ACreatureThatCantBlockAfterAnAttackTrigger_IsNotOfferedAsABlocker()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Frenzied Goblin", "Mountain"]),
            new Seat(Battlefield: [Bears]));
        var goblin = On(t, t.Alice, "Frenzied Goblin");
        var blocker = On(t, t.Bob, Bears);
        t.Attack.Add(goblin.InstanceId);
        t.PreferTargets.Add(blocker.InstanceId);
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(_ => null);

        t.Problems.Should().BeEmpty();
        ask.Prompt!.EligibleBlockerIds.Should().BeEmpty("the trigger resolved before blocks: it can't block this turn");
        t.Bob.LifeTotal.Should().Be(19);
    }

    [Fact]
    public async Task AMenaceAttacker_CanBeBlockedOnceASecondCreatureIsFlashedIn()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Insolent Neonate"]),
            new Seat(Hand: ["Ambush Viper"], Battlefield: [Bears, "Forest", "Forest"]));
        var attacker = On(t, t.Alice, "Insolent Neonate");
        var bears = On(t, t.Bob, Bears);
        var viper = t.In(t.Bob, ZoneType.Hand, "Ambush Viper");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((bears.InstanceId, attacker.InstanceId));
        t.Blocks.Add((viper.InstanceId, attacker.InstanceId));
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(_ => null, Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(viper)));

        t.Problems.Should().BeEmpty();
        ask.Prompt!.BlockOptions!.Select(o => o.BlockerId).Should().Contain(viper.InstanceId);
        attacker.Zone.Should().Be(ZoneType.Graveyard);
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task ACreatureFlashedIn_OwesTheBlockRequirement()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["Breaker of Armies"]),
            new Seat(Hand: ["Ambush Viper"], Battlefield: ["Forest", "Forest"]));
        var attacker = On(t, t.Alice, "Breaker of Armies");
        var viper = t.In(t.Bob, ZoneType.Hand, "Ambush Viper");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((viper.InstanceId, attacker.InstanceId));
        var ask = BlockAsk.Watch(t);

        await t.RunAsync(_ => null, Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(viper)));

        t.Problems.Should().BeEmpty();
        ask.Prompt!.RequirementsToObey.Should().Be(1, "all creatures able to block it must (CR 509.1c)");
        t.Bob.LifeTotal.Should().Be(20);
    }

    /// <summary>The in-process bot seat decides its blocks from the same list.</summary>
    [Fact]
    public async Task TheBot_BlocksWithACreatureUntappedDuringDeclareAttackers()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pestermite"], Battlefield: [Bears, "Island", "Island", "Island"]),
            new Seat(Battlefield: ["Wall of Omens"]));
        var attacker = On(t, t.Alice, Bears);
        var wall = On(t, t.Bob, "Wall of Omens");
        wall.Tap();
        var mite = t.In(t.Alice, ZoneType.Hand, "Pestermite");
        t.Facade.ReplaceBobAgent(new Majik.Core.Players.Agents.HeuristicBotAgent());
        t.Attack.Add(attacker.InstanceId);
        t.PreferTargets.Add(wall.InstanceId);
        t.PreferNames.Add("Untap");
        var blocked = false;
        t.Facade.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.CreatureBlocksEvent>(
            e => blocked |= ReferenceEquals(e.Blocker, wall));

        await t.RunAsync(Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(mite)));

        blocked.Should().BeTrue("the untapped 0/4 Wall blocks a 2/2");
        t.Bob.LifeTotal.Should().Be(20);
    }

    // ---- attackers: what is true when the declare attackers step begins ----

    [Fact]
    public async Task ALandAnimatedInBeginningOfCombat_CanAttack()
    {
        var t = LiveTable.Create(new Seat(Battlefield: ["Mutavault", "Wastes"]), new Seat());
        var vault = On(t, t.Alice, "Mutavault");
        t.Attack.Add(vault.InstanceId);

        await t.RunAsync(Animate(t, t.Alice, StepStateType.BeginningOfCombat));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task ACreatureUntappedInBeginningOfCombat_CanAttack()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Pestermite"], Battlefield: [Bears, "Island", "Island", "Island"]),
            new Seat());
        var attacker = On(t, t.Alice, Bears);
        var mite = t.In(t.Alice, ZoneType.Hand, "Pestermite");
        t.Attack.Add(attacker.InstanceId);
        t.PreferTargets.Add(attacker.InstanceId);
        t.PreferNames.Add("Untap");
        var cast = Once(t, StepStateType.BeginningOfCombat, () => LiveTable.Cast(mite));

        await t.RunAsync(p =>
        {
            // Tapped in the main phase, after Alice's untap step.
            if (t.AliceTurn && t.Facade.CurrentPhase == StepStateType.PreCombatMain && !attacker.IsTapped) attacker.Tap();
            return cast(p);
        });

        t.Bob.LifeTotal.Should().Be(18);
    }

    [Fact]
    public async Task ACreatureTappedInBeginningOfCombat_CannotAttack()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Bears]),
            new Seat(Hand: ["Pestermite"], Battlefield: ["Island", "Island", "Island"]));
        var attacker = On(t, t.Alice, Bears);
        var mite = t.In(t.Bob, ZoneType.Hand, "Pestermite");
        t.PreferTargets.Add(attacker.InstanceId);
        t.PreferNames.Add("Tap");

        await t.RunAsync(_ => null, Once(t, StepStateType.BeginningOfCombat, () => LiveTable.Cast(mite)));

        t.Problems.Should().BeEmpty();
        t.Prompts.Should().NotContain(p => p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand))
            && p.EligibleAttackerIds!.Contains(attacker.InstanceId));
        t.Bob.LifeTotal.Should().Be(20);
    }

    // ---- removed from combat in a priority window (CR 506.4, 400.7) ----

    [Fact]
    public async Task AnAttackerFlickeredDuringDeclareAttackers_IsNoLongerAttacking()
    {
        var t = LiveTable.Create(new Seat(Hand: ["Cloudshift"], Battlefield: [Bears, "Plains"]), new Seat());
        var attacker = On(t, t.Alice, Bears);
        var shift = t.In(t.Alice, ZoneType.Hand, "Cloudshift");
        t.Attack.Add(attacker.InstanceId);
        t.PreferTargets.Add(attacker.InstanceId);

        await t.RunAsync(Once(t, StepStateType.DeclareAttackers, () => LiveTable.Cast(shift)));

        t.Problems.Should().BeEmpty();
        attacker.Zone.Should().Be(ZoneType.Battlefield, "Cloudshift returned it");
        t.Bob.LifeTotal.Should().Be(20, "the returned card is a new object that never attacked");
    }

    [Fact]
    public async Task ABlockerFlickeredAfterBlocks_DealsAndTakesNoCombatDamage_AndTheAttackerStaysBlocked()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: [Bears]),
            new Seat(Hand: ["Cloudshift"], Battlefield: [Bears, "Plains"]));
        var attacker = On(t, t.Alice, Bears);
        var blocker = On(t, t.Bob, Bears);
        var shift = t.In(t.Bob, ZoneType.Hand, "Cloudshift");
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((blocker.InstanceId, attacker.InstanceId));
        t.PreferTargets.Add(blocker.InstanceId);

        await t.RunAsync(_ => null, Once(t, StepStateType.DeclareBlockers, () => LiveTable.Cast(shift)));

        t.Problems.Should().BeEmpty();
        shift.Zone.Should().Be(ZoneType.Graveyard, "Cloudshift resolved");
        attacker.Zone.Should().Be(ZoneType.Battlefield, "the new object deals no combat damage");
        blocker.Zone.Should().Be(ZoneType.Battlefield, "and takes none");
        t.Bob.LifeTotal.Should().Be(20, "the attacker remains blocked (CR 509.1h)");
    }

    [Fact]
    public async Task ABlockerRegeneratedInTheFirstStrikeStep_DealsNoRegularDamage()
    {
        var t = LiveTable.Create(
            new Seat(Battlefield: ["White Knight"]),
            new Seat(Battlefield: ["River Boa", "Forest"]));
        var attacker = On(t, t.Alice, "White Knight");
        var boa = On(t, t.Bob, "River Boa");
        var regenerate = boa.Abilities.OfType<ActivatedAbility>().Single();
        t.Attack.Add(attacker.InstanceId);
        t.Blocks.Add((boa.InstanceId, attacker.InstanceId));

        await t.RunAsync(_ => null,
            Once(t, StepStateType.DeclareBlockers, () => new ActivateAbilityCommand(boa.InstanceId, regenerate.Id)));

        t.Problems.Should().BeEmpty();
        boa.Zone.Should().Be(ZoneType.Battlefield, "the shield replaced its destruction by first-strike damage");
        boa.IsTapped.Should().BeTrue("regenerating taps it (CR 701.15b)");
        attacker.Zone.Should().Be(ZoneType.Battlefield,
            "a regenerated blocker is removed from combat (CR 701.15b, 506.4) and deals no regular combat damage");
        t.Bob.LifeTotal.Should().Be(20, "the attacker remains blocked (CR 509.1h)");
    }
}
