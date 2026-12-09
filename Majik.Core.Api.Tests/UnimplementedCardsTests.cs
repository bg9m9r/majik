using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Random;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4156 — owner decision (#4123, #4147): a card the engine does not
/// implement is not playable. One predicate, <see cref="CardImplementation"/>,
/// refuses it at the cast offer (every way to cast), a cast sent anyway, the
/// land play offer and a land play sent anyway; the snapshot tells a client
/// why; deck validation reports it.
/// </summary>
[Trait("Category", "Guard")]
public class UnimplementedCardsTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>One card from each source of refusal, cast or played in a real game.</summary>
    private static readonly string[] Refused =
    [
        "Accumulate Wisdom",    // PartialTemplateBinds (a): template-only spell bound in part
        "Night's Whisper",      // PartialTemplateBinds (b): a factory, bound in part
        "Expressive Iteration",    // PartialTemplateBinds (c): a built-in deck card, bound in part
        "Territorial Kavu",     // UnimplementedCards.Lines (#4353)
        "Utopia Sprawl",        // an Aura not proved (#4895, #4206)
        "Abzan Kin-Guard",      // a vanilla shell with no factory
        "Old Thrush",           // NewCards (#4633): a new card with no definition, though Flying binds
        "Ragavan, Nimble Pilferer", // UnimplementedCards.CastWayKeywords (#4163, #4825): dash is never offered
        "Kird Ape",             // UncalledOverloadLosses (#4885, #4887): built without its Forest bonus
    ];

    private const string ShellLand = "Arena";

    /// <summary>
    /// In a real game none of the refused cards is offered by any way to
    /// cast, the shell land is not offered as a land play, while Lightning
    /// Bolt and a Mountain with the same mana are; a remote cast and a remote
    /// land play of a refused card are rejected with the reason; the snapshot
    /// marks each refused card not playable with its reason.
    /// </summary>
    [Fact]
    public async Task InAGame_ARefusedCardIsNotOffered_ARemoteCastOrLandPlayIsRejected_AndTheSnapshotSaysWhy()
    {
        ICard Wastes() => new Land("Wastes");
        var inHand = Refused.Concat(new[] { ShellLand, "Lightning Bolt", "Mountain" }).ToArray();
        var aliceDeck = Enumerable.Range(0, 20).Select(_ => Wastes())
            .Concat(inHand.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!))).ToList();
        var f = GameFacade.Create("Alice", "Bob", aliceDeck,
            Enumerable.Range(0, 30).Select(_ => Wastes()).ToList(), cardRepo: Repo);
        var alice = f.Alice;
        foreach (var name in inHand)
        {
            var c = alice.Zones.Library.GetCards().First(x => x.Name == name);
            f.Place(alice, c, ZoneType.Hand);
        }
        foreach (var (name, subtype) in new[]
                 {
                     ("Mountain", CardSubtype.Mountain), ("Island", CardSubtype.Island), ("Swamp", CardSubtype.Swamp),
                     ("Forest", CardSubtype.Forest), ("Plains", CardSubtype.Plains),
                 })
        {
            foreach (var _ in Enumerable.Range(0, 3))
            {
                var land = new Land(name, supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { subtype });
                land.SetOwner(alice);
                OracleManaBinder.BindBasicLandMana(land, alice);
                DeckCardBehaviour.StartingPosition.Put(f, alice, land, ZoneType.Battlefield);
            }
        }
        ICard InHand(string name) => alice.Zones.Hand.GetCards().First(c => c.Name == name);
        var refusedIds = Refused.Select(n => InHand(n).InstanceId).ToHashSet();
        var iteration = InHand("Expressive Iteration");
        var shellLand = InHand(ShellLand);
        var bolt = InHand("Lightning Bolt");
        var mountain = InHand("Mountain");

        var offeredRefused = new List<string>();
        var offeredBolt = false;
        var offeredMountain = false;
        var offeredShellLand = false;
        string? castRejection = null, landRejection = null;
        GameStateDto? state = null;
        var attempted = 0;
        var landAttempted = 0;
        var problems = new List<string>();
        var cast = new List<string>();
        f.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(e => { lock (cast) cast.Add(e.Spell.Card.Name); });
        using var sub = f.SubscribePrompts(p =>
        {
            GameCommand answer;
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                answer = new PassPriorityCommand();
                if (p.PlayerId == alice.Id && p.LegalActions is { } legal)
                {
                    lock (offeredRefused)
                    {
                        offeredRefused.AddRange(legal.CastableCardIds.Where(refusedIds.Contains).Select(id => alice.Zones.Hand.GetCards().First(c => c.InstanceId == id).Name));
                        offeredRefused.AddRange((legal.CastOptions ?? Array.Empty<CastOptionDto>()).Where(o => refusedIds.Contains(o.CardInstanceId)).Select(o => "option " + o.Kind));
                    }
                    offeredShellLand |= legal.PlayableLandIds.Contains(shellLand.InstanceId);
                    if (legal.PlayableLandIds.Contains(mountain.InstanceId))
                    {
                        offeredMountain = true;
                        if (Interlocked.Exchange(ref landAttempted, 1) == 0)
                            landRejection = Rejection(new PlayLandCommand(shellLand.InstanceId) with { PlayerId = alice.Id }, ShellLand);
                    }
                    if (legal.CastableCardIds.Contains(bolt.InstanceId))
                    {
                        offeredBolt = true;
                        if (Interlocked.Exchange(ref attempted, 1) == 0)
                        {
                            state = f.GetState();
                            castRejection = Rejection(new CastSpellCommand(iteration.InstanceId, Array.Empty<Guid>(), null, null) with { PlayerId = alice.Id }, "Expressive Iteration");
                        }
                    }
                }
            }
            else if (p.ExpectedKinds.Contains(nameof(DeclareAttackersCommand))) answer = new DeclareAttackersCommand(Array.Empty<AttackerDeclarationDto>());
            else if (p.ExpectedKinds.Contains(nameof(DeclareBlockersCommand))) answer = new DeclareBlockersCommand(Array.Empty<BlockerDeclarationDto>());
            else if (CleanupDiscardAnswer.For(p) is { } discard) answer = discard;
            else { lock (problems) problems.Add("unexpected prompt " + string.Join("/", p.ExpectedKinds)); return; }
            _ = f.SubmitAsync(answer with { PlayerId = p.PlayerId }).ContinueWith(
                r => { lock (problems) problems.Add("rejected: " + r.Exception!.InnerException!.Message); },
                TaskContinuationOptions.OnlyOnFaulted);
        });

        string? Rejection(GameCommand command, string what)
        {
            try
            {
                f.SubmitAsync(command).Wait(TimeSpan.FromSeconds(5));
                lock (problems) problems.Add($"the {what} command was accepted");
                return null;
            }
            catch (Exception ex) { return (ex as AggregateException)?.InnerException?.Message ?? ex.Message; }
        }

        await f.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 2, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        (await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(game);
        await game;

        problems.Should().BeEmpty();
        offeredBolt.Should().BeTrue("the control spell is castable with the same mana");
        offeredMountain.Should().BeTrue("the control land is playable");
        offeredRefused.Should().BeEmpty("a card the engine does not implement is not offered by any way to cast");
        offeredShellLand.Should().BeFalse($"{ShellLand} is built as a vanilla shell");
        castRejection.Should().Contain("Expressive Iteration is not implemented in full").And.Contain("#3942");
        landRejection.Should().Contain($"{ShellLand} is not implemented");
        cast.Should().NotContain("Expressive Iteration", "the rejected cast never began");

        var hand = state!.Players.First(pl => pl.Id == alice.Id).Hand.Cards;
        foreach (var name in Refused.Append(ShellLand))
        {
            var dto = hand.First(c => c.Name == name);
            dto.IsPlayable.Should().BeFalse(name);
            dto.NotPlayableReason.Should().Contain(name).And.Contain("not implemented", name);
            dto.NotPlayableSummary.Should().Be(PlainWords[name], "the snapshot says what {0} is missing in plain words", name);
        }
        hand.First(c => c.Name == "Lightning Bolt").Should().Match<CardSnapshotDto>(
            c => c.IsPlayable && c.NotPlayableReason == null && c.NotPlayableSummary == null);
    }

    /// <summary>majik.client#52 — what each refused card of <see cref="Refused"/>
    /// is missing, as a player reads it: one for each source of refusal.</summary>
    private static readonly Dictionary<string, string> PlainWords = new(StringComparer.Ordinal)
    {
        ["Accumulate Wisdom"] = "Part of its text is not supported yet.",
        ["Night's Whisper"] = "Part of its text is not supported yet: \"" + PartialTemplateBinds.ImplementedCards["Night's Whisper"].DroppedText.Trim() + "\"",
        ["Expressive Iteration"] = "Part of its text is not supported yet: \"" + PartialTemplateBinds.BuiltInDeckCards["Expressive Iteration"].DroppedText.Trim() + "\"",
        ["Territorial Kavu"] = "Part of its text is not supported yet: \"Exile up to one target card from a graveyard.\"",
        ["Utopia Sprawl"] = "This Aura is not supported yet.",
        ["Abzan Kin-Guard"] = "Its rules text is not supported yet.",
        ["Old Thrush"] = "This card is new and not supported yet.",
        ["Ragavan, Nimble Pilferer"] = "Dash is not supported yet.",
        ["Kird Ape"] = "Part of this card is not supported yet: a continuous effect it prints is not applied, text that applies while it is on the battlefield is not applied.",
        [ShellLand] = "Its rules text is not supported yet.",
    };

    /// <summary>
    /// majik.client#52 — every card of a built-in deck that a game refuses is
    /// reported with a summary a player can read: a sentence that names
    /// neither the card (the client shows it beside the card) nor an item
    /// number, while the full reason still does. A name with no card data is
    /// reported too.
    /// </summary>
    [Fact]
    public void EveryRefusedBuiltInDeckCard_HasASummaryInPlainWords()
    {
        var names = BotDeckCatalog.AllArchetypes
            .SelectMany(a => BotDeckCatalog.Get(a).Concat(BotDeckCatalog.GetSideboard(a)))
            .Distinct(StringComparer.Ordinal).ToList();

        var refused = CardPlayability.RefusedIn(names.Append("No Such Card"), Repo);

        refused.Should().NotBeEmpty();
        // RefusedIn answers once for each name asked for, NotPlayableIn once for
        // each card: a card two lists name differently (#4886 refuses many more
        // cards, one of them under two names) is one reason in both.
        refused.Select(r => r.Reason).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Should().Equal(
            CardPlayability.NotPlayableIn(names.Append("No Such Card"), Repo).Select(r => r.Reason).Order(StringComparer.Ordinal),
            "both lists come from the one check");
        foreach (var r in refused)
        {
            r.Summary.Should().NotBeNullOrWhiteSpace(r.Name);
            r.Summary.Should().NotContain("#", "{0}'s summary is for a player; the item is in the reason", r.Name);
            r.Summary.Should().NotContain(r.Name, "the client shows the summary beside the card");
            r.Summary.Should().NotContain("engine").And.NotContain("template").And.NotContain("factory");
            r.Summary.Should().NotContain("~", "the lists' stand-in for the card's name is not shown to a player");
            char.IsUpper(r.Summary[0]).Should().BeTrue(r.Summary);
        }
        refused.Single(r => r.Name == "Galvanic Blast").Summary.Should().Be(
            "Part of its text is not supported yet: \"This spell deals 4 damage instead if you control three or more artifacts.\"");
        refused.Single(r => r.Name == "No Such Card").Summary.Should().Be("This card is not in the card data.");
        refused.Single(r => r.Name == "Ragavan, Nimble Pilferer").Summary.Should().Be("Dash is not supported yet.");
    }

    /// <summary>
    /// majik.client#52 — a deck a player types or imports (client#185) names
    /// a card as its list does: a two-faced card by its front face or by
    /// "Front // Back", a reprint by its own name. <see cref="CardPlayability.RefusedIn"/>
    /// answers under the name asked for, once for each, so the caller finds
    /// every refused line of its list; a name the card data resolves to a
    /// playable card is not reported. <see cref="CardPlayability.NotPlayableIn"/>
    /// keeps reporting the card once, by its own name.
    /// </summary>
    [Fact]
    public void RefusedIn_AnswersUnderTheNameAskedFor()
    {
        const string front = "Glasswing Grace";
        const string both = "Glasswing Grace // Age-Graced Chapel";
        const string reprint = "Assaultron Invader"; // CardNameAliases: Walking Ballista
        Repo.GetByName(front).Should().BeSameAs(Repo.GetByName(both), "both names are the one card");
        Repo.GetByName(reprint)!.Name.Should().Be("Walking Ballista");
        string[] names = [front, "Lightning Bolt", both, reprint, "Ragavan, Nimble Pilferer", front];

        var refused = CardPlayability.RefusedIn(names, Repo);

        refused.Select(r => (r.Name, r.Summary)).Should().Equal(
            (front, "This Aura is not supported yet."),
            (both, "This Aura is not supported yet."),
            ("Ragavan, Nimble Pilferer", "Dash is not supported yet."));
        var cardName = DeckCardShellBuilder.Build(Repo.GetByName(front)!).Name;
        CardPlayability.NotPlayableIn(names, Repo).Select(r => r.Name).Should().Equal(
            new[] { cardName, "Ragavan, Nimble Pilferer" }.Order(StringComparer.Ordinal),
            "the report for a log names each refused card once, by its own name");
    }

    /// <summary>
    /// majik.client#52 — a player's own deck may hold any card (client#185),
    /// so the summary is readable for every listed card, not only those of
    /// the built-in decks: each name of every refusal list gets a sentence
    /// with no item number, no engine term and no "~" (the lists' stand-in
    /// for the card's name), and the card's name opens a sentence capitalised.
    /// </summary>
    [Fact]
    public void EveryListedCard_HasASummaryInPlainWords()
    {
        var listed = PartialTemplateBinds.UnimplementedNames
            .Concat(PartialTemplateBinds.ImplementedCards.Keys)
            .Concat(PartialTemplateBinds.BuiltInDeckCards.Keys)
            .Concat(UnchargedAdditionalCosts.Cards.Keys)
            .Concat(UnimplementedCards.Lines.Keys)
            .Concat(UnimplementedCards.CastWays.Keys)
            .Concat(UnsupportedSpells.Names)
            // Every card of the pool too: a keyword's refusal (#4847) lists no card by name.
            .Concat(Repo.Search(q: null, implementedOnly: false, limit: int.MaxValue).Select(c => c.Name))
            .Distinct(StringComparer.Ordinal).ToList();

        var refusals = listed.Select(n => (Name: n, Refusal: CardImplementation.RefusalOf(n)))
            .Where(r => r.Refusal is not null).ToList();

        refusals.Count.Should().BeGreaterThan(UnsupportedSpells.Names.Count, "the lists refuse cards");
        var unreadable = refusals.Where(r => r.Refusal!.Summary is var s
            && (string.IsNullOrWhiteSpace(s) || !char.IsUpper(s[0]) || s.Contains('#') || s.Contains('~')
                || s.Contains("engine", StringComparison.OrdinalIgnoreCase)
                || s.Contains("template", StringComparison.OrdinalIgnoreCase)
                || s.Contains("factory", StringComparison.OrdinalIgnoreCase)
                || s.Contains(". this spell", StringComparison.Ordinal)
                || s.Contains("\"this spell", StringComparison.Ordinal)))
            .Select(r => $"{r.Name}: {r.Refusal!.Summary}").ToList();
        unreadable.Should().BeEmpty("a summary is for a player");

        foreach (var (name, refusal) in refusals)
        {
            CardImplementation.IsPlayable(name, out var reason).Should().BeFalse(name);
            reason.Should().Be(refusal!.Reason, "the reason and the summary of {0} come from the one check", name);
        }
        CardImplementation.RefusalOf("Heated Debate")!.Summary.Should().Be(
            "Part of its text is not supported yet: \"This spell can't be countered. This spell … or planeswalker.\"");
        CardImplementation.RefusalOf("Galvanic Blast")!.Summary.Should().Be(
            "Part of its text is not supported yet: \"This spell deals 4 damage instead if you control three or more artifacts.\"");
    }

    /// <summary>
    /// "Cast without paying its mana cost" (cascade and the like, CR 702.85a)
    /// skips a refused card: the effect's cast path does not cast it. Driven
    /// through the game context the priority loop gives a resolving effect.
    /// </summary>
    [Fact]
    public async Task TheSpellCastFlow_RefusesAnUnimplementedCard_InARealGameContext()
    {
        var game = new TestGame();
        var player = game.Alice;
        var iteration = DeckCardShellBuilder.Build(Repo.GetByName("Expressive Iteration")!);
        var stack = game.Services.Stack;
        var flow = new Majik.Core.Game.SpellCastFlow(stack, game.Services.Zones, game.Services.EventBus);
        var ctx = new Majik.Core.Game.GameContext(player, new[] { player }, player, 1,
            Majik.Core.StateMachine.StepStateType.PreCombatMain, stack) { RefusesUnimplementedCards = true };
        var act = () => flow.CastAsync(player, iteration,
            Majik.Core.Game.SpellDefinition.Vanilla(_ => Array.Empty<Majik.Core.Abilities.IEffect>()),
            new Moq.Mock<Majik.Core.Players.Agents.IPlayerAgent>().Object, ctx);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Expressive Iteration is not implemented in full*");
        stack.Count.Should().Be(0, "nothing moved");
    }

    /// <summary>
    /// Every distinct card of every built-in deck (main deck and sideboard),
    /// built as a game builds it, is playable or is named here, exactly, with
    /// the item that makes it playable, or is refused for a way to cast that
    /// is never offered (<see cref="UnimplementedCards.TryGetCastWay"/>, which
    /// names its item; owner decision, 2026-12-07, #4825). Shrink-only: a card
    /// leaves when its item is fixed; a new entry needs the owner.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> DeckCardsNotImplemented = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // PartialTemplateBinds (c): spells bound with part of their text dropped.
        ["Damnation"] = 3939,
        ["Expressive Iteration"] = 3942,
        ["Galvanic Blast"] = 4232, ["Glimpse the Impossible"] = 3943, ["Kozilek's Return"] = 3944,
        ["Manamorphose"] = 3945, ["March of Wretched Sorrow"] = 4236,
        ["Molten Rain"] = 4237, ["Soul Spike"] = 4236, ["Stock Up"] = 3941, ["Supreme Verdict"] = 3938,
        ["Tear Asunder"] = 3946, ["Thraben Charm"] = 4233, ["Veil of Summer"] = 3947, ["Wrath of God"] = 3939,
        // UnimplementedCards.Lines.
        ["Territorial Kavu"] = 4353, ["World Breaker"] = 4021,
        // Built with an ability the card does not print (#4908's pool guard); owner decisions #4884, #4885.
        ["Shadowspear"] = 4913, ["Subtlety"] = 4913, ["Umezawa's Jitte"] = 4913,
        // Auras are not attached when cast.
        ["Utopia Sprawl"] = 4895,
        // UnsupportedSpells and split cards with no half supported: no rules at all (#3617).
        ["Consult the Star Charts"] = 3617, ["Desperate Ritual"] = 3617,
        ["Irencrag Feat"] = 3617, ["Past in Flames"] = 3617, ["Reckless Impulse"] = 3617,
        ["Wrenn's Resolve"] = 3617, ["Boom // Bust"] = 3617,
        // UncalledOverloadLosses: built with less than their factory gives (owner decision, 2026-12-07, #4885).
        ["Cori-Steel Cutter"] = 4786,
        ["Harbinger of the Seas"] = 4788, ["Leyline of the Guildpact"] = 4788,
        ["Magus of the Moon"] = 4789, ["Ocelot Pride"] = 4789, ["Pinnacle Monk"] = 4789,
        ["Skateboard"] = 4790,
        ["Tameshi, Reality Architect"] = 4791,
    };

    [Fact]
    public void EveryBuiltInDeckCard_IsPlayable_OrListedWithItsItem()
    {
        var names = BotDeckCatalog.AllArchetypes
            .SelectMany(a => BotDeckCatalog.Get(a).Concat(BotDeckCatalog.GetSideboard(a)))
            .Distinct(StringComparer.Ordinal).ToList();
        var notPlayable = CardPlayability.NotPlayableIn(names, Repo);
        // #4886 — a card refused only because a printed line is not proved in a
        // real game is listed by its done record, with the open lines as data:
        // it needs no entry here.
        var all = notPlayable.Where(r => r.Reason != CardImplementation.NotProved(r.Name)?.Reason)
            .ToDictionary(r => r.Name, r => r.Reason, StringComparer.Ordinal);
        // A card an earlier rule refuses (Desperate Ritual: no rules for the
        // spell, and it prints splice) keeps that rule's reason and its entry
        // above; the others are refused for the way to cast, with its item.
        bool ForAWayToCast(string name) => UnimplementedCards.TryGetCastWay(name, out _)
            && all[name].Contains("never offered", StringComparison.Ordinal);
        foreach (var name in all.Keys.Where(ForAWayToCast))
        {
            UnimplementedCards.TryGetCastWay(name, out var way);
            all[name].Should().Contain($"#{way.Issue}", $"{name}'s reason names its item");
        }
        DeckCardsNotImplemented.Keys.Where(n => all.ContainsKey(n) && ForAWayToCast(n)).Should().BeEmpty("a card is listed once");
        var byName = all.Where(r => !ForAWayToCast(r.Key))
            .ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);

        string.Join("\n", byName.Keys.Except(DeckCardsNotImplemented.Keys).Select(n => $"{n}: {byName[n]}")).Should().BeEmpty(
            "a built-in deck card that is not playable is listed with the item that fixes it (owner decision for a new entry)");
        string.Join(", ", DeckCardsNotImplemented.Keys.Except(byName.Keys)).Should().BeEmpty(
            "a listed card that is now playable leaves the list (shrink-only)");
        foreach (var (name, reason) in byName)
        {
            var item = DeckCardsNotImplemented[name];
            if (item != 3617) reason.Should().Contain($"#{item}", $"{name}'s reason names its item");
        }
    }

    /// <summary>
    /// The deck coverage table's defects on built-in deck cards are each
    /// accounted for: the card is refused, or the check cannot see the
    /// effect (listed here, for follow-up; shrink-only).
    /// </summary>
    private static readonly string[] CoverageCannotSeeTheEffect =
    [
        "Artist's Talent",       // class levels: the probe does not read a level (#3689)
        "Dauthi Voidwalker",     // plays an exiled card with a void counter: none in the position (real game: ObjectChoicesAndExileLinksTests)
        "Dalkovan Encampment",   // a delayed "whenever you attack this turn" trigger: no attack in the position
        "Disrupting Shoal",      // counters only a spell whose mana value is X: the probe announces 2 whatever it aims at (real game: CastOptionsInAGameTests)
        "Force of Despair",      // destroys creatures that entered this turn: none did in the position
        "Isochron Scepter",      // copies the imprinted card: nothing imprinted in the position
        "Mishra's Bauble",       // the draw is at the next upkeep, after the one-turn position
        "Mistrise Village",      // "can't be countered" on the next spell: no change visible
        "Spymaster's Vault",     // connives X = creatures that died this turn: none did in the position (#4104)
        "Ugin's Labyrinth",      // returns the imprinted card: nothing imprinted in the position (#4104)
        "Welding Jar",           // a regeneration shield: no change visible
    ];

    [Fact]
    public void EveryDeckCoverageDefect_IsRefused_OrCannotBeSeenByTheProbe()
    {
        var tsv = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "DeckCoverage", "deck-coverage.tsv");
        var defects = File.ReadAllLines(tsv).Skip(1).Select(l => l.Split('\t'))
            .Where(r => r[4] is "missing ability" or "enters wrong" or "cast changes nothing")
            .Select(r => r[2]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var unaccounted = defects.Where(n =>
                CardImplementation.IsImplementedInFull(n, out _)
                && !DeckCardsNotImplemented.ContainsKey(n)
                && !CoverageCannotSeeTheEffect.Contains(n))
            .ToList();
        string.Join(", ", unaccounted).Should().BeEmpty(
            "a deck card the coverage table finds defective is refused (UnimplementedCards.Lines, or a way to cast that is never offered), or is a probe limitation listed here");
        string.Join(", ", CoverageCannotSeeTheEffect.Where(n => !defects.Contains(n))).Should().BeEmpty(
            "a card the coverage table no longer finds defective leaves the list (shrink-only)");
    }

    /// <summary>The name-level lists flow into the card pool's implemented flag.</summary>
    [Fact]
    public void ARefusedCard_IsReportedAsNotImplemented_InTheCardPool()
    {
        Repo.IsImplemented("Expressive Iteration").Should().BeFalse("bound in part (PartialTemplateBinds)");
        Repo.IsImplemented("World Breaker").Should().BeFalse("a printed line is not run (#4021)");
        Repo.IsImplemented("Lightning Bolt").Should().BeTrue();
        Repo.IsImplemented("Ragavan, Nimble Pilferer").Should().BeFalse("dash is never offered (#4163; owner decision, 2026-12-07, #4825)");
    }

    /// <summary>#4633 — an implemented card whose new Oracle text the factory
    /// does not run is refused until its item is fixed.</summary>
    [Theory]
    [InlineData("Chromatic Sphere", 4695)]
    [InlineData("Werewolf Pack Leader", 4696)]
    public void AnImplementedCardTheRefreshChangedAndTheEngineDoesNotFollow_IsRefused(string name, int item)
    {
        var refusal = CardPlayability.NotPlayableIn([name], Repo).Should().ContainSingle().Subject;
        refusal.Reason.Should().Contain($"#{item}");
        Repo.IsImplemented(name).Should().BeFalse();
        Repo.GetByName(name)!.OracleText.Should().Contain(UnimplementedCards.Lines[name].Text);
    }

    /// <summary>CR 712.3 — a modal double-faced card is judged by the face it
    /// is cast or played as: the front face is the built card, the back face
    /// is judged by its name, and a land play of a card whose front is not a
    /// land plays (and is judged as) its back face.</summary>
    [Fact]
    public void AModalDoubleFacedCard_IsJudgedByTheFaceCastOrPlayed()
    {
        var card = (Card)DeckCardShellBuilder.Build(Repo.GetByName("Lightning Bolt")!);
        card.MdfcState = new Majik.Core.CardData.MDFCs.MdfcState("Lightning Bolt", "Expressive Iteration");

        CardImplementation.IsFacePlayable(card, backFace: false, out _).Should().BeTrue("the front face is Lightning Bolt");
        CardImplementation.IsFacePlayable(card, backFace: true, out var back).Should().BeFalse("the back face is refused by name");
        back.Should().Contain("Expressive Iteration");
        CardImplementation.IsLandPlayable(card, out var land).Should().BeFalse("a land play of a nonland front plays its back face");
        land.Should().Contain("Expressive Iteration");

        var plain = DeckCardShellBuilder.Build(Repo.GetByName("Expressive Iteration")!);
        CardImplementation.IsFacePlayable(plain, backFace: true, out _).Should().BeFalse("a card that is not modal double-faced is judged whole");
    }

    /// <summary>#4147 — every card whose printed additional cost the engine
    /// does not charge is refused, with that reason.</summary>
    [Fact]
    public void EveryCardWithAnUnchargedAdditionalCost_IsRefused()
    {
        UnchargedAdditionalCosts.Cards.Should().NotBeEmpty();
        foreach (var name in UnchargedAdditionalCosts.Cards.Keys)
        {
            CardImplementation.IsPlayable(name, out var reason).Should().BeFalse(name);
            reason.Should().Contain("additional cost not charged").And.Contain("#4147", name);
            Repo.IsImplemented(name).Should().BeFalse(name);
        }
    }

    /// <summary>The lists are disjoint from each other where they overlap in meaning.</summary>
    [Fact]
    public void UnimplementedLines_HoldNoSpellOnTheSpellLists()
    {
        UnimplementedCards.Lines.Keys.Where(n => PartialTemplateBinds.Contains(n) || UnsupportedSpells.Contains(n))
            .Should().BeEmpty("a spell bound in part is on PartialTemplateBinds, with its item");
    }
}
