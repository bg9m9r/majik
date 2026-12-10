using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 608.2 — an instant or sorcery resolves by following its instructions.
/// One the live cast path has no definition for (issue 3617) would do
/// nothing: it is listed in <see cref="UnsupportedSpells"/>, reported as not
/// implemented, not offered as a cast, and a remote cast of it is rejected.
/// </summary>
[Trait("Category", "Guard")]
public class UnsupportedSpellsTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    /// <summary>
    /// The checked-in list is exactly the set of implemented instants and
    /// sorceries the facade's cast resolver returns no definition for. A card
    /// joining the set fails (a new dead spell); a listed card that starts
    /// resolving fails too (take it off the list), so the list only shrinks.
    /// Split, modal double-faced and adventure cards are left out: their
    /// spell is chosen as the cast begins (tracked separately).
    /// </summary>
    [Fact]
    public void TheListIsExactlyTheSpellsTheCastPathCannotResolve()
    {
        ICard Wastes() => new Land("Wastes");
        var facade = GameFacade.Create("Alice", "Bob",
            Enumerable.Range(0, 40).Select(_ => Wastes()).ToList(),
            Enumerable.Range(0, 40).Select(_ => Wastes()).ToList(), cardRepo: Repo);
        var resolver = SpellDefinitionResolverFactory.Create(
            Repo, facade.Replacements, facade.ContinuousEffects, facade.Triggers, facade.EventBus)!;
        var stack = facade.LiveStack;

        var unresolved = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in ImplementedCardNames.All)
        {
            if (Repo.GetByName(name) is not { TypeLine: { } typeLine } entity) continue;
            if (typeLine.Contains("//")) continue;
            if (!typeLine.Contains("Instant") && !typeLine.Contains("Sorcery")) continue;
            // A card defined as data is built from its definition, as a game builds it; the rest as a bare shell.
            var card = NamedCardFactory.DefinitionOf(name) is { } defined
                ? Majik.Core.Definitions.DefinitionBuild.Build(defined, facade.Alice)
                : DeckCardShellBuilder.Build(entity);
            Majik.Core.Game.SpellDefinition? def;
            try { def = resolver(card, facade.Alice, stack); }
            catch (InvalidOperationException) { def = null; }
            if (def is null) unresolved.Add(name);
        }

        string.Join(", ", unresolved.Except(UnsupportedSpells.Names)).Should().BeEmpty(
            "these instants and sorceries have no live definition: implement them, or (only if that cannot be done now) list them in UnsupportedSpells");
        string.Join(", ", UnsupportedSpells.Names.Except(unresolved).Order(StringComparer.Ordinal)).Should().BeEmpty(
            "these listed cards now resolve in a real game: remove them from UnsupportedSpells");
    }

    /// <summary>
    /// Every implemented modal double-faced card whose front face is an
    /// instant or sorcery, built as a deck builds it, has a live definition
    /// for that face (issue 3623): the front face is cast under its own name.
    /// The ones that do not are exactly the checked-in
    /// <see cref="UnsupportedSpells.ModalDoubleFacedFrontFaces"/>; their front
    /// face is not offered as a cast (see the in-game test below).
    /// </summary>
    [Fact]
    public void TheModalDoubleFacedFrontFacesWithoutADefinition_AreExactlyTheListedOnes()
    {
        ICard Wastes() => new Land("Wastes");
        var facade = GameFacade.Create("Alice", "Bob",
            Enumerable.Range(0, 40).Select(_ => Wastes()).ToList(),
            Enumerable.Range(0, 40).Select(_ => Wastes()).ToList(), cardRepo: Repo);
        var resolver = SpellDefinitionResolverFactory.Create(
            Repo, facade.Replacements, facade.ContinuousEffects, facade.Triggers, facade.EventBus)!;
        var stack = facade.LiveStack;

        var checkedFaces = 0;
        var unresolved = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in ImplementedCardNames.All)
        {
            if (Repo.GetByName(name) is not { TypeLine: { } typeLine } entity || !typeLine.Contains("//")) continue;
            ICard card;
            try
            {
                card = DeckCardBuilder.BuildFromShell(DeckCardShellBuilder.Build(entity), facade.Alice, Repo,
                    facade.Replacements, facade.ContinuousEffects, routeThroughNamedFactories: true);
            }
            catch (Exception) { continue; }
            if (card is not Card { MdfcState: { CanCastEitherFace: true } }) continue;
            if (!card.HasType(CardType.Instant) && !card.HasType(CardType.Sorcery)) continue;
            checkedFaces++;
            Majik.Core.Game.SpellDefinition? def;
            try { def = resolver(card, facade.Alice, stack); }
            catch (InvalidOperationException) { def = null; }
            if (def is null) unresolved.Add(card.Name);
        }

        checkedFaces.Should().BeGreaterThan(20, "about thirty modal double-faced spells are implemented");
        string.Join(", ", unresolved.Except(UnsupportedSpells.ModalDoubleFacedFrontFaces)).Should().BeEmpty(
            "these front faces have no live definition: implement them, or (only if that cannot be done now) list them");
        string.Join(", ", UnsupportedSpells.ModalDoubleFacedFrontFaces.Except(unresolved).Order(StringComparer.Ordinal)).Should().BeEmpty(
            "these listed front faces now resolve: remove them from the list");
    }

    /// <summary>
    /// #4368 — the listed spells whose factory writes a resolution the game
    /// never runs, each with the item that wires it. Shrink-only: a card
    /// leaves when its factory declares <c>Definition(SpellBindContext)</c>.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, int> ResolveHelpersNotWired = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["Boom"] = 3730,
        ["Bust"] = 3730,
        ["Cabal Ritual"] = 4795,
        ["Cabal Therapy"] = 4795,
        ["Consult the Star Charts"] = 4406,
        ["Crime"] = 3730,
        ["Dead"] = 3730,
        ["Dead of Winter"] = 4405,
        ["Decree of Pain"] = 4795,
        ["Desperate Ritual"] = 4407,
        ["Dig Through Time"] = 4795,
        ["Distress"] = 4916,
        ["Divest"] = 4916,
        ["Engulf the Shore"] = 4405,
        ["Exhume"] = 4795,
        ["Galvanic Relay"] = 4408,
        ["Gone"] = 3730,
        ["Irencrag Feat"] = 4407,
        ["Kazuul's Fury"] = 3641,
        ["Lead the Stampede"] = 4406,
        ["Light Up the Stage"] = 3836,
        ["Meltdown"] = 4405,
        ["Memory Deluge"] = 4076,
        ["Past in Flames"] = 4076,
        ["Pelakka Predation"] = 3641,
        ["Ponder"] = 4795,
        ["Punishment"] = 3730,
        ["Reanimate"] = 4795,
        ["Reckless Impulse"] = 3789,
        ["Reforge the Soul"] = 4405,
        ["Rite of Flame"] = 4795,
        ["Scapeshift"] = 4406,
        ["Sejiri Shelter"] = 3641,
        ["Show and Tell"] = 4795,
        ["Silundi Vision"] = 3641,
        ["Terminus"] = 4405,
        ["Terror Tide"] = 4405,
        ["Through the Breach"] = 4407,
        ["Wheel of Fortune"] = 4795,
        ["Wrenn's Resolve"] = 4408,
        ["Yawgmoth's Will"] = 4795,
        ["Zealous Persecution"] = 4405,
    };

    /// <summary>
    /// #4368 — a factory's resolve helper passes its own unit tests while the
    /// card cannot be cast (All Is Dust). Every unsupported spell, split half
    /// or modal front face whose factory has one is named above with its item;
    /// a new one fails here until it is wired.
    /// </summary>
    [Fact]
    public void EveryUnsupportedSpellWhoseFactoryHasAResolveHelper_IsListedWithItsItem()
    {
        var factories = typeof(UnsupportedSpells).Assembly.GetTypes()
            .Select(type => (Type: type, Names: type.GetCustomAttributes<CardNameAttribute>(inherit: false)
                .SelectMany(a => a.Name.Split(" // ")).ToHashSet(StringComparer.Ordinal)))
            .Where(f => f.Names.Count > 0).ToList();
        var listed = UnsupportedSpells.Names
            .Concat(UnsupportedSpells.SplitHalves)
            .Concat(UnsupportedSpells.ModalDoubleFacedFrontFaces);

        var withHelper = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in listed)
        {
            var own = factories.Where(f => f.Names.Contains(name)).ToList();
            own.Should().NotBeEmpty($"{name} is listed, so a factory is registered for it");
            var helpers = own
                .SelectMany(f => f.Type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .Where(m => !m.IsPrivate && IsResolveHelper(m))
                .Select(m => $"{m.DeclaringType!.Name}.{m.Name}").Distinct().Order(StringComparer.Ordinal).ToList();
            if (helpers.Count > 0) withHelper[name] = string.Join(", ", helpers);
        }

        string.Join("\n", withHelper.Where(f => !ResolveHelpersNotWired.ContainsKey(f.Key)).Select(f => $"{f.Key}: {f.Value}"))
            .Should().BeEmpty("a resolve helper the game never runs is wired through Definition(SpellBindContext), or listed with the item that wires it");
        string.Join(", ", ResolveHelpersNotWired.Keys.Except(withHelper.Keys))
            .Should().BeEmpty("a listed card that is wired leaves the list (shrink-only)");
    }

    private static bool IsResolveHelper(MethodInfo method) =>
        method.Name.Contains("Resolve", StringComparison.Ordinal)
        || Mentions(method.ReturnType, typeof(IEffect))
        || Mentions(method.ReturnType, typeof(SpellDefinition));

    private static bool Mentions(Type type, Type wanted) =>
        wanted.IsAssignableFrom(type)
        || (type.IsArray && Mentions(type.GetElementType()!, wanted))
        || (type.IsGenericType && type.GetGenericArguments().Any(a => Mentions(a, wanted)));

    [Fact]
    public void AnUnsupportedSpell_IsReportedAsNotImplemented()
    {
        Repo.GetByName("Reckless Impulse")!.IsImplemented.Should().BeFalse();
        Repo.IsImplemented("Reckless Impulse").Should().BeFalse();
        Repo.GetByName("Lightning Bolt")!.IsImplemented.Should().BeTrue();
        ImplementedCardNames.Contains("Reckless Impulse").Should().BeTrue(
            "the factory still builds the card; only its spell cannot be cast");
    }

    /// <summary>
    /// In a real game Reckless Impulse (no live definition) is never offered,
    /// while Lightning Bolt, with the same mana, is; a remote cast of
    /// Reckless Impulse is rejected with a reason that says it is not
    /// supported, and no cast of it begins.
    /// </summary>
    [Fact]
    public async Task InAGame_AnUnsupportedSpellIsNotOffered_AndARemoteCastIsRejected()
    {
        ICard Wastes() => new Land("Wastes");
        List<ICard> Deck(params string[] real) => Enumerable.Range(0, 20).Select(_ => Wastes())
            .Concat(real.Select(n => DeckCardShellBuilder.Build(Repo.GetByName(n)!))).ToList();
        var f = GameFacade.Create("Alice", "Bob", Deck("Reckless Impulse", "Lightning Bolt"), Deck(), cardRepo: Repo);
        var alice = f.Alice;
        foreach (var name in new[] { "Reckless Impulse", "Lightning Bolt" })
        {
            var c = alice.Zones.Library.GetCards().First(x => x.Name == name);
            f.Place(alice, c, ZoneType.Hand);
        }
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var land = new Land("Mountain", supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { CardSubtype.Mountain });
            land.SetOwner(alice); land.ChangeController(alice);
            OracleManaBinder.BindBasicLandMana(land, alice);
            f.Place(alice, land, ZoneType.Battlefield);
        }
        var impulse = alice.Zones.Hand.GetCards().First(c => c.Name == "Reckless Impulse");
        var bolt = alice.Zones.Hand.GetCards().First(c => c.Name == "Lightning Bolt");

        var offeredImpulse = false;
        var offeredBolt = false;
        string? rejection = null;
        var attempted = 0;
        var problems = new List<string>();
        var cast = new List<string>();
        f.EventBus.Subscribe<Majik.Core.Domain.DomainEvents.SpellCastEvent>(e =>
        {
            lock (cast) cast.Add(e.Spell.Card.Name);
        });
        using var sub = f.SubscribePrompts(p =>
        {
            GameCommand answer;
            if (p.ExpectedKinds.Contains(nameof(MulliganCommand))) answer = new MulliganCommand(Keep: true);
            else if (p.ExpectedKinds.Contains(nameof(PassPriorityCommand)))
            {
                answer = new PassPriorityCommand();
                if (p.PlayerId == alice.Id && p.LegalActions is { } legal)
                {
                    offeredImpulse |= legal.CastableCardIds.Contains(impulse.InstanceId);
                    if (legal.CastableCardIds.Contains(bolt.InstanceId))
                    {
                        offeredBolt = true;
                        if (Interlocked.Exchange(ref attempted, 1) == 0)
                        {
                            try
                            {
                                f.SubmitAsync(new CastSpellCommand(impulse.InstanceId, Array.Empty<Guid>(), null, null)
                                    with { PlayerId = alice.Id }).Wait(HangGuard.Bound);
                                lock (problems) problems.Add("the cast of Reckless Impulse was accepted");
                                return;
                            }
                            catch (Exception ex) { rejection = (ex as AggregateException)?.InnerException?.Message ?? ex.Message; }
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

        await f.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 2, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        (await Task.WhenAny(game, Task.Delay(HangGuard.Bound))).Should().BeSameAs(game);
        await game;

        problems.Should().BeEmpty();
        offeredBolt.Should().BeTrue("the control spell is castable with the same mana");
        offeredImpulse.Should().BeFalse("the cast path has no definition for Reckless Impulse");
        rejection.Should().Contain("not supported yet");
        cast.Should().NotContain("Reckless Impulse", "the rejected cast never began");
    }
    /// <summary>
    /// Issue 3640 — the split-card table matches the card data, covers every
    /// implemented split card, and the halves with no live definition are
    /// exactly <see cref="UnsupportedSpells.SplitHalves"/>. Every implemented
    /// adventurer card has a definition for its adventure.
    /// </summary>
    [Fact]
    public void SplitHalvesAndAdventures_WithoutADefinition_AreExactlyTheListedOnes()
    {
        ICard Wastes() => new Land("Wastes");
        var facade = GameFacade.Create("Alice", "Bob",
            Enumerable.Range(0, 40).Select(_ => Wastes()).ToList(),
            Enumerable.Range(0, 40).Select(_ => Wastes()).ToList(), cardRepo: Repo);
        var resolver = SpellDefinitionResolverFactory.Create(
            Repo, facade.Replacements, facade.ContinuousEffects, facade.Triggers, facade.EventBus)!;
        var stack = facade.LiveStack;

        var unresolved = new SortedSet<string>(StringComparer.Ordinal);
        var tableNames = Majik.Core.Game.SplitCards.All.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var dataSplitCards = new SortedSet<string>(StringComparer.Ordinal);
        var adventures = 0;
        foreach (var name in ImplementedCardNames.All)
        {
            if (Repo.GetByName(name) is not { TypeLine: { } typeLine } entity || !typeLine.Contains("//")) continue;
            var sides = typeLine.Split(" // ");
            static bool Spell(string side) => side.StartsWith("Instant") || side.StartsWith("Sorcery");
            if (sides.Length == 2 && Spell(sides[0]) && Spell(sides[1]) && !sides[1].Contains("Adventure")
                && entity.Name == name)
            {
                dataSplitCards.Add(name);
                var spec = Majik.Core.Game.SplitCards.Named(name);
                spec.Should().NotBeNull($"{name} is a split card: add it to SplitCards");
                entity.ManaCost.Should().Be($"{spec!.Left.ManaCost} // {spec.Right.ManaCost}", $"{name}'s half costs");
                sides[0].StartsWith("Sorcery").Should().Be(spec.Left.IsSorcery, $"{name}'s left half type");
                sides[1].StartsWith("Sorcery").Should().Be(spec.Right.IsSorcery, $"{name}'s right half type");
                var card = DeckCardBuilder.BuildFromShell(DeckCardShellBuilder.Build(entity), facade.Alice, Repo,
                    facade.Replacements, facade.ContinuousEffects, routeThroughNamedFactories: true);
                Majik.Core.Game.SplitCards.For(card).Should().BeSameAs(spec, $"the deck-built {card.Name} is {name}");
                foreach (var half in new[] { Majik.Core.Game.SplitCardCast.Half.Left, Majik.Core.Game.SplitCardCast.Half.Right })
                {
                    Majik.Core.Game.SpellDefinition? def;
                    try { def = resolver(Majik.Core.Game.SplitCards.HalfReference(card, half), facade.Alice, stack); }
                    catch (InvalidOperationException) { def = null; }
                    if (def is null) unresolved.Add(spec[half].Name);
                }
                continue;
            }
            if (sides.Length == 2 && sides[1].Contains("Adventure"))
            {
                ICard built;
                try
                {
                    built = DeckCardBuilder.BuildFromShell(DeckCardShellBuilder.Build(entity), facade.Alice, Repo,
                        facade.Replacements, facade.ContinuousEffects, routeThroughNamedFactories: true);
                }
                catch (Exception) { continue; }
                if (built is not Card { AdventureSpec: { } adventure }) continue;
                adventures++;
                // CR 715.2 — the adventure's characteristics are the data's
                // second face: its name, mana cost and card type.
                var faceNames = entity.Name.Split(" // ");
                var faceCosts = (entity.ManaCost ?? "").Split(" // ");
                adventure.Name.Should().Be(faceNames[1], $"{name}'s adventure name");
                faceCosts.Should().HaveCount(2, $"{name}'s card data gives a cost per face");
                // The creature is the data's first face: its mana cost (#3760).
                ((Card)built).ManaCostValue.Should().Be(Majik.Core.ValueObjects.ManaCost.Parse(faceCosts[0]),
                    $"{built.Name}'s mana cost is printed {faceCosts[0]}");
                adventure.ManaCost.Should().Be(Majik.Core.ValueObjects.ManaCost.Parse(faceCosts[1]),
                    $"{adventure.Name}'s mana cost is printed {faceCosts[1]}");
                adventure.IsSorcery.Should().Be(sides[1].StartsWith("Sorcery"), $"{adventure.Name} is a{(sides[1].StartsWith("Sorcery") ? " sorcery" : "n instant")}");
                (sides[1].StartsWith("Sorcery") || sides[1].StartsWith("Instant")).Should().BeTrue($"{adventure.Name}'s type line {sides[1]}");
                adventure.BuildDefinition(facade.Alice, raw => raw).Should().NotBeNull($"{adventure.Name}'s definition");
            }
        }

        dataSplitCards.Should().BeEquivalentTo(tableNames, "SplitCards lists exactly the implemented split cards");
        adventures.Should().BeGreaterThan(4, "Bonecrusher Giant, Brazen Borrower, Murderous Rider and others are implemented");
        string.Join(", ", unresolved.Except(UnsupportedSpells.SplitHalves)).Should().BeEmpty(
            "these split halves have no live definition: implement them, or (only if that cannot be done now) list them");
        string.Join(", ", UnsupportedSpells.SplitHalves.Except(unresolved).Order(StringComparer.Ordinal)).Should().BeEmpty(
            "these listed split halves now resolve: remove them from the list");
    }
}
