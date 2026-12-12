using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5293 — cards the rules move at the same time move as one event: the
/// state-based actions of one check (CR 704.3) and a resolving "destroy all"
/// (CR 701.7). Every leaves-the-battlefield ability looks back at the game as
/// it was immediately before the event (CR 603.10a): a creature dying with
/// others sees each of them, whichever is announced first, and judges "you" and
/// "an opponent" by the player who controlled it then; control that lasts while
/// a Sower of Temptation stays ends only after that (CR 611.2b).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class SimultaneousMovesInAGameTests
{
    private static readonly string[] FourIslands = ["Island", "Island", "Island", "Island"];
    private static readonly string[] FourPlains = ["Plains", "Plains", "Plains", "Plains"];

    [Fact]
    public async Task RestInPeaceExilesEveryPlayersGraveyardInOneEvent()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Rest in Peace"], Battlefield: ["Plains", "Plains"], Graveyard: ["Lightning Bolt"]),
            new Seat(Graveyard: ["Young Wolf", "Fatal Push"]),
            new Seat(Graveyard: ["Island"]));
        var moves = Moves(t);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Rest in Peace"))));

        t.Problems.Should().BeEmpty();
        var exiled = moves.Where(m => m.FromZone == ZoneType.Graveyard && m.ToZone == ZoneType.Exile).ToList();
        exiled.Select(m => m.Card.Name).Should().BeEquivalentTo(["Lightning Bolt", "Young Wolf", "Fatal Push", "Island"]);
        exiled.Select(m => m.Simultaneous).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
    }

    private static bool HasPriority(PromptDto p) => p.ExpectedKinds.Contains(nameof(PassPriorityCommand));

    /// <summary>Each firing of <paramref name="source"/>'s triggers: its
    /// controller and the card whose move it is for.</summary>
    private static List<(string Controller, string Moved)> Firings(LiveTable t, ICard source)
    {
        var firings = new List<(string, string)>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, source) && e.TriggeringEvent is CardMovedEvent moved)
                lock (firings) firings.Add((e.Ability.Controller.Name, moved.Card.Name));
        });
        return firings;
    }

    /// <summary>The moves announced, grouped by the event they were part of.</summary>
    private static List<CardMovedEvent> Moves(LiveTable t)
    {
        var moves = new List<CardMovedEvent>();
        t.Facade.EventBus.Subscribe<CardMovedEvent>(e => { lock (moves) moves.Add(e); });
        return moves;
    }

    /// <summary>Bob takes <paramref name="stolenName"/> with Sower of Temptation
    /// on his turn; on hers Alice casts <paramref name="sweeper"/>, which kills
    /// it, Sower, Bob's Ornithopter and whatever else is named.</summary>
    private static async Task<(LiveTable T, ICard Stolen, List<(string Controller, string Moved)> Firings)> StolenThenSweptAsync(
        string sweeper, string[] alicesLands, string stolenName, params string[] alicesOthers)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [sweeper], Battlefield: [stolenName, .. alicesOthers, .. alicesLands]),
            new Seat(Hand: ["Sower of Temptation"], Battlefield: [.. FourIslands, "Ornithopter"]));
        var stolen = t.In(t.Alice, ZoneType.Battlefield, stolenName);
        var spell = t.In(t.Alice, ZoneType.Hand, sweeper);
        var sower = t.In(t.Bob, ZoneType.Hand, "Sower of Temptation");
        var firings = Firings(t, stolen);
        bool cast = false, swept = false;
        GameCommand? Bob(PromptDto p)
        {
            if (cast || t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)) return null;
            cast = true;
            t.PreferTargets.Add(stolen.InstanceId);
            return LiveTable.Cast(sower);
        }
        GameCommand? Alice(PromptDto p)
        {
            if (swept || !t.AliceTurn || !t.IsMain || t.StackCount > 0 || !HasPriority(p)
                || !ReferenceEquals(stolen.Controller, t.Bob)) return null;
            swept = true;
            return LiveTable.Cast(spell);
        }

        await t.RunAsync(Alice, Bob, maxTurns: 3);

        t.Problems.Should().BeEmpty();
        swept.Should().BeTrue($"Alice cast {sweeper} while Bob controlled {stolenName}");
        stolen.Zone.Should().Be(ZoneType.Graveyard);
        return (t, stolen, firings);
    }

    /// <summary>Proof 1, a resolving "destroy all": a stolen Blood Artist dies
    /// in a Day of Judgment with Sower and Bob's Ornithopter. Every firing is
    /// the thief's (CR 603.3a, 603.10a).</summary>
    [Fact]
    public async Task AStolenBloodArtist_DestroyedWithTheSower_TriggersAsTheThiefForEveryDeath()
    {
        var (_, _, firings) = await StolenThenSweptAsync("Day of Judgment", FourPlains, "Blood Artist");

        firings.Select(f => f.Moved).Should().BeEquivalentTo(["Blood Artist", "Sower of Temptation", "Ornithopter"]);
        firings.Should().OnlyContain(f => f.Controller == "Bob");
    }

    /// <summary>Proof 1, state-based actions: the same with Pyroclasm, whose
    /// damage kills them in one check (CR 704.3), and Alice's own Grizzly Bears
    /// dying in it too.</summary>
    [Fact]
    public async Task AStolenBloodArtist_KilledWithTheSowerByStateBasedActions_TriggersAsTheThiefForEveryDeath()
    {
        var (_, _, firings) = await StolenThenSweptAsync(
            "Pyroclasm", ["Mountain", "Mountain"], "Blood Artist", "Grizzly Bears");

        firings.Select(f => f.Moved).Should().BeEquivalentTo(
            ["Blood Artist", "Sower of Temptation", "Ornithopter", "Grizzly Bears"]);
        firings.Should().OnlyContain(f => f.Controller == "Bob");
    }

    /// <summary>#5296 — a stolen Massacre Wurm destroyed with Sower judges "a
    /// creature an opponent controls" by the thief, who controlled it as it
    /// left (CR 603.10a): Alice's Grizzly Bears is an opponent's creature and
    /// Alice loses 2; Sower, Ornithopter and the Wurm itself are Bob's.</summary>
    [Fact]
    public async Task AStolenMassacreWurm_DestroyedWithTheSower_JudgesOpponentsByTheThief()
    {
        var (t, _, firings) = await StolenThenSweptAsync("Day of Judgment", FourPlains, "Massacre Wurm", "Grizzly Bears");

        firings.Should().Equal([("Bob", "Grizzly Bears")]);
        t.Bob.LifeTotal.Should().Be(20, "none of the creatures Bob controlled is an opponent's to Bob");
        t.Alice.LifeTotal.Should().Be(18, "Alice's Grizzly Bears died under her control");
    }

    /// <summary>Proof 2: a Wrath with two "whenever a creature dies" watchers
    /// that die in it. Each sees every death of the event, the ones announced
    /// after its own included: Bob's Massacre Wurm sees Alice's Bears, his
    /// Cruel Celebrant each of his creatures, and every move is one event.</summary>
    [Fact]
    public async Task AWrath_WithTwoDeathWatchersInIt_EachSeesEveryOtherDeath()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Day of Judgment"], Battlefield: ["Grizzly Bears", .. FourPlains]),
            new Seat(Battlefield: ["Cruel Celebrant", "Massacre Wurm", "Grizzly Bears", "Ornithopter"]));
        var wurm = t.In(t.Bob, ZoneType.Battlefield, "Massacre Wurm");
        var celebrant = t.In(t.Bob, ZoneType.Battlefield, "Cruel Celebrant");
        var wurmSaw = Firings(t, wurm);
        var celebrantSaw = Firings(t, celebrant);
        var moves = Moves(t);
        var wrath = t.In(t.Alice, ZoneType.Hand, "Day of Judgment");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(wrath)));

        t.Problems.Should().BeEmpty();
        wurmSaw.Should().Equal([("Bob", "Grizzly Bears")]);
        celebrantSaw.Select(f => f.Moved).Should().BeEquivalentTo(
            ["Cruel Celebrant", "Massacre Wurm", "Grizzly Bears", "Ornithopter"]);
        var deaths = moves.Where(m => m.FromZone == ZoneType.Battlefield && m.ToZone == ZoneType.Graveyard).ToList();
        deaths.Should().HaveCount(5);
        deaths.Select(m => m.Simultaneous).Distinct().Should().ContainSingle()
            .Which.Should().NotBeNull("the creatures are destroyed at the same time (CR 701.7)");
    }

    /// <summary>Proof 4: a destroy-all with a replacement on one card. Bob's
    /// River Boa has a regeneration shield, which replaces its destruction (CR
    /// 701.15b): it stays, and his Cruel Celebrant, dying in the same event,
    /// sees the others and not the Boa.</summary>
    [Fact]
    public async Task MassReanimation_PutsPrizedAmalgamOntoTheBattlefieldWithoutTriggeringIt()
    {
        const string spell = "Mass Reanimation";
        var pool = new EmbeddedCardRepository(() =>
        [
            .. EmbeddedCardRepository.Shared.GetByNames(["Swamp", "Wastes", "Prized Amalgam", "Gravecrawler"]),
            new CardEntity
            {
                Name = spell,
                TypeLine = "Sorcery",
                ManaCost = "{3}{B}{B}",
                OracleText = "Return all creature cards from your graveyard to the battlefield.",
            },
        ]);
        // Let the facade bind the fixture's printed text through the production reanimation template.
        var t = LiveTable.Create(
            pool, new Seat(Hand: [spell], Battlefield: Enumerable.Repeat("Swamp", 5).ToArray(),
                Graveyard: ["Prized Amalgam", "Gravecrawler"]), new Seat());
        var amalgam = t.In(t.Alice, ZoneType.Graveyard, "Prized Amalgam");
        var crawler = t.In(t.Alice, ZoneType.Graveyard, "Gravecrawler");
        var cast = t.In(t.Alice, ZoneType.Hand, spell);
        var firings = Firings(t, amalgam);
        var moves = Moves(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(cast)));

        t.Problems.Should().BeEmpty();
        var returned = moves.Where(m => m.FromZone == ZoneType.Graveyard && m.ToZone == ZoneType.Battlefield).ToArray();
        returned.Select(m => m.ArrivedCard).Should().BeEquivalentTo([amalgam, crawler]);
        returned[0].Simultaneous.Should().NotBeNull().And.BeSameAs(returned[1].Simultaneous);
        firings.Should().BeEmpty("Prized Amalgam is on the battlefield when the enters trigger is checked (CR 603.6a)");
    }

    [Fact]
    public async Task ADestroyAll_WithARegenerationShieldOnOne_MovesTheRestTogether()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Day of Judgment"], Battlefield: [.. FourPlains]),
            new Seat(Battlefield: ["Cruel Celebrant", "River Boa", "Grizzly Bears", "Ornithopter"]));
        var boa = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "River Boa");
        boa.AddRegenerationShield();
        var celebrant = t.In(t.Bob, ZoneType.Battlefield, "Cruel Celebrant");
        var saw = Firings(t, celebrant);
        var moves = Moves(t);
        var wrath = t.In(t.Alice, ZoneType.Hand, "Day of Judgment");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(wrath)));

        t.Problems.Should().BeEmpty();
        boa.Zone.Should().Be(ZoneType.Battlefield, "the shield replaced its destruction");
        saw.Select(f => f.Moved).Should().BeEquivalentTo(["Cruel Celebrant", "Grizzly Bears", "Ornithopter"]);
        moves.Where(m => m.FromZone == ZoneType.Battlefield).Select(m => m.Simultaneous).Distinct()
            .Should().ContainSingle().Which.Should().NotBeNull();
    }

    /// <summary>Proof 3: one check of state-based actions with a lethal-damage
    /// death and a legend-rule choice (CR 704.3, 704.5g, 704.5j). Alice controls
    /// two Isamarus, one with lethal damage. Both are legends on the battlefield
    /// as the check is made, so she is asked which to keep; she keeps the
    /// damaged one, which is destroyed by the same check, and both go to the
    /// graveyard in one event, which her Cruel Celebrant sees twice.</summary>
    [Fact]
    public async Task OneCheck_WithLethalDamageAndTheLegendRule_PerformsThemTogether()
    {
        const string isamaru = "Isamaru, Hound of Konda";
        var t = LiveTable.Create(
            new Seat(Battlefield: [isamaru, isamaru, "Cruel Celebrant"]),
            new Seat());
        var isamarus = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == isamaru).Cast<Permanent>().ToList();
        var damaged = isamarus[0];
        damaged.MarkDamage(2);
        var celebrant = t.In(t.Alice, ZoneType.Battlefield, "Cruel Celebrant");
        var saw = Firings(t, celebrant);
        var moves = Moves(t);
        var candidates = new List<Guid>();
        t.ChoiceAnswer = p =>
        {
            if (p.Label?.StartsWith("Legend rule") != true) return null;
            candidates.AddRange(p.Candidates!.Select(c => c.InstanceId));
            return new ChoiceCommand(p.ChoiceView!.Kind, [damaged.InstanceId]);
        };

        await t.RunAsync(_ => null, _ => null, maxTurns: 1);

        t.Problems.Should().BeEmpty();
        candidates.Should().BeEquivalentTo(isamarus.Select(c => c.InstanceId),
            "the damaged Isamaru is still on the battlefield when the legend rule is checked (CR 704.3)");
        isamarus.Should().OnlyContain(c => c.Zone == ZoneType.Graveyard);
        saw.Select(f => f.Moved).Should().Equal([isamaru, isamaru]);
        moves.Where(m => m.Card.Name == isamaru && m.ToZone == ZoneType.Graveyard).Select(m => m.Simultaneous)
            .Distinct().Should().ContainSingle().Which.Should().NotBeNull("one check, one event");
    }
}
