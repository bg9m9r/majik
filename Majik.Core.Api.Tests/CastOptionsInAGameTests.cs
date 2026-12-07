using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 601.2b / 118.9 — a human (remote) seat casts with an alternative cost
/// and from zones other than the hand, choosing a way listed on the priority
/// prompt's <see cref="LegalActionsDto.CastOptions"/> and echoing its id
/// (issues 3572, 3560). Real games through <see cref="GameFacade"/>, cards
/// built by the dispatcher from deck shells.
/// </summary>
public class CastOptionsInAGameTests
{
    private static readonly ICardRepository Repo = new WithForceOfWill(new EmbeddedCardRepository());

    /// <summary>The embedded pool is Modern; Force of Will (implemented, and
    /// the one pitch Force without "if it's not your turn") is added here.</summary>
    private sealed class WithForceOfWill(ICardRepository inner) : ICardRepository
    {
        private static readonly CardEntity ForceOfWill = new()
        {
            Name = "Force of Will",
            ManaCost = "{3}{U}{U}",
            Cmc = 5,
            TypeLine = "Instant",
            OracleText = "You may pay 1 life and exile a blue card from your hand rather than pay this spell's mana cost.\nCounter target spell.",
            Colors = "[\"U\"]",
            ColorIdentity = "[\"U\"]",
            IsImplemented = true,
        };

        public CardEntity? GetByName(string name) => name == ForceOfWill.Name ? ForceOfWill : inner.GetByName(name);
        public IReadOnlyList<CardEntity> Search(string? q, bool implementedOnly, int limit,
            IReadOnlyList<string>? colors = null, IReadOnlyList<string>? types = null, IReadOnlyList<int>? cmcBuckets = null) =>
            inner.Search(q, implementedOnly, limit, colors, types, cmcBuckets);
        public IReadOnlyList<CardEntity> GetByNames(IEnumerable<string> names) =>
            names.Select(GetByName).OfType<CardEntity>().ToList();
        public bool IsImplemented(string name) => name == ForceOfWill.Name || inner.IsImplemented(name);
        public void SetImplemented(string name, bool value) => inner.SetImplemented(name, value);
    }

    private sealed class Table
    {
        public required GameFacade Facade { get; init; }
        public Player Alice => Facade.Alice;
        public Player Bob => Facade.Bob;
        public ICard Find(Player p, string name) =>
            new[] { ZoneType.Hand, ZoneType.Graveyard, ZoneType.Exile, ZoneType.Battlefield, ZoneType.Library }
                .SelectMany(z => p.Zones.GetZone(z).GetCards()).First(c => c.Name == name);
    }

    /// <summary>Two 20-card decks (filler plus the named cards); each named
    /// card is moved to the zone asked for, and each seat gets the lands.</summary>
    private static Table Build(
        (string Name, ZoneType Zone)[] alice, CardSubtype[] aliceLands,
        (string Name, ZoneType Zone)[] bob, CardSubtype[] bobLands,
        string? aliceFiller = null)
    {
        List<ICard> Deck((string Name, ZoneType Zone)[] real, string? filler) =>
            Enumerable.Range(0, 20)
                .Select(_ => filler is null ? (ICard)new Land("Wastes") : DeckCardShellBuilder.Build(Repo.GetByName(filler)!))
                .Concat(real.Select(r => DeckCardShellBuilder.Build(Repo.GetByName(r.Name)!)))
                .ToList();
        var facade = GameFacade.Create("Alice", "Bob", Deck(alice, aliceFiller), Deck(bob, null), cardRepo: Repo);
        void Seat(Player p, (string Name, ZoneType Zone)[] cards, CardSubtype[] lands)
        {
            foreach (var (name, zone) in cards)
            {
                var built = p.Zones.Library.GetCards().First(c => c.Name == name && c.Zone == ZoneType.Library);
                p.Zones.Library.RemoveCard(built);
                p.Zones.GetZone(zone).AddCard(built);
                built.SetZone(zone);
                if (zone == ZoneType.Battlefield && built is Card onBattlefield) onBattlefield.ChangeController(p);
            }
            foreach (var sub in lands)
            {
                var land = new Land(sub.ToString(), supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { sub });
                land.SetOwner(p); land.ChangeController(p);
                land.SetZone(ZoneType.Battlefield);
                OracleManaBinder.BindBasicLandMana(land, p);
                p.Zones.Battlefield.AddCard(land);
            }
        }
        Seat(facade.Alice, alice, aliceLands);
        Seat(facade.Bob, bob, bobLands);
        return new Table { Facade = facade };
    }

    /// <summary>
    /// Plays a game. On a priority prompt <paramref name="onPriority"/> may
    /// return a command (null passes). Every other decision takes the first
    /// legal answer: targets are a spell on the stack, else the opponent.
    /// Returns every prompt seen; fails on a prompt the script cannot answer,
    /// a rejected answer, or a game that does not reach its turn limit.
    /// </summary>
    private static async Task<List<PromptDto>> Play(
        Table t, int firstSlot, int maxTurns, Func<PromptDto, Player, GameCommand?> onPriority,
        Func<PromptDto, Player, GameCommand?>? onDecision = null)
    {
        var f = t.Facade;
        var prompts = new List<PromptDto>();
        var problems = new List<string>();
        using var sub = f.SubscribePrompts(p =>
        {
            lock (prompts) prompts.Add(p);
            try { Answer(p); }
            catch (Exception ex) { lock (problems) problems.Add($"script threw on {string.Join("/", p.ExpectedKinds)}: {ex.Message}"); }
        });
        void Answer(PromptDto p)
        {
            var me = p.PlayerId == f.Alice.Id ? f.Alice : f.Bob;
            var them = ReferenceEquals(me, f.Alice) ? f.Bob : f.Alice;
            GameCommand? answer = null;
            var kinds = p.ExpectedKinds;
            if (!kinds.Contains(nameof(PassPriorityCommand)) && onDecision?.Invoke(p, me) is { } scripted) answer = scripted;
            else if (kinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (kinds.Contains(nameof(ChooseTargetsCommand)))
                answer = new ChooseTargetsCommand(new[]
                {
                    p.StackCandidates is { Count: > 0 } s ? (s.FirstOrDefault(c => c.ControllerId == them.Id) ?? s[0]).Id
                    : p.PlayerCandidates is { Count: > 0 } pl ? pl.First(c => c.Id == them.Id).Id
                    : p.Candidates![0].InstanceId,
                });
            else if (kinds.Contains(nameof(ChooseManaCommand)))
                // #3916: the sources the prompt lists (a land whose mana pays no
                // part of the cost is refused).
                answer = new ChooseManaCommand(p.ManaPayment?.PayableSources is { Count: > 0 } listed
                    ? listed.Select(s => s.PermanentId).ToList()
                    : me.Zones.Battlefield.GetCards().OfType<Land>().Where(l => !l.IsTapped).Select(l => l.InstanceId).ToList());
            else if (kinds.Contains(nameof(ChooseXCommand))) answer = new ChooseXCommand(0);
            else if (kinds.Contains(nameof(ChooseYesNoCommand))) answer = new ChooseYesNoCommand(true);
            else if (kinds.Contains(nameof(ChoiceCommand)) && p.ChoiceView is { } view && p.ChoiceOptions is { } options)
                answer = new ChoiceCommand(view.Kind,
                    options.Take(Math.Max(view.Min, 1)).Select(o => o.Id).ToList());
            else if (kinds.Contains(nameof(PassPriorityCommand)))
                answer = onPriority(p, me) ?? new PassPriorityCommand();
            else if (kinds.Contains(nameof(DeclareAttackersCommand))) answer = new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>());
            else if (kinds.Contains(nameof(DeclareBlockersCommand))) answer = new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>());
            else lock (problems) problems.Add("unanswered: " + string.Join("/", kinds));
            if (answer == null) return;
            var sent = answer with { PlayerId = p.PlayerId };
            _ = f.SubmitAsync(sent).ContinueWith(r =>
            {
                lock (problems) problems.Add($"{sent.GetType().Name} rejected: {r.Exception!.InnerException!.Message}");
            }, TaskContinuationOptions.OnlyOnFaulted);
        }
        await f.StartFullGameAsync(firstPlayerSlot: firstSlot, maxTurns: maxTurns, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        var finished = await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(30))) == game;
        problems.Should().BeEmpty("the script answers every prompt and every answer is accepted");
        finished.Should().BeTrue("the game reaches its turn limit");
        await game;
        return prompts;
    }

    /// <summary>Casts <paramref name="card"/> once, the first time Alice is
    /// offered <paramref name="optionId"/> for it.</summary>
    private static Func<PromptDto, Player, GameCommand?> CastOnce(Table t, ICard card, string optionId, Func<bool>? when = null)
    {
        var done = false;
        return (p, me) =>
        {
            if (done || !ReferenceEquals(me, t.Alice) || (when != null && !when())) return null;
            if (p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == card.InstanceId && o.Id == optionId) != true) return null;
            done = true;
            return new CastSpellCommand(card.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: optionId);
        };
    }

    private static CastOptionDto? Offered(IEnumerable<PromptDto> prompts, ICard card, string kind) =>
        prompts.Select(p => p.LegalActions?.CastOptions).Where(o => o != null)
            .SelectMany(o => o!).FirstOrDefault(o => o.CardInstanceId == card.InstanceId && o.Kind == kind);

    [Fact]
    public async Task ThinkTwice_IsCastWithFlashbackFromTheGraveyard_AndIsExiled()
    {
        var t = Build(new[] { ("Think Twice", ZoneType.Graveyard) },
            new[] { CardSubtype.Island, CardSubtype.Island, CardSubtype.Island },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var thinkTwice = t.Find(t.Alice, "Think Twice");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, thinkTwice, "flashback"));

        var option = Offered(prompts, thinkTwice, "Flashback");
        option.Should().NotBeNull("flashback is offered from the graveyard");
        option!.Zone.Should().Be("Graveyard");
        option.ManaCost.Should().Be("{2}{U}");
        option.Label.Should().Be("Flashback — {2}{U}");
        prompts.First(p => p.LegalActions?.CastOptions?.Contains(option) == true)
            .LegalActions!.CastableCardIds.Should().Contain(thinkTwice.InstanceId);

        // CR 702.34a — a flashback spell is exiled instead of going anywhere else.
        thinkTwice.Zone.Should().Be(ZoneType.Exile);
        t.Alice.Zones.Exile.GetCards().Should().Contain(thinkTwice);
        t.Alice.Zones.Graveyard.GetCards().Should().NotContain(thinkTwice);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => l.IsTapped);
    }

    [Fact]
    public async Task LavaDart_IsCastWithFlashbackBySacrificingAMountain()
    {
        var t = Build(new[] { ("Lava Dart", ZoneType.Graveyard) },
            new[] { CardSubtype.Mountain, CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var dart = t.Find(t.Alice, "Lava Dart");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, dart, "flashback"));

        var option = Offered(prompts, dart, "Flashback");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Flashback — Sacrifice a Mountain");
        prompts.Should().Contain(p => p.ExpectedKinds.Contains(nameof(ChoiceCommand)),
            "with two Mountains the player chooses which to sacrifice (CR 601.2h)");

        t.Bob.LifeTotal.Should().Be(19, "Lava Dart deals 1 damage");
        dart.Zone.Should().Be(ZoneType.Exile);
        t.Alice.Zones.Battlefield.GetCards().Where(c => c.HasSubtype(CardSubtype.Mountain)).Should().HaveCount(1);
        t.Alice.Zones.Graveyard.GetCards().Where(c => c.HasSubtype(CardSubtype.Mountain)).Should().HaveCount(1);
    }

    /// <summary>CR 601.2g-h: mana abilities come before costs are paid, so the
    /// Mountain sacrificed for the flashback can also be one of the three tapped
    /// for Trinisphere's {3}. It is tapped on the battlefield, then
    /// sacrificed.</summary>
    [Fact]
    public async Task LavaDart_UnderTrinisphere_TapsAMountainForMana_ThenSacrificesIt()
    {
        var t = Build(new[] { ("Lava Dart", ZoneType.Graveyard) },
            new[] { CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain, CardSubtype.Mountain },
            new[] { ("Trinisphere", ZoneType.Battlefield) }, Array.Empty<CardSubtype>());
        var dart = t.Find(t.Alice, "Lava Dart");
        var events = new List<(string What, ICard Card)>();
        t.Facade.EventBus.Subscribe<PermanentTappedEvent>(e => events.Add(("tapped", e.Permanent)));
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => events.Add(($"to {e.ToZone}", e.Card)));

        await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, dart, "flashback"));

        t.Bob.LifeTotal.Should().Be(19, "the spell was cast and paid for");
        dart.Zone.Should().Be(ZoneType.Exile);
        var sacrificed = t.Alice.Zones.Graveyard.GetCards().Single(c => c.HasSubtype(CardSubtype.Mountain));
        events.Where(e => ReferenceEquals(e.Card, sacrificed)).Select(e => e.What)
            .Should().Equal("tapped", "to Graveyard");
    }

    [Fact]
    public async Task ForceOfNegation_IsCastByPitchingABlueCard_OnTheOpponentsTurn()
    {
        var t = Build(new[] { ("Force of Negation", ZoneType.Hand), ("Opt", ZoneType.Hand) },
            Array.Empty<CardSubtype>(),
            new[] { ("Lightning Bolt", ZoneType.Hand) }, new[] { CardSubtype.Mountain });
        var force = t.Find(t.Alice, "Force of Negation");
        var opt = t.Find(t.Alice, "Opt");
        var bolt = t.Find(t.Bob, "Lightning Bolt");
        var bobCast = false;
        var pitchId = "pitch:" + opt.InstanceId;
        var aliceCast = CastOnce(t, force, pitchId, when: () => bolt.Zone == ZoneType.Stack);
        ZoneType? optWhileForceOnStack = null;

        var prompts = await Play(t, firstSlot: 1, maxTurns: 1, (p, me) =>
        {
            if (force.Zone == ZoneType.Stack) optWhileForceOnStack ??= opt.Zone;
            if (ReferenceEquals(me, t.Bob) && !bobCast && p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true)
            {
                bobCast = true;
                return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
            }
            return aliceCast(p, me);
        });

        var option = Offered(prompts, force, "Pitch");
        option.Should().NotBeNull("Alice has no lands, so only the pitch cost can pay");
        optWhileForceOnStack.Should().Be(ZoneType.Exile,
            "CR 601.2h — the pitch is paid as Force of Negation is cast, before it resolves");
        option!.Id.Should().Be(pitchId);
        option.Label.Should().Be("Exile Opt from your hand rather than pay Force of Negation's mana cost");

        t.Alice.LifeTotal.Should().Be(20, "the countered Bolt does not resolve");
        bolt.Zone.Should().Be(ZoneType.Exile, "Force of Negation exiles the spell it counters");
        opt.Zone.Should().Be(ZoneType.Exile, "the pitched card is exiled");
        force.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ACounteredForceOfNegation_KeepsItsPitchedCardInExile()
    {
        var t = Build(new[] { ("Force of Negation", ZoneType.Hand), ("Opt", ZoneType.Hand) },
            Array.Empty<CardSubtype>(),
            new[] { ("Lightning Bolt", ZoneType.Hand), ("Counterspell", ZoneType.Hand) },
            new[] { CardSubtype.Mountain, CardSubtype.Island, CardSubtype.Island });
        var force = t.Find(t.Alice, "Force of Negation");
        var opt = t.Find(t.Alice, "Opt");
        var bolt = t.Find(t.Bob, "Lightning Bolt");
        var counterspell = t.Find(t.Bob, "Counterspell");
        var bobBolted = false;
        var bobCountered = false;
        var aliceCast = CastOnce(t, force, "pitch:" + opt.InstanceId, when: () => bolt.Zone == ZoneType.Stack);

        await Play(t, firstSlot: 1, maxTurns: 1, (p, me) =>
        {
            if (ReferenceEquals(me, t.Bob))
            {
                if (!bobBolted && p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true)
                {
                    bobBolted = true;
                    return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
                }
                if (!bobCountered && force.Zone == ZoneType.Stack
                    && p.LegalActions?.CastableCardIds.Contains(counterspell.InstanceId) == true)
                {
                    bobCountered = true;
                    return new CastSpellCommand(counterspell.InstanceId, Array.Empty<Guid>(), null, null);
                }
                return null;
            }
            return aliceCast(p, me);
        });

        bobCountered.Should().BeTrue("Bob counters Force of Negation");
        force.Zone.Should().Be(ZoneType.Graveyard, "Force of Negation was countered");
        opt.Zone.Should().Be(ZoneType.Exile, "CR 601.2h — the pitched card paid the cost; countering the spell does not return it");
        t.Alice.LifeTotal.Should().Be(17, "the Bolt was not countered");
    }

    [Fact]
    public async Task ForceOfWill_CanBePitched_OnItsControllersOwnTurn()
    {
        var t = Build(new[] { ("Force of Will", ZoneType.Hand), ("Opt", ZoneType.Hand), ("Lightning Bolt", ZoneType.Hand) },
            new[] { CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var will = t.Find(t.Alice, "Force of Will");
        var opt = t.Find(t.Alice, "Opt");
        var bolt = t.Find(t.Alice, "Lightning Bolt");
        var bolted = false;
        var forceCast = CastOnce(t, will, "pitch:" + opt.InstanceId, when: () => bolt.Zone == ZoneType.Stack);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (!ReferenceEquals(me, t.Alice)) return null;
            if (!bolted && p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true)
            {
                bolted = true;
                return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
            }
            return forceCast(p, me);
        });

        Offered(prompts, will, "Pitch").Should().NotBeNull("Force of Will has no \"if it's not your turn\" condition");
        will.Zone.Should().Be(ZoneType.Graveyard);
        opt.Zone.Should().Be(ZoneType.Exile);
        t.Alice.LifeTotal.Should().Be(19, "Force of Will's pitch costs 1 life");
        t.Bob.LifeTotal.Should().Be(20, "Alice's own Bolt was countered");
    }

    [Fact]
    public async Task ForceOfNegation_PitchIsNotOffered_OnItsControllersOwnTurn()
    {
        var t = Build(new[] { ("Force of Negation", ZoneType.Hand), ("Opt", ZoneType.Hand) },
            Array.Empty<CardSubtype>(), Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var force = t.Find(t.Alice, "Force of Negation");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

        prompts.Where(p => p.PlayerId == t.Alice.Id && p.LegalActions != null).Should().NotBeEmpty();
        Offered(prompts, force, "Pitch").Should().BeNull("CR 118.9 — this pitch cost applies only if it's not your turn");
    }

    [Fact]
    public async Task ACardWithAPermissionToCastItFromExile_IsCastFromExile()
    {
        var t = Build(new[] { ("Lightning Bolt", ZoneType.Exile) }, new[] { CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt");
        bolt.GrantRuntimeExileCast(t.Alice, ManaCost.Parse("R"));

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, bolt, "exile"));

        var option = Offered(prompts, bolt, "FromExile");
        option.Should().NotBeNull();
        option!.Zone.Should().Be("Exile");
        t.Bob.LifeTotal.Should().Be(17);
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    /// <summary>
    /// CR 609.4b — under "you may spend mana as though it were mana of any
    /// color to cast that spell" (Robber of the Rich's exile-cast) a named
    /// Forest pays Lightning Bolt's {R}: the check of the named answer accepts
    /// exactly what the payment accepts.
    /// </summary>
    [Fact]
    public async Task AnExileCastUnderAnyColourMana_PaidByANamedForest_IsCast()
    {
        var t = Build(new[] { ("Lightning Bolt", ZoneType.Exile) }, new[] { CardSubtype.Forest },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt");
        bolt.GrantRuntimeExileCast(t.Alice, ManaCost.Parse("R"), spendAsAnyColor: true);

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, bolt, "exile"));

        prompts.Where(p => p.PlayerId == t.Alice.Id).Select(p => p.Notice).Should().NotContain(n => n != null && n.Contains("cannot pay"),
            "the named Forest may pay {R} as though it were red mana");
        t.Bob.LifeTotal.Should().Be(17, "Bolt was cast with the Forest's mana and resolved");
        bolt.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task AnUnknownCastOptionId_IsRejected_AndThePromptStays()
    {
        var t = Build(new[] { ("Lightning Bolt", ZoneType.Hand) }, new[] { CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var bolt = t.Find(t.Alice, "Lightning Bolt");
        Exception? rejected = null;
        var tried = false;

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (tried || !ReferenceEquals(me, t.Alice)) return null;
            tried = true;
            var bogus = new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: "flashback")
                { PlayerId = t.Alice.Id };
            try { t.Facade.SubmitAsync(bogus).GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex) { rejected = ex; }
            return null; // then pass, on the same prompt
        });

        rejected.Should().NotBeNull("an option that was not offered for this card is rejected, not coerced");
        rejected!.Message.Should().Contain("not offered");
        t.Bob.LifeTotal.Should().Be(20, "the rejected cast never happened; Alice passed on the same prompt");
        t.Alice.Zones.Exile.GetCards().Should().NotContain(bolt);
        prompts.Should().NotBeEmpty();
    }

    [Fact]
    public async Task AHandCast_ListsItsPrintedCostOption_AndACastWithoutAnOptionIdStillWorks()
    {
        var t = Build(new[] { ("Lightning Bolt", ZoneType.Hand) }, new[] { CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var bolt = t.Find(t.Alice, "Lightning Bolt");
        var cast = false;

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (cast || !ReferenceEquals(me, t.Alice) || p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) != true) return null;
            cast = true;
            return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
        });

        var option = Offered(prompts, bolt, "Normal");
        option.Should().BeEquivalentTo(new CastOptionDto("normal", bolt.InstanceId, "Hand", "Normal", "{R}", "Cast Lightning Bolt"));
        t.Bob.LifeTotal.Should().Be(17);
    }

    // ── Issue 3609: reversal, flashback exile, expiry, other flashback costs ──

    /// <summary>Alice casts <paramref name="card"/> with <paramref name="optionId"/>
    /// once, then cancels the cast (CancelCastCommand) at its first target
    /// prompt. Returns the priority script and the decision script.</summary>
    private static (Func<PromptDto, Player, GameCommand?> OnPriority, Func<PromptDto, Player, GameCommand?> OnDecision, Func<bool> Cancelled)
        CastThenCancel(Table t, ICard card, string optionId, Func<bool>? when = null)
    {
        var cast = CastOnce(t, card, optionId, when);
        var casting = false;
        var cancelled = false;
        return (
            (p, me) =>
            {
                var command = cast(p, me);
                if (command != null) casting = true;
                return command;
            },
            (p, me) =>
            {
                if (!casting || cancelled || !ReferenceEquals(me, t.Alice)) return null;
                if (!p.ExpectedKinds.Contains(nameof(ChooseTargetsCommand))) return null;
                p.ExpectedKinds.Should().Contain(nameof(CancelCastCommand), "a casting prompt may be cancelled");
                cancelled = true;
                return new CancelCastCommand();
            },
            () => cancelled);
    }

    [Fact]
    public async Task ACancelledFlashback_LeavesTheCardInTheGraveyard_AndPaysNothing()
    {
        var t = Build(new[] { ("Lava Dart", ZoneType.Graveyard) },
            new[] { CardSubtype.Mountain, CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var dart = t.Find(t.Alice, "Lava Dart");
        var (onPriority, onDecision, cancelled) = CastThenCancel(t, dart, "flashback");
        var offeredAfterCancel = false;

        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (cancelled() && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == dart.InstanceId) == true)
                offeredAfterCancel = true;
            return onPriority(p, me);
        }, onDecision);

        cancelled().Should().BeTrue();
        dart.Zone.Should().Be(ZoneType.Graveyard, "CR 732.1 — the cancelled cast is reversed");
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.HasSubtype(CardSubtype.Mountain)).Should().Be(2, "no Mountain was sacrificed");
        t.Bob.LifeTotal.Should().Be(20);
        offeredAfterCancel.Should().BeTrue("the flashback is still available");
    }

    [Fact]
    public async Task ACancelledCastFromExile_LeavesTheCardInExile_WithItsPermission()
    {
        var t = Build(new[] { ("Lightning Bolt", ZoneType.Exile) }, new[] { CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt");
        bolt.GrantRuntimeExileCast(t.Alice, ManaCost.Parse("R"));
        var (onPriority, onDecision, cancelled) = CastThenCancel(t, bolt, "exile");
        var offeredAfterCancel = false;

        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (cancelled() && p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == bolt.InstanceId && o.Kind == "FromExile") == true)
                offeredAfterCancel = true;
            return onPriority(p, me);
        }, onDecision);

        cancelled().Should().BeTrue();
        bolt.Zone.Should().Be(ZoneType.Exile);
        bolt.RuntimeExileCastAllowedCaster.Should().BeSameAs(t.Alice, "cancelling does not use up the permission");
        t.Bob.LifeTotal.Should().Be(20);
        t.Alice.Zones.Battlefield.GetCards().OfType<Land>().Should().OnlyContain(l => !l.IsTapped, "no mana was paid");
        offeredAfterCancel.Should().BeTrue();
    }

    [Fact]
    public async Task ACancelledPitchCast_LeavesBothCardsInHand()
    {
        var t = Build(new[] { ("Force of Negation", ZoneType.Hand), ("Opt", ZoneType.Hand) },
            Array.Empty<CardSubtype>(),
            new[] { ("Lightning Bolt", ZoneType.Hand) }, new[] { CardSubtype.Mountain });
        var force = t.Find(t.Alice, "Force of Negation");
        var opt = t.Find(t.Alice, "Opt");
        var bolt = t.Find(t.Bob, "Lightning Bolt");
        var (onPriority, onDecision, cancelled) = CastThenCancel(t, force, "pitch:" + opt.InstanceId,
            when: () => bolt.Zone == ZoneType.Stack);
        var bobCast = false;

        await Play(t, firstSlot: 1, maxTurns: 1, (p, me) =>
        {
            if (ReferenceEquals(me, t.Bob) && !bobCast && p.LegalActions?.CastableCardIds.Contains(bolt.InstanceId) == true)
            {
                bobCast = true;
                return new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null);
            }
            return onPriority(p, me);
        }, onDecision);

        cancelled().Should().BeTrue();
        force.Zone.Should().Be(ZoneType.Hand);
        opt.Zone.Should().Be(ZoneType.Hand, "the pitch was never paid");
        t.Alice.LifeTotal.Should().Be(17, "the Bolt resolved");
    }

    [Fact]
    public async Task ACounteredFlashbackSpell_IsExiled()
    {
        var t = Build(new[] { ("Think Twice", ZoneType.Graveyard) },
            new[] { CardSubtype.Island, CardSubtype.Island, CardSubtype.Island },
            new[] { ("Counterspell", ZoneType.Hand) }, new[] { CardSubtype.Island, CardSubtype.Island });
        var looting = t.Find(t.Alice, "Think Twice");
        var counterspell = t.Find(t.Bob, "Counterspell");
        var aliceCast = CastOnce(t, looting, "flashback");
        var countered = false;

        await Play(t, firstSlot: 0, maxTurns: 1, (p, me) =>
        {
            if (ReferenceEquals(me, t.Bob) && !countered && looting.Zone == ZoneType.Stack
                && p.LegalActions?.CastableCardIds.Contains(counterspell.InstanceId) == true)
            {
                countered = true;
                return new CastSpellCommand(counterspell.InstanceId, Array.Empty<Guid>(), null, null);
            }
            return aliceCast(p, me);
        });

        countered.Should().BeTrue();
        counterspell.Zone.Should().Be(ZoneType.Graveyard);
        looting.Zone.Should().Be(ZoneType.Exile, "CR 702.34a — a flashback spell that leaves the stack is exiled");
    }

    [Fact]
    public async Task AnExpiredCastFromExilePermission_IsNotOffered_AndItsIdIsRejected()
    {
        // The permission is granted for Alice's first turn and revoked at its
        // cleanup step, the way an "until end of turn" grant ends (CR 514.2).
        // The test schedules the revocation itself; the card-side expiry is
        // covered per card.
        var t = Build(new[] { ("Lightning Bolt", ZoneType.Exile) }, new[] { CardSubtype.Mountain },
            Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var bolt = (Card)t.Find(t.Alice, "Lightning Bolt");
        bolt.GrantRuntimeExileCast(t.Alice, ManaCost.Parse("R"));
        void Expire(Majik.Core.Events.StepStartedEvent e)
        {
            if (e.StepType == Majik.Core.StateMachine.StepStateType.Cleanup) bolt.ClearRuntimeExileCast();
        }
        var bus = t.Facade.EventBus;
        bus.Subscribe<Majik.Core.Events.StepStartedEvent>(Expire);
        var offeredOnItsTurn = false;
        var offeredLater = false;
        var staleAccepted = false;
        Exception? staleRejected = null;

        await Play(t, firstSlot: 0, maxTurns: 3, (p, me) =>
        {
            if (ReferenceEquals(me, t.Bob)) return null;
            var later = t.Facade.CurrentTurn > 1;
            var offered = p.LegalActions?.CastOptions?.Any(o => o.CardInstanceId == bolt.InstanceId && o.Kind == "FromExile") == true;
            if (!later && offered) offeredOnItsTurn = true;
            if (later && offered) offeredLater = true;
            if (later && staleRejected == null && !staleAccepted)
            {
                var stale = new CastSpellCommand(bolt.InstanceId, Array.Empty<Guid>(), null, null, CastOptionId: "exile")
                    { PlayerId = t.Alice.Id };
                // An accepted cast would wait on this prompt callback for its
                // target; bound the wait so a regression fails, not hangs.
                var submitted = t.Facade.SubmitAsync(stale);
                try { staleAccepted = !submitted.Wait(TimeSpan.FromSeconds(5)); }
                catch (AggregateException ex) when (ex.InnerException is InvalidOperationException inner) { staleRejected = inner; }
            }
            return null;
        });

        bus.Unsubscribe<Majik.Core.Events.StepStartedEvent>(Expire);
        offeredOnItsTurn.Should().BeTrue();
        offeredLater.Should().BeFalse("the permission has expired");
        staleAccepted.Should().BeFalse("the expired permission cannot be used");
        staleRejected.Should().NotBeNull("an option that is no longer offered is rejected");
        bolt.Zone.Should().Be(ZoneType.Exile);
        t.Bob.LifeTotal.Should().Be(20);
    }

    [Fact]
    public async Task BattleScreech_IsCastWithFlashbackByTappingThreeWhiteCreatures_ChosenByThePlayer()
    {
        var t = Build(new[]
            {
                ("Battle Screech", ZoneType.Graveyard),
                ("Savannah Lions", ZoneType.Battlefield), ("Savannah Lions", ZoneType.Battlefield),
                ("Savannah Lions", ZoneType.Battlefield), ("Savannah Lions", ZoneType.Battlefield),
            },
            Array.Empty<CardSubtype>(), Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
        var screech = t.Find(t.Alice, "Battle Screech");

        var prompts = await Play(t, firstSlot: 0, maxTurns: 1, CastOnce(t, screech, "flashback"));

        var option = Offered(prompts, screech, "Flashback");
        option.Should().NotBeNull();
        option!.ManaCost.Should().Be("{0}");
        option.Label.Should().Be("Flashback — Tap three untapped white creatures you control");
        prompts.Should().Contain(p => p.PlayerId == t.Alice.Id && p.ExpectedKinds.Contains(nameof(ChoiceCommand)),
            "with four white creatures the player chooses which three to tap (CR 601.2h)");
        screech.Zone.Should().Be(ZoneType.Exile);
        var lions = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Where(c => c.Name == "Savannah Lions").ToList();
        lions.Count(c => c.IsTapped).Should().Be(3);
        t.Alice.Zones.Battlefield.GetCards().Count(c => c.Name == "Bird").Should().Be(2);
    }

    [Fact]
    [ExpectsContainedFault]
    public async Task AFlashbackCostTheEngineCannotPay_IsNotOffered_AndIsReported()
    {
        var reports = new List<string>();
        void Observe(Exception ex, string context) { lock (reports) reports.Add(context); }
        GameFacade.ContainedFaultReported += Observe;
        try
        {
            // Deep Analysis: "Flashback—{1}{U}, Pay 3 life."
            var t = Build(new[] { ("Deep Analysis", ZoneType.Graveyard) },
                new[] { CardSubtype.Island, CardSubtype.Island, CardSubtype.Island, CardSubtype.Island },
                Array.Empty<(string, ZoneType)>(), Array.Empty<CardSubtype>());
            var analysis = t.Find(t.Alice, "Deep Analysis");

            var prompts = await Play(t, firstSlot: 0, maxTurns: 1, (_, _) => null);

            Offered(prompts, analysis, "Flashback").Should().BeNull("the engine would not charge the 3 life");
            lock (reports)
            {
                reports.Should().Contain(r => r.Contains("Deep Analysis") && r.Contains("Pay 3 life"));
            }
        }
        finally
        {
            GameFacade.ContainedFaultReported -= Observe;
        }
    }
}
