using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// CR 608.2 — an instant or sorcery resolves by following its instructions.
/// One the live cast path has no definition for (issue 3617) would do
/// nothing: it is listed in <see cref="UnsupportedSpells"/>, reported as not
/// implemented, not offered as a cast, and a remote cast of it is rejected.
/// </summary>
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
        var stack = new Majik.Core.Stack.Stack();

        var unresolved = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in ImplementedCardNames.All)
        {
            if (Repo.GetByName(name) is not { TypeLine: { } typeLine } entity) continue;
            if (typeLine.Contains("//")) continue;
            if (!typeLine.Contains("Instant") && !typeLine.Contains("Sorcery")) continue;
            var card = DeckCardShellBuilder.Build(entity);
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
            alice.Zones.Library.RemoveCard(c);
            alice.Zones.Hand.AddCard(c);
            c.SetZone(ZoneType.Hand);
        }
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var land = new Land("Mountain", supertypes: new[] { CardSupertype.Basic }, subtypes: new[] { CardSubtype.Mountain });
            land.SetOwner(alice); land.ChangeController(alice);
            land.SetZone(ZoneType.Battlefield);
            OracleManaBinder.BindBasicLandMana(land, alice);
            alice.Zones.Battlefield.AddCard(land);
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
                                    with { PlayerId = alice.Id }).Wait(TimeSpan.FromSeconds(5));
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
            else { lock (problems) problems.Add("unexpected prompt " + string.Join("/", p.ExpectedKinds)); return; }
            _ = f.SubmitAsync(answer with { PlayerId = p.PlayerId }).ContinueWith(
                r => { lock (problems) problems.Add("rejected: " + r.Exception!.InnerException!.Message); },
                TaskContinuationOptions.OnlyOnFaulted);
        });

        await f.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 2, rng: new GameRandom(1));
        var game = f.FullGameTask!;
        (await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(game);
        await game;

        problems.Should().BeEmpty();
        offeredBolt.Should().BeTrue("the control spell is castable with the same mana");
        offeredImpulse.Should().BeFalse("the cast path has no definition for Reckless Impulse");
        rejection.Should().Contain("not supported yet");
        cast.Should().NotContain("Reckless Impulse", "the rejected cast never began");
    }
}
