using System.Reflection;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Abilities;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Tokens;
using Majik.Core.Services;
using Majik.Core.Simulation;
using Majik.Core.StateMachine;
using Majik.Core.Targeting;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// Issue 4757 — a simulated copy of a game (<see cref="GameBuilder.BuildCopy"/>,
/// what the bot's search plays) is a game of its own: nothing it holds is an
/// object of the game it copies, and nothing done to it changes that game.
///
/// <para>The game copied here holds every kind of reference between objects
/// that is not "a card in a zone": a face-down permanent and the card it
/// represents (CR 708.2; manifest CR 701.40, cloak CR 701.58), one that has
/// died (its last known information, CR 708.9), a back-face object standing in
/// for its card (CR 712.8a), cards exiled with a permanent "until it leaves"
/// and imprinted on one (CR 607.2a, 610.3), a card exiled face down that one
/// player may look at (CR 406.3), Auras and Equipment (CR 301.5, 303.4), a
/// copy of a permanent and a copy of a spell (CR 707), a spell that targets a
/// spell, a token that has ceased to exist (CR 111.7), continuous effects, a
/// life-gain replacement, and the game's commanders with what it counts for
/// them (CR 903.3, 903.8, 903.10a).</para>
///
/// <para>Both checks read the two games by reflection
/// (<see cref="GameGraph"/>), so a new field, link or service is covered
/// without being listed.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class ACopyOfAGameSharesNothingTests(ITestOutputHelper output)
{
    [Fact]
    public void ACopy_ReachesNoObjectOfTheGameItCopies()
    {
        using var game = new TestGame();
        var position = Arrange(game);

        var (copy, state) = Copy(game, position);

        Report(GameGraph.Of(Roots(copy, state)).SharedWith(GameGraph.Of(game.Game)))
            .Should().BeEmpty("a copy of a game holds its own objects only");
    }

    /// <summary>The position is what the summary says: a link the engine
    /// stopped making here would leave the guard with nothing to find.</summary>
    [Fact]
    public void ThePositionHoldsEveryKindOfLink_AndSoDoesItsCopy()
    {
        using var game = new TestGame();
        var position = Arrange(game);
        var (copy, state) = Copy(game, position);

        foreach (var (name, g, stack, turn) in new[]
                 {
                     ("the game", game.Game, game.Services.Stack, position.TurnState),
                     ("its copy", copy, state.Stack!, state.TurnState),
                 })
        {
            var battlefield = g.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>().ToList();
            battlefield.OfType<ManifestedCreature>().Should().HaveCount(3, name);
            battlefield.Count(p => p.BackFaceOf is not null).Should().Be(1, name);
            battlefield.Count(p => p.AttachedTo is not null).Should().Be(2, name);
            battlefield.Sum(p => g.ExiledWith(p.Ref).Count).Should().Be(2, name);
            battlefield.Sum(p => p.ImprintedCards.Count).Should().Be(1, name);
            g.Players.SelectMany(p => p.Zones.Exile.GetCards()).Count(c => ((Card)c).IsExiledFaceDown).Should().Be(1, name);
            g.LastKnown(position.DiedFaceDown).Should().NotBeNull(name);
            g.RememberedObjectCount.Should().BeGreaterThanOrEqualTo(3, name);
            g.Services.Replacements.Registered<LifeGainIntent>().Should().NotBeEmpty(name);
            g.Services.Replacements.Registered<LifeLossIntent>().Should().ContainSingle(name)
                .Which.Should().BeOfType<NoLifeLost>().Which.Source.Controller!.Game.Should().BeSameAs(g, name);
            g.Services.Effects.RegisteredEffects.Should().NotBeEmpty(name);
            stack.GetAll().OfType<Majik.Core.Spells.Spell>().Should().HaveCount(4, name);
            var end = stack.GetAll().OfType<Majik.Core.Spells.Spell>().Single(spell => spell.Card.Name == "Tale's End");
            var target = end.HeldTargetsForChange().Slots.Single().Single();
            target.StackObject.Should().Be(game.Services.Stack.GetEntryIds()[^2], name);
            stack.GetAll().OfType<Majik.Core.Spells.Spell>().Count(s => s.IsCopy).Should().Be(1, name);
            turn!.PermanentsEnteredThisTurn.Should().NotBeEmpty(name);
            var commander = g.Commanders.Commanders.Should().ContainSingle(name).Subject;
            battlefield.Should().ContainSingle(p => g.Commanders.IsCommander(p), name);
            g.Commanders.CastsFromCommandZone(commander.Card, commander.Owner).Should().Be(1, name);
            g.Commanders.CountedPairs.Should().HaveCount(2, name);
            // CR 800.1 — the rules of the start are the source game's.
            g.Start.Should().Be(game.Game.Start, name);
        }
        state.StackCopyIssues[^1].Reasons.Should().Be(StackCopyReason.MissingSpellProgram | StackCopyReason.UnmappedOperand);
    }

    // CR 310.11b: the one kind of ability a copy carries is built over the copy's own Siege, also
    // for a token that left (CR 111.7) and is in no zone the copy was made from.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ACopyCarryingADefeat_ReachesNoObjectOfTheGameItCopies(bool stacked, bool goneToken)
    {
        using var game = new TestGame();
        var siege = (Permanent)await game.EnterAsync(game.Alice, "Invasion of Gobakhan // Lightshield Array");
        if (goneToken)
            using (game.Game.EnterScope())
                siege = (await TokenFactory.CreateCopiesAsync(siege, game.Alice,
                    new ResolutionContext(game.Alice, null, game.Context(), []))).Single();
        game.Services.Triggers.Withdraw(game.Services.Triggers.QueuedSince(0));
        using (game.Game.EnterScope())
        {
            CountersService.RemoveAll(siege, CounterType.Defense);
            if (stacked) game.Services.Triggers.PutPendingTriggersOnStack(game.Alice);
        }
        if (goneToken)
        {
            game.Leave(siege, ZoneType.Graveyard);
            game.CheckStateBasedActions();
        }

        var (copy, state) = GameBuilder.BuildCopy(game.Players, game.Services.Stack, null, game.Services.Cards);

        copy.Services.Triggers.PendingCount.Should().Be(stacked ? 0 : 1);
        copy.Services.Stack.Count.Should().Be(stacked ? 1 : 0);
        state.Stack.Should().BeSameAs(copy.Services.Stack);
        state.StackCopyIssues.Should().BeEmpty();
        copy.Services.Stack.GetEntryIds().Should().Equal(game.Services.Stack.GetEntryIds());
        Report(GameGraph.Of(Roots(copy, state)).SharedWith(GameGraph.Of(game.Game))).Should().BeEmpty();
    }

    [Fact]
    public void WhatIsDoneToACopy_ChangesNothingInTheGameItCopies()
    {
        using var game = new TestGame();
        var position = Arrange(game);
        var before = Settled(game);

        var (copy, state) = Copy(game, position);
        ChangeEverything(copy, state);

        Changed(before, GameGraph.Of(game.Game).Describe())
            .Should().BeEmpty("the game is as it was before it was copied and the copy was changed");
        Report(GameGraph.Of(Roots(copy, state)).SharedWith(GameGraph.Of(game.Game)))
            .Should().BeEmpty("the copy still holds its own objects only");
    }

    [Fact]
    public async Task ACopyRunOnTheGamesOwnFlow_ChangesNothingInTheGameItCopies()
    {
        using var game = new TestGame();
        Arrange(game);
        var before = Settled(game);

        // As the bot's search does: asked inside the live run, it builds and
        // runs its copies there, with the live game's scope the ambient one.
        using (game.Game.EnterScope())
        {
            var sandbox = SandboxGame.From(game.Players, new Majik.Core.Random.GameRandom(7),
                _ => new ScriptedAgent { PlainAnswers = true }, cardRepo: game.Services.Cards);
            var alice = sandbox.State.PlayerFor(game.Alice);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await sandbox.ResumeAsync(PhaseStateType.PreCombatMain, alice, turnNumber: 1, maxTurns: 3, cts.Token);
            // And an object the copy's run makes (CR 111.1) is numbered by the copy.
            using (sandbox.Driver.Open())
                TokenFactory.CreateTreasure(alice, sandbox.Game.Services.Zones);
        }

        Changed(before, GameGraph.Of(game.Game).Describe())
            .Should().BeEmpty("the game is as it was before its copy was run");
    }

    /// <summary>CR 708.2, 708.8 — the acceptance case of the issue.</summary>
    [Fact]
    public void AFaceDownPermanentTurnedFaceUpInACopy_LeavesTheLiveCardWhereItWas()
    {
        using var game = new TestGame();
        var position = Arrange(game);
        var live = position.FaceDown;
        var card = (Card)live.UnderlyingCard;
        var (zone, heldBy, controller, reference) = (card.Zone, card.HeldBy, card.Controller, card.Ref);

        var (copy, state) = Copy(game, position);
        var copied = (ManifestedCreature)state.CardMap[live.InstanceId];
        copied.UnderlyingCard.Should().NotBeSameAs(card, "the copy's face-down permanent represents the copy's card");
        copied.UnderlyingCard.InstanceId.Should().Be(card.InstanceId);
        copied.Ref.Should().Be(live.Ref, "the same object in both games (CR 708.2)");
        using (copy.EnterScope())
        {
            var turnedUp = copied.TryTurnFaceUp(copy.Services.Zones);
            turnedUp.Should().BeSameAs(copied.UnderlyingCard);
            turnedUp!.Zone.Should().Be(ZoneType.Battlefield);
        }

        live.IsFaceDown.Should().BeTrue();
        game.Bob.Zones.Battlefield.GetCards().Should().Contain(live).And.NotContain(card);
        (card.Zone, card.HeldBy, card.Controller, card.Ref).Should().Be((zone, heldBy, controller, reference));
    }

    /// <summary>CR 708.9 — the second acceptance case of the issue.</summary>
    [Fact]
    public void TheLastKnownInformationOfAFaceDownPermanentThatDied_IsANameless2x2InACopy()
    {
        using var game = new TestGame();
        var position = Arrange(game);

        var (copy, _) = Copy(game, position);

        var known = copy.LastKnown(position.DiedFaceDown)!;
        var of = (Card)typeof(ObjectSnapshot).GetField("_card", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(known)!;
        of.Should().BeOfType<ManifestedCreature>("it is the face-down object's information, not the card's (Memnite, a 1/1)");
        of.Name.Should().Be(ManifestedCreature.FaceDownName);
        of.Should().NotBeSameAs(position.DiedFaceDownObject, "and of the copy's own object");
        // What a read falls back to when no power was recorded as it left.
        CurrentObjectView.PowerOf(of).Should().Be(2);
        CurrentObjectView.ToughnessOf(of).Should().Be(2);
        (known.Power, known.Toughness).Should().Be((2, 2));
    }

    // ── The game ────────────────────────────────────────────────────────

    private sealed record Position(ManifestedCreature FaceDown, ObjectRef DiedFaceDown, Card DiedFaceDownObject, TurnState? TurnState);

    private static Position Arrange(TestGame game)
    {
        var (alice, bob) = (game.Alice, game.Bob);
        var zones = game.Services.Zones;
        using var scope = game.Game.EnterScope();

        // CR 701.40 — manifested: a creature card (it can be turned face up)
        // and a land card (it cannot).
        game.Place(bob, "Tarmogoyf", ZoneType.Library);
        var faceDown = ManifestEffect.Resolve(bob, zones)!;
        game.Place(bob, "Forest", ZoneType.Library);
        ManifestEffect.Resolve(bob, zones);
        // CR 701.58 — cloaked.
        game.Place(alice, "Grizzly Bears", ZoneType.Library);
        var cloaked = CloakEffect.Cloak(alice, zones)!;
        // CR 708.9 — one that died: the game remembers the face-down object.
        game.Place(alice, "Memnite", ZoneType.Library);
        var died = ManifestEffect.Resolve(alice, zones)!;
        var diedRef = died.Ref;
        zones.MoveCard(died, ZoneType.Battlefield, ZoneType.Graveyard);

        // CR 712.8a — a back-face object standing in for its card.
        var front = new Creature("Front", manaCost: "{1}{R}", power: 1, toughness: 1);
        var back = new Artifact("Back", manaCost: "{2}{R}");
        back.ChangeOwner(alice);
        game.Place(alice, front, ZoneType.Hand);
        ZoneService.StandInFace(front, back);
        zones.MoveCard(back, ZoneType.Hand, ZoneType.Battlefield, alice);

        // CR 301.5, 303.4 — Equipment on a face-down permanent, an Aura on a creature.
        var bear = (Permanent)game.Place(alice, "Runeclaw Bear");
        ((Permanent)game.Place(alice, "Rancor")).AttachTo(bear);
        ((Permanent)game.Place(alice, "Bonesplitter")).AttachTo(cloaked);
        // CR 903.3, 903.8, 903.10a — a commander, a cast of it from the command
        // zone and combat damage it dealt, which the game counts.
        game.Game.Commanders.Designate(bear, alice, game.Services.Cards);
        game.Game.Commanders.NoteCastFromCommandZone(bear, alice);
        game.Game.Commanders.NoteCombatDamage(bear, bob, 3);

        // CR 610.3 — exiled "until this leaves"; CR 607.2a — imprinted.
        var journey = game.Place(alice, "Journey to Nowhere");
        var taken = game.Place(bob, "Memnite");
        zones.MoveCard(taken, ZoneType.Battlefield, ZoneType.Exile);
        journey.RecordExiledBy(journey.Ref, taken);
        var mox = game.Place(bob, "Isochron Scepter");
        var imprinted = game.Place(bob, "Lightning Bolt", ZoneType.Hand);
        zones.MoveCard(imprinted, ZoneType.Hand, ZoneType.Exile);
        mox.RecordExiledBy(mox.Ref, imprinted, imprinted: true);
        // CR 406.3 — exiled face down, one player may look.
        var hidden = game.Place(alice, "Island", ZoneType.Hand);
        zones.ExileFaceDown(hidden, ZoneType.Hand, [alice]);

        // CR 707.2 — a copy of a permanent; CR 613 — a lord, a pump this turn.
        var lord = (Creature)game.Place(bob, "Lord of Atlantis");
        var image = (Creature)game.Place(bob, "Phantasmal Image");
        CopyEffects.RegisterCopy(game.Services.Effects, image, lord);
        game.Services.Effects.Register(PtEffects.PumpUntilEndOfTurn(bear, 2, 2));
        // CR 614 — a life-gain replacement the copy carries over.
        game.Place(bob, "Rampaging Ferocidon");
        // And one of life loss, made by a permanent.
        game.Services.Replacements.Register(new NoLifeLost(lord));

        // CR 111.7 — a token that has ceased to exist, remembered.
        var treasure = TokenFactory.CreateTreasure(alice, zones);
        zones.MoveCard(treasure, ZoneType.Battlefield, ZoneType.Graveyard);
        game.CheckStateBasedActions();

        // CR 707.10 — a spell, a copy of it, and a spell that targets the first.
        var bolt = game.PushSpell(alice, game.Game.CreateCard(alice, "Lightning Bolt"), new Effect("3 damage.", () => { }));
        bolt.ChosenTargets.Add(bob);
        bolt.ChosenTargets.Add(lord);
        SpellCopier.PushCopyOfTopSpell(game.Services.Stack, bolt);
        var counter = new Majik.Core.Spells.Spell(game.Place(bob, "Counterspell", ZoneType.Stack), bob, targets: [Target.Spell(bolt)]);
        counter.ChosenTargets.Add(bolt);
        game.Services.Stack.Push(counter);
        // CR 113.3b — an ability on the stack, and a spell that targets it.
        var ability = new ActivatedAbility(lord, bob, effects: [new Effect("Nothing.", () => { })]);
        game.Services.Stack.Push(ability);
        var end = new Majik.Core.Spells.Spell(game.Place(alice, "Tale's End", ZoneType.Stack), alice, targets: [Target.Ability(ability)]);
        // CR 113.7 — hold the occurrence stamp even if its ability has no program in a fork.
        end.ChosenTargets.Add(game.Services.Stack.TargetableEntries()[^1]);
        game.Services.Stack.Push(end);

        // Hands, libraries, graveyards.
        foreach (var player in game.Players)
        {
            game.Place(player, "Mountain", ZoneType.Library);
            game.Place(player, "Sunbaked Canyon", ZoneType.Library);
            game.Place(player, "Monastery Swiftspear", ZoneType.Hand);
            game.Place(player, "Psychic Frog", ZoneType.Graveyard);
        }

        return new Position(faceDown, diedRef, died, game.Context().TurnState);
    }

    private static (Majik.Core.Game.Game Copy, ClonedGame State) Copy(TestGame game, Position position)
    {
        var (copy, state) = GameBuilder.BuildCopy(game.Players, game.Services.Stack, position.TurnState, game.Services.Cards);
        // A library card is bound when first needed; bind them all, as the
        // copy would on first use.
        foreach (var player in copy.Players)
            foreach (var card in player.Zones.Library.GetCards()) ((Card)card).MaterializeBehaviour();
        return (copy, state);
    }

    /// <summary>
    /// The game's state once every card has been read: a card makes its empty
    /// per-object state when it is first asked for it, so one copy is made and
    /// dropped first (#4849). Everything a copy does that is not that (an id taken, a
    /// cache invalidated, a registration, a move) happens again on the next
    /// copy, and shows.
    /// </summary>
    private static string Settled(TestGame game)
    {
        GameBuilder.BuildCopy(game.Players, game.Services.Stack, game.Context().TurnState, game.Services.Cards);
        return GameGraph.Of(game.Game).Describe();
    }

    /// <summary>The copy, and what its build hands back beside it. Not the
    /// remap tables: their keys are the live players.</summary>
    private static object?[] Roots(Majik.Core.Game.Game copy, ClonedGame state) =>
        [copy, state.Players, state.Stack, state.TurnState, state.Effects, state.CardMap.Values.ToArray()];

    // ── The changes ─────────────────────────────────────────────────────

    /// <summary>Everything in the copy is turned up, tapped, marked, detached,
    /// moved to another zone and forgotten; the players' totals change.</summary>
    private static void ChangeEverything(Majik.Core.Game.Game copy, ClonedGame state)
    {
        using var scope = copy.EnterScope();
        var zones = copy.Services.Zones;
        Permanent[] Battlefield() =>
            copy.Players.SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>().ToArray();

        // CR 903.8, 903.10a — the copy counts for its own commanders.
        var commander = Battlefield().Single(p => copy.Commanders.IsCommander(p));
        foreach (var player in copy.Players)
        {
            copy.Commanders.NoteCastFromCommandZone(commander, player);
            copy.Commanders.NoteCombatDamage(commander, player, CommanderState.LethalCombatDamage);
        }

        foreach (var faceDown in Battlefield().OfType<ManifestedCreature>()) faceDown.TryTurnFaceUp(zones);
        foreach (var permanent in Battlefield())
        {
            permanent.Tap();
            permanent.Counters.Add(CounterType.PlusOnePlusOne, 3);
            if (permanent is Creature creature) creature.TakeDamage(1);
            if (permanent.AttachedTo is not null) permanent.Unattach();
        }

        // Every card to another zone, by the copy's zone service.
        (ZoneType From, ZoneType To)[] moves =
        [
            (ZoneType.Exile, ZoneType.Hand), (ZoneType.Graveyard, ZoneType.Exile), (ZoneType.Battlefield, ZoneType.Graveyard),
            (ZoneType.Hand, ZoneType.Battlefield), (ZoneType.Library, ZoneType.Hand), (ZoneType.Stack, ZoneType.Graveyard),
        ];
        foreach (var (from, to) in moves)
            foreach (var player in copy.Players)
                foreach (var card in player.Zones.GetZone(from).GetCards().ToArray())
                    zones.MoveCard(card, from, to, player);

        foreach (var stack in new[] { copy.Services.Stack, state.Stack })
            while (stack is { Count: > 0 }) stack.Pop();
        foreach (var player in copy.Players)
        {
            player.LoseLife(5);
            player.AddManaToPool(Majik.Core.ValueObjects.ManaCost.Parse("{R}{G}"));
        }

        copy.Services.StateBasedActions.CheckStateBasedActions(copy.Players, Battlefield());
        copy.Services.Effects.ExpireEndOfTurn();
        copy.ForgetUnreferencedObjects();
        state.TurnState?.Reset();
        copy.Services.EventBus.Publish(new TurnStartedEvent(copy.Players[0], 9));
    }

    // ── Reports ─────────────────────────────────────────────────────────

    private List<string> Report(List<string> shared)
    {
        foreach (var line in shared.Take(80)) output.WriteLine("SHARED " + line);
        return shared;
    }

    private List<string> Changed(string before, string after)
    {
        var was = before.Split('\n');
        var now = after.Split('\n');
        var changed = was.Except(now).Select(l => "- " + l).Concat(now.Except(was).Select(l => "+ " + l)).ToList();
        foreach (var line in changed.Take(40)) output.WriteLine("CHANGED " + (line.Length > 600 ? line[..600] : line));
        return changed;
    }

    /// <summary>"Players can't lose life" while <paramref name="source"/> is on the battlefield.</summary>
    private sealed class NoLifeLost(Permanent source) : IReplacementEffect<LifeLossIntent>
    {
        public Permanent Source { get; } = source;
        public bool OneShot => false;
        public object? Tag => Source;
        public bool Applies(LifeLossIntent intent, IReadOnlyList<object> history) => Source.Zone == ZoneType.Battlefield;
        public LifeLossIntent? Replace(LifeLossIntent intent, IReadOnlyList<object> history) => null;
    }
}
