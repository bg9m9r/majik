using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Definitions;

[Trait("Category", "Guard")]
public sealed class CopiedFactoryDepartureTriggersGuardTests(ITestOutputHelper output)
{
    private sealed class UnclassifiedMove : ITriggerCondition
    {
        public Type EventType => typeof(CardMovedEvent);
        public bool Matches(GameEvent occurrence, ITriggeredAbility ability) => true;
    }

    [Fact]
    public void AZoneChangeWatcherMustDeclareItsTiming()
    {
        using var game = new TestGame();
        var source = game.Place(game.Alice, "Forest");
        Assert.Throws<InvalidOperationException>(() => new EventTriggerCondition<CardMovedEvent>((_, _) => true));
        Assert.Throws<InvalidOperationException>(() => new TriggeredAbility(source, game.Alice, new UnclassifiedMove()));
    }

    // CR 113.6, 603.6c, 603.10a. Another nontoken creature of the watcher's owner dies.
    // Bridge explicitly functions in the graveyard. The other four function on the battlefield.
    [Theory]
    [InlineData("Aetherworks Marvel", 1, 0)]
    [InlineData("Blood Artist", 1, 0)]
    [InlineData("Zulaport Cutthroat", 1, 0)]
    [InlineData("Falkenrath Noble", 1, 0)]
    [InlineData("Bridge from Below", 0, 1)]
    public void WatchersOfOtherObjectsFunctionInTheirPrintedZone(string name, int battlefield, int graveyard)
    {
        using var game = new TestGame(carol: new TestSeat());
        var onField = game.Place(game.Carol, name);
        var inGrave = game.Place(game.Carol, name, ZoneType.Graveyard);
        var inHand = game.Place(game.Carol, name, ZoneType.Hand);
        var other = (Permanent)game.Place(game.Carol, "Grizzly Bears");
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        game.Leave(other, ZoneType.Graveyard);
        fired.Count(f => ReferenceEquals(f.Ability.Source, onField)).Should().Be(battlefield);
        fired.Count(f => ReferenceEquals(f.Ability.Source, inGrave)).Should().Be(graveyard);
        fired.Count(f => ReferenceEquals(f.Ability.Source, inHand)).Should().Be(0);
    }

    [Theory]
    [InlineData(ZoneType.Graveyard, false)]
    [InlineData(ZoneType.Graveyard, true)]
    [InlineData(ZoneType.Exile, false)]
    public async Task AFactoryTokenCopyFiresTheExpectedTriggersForItsDeparture(ZoneType destination, bool sacrifice)
    {
        var rows = typeof(NamedCardFactory).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<CardNameAttribute>())
            .Select(attribute => EmbeddedCardRepository.Shared.GetByName(attribute.Name))
            .OfType<CardEntity>().DistinctBy(row => row.Name).OrderBy(row => row.Name);

        var mismatches = new List<string>();
        var covered = 0;
        var positive = 0;
        foreach (var row in rows)
        {
            using var game = new TestGame();
            game.Services.Effects.ActivePlayer = game.Alice;
            var faces = CopiedTriggersGuardTests.Faces(game, row);
            foreach (var (face, donor) in faces)
            {
                if (!donor.Abilities.OfType<ITriggeredAbility>().Any(t => t.Condition.EventType == typeof(CardMovedEvent)
                    || sacrifice && t.Condition.EventType == typeof(PermanentSacrificedEvent))) continue;

                // CR 113.6, 603.6c. Check each factory's functional zone independently
                // of whether the particular departure below matches its condition.
                foreach (var watcher in donor.Abilities.OfType<ITriggeredAbility>().Where(t =>
                    t.Condition.EventType == typeof(CardMovedEvent) || t.Condition.EventType == typeof(PermanentSacrificedEvent)))
                {
                    var expectedZone = FunctionalZone(face, watcher.Condition.ZoneTiming);
                    if (!watcher.ActiveZones.SetEquals([expectedZone]))
                        mismatches.Add($"{face}: expected a {watcher.Condition.ZoneTiming} watcher only in {expectedZone}, got {string.Join(", ", watcher.ActiveZones)}");
                }

                // Give the printed control the same token characteristics as the copy.
                // Check both against the scenario's expectation, including zero.
                donor.IsToken = true;
                game.Place(game.Alice, donor);
                var expected = ExpectedFirings(face, destination, sacrifice);
                var (departure, printed) = await ReadDeparture(game, donor, destination, sacrifice);
                var copy = CopyFromDeparture(game, donor, departure);
                if (copy is null)
                {
                    if (expected != 0) mismatches.Add($"{face}: the copy could not enter");
                    continue;
                }

                covered++;
                if (expected != 0) positive++;
                var (_, actual) = await ReadDeparture(game, copy, destination, sacrifice);
                output.WriteLine($"{face}\t{(sacrifice ? "Sacrificed" : destination.ToString())}\t{CardImplementation.IsPlayable(row, out _)}\t{expected}\t{printed}\t{actual}");
                if (expected != printed || expected != actual)
                    mismatches.Add($"{face}: expected {expected}, printed fired {printed}, copy fired {actual}");
            }
        }

        output.WriteLine($"{covered} factory faces entered, {positive} expected to fire.");
        positive.Should().BeGreaterThan(0);
        covered.Should().BeGreaterThan(positive, "this sweep also exercises zero-firing scenarios");
        mismatches.Should().BeEmpty();
    }

    private static ZoneType FunctionalZone(string face, ZoneTriggerTiming timing) => (face, timing) switch
    {
        ("Bridge from Below" or "Curious Cadaver", ZoneTriggerTiming.LookBack) => ZoneType.Graveyard,
        ("Worldspine Wurm" or "Kozilek, Butcher of Truth", ZoneTriggerTiming.Arrival) => ZoneType.Graveyard,
        ("Bloodghast" or "Creeping Chill" or "Narcomoeba" or "Ovalchase Daredevil"
            or "Prized Amalgam" or "Sword of the Meek", ZoneTriggerTiming.Ordinary) => ZoneType.Graveyard,
        _ => ZoneType.Battlefield,
    };

    private static int ExpectedFirings(string face, ZoneType destination, bool sacrifice)
    {
        if (face is "Soulherder" or "Ketramose, the New Dawn") return destination == ZoneType.Exile ? 1 : 0;
        if (LeavesBattlefield.Contains(face)) return 1;
        if (destination != ZoneType.Graveyard) return 0;
        if (face == "Worldspine Wurm") return 2;
        if (DiesOrEntersGraveyard.Contains(face)) return 1;
        return sacrifice && face is "Carrot Cake" or "Disturbing Mirth" or "Heaped Harvest" or "Mayhem Devil" or "Mortician Beetle" ? 1 : 0;
    }

    // One departure against a token with no counters, other than ones it enters with.
    // The fixture supplies an attachment when the face is an Aura.
    private static readonly HashSet<string> LeavesBattlefield =
    [
        "Animate Dead", "Detention Sphere", "Emrakul, the World Anew", "Experimental Synthesizer",
        "Journey to Nowhere", "Keldon Marauders", "Leonin Relic-Warder", "Oblivion Ring",
        "Reveillark", "Severance Priest", "Skyclave Apparition", "Slogurk, the Overslime",
        "Spell Queller", "Sundering Titan", "Thought-Knot Seer", "Thragtusk",
        "Tidehollow Sculler", "Vesperlark",
    ];

    private static readonly HashSet<string> DiesOrEntersGraveyard =
    [
        "Aetherworks Marvel", "Arcbound Ravager", "Arcbound Stinger", "Arcbound Worker", "Aven Fisher",
        "Blood Artist", "Chromatic Star", "Conclave Mentor", "Cruel Celebrant", "Doomed Dissenter",
        "Doomed Traveler", "Enduring Courage", "Enduring Curiosity", "Enduring Innocence",
        "Enduring Tenacity", "Enduring Vitality", "Falkenrath Noble", "Fear of Lost Teeth",
        "Festering Mummy", "Filigree Familiar", "Flagstones of Trokair", "Geralf's Messenger",
        "Glen Elendra Archmage", "Goldvein Hydra", "Hangarback Walker", "Haywire Mite", "Heartfire Hero",
        "Horizon Spellbomb", "Ichor Wellspring", "Implement of Combustion", "Innocuous Rat",
        "Kitchen Finks", "Kozilek, Butcher of Truth", "Lembas", "Matter Reshaper", "Mogg War Marshal",
        "Mosswood Dreadknight", "Murderous Redcap", "Necropede", "Nihil Spellbomb", "Old-Growth Troll",
        "Origin Spellbomb", "Pashalik Mons", "Putrid Goblin", "Quirion Beastcaller", "Rancor",
        "Restless Apparition", "Safehold Elite", "Sanguine Evangelist", "Servant of the Scale",
        "Servo Schematic", "Solemn Simulacrum", "Star Pupil", "Stitcher's Supplier", "Strangleroot Geist",
        "Terrarion", "Unstoppable Slasher", "Vengeful Bloodwitch", "Veteran Explorer", "Voice of Resurgence",
        "Wary Thespian", "Wary Watchdog", "Wurmcoil Engine", "Yavimaya Elder", "Young Wolf", "Zulaport Cutthroat",
    ];

    private static async Task<(CardMovedEvent Departure, int Firings)> ReadDeparture(TestGame game, Permanent card, ZoneType destination, bool sacrifice)
    {
        var fired = game.Record<TriggeredAbilityTriggeredEvent>();
        var moved = game.Record<CardMovedEvent>();
        if (sacrifice)
            await game.Services.Zones.SacrificeAsync(card, ResolutionContext.For(game.Alice, null, game.Context(), chosenTargets: null));
        else game.Leave(card, destination);
        var firings = fired.Where(e => ReferenceEquals(e.Ability.Source, card))
            .Select(e => e.TriggeringEvent is PermanentSacrificedEvent sacrificed ? sacrificed.Move : e.TriggeringEvent)
            .OfType<CardMovedEvent>()
            .Count(e => ReferenceEquals(e.DepartedCard, card));
        return (moved.Single(e => ReferenceEquals(e.DepartedCard, card)), firings);
    }

    private static Permanent? CopyFromDeparture(TestGame game, Permanent donor, CardMovedEvent departure)
    {
        var bear = game.Place(game.Alice, "Grizzly Bears");
        var grave = game.Place(game.Bob, "Grizzly Bears", ZoneType.Graveyard);
        var host = new object[] { bear, grave, game.Alice, game.Bob }.FirstOrDefault(host => AuraEnchant.CanEnchant(donor, host));
        return TokenFactory.CreateCopies(donor, game.Alice, sourceObject: departure.ObjectThatLeft,
            auraEntry: AuraEntry.AttachedTo(host)).SingleOrDefault();
    }
}
