using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4429 — CR 122.6: the counters a permanent enters with are "put" on it, so
/// "whenever one or more counters are put on ..." abilities trigger on them
/// (CR 603.2), the entering permanent's own included (CR 603.6a). One
/// <see cref="CounterAddedEvent"/> per kind, with the post-replacement amount.
/// Real games, deck-built cards, through the facade.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EntryCounterTriggersInAGameTests
{
    private sealed record Put(Permanent Target, CounterType Type, int Amount, int OnItThen, ZoneType ZoneThen);

    private static List<Put> Watch(LiveTable t)
    {
        var seen = new List<Put>();
        t.Facade.EventBus.Subscribe<CounterAddedEvent>(e =>
        {
            lock (seen) seen.Add(new Put(e.Target, e.CounterType, e.Amount, e.Target.Counters.Count(e.CounterType), e.Target.Zone));
        });
        return seen;
    }

    private static int Tokens(LiveTable t, string name) =>
        t.Alice.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsToken: true } && c.Name.Contains(name))
        + t.Bob.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsToken: true } && c.Name.Contains(name));

    private static string[] Wastes(int n, params string[] others) =>
        [.. others, .. Enumerable.Repeat("Wastes", n)];

    /// <summary>A "counters are put on a permanent" trigger condition in
    /// printed text (a player's energy or other counters are not counters on a
    /// permanent, and not this event).</summary>
    private static readonly Regex ListenerCondition = new(
        @"\bWhen(?:ever)?\b[^,.\n]*?(?:counters? (?:is|are) (?:put|placed) on|\byou put [^,.\n]*counters? on)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Per implemented listener: the creature cast so that counters
    /// enter on something its condition watches, and its cast X.</summary>
    private static readonly IReadOnlyDictionary<string, (string Entering, int X)> Listeners =
        new Dictionary<string, (string, int)>(StringComparer.Ordinal)
        {
            ["Animation Module"] = ("Walking Ballista", 2),
            // "this creature": it enters with Grumgully's additional counter.
            ["Basking Broodscale"] = ("Basking Broodscale", 0),
            ["Emperor of Bones"] = ("Emperor of Bones", 0),
        };

    public static TheoryData<string> ListenerNames() => new(Listeners.Keys);

    /// <summary>The class from the data side: an implemented card that watches
    /// counters being put on a permanent needs a row here, and so a proof
    /// below that it sees entry counters.</summary>
    [Fact]
    public void EveryImplementedCounterListener_HasAnEntryCounterProof()
    {
        var repo = new EmbeddedCardRepository();
        var found = ImplementedCardNames.All
            .Where(n => ListenerCondition.IsMatch(repo.GetByName(n)?.OracleText ?? ""))
            .ToList();

        found.Should().BeEquivalentTo(Listeners.Keys);
    }

    [Theory]
    [MemberData(nameof(ListenerNames))]
    public async Task ImplementedCounterListener_TriggersOnce_OnEntryCounters(string listener)
    {
        var (entering, x) = Listeners[listener];
        var self = entering == listener;
        var t = LiveTable.Create(
            new Seat(Hand: [entering],
                Battlefield: self
                    ? ["Grumgully, the Generous", "Forest", "Forest", "Swamp", "Swamp"]
                    : Wastes((2 * x) + 3, listener)),
            new Seat());
        var card = (Permanent)t.In(t.Alice, ZoneType.Hand, entering);
        var watcher = self ? card : (Permanent)t.In(t.Alice, ZoneType.Battlefield, listener);
        var triggered = new List<CounterAddedEvent>();
        t.Facade.EventBus.Subscribe<TriggeredAbilityTriggeredEvent>(e =>
        {
            if (ReferenceEquals(e.Ability.Source, watcher) && e.TriggeringEvent is CounterAddedEvent put)
                lock (triggered) triggered.Add(put);
        });

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card, x)));

        t.Problems.Should().BeEmpty();
        triggered.Should().ContainSingle().Which.Target.Should().BeSameAs(card);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // "one or more": one trigger for the whole placement
    public async Task AnimationModule_TriggersOnce_ForWalkingBallistasEntryCounters(int x)
    {
        // Spare lands: a second trigger could be paid for and would show.
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes((2 * x) + 3, "Animation Module")),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var seen = Watch(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, x)));

        t.Problems.Should().BeEmpty();
        seen.Where(p => ReferenceEquals(p.Target, ballista)).Should().Equal(
            new Put(ballista, CounterType.PlusOnePlusOne, x, x, ZoneType.Battlefield));
        Tokens(t, "Servo").Should().Be(1, "the entry counters are put on a permanent you control (CR 122.6)");
    }

    /// <summary>CR 616.1 — the path that asks the controller to order the
    /// replacements announces the placement once, with the chosen result.</summary>
    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 3)]
    public async Task AfterTheControllerOrdersTheReplacements_OneEventCarriesTheResult(int answer, int expected)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"],
                Battlefield: Wastes(5, "Animation Module", "Hardened Scales", "Doubling Season")),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var seen = Watch(t);
        t.ModeAnswer = answer;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        seen.Where(p => ReferenceEquals(p.Target, ballista)).Should().Equal(
            new Put(ballista, CounterType.PlusOnePlusOne, expected, expected, ZoneType.Battlefield));
        // Doubling Season doubles the Servo token too (CR 614): one trigger, two Servos.
        Tokens(t, "Servo").Should().Be(2);
    }

    /// <summary>CR 122.6, 603.6a — a permanent's own ability sees the counters
    /// it enters with.</summary>
    [Fact]
    public async Task BaskingBroodscale_EnteringWithGrumgullysCounter_TriggersItsOwnAbility()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Basking Broodscale"],
                Battlefield: ["Grumgully, the Generous", "Forest", "Forest"]),
            new Seat());
        var broodscale = (Permanent)t.In(t.Alice, ZoneType.Hand, "Basking Broodscale");
        var seen = Watch(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(broodscale)));

        t.Problems.Should().BeEmpty();
        broodscale.Counters.Count(CounterType.PlusOnePlusOne).Should().Be(1);
        seen.Where(p => ReferenceEquals(p.Target, broodscale)).Should().ContainSingle();
        Tokens(t, "Eldrazi Spawn").Should().Be(1, "\"whenever one or more +1/+1 counters are put on this creature\"");
        seen.Where(p => p.Target.IsToken).Should().ContainSingle(
            "a token created with an entry counter is announced too").Which.Amount.Should().Be(1);
    }

    [Fact]
    public async Task OpponentsAnimationModule_DoesNotTrigger_ForYourEntryCounters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(2)),
            new Seat(Battlefield: Wastes(3, "Animation Module")));
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        Tokens(t, "Servo").Should().Be(0, "\"a permanent you control\"");
    }

    [Fact]
    public async Task ChargeCountersOnALandThatIsPlayed_AreAnnounced_AndAreNotPlusOneCounters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Vivid Crag"], Battlefield: Wastes(2, "Animation Module")),
            new Seat());
        var land = (Permanent)t.In(t.Alice, ZoneType.Hand, "Vivid Crag");
        var seen = Watch(t);

        await t.RunAsync(t.InMain(() => new PlayLandCommand(land.InstanceId)));

        t.Problems.Should().BeEmpty();
        seen.Should().Equal(new Put(land, CounterType.Charge, 2, 2, ZoneType.Battlefield));
        Tokens(t, "Servo").Should().Be(0);
    }

    /// <summary>CR 614 — a replacement that leaves no counters to put: nothing
    /// was put, so nothing is announced.</summary>
    [Fact]
    public async Task WithSolemnity_NoCountersArePut_AndNothingIsAnnounced()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Walking Ballista"], Battlefield: Wastes(5, "Animation Module", "Solemnity")),
            new Seat());
        var ballista = (Permanent)t.In(t.Alice, ZoneType.Hand, "Walking Ballista");
        var seen = Watch(t);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(ballista, 1)));

        t.Problems.Should().BeEmpty();
        ballista.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().BeEmpty();
        Tokens(t, "Servo").Should().Be(0);
    }
}
