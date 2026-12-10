using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #5140 — a card with no definition has its printed "{cost}: This creature
/// gets ±N/±N until end of turn." (CR 602.1, 613.4c; the effect ends in the
/// cleanup step, CR 514.2).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class PrintedSelfPumpInAGameTests
{
    [Fact]
    [Validates("Char-Rumbler", 2)]
    public async Task CharRumbler_GetsPlusOnePowerForEachRed_UntilEndOfTurn()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Char-Rumbler", "Mountain", "Mountain" }), new Seat());
        var rumbler = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Char-Rumbler");
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(rumbler),
            () => Activate(rumbler),
            () => { seen = (rumbler.Power, rumbler.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        seen.Should().Be((1, 3), "two activations, from -1/3");
        rumbler.Power.Should().Be(-1, "the effects ended with the turn");
    }

    [Fact]
    [Validates("Char-Rumbler", 1)]
    public async Task CharRumbler_DealsItsPumpedPowerTwice()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Char-Rumbler", "Mountain", "Mountain" }), new Seat());
        var rumbler = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Char-Rumbler");
        var dealt = new List<int>();
        t.Facade.EventBus.Subscribe<CombatDamageDealtEvent>(e =>
        {
            if (ReferenceEquals(e.SourceCard, rumbler) && e.Amount > 0) lock (dealt) dealt.Add(e.Amount);
        });
        t.Attack.Add(rumbler.InstanceId);

        await t.RunAsync(t.InStep(StepStateType.DeclareBlockers, () => Activate(rumbler), () => Activate(rumbler)));

        t.Problems.Should().BeEmpty();
        lock (dealt) dealt.Should().Equal(1, 1);
        t.Bob.LifeTotal.Should().Be(18);
    }

    /// <summary>CR 400.7 — blinked in response, it is a new object, which the
    /// ability's "this creature" does not mean.</summary>
    [Fact]
    public async Task ACreatureThatLeftAndCameBack_IsNotPumped()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Cloudshift" },
            Battlefield: new[] { "Char-Rumbler", "Mountain", "Plains" }), new Seat());
        var rumbler = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Char-Rumbler");
        var cloudshift = t.In(t.Alice, ZoneType.Hand, "Cloudshift");
        t.PreferTargets.Add(rumbler.InstanceId);
        var step = 0;
        var seen = int.MinValue;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || !p.ExpectedKinds.Contains(nameof(PassPriorityCommand))) return null;
            if (step == 0 && t.StackCount == 0) { step = 1; return Activate(rumbler); }
            if (step == 1 && t.StackCount == 1) { step = 2; return LiveTable.Cast(cloudshift); }
            if (step == 2 && t.StackCount == 0) { step = 3; seen = rumbler.Power; }
            return null;
        });

        t.Problems.Should().BeEmpty();
        cloudshift.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be(-1);
    }

    [Theory]
    [InlineData("Darkthicket Wolf", "Forest", 1, 4, 4)]
    [InlineData("Pit Imp", "Swamp", 2, 2, 1)]
    public async Task ALimitedAbility_IsRefusedPastItsNumberForTheTurn(
        string name, string land, int allowed, int power, int toughness)
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { name }.Concat(Enumerable.Repeat(land, 6)).ToArray()), new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        var seen = (0, 0);
        var steps = Enumerable.Range(0, allowed + 1)
            .Select(_ => (Func<GameCommand?>)(() => Activate(creature)))
            .Append(() => { seen = (creature.Power, creature.Toughness); return null; })
            .ToArray();

        await t.RunAsync(t.InMain(steps));

        t.Problems.Should().ContainSingle().Which.Should().StartWith("ActivateAbilityCommand rejected");
        seen.Should().Be((power, toughness));
    }

    /// <summary>Each cost it is printed with is paid (CR 602.2b) and the
    /// creature changes as printed: mana, hybrid mana (CR 107.4e), {T}, and
    /// the card's own name for itself (CR 201.5).</summary>
    [Theory]
    [InlineData("Flowstone Shambler", new[] { "Mountain" }, 3, 1)]
    [InlineData("Frostburn Weird", new[] { "Island" }, 2, 3)]
    [InlineData("Llanowar Vanguard", new string[0], 1, 5)]
    [InlineData("Pavel Maliki", new[] { "Swamp", "Mountain" }, 6, 3)]
    public async Task TheAbility_ChangesPowerAndToughness(string name, string[] lands, int power, int toughness)
    {
        var t = LiveTable.Create(new Seat(Battlefield: lands.Prepend(name).ToArray()), new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(creature),
            () => { seen = (creature.Power, creature.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        seen.Should().Be((power, toughness));
    }

    /// <summary>CR 704.5f — a pump that takes toughness to 0 puts it into the
    /// graveyard.</summary>
    [Fact]
    public async Task ASignedPump_CanTakeItsToughnessToZero()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Viashino Slasher", "Mountain", "Mountain" }), new Seat());
        var slasher = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Viashino Slasher");

        await t.RunAsync(t.InMain(() => Activate(slasher), () => Activate(slasher)));

        t.Problems.Should().BeEmpty();
        slasher.Zone.Should().Be(ZoneType.Graveyard);
    }

    [Fact]
    public async Task ASacrificeCost_SacrificesACreature()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Nantuko Husk", "Grizzly Bears" }), new Seat());
        var husk = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Nantuko Husk");
        var bears = t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(husk),
            () => { seen = (husk.Power, husk.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        husk.Zone.Should().Be(ZoneType.Battlefield);
        seen.Should().Be((4, 4));
    }

    [Fact]
    public async Task ADiscardCost_DiscardsACard()
    {
        var t = LiveTable.Create(new Seat(Hand: new[] { "Grizzly Bears" }, Battlefield: new[] { "Ravenous Bloodseeker" }), new Seat());
        var seeker = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Ravenous Bloodseeker");
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(seeker),
            () => { seen = (seeker.Power, seeker.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        bears.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be((3, 1));
    }

    [Fact]
    public async Task APayLifeCost_PaysLife()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Carrion Howler" }), new Seat());
        var howler = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Carrion Howler");
        var seen = (0, 0);

        await t.RunAsync(t.InMain(
            () => Activate(howler),
            () => { seen = (howler.Power, howler.Toughness); return null; }));

        t.Problems.Should().BeEmpty();
        t.Alice.LifeTotal.Should().Be(19);
        seen.Should().Be((4, 1));
    }

    // The line as the guard reads it, apart from the binder.
    private static readonly Regex SelfPumpLine = new(
        @"^(?<cost>[^:""—]+): (?<subject>[^.:""]+?) gets [+-](?:\d+|X)/[+-](?:\d+|X)"
        + @"(?: and gains [a-z ]+)? until end of turn(?:, where X is (?<x>[^.]+))?\."
        + @"(?: Activate only once each turn\.| Activate no more than twice each turn\.)?"
        + @"(?: Activate only as a sorcery\.)?(?: \([^()]*\))?$");

    // Cost parts the binder does not read yet (#5154).
    private static readonly Regex UnreadCost = new(
        @"\{S\}|\{Q\}|\{E\}|/P\}|^Tap (an|another|two|three|any) |^Exile |^Put a card "
        + @"|^Discard (a card at random|an? \w+ card)|^Remove (?!(a|one|two|three|four|five|\d+) \+1/\+1 counters? from this creature)"
        + @"|^Sacrifice another nonland permanent$|^Sacrifice another creature or an enchantment$");

    // "where X is …" phrases the binder does not read yet (#5154).
    private static readonly Regex UnreadX = new(@"^the sacrificed enchantment's mana value$");

    /// <summary>Guard: every card of the pool with no definition that prints the
    /// line, with a cost the binder reads, has one ability for each such line
    /// when a game builds it. A leveler's line is had only at its level
    /// (CR 711.2).</summary>
    [Fact]
    public void EveryTextBuiltCardPrintingTheLine_HasTheAbility()
    {
        using var g = new TestGame();
        var missing = new List<string>();
        var built = 0;
        foreach (var row in EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue))
        {
            if (row.OracleText is not { } text || ImplementedCardNames.HasRealFactory(row.Name)
                || text.Contains("LEVEL ", StringComparison.Ordinal)) continue;
            var lines = text.Split('\n')
                .Select(l => SelfPumpLine.Match(l.Trim()))
                .Count(m => m.Success
                    && (m.Groups["subject"].Value == "This creature"
                        || row.Name == m.Groups["subject"].Value
                        || row.Name.StartsWith(m.Groups["subject"].Value + ",", StringComparison.Ordinal))
                    && !m.Groups["cost"].Value.Split(", ").Any(UnreadCost.IsMatch)
                    && !UnreadX.IsMatch(m.Groups["x"].Value));
            if (lines == 0) continue;

            var card = g.Game.CreateCard(g.Alice, row.Name);
            var abilities = card.Abilities.OfType<ActivatedAbility>()
                .Count(a => a.Effects.Any(e => e.Description.StartsWith($"{card.Name}: gets ", StringComparison.Ordinal))
                        || a.Label is { } printed && SelfPumpLine.Match(printed) is { Success: true } match
                            && (match.Groups["subject"].Value == "This creature"
                                || row.Name == match.Groups["subject"].Value
                                || row.Name.StartsWith(match.Groups["subject"].Value + ",", StringComparison.Ordinal)));
            if (abilities == lines) built++;
            else missing.Add($"{row.Name}: {abilities} of {lines}");
        }

        missing.Should().BeEmpty();
        built.Should().BeGreaterThan(300);
    }

    private static ActivateAbilityCommand Activate(ICard card) =>
        new(card.InstanceId, card.Abilities.OfType<ActivatedAbility>().Single().Id);
}
