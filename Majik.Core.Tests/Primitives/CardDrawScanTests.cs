using Majik.Core.Zones;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Xunit;
using Majik.TestSupport;

namespace Majik.Core.Tests.Primitives;

/// <summary>
/// #3720 — CR 121.1 / 121.2: every card draw publishes one
/// <see cref="CardDrawnEvent"/>, through <see cref="Fx.CompleteDraw"/>.
/// A draw that moves the top card by hand (library remove, hand add) skips
/// the event, and with it every "whenever a player draws a card" trigger,
/// miracle and the per-turn draw tally.
///
/// <para>The scan finds every library-to-hand move written by hand in
/// <c>Majik.Core</c>. Each one left is not a draw (a search, a reveal or a
/// "look at the top N, put one into your hand"), and is listed below with
/// its count per file. A new hand-written move fails the scan: if it is a
/// draw, call <see cref="Fx.CompleteDraw"/> (or <see cref="Fx.DrawCards"/>);
/// if it is not, list it. A listed file whose count drops must be updated,
/// so the list cannot go stale.</para>
/// </summary>
public class CardDrawScanTests
{
    private readonly TestGame _game = new();
    /// <summary>Library-to-hand moves that are not draws, per file.</summary>
    private static readonly Dictionary<string, int> NotADraw = new()
    {
        // A searched card put into hand, on the path with no zone service (#4616).
        ["CardData/Definitions/CardDefRuntime.cs"] = 1,
        ["CardData/Factories/AnticipateFactory.cs"] = 1,
        ["CardData/Factories/ArmillarySphereFactory.cs"] = 1,
        ["CardData/Factories/AsmoranomardicadaistinaculdacarFactory.cs"] = 1,
        ["CardData/Factories/BorderlandRangerFactory.cs"] = 1,
        ["CardData/Factories/BrightglassGearhulkFactory.cs"] = 1,
        ["CardData/Factories/BushwhackFactory.cs"] = 1,
        ["CardData/Factories/ChannelLandCycleFactory.cs"] = 1,
        ["CardData/Factories/ConsultTheStarChartsFactory.cs"] = 1,
        ["CardData/Factories/DarkConfidantFactory.cs"] = 1,
        ["CardData/Factories/DriftOfPhantasmsFactory.cs"] = 1,
        ["CardData/Factories/ExpeditionMapFactory.cs"] = 1,
        ["CardData/Factories/ExpressiveIterationFactory.cs"] = 1,
        ["CardData/Factories/EyeOfUginFactory.cs"] = 1,
        ["CardData/Factories/FaunaShamanFactory.cs"] = 1,
        ["CardData/Factories/FierceEmpathFactory.cs"] = 1,
        ["CardData/Factories/GoblinGuideFactory.cs"] = 1,
        ["CardData/Factories/GoblinMatronFactory.cs"] = 1,
        ["CardData/Factories/GrimTutorFactory.cs"] = 1,
        ["CardData/Factories/HeliodsPilgrimFactory.cs"] = 1,
        ["CardData/Factories/HorizonSpellbombFactory.cs"] = 1,
        ["CardData/Factories/ImperialRecruiterFactory.cs"] = 1,
        ["CardData/Factories/JourneyersKiteFactory.cs"] = 1,
        ["CardData/Factories/KarnScionOfUrzaFactory.cs"] = 1,
        ["CardData/Factories/MastermindsAcquisitionFactory.cs"] = 1,
        ["CardData/Factories/MemoryDelugeFactory.cs"] = 1,
        ["CardData/Factories/NarsetParterOfVeilsFactory.cs"] = 1,
        ["CardData/Factories/OutcasterGreenbladeFactory.cs"] = 1,
        ["CardData/Factories/PilgrimsEyeFactory.cs"] = 1,
        ["CardData/Factories/RangerCaptainOfEosFactory.cs"] = 1,
        ["CardData/Factories/RangerOfEosFactory.cs"] = 1,
        ["CardData/Factories/RecruiterOfTheGuardFactory.cs"] = 1,
        ["CardData/Factories/RenegadeMapFactory.cs"] = 1,
        ["CardData/Factories/RuneScarredDemonFactory.cs"] = 1,
        ["CardData/Factories/SanctumOfUginFactory.cs"] = 1,
        ["CardData/Factories/ScryingSheetsFactory.cs"] = 1,
        ["CardData/Factories/SeaGateOracleFactory.cs"] = 2,
        ["CardData/Factories/SleightOfHandFactory.cs"] = 1,
        ["CardData/Factories/SpellseekerFactory.cs"] = 1,
        ["CardData/Factories/SpineseekerCentipedeFactory.cs"] = 1,
        ["CardData/Factories/SteelshaperApprenticeFactory.cs"] = 1,
        ["CardData/Factories/SteelshapersGiftFactory.cs"] = 1,
        ["CardData/Factories/StoneforgeMysticFactory.cs"] = 1,
        ["CardData/Factories/SummonersPactFactory.cs"] = 1,
        ["CardData/Factories/TezzeretAgentOfBolasFactory.cs"] = 1,
        ["CardData/Factories/ThaliasLancersFactory.cs"] = 1,
        ["CardData/Factories/ToothAndNailFactory.cs"] = 1,
        ["CardData/Factories/TravelersAmuletFactory.cs"] = 1,
        ["CardData/Factories/TributeMageFactory.cs"] = 1,
        ["CardData/Factories/TrinketMageFactory.cs"] = 1,
        ["CardData/Factories/VibranceFactory.cs"] = 1,
        ["CardData/Factories/WakerOfWavesFactory.cs"] = 1,
        ["CardData/Factories/WaterloggedTeachingsFactory.cs"] = 1,
        ["CardData/Factories/WishclawTalismanFactory.cs"] = 1,
        ["CardData/Factories/WrennAndSevenFactory.cs"] = 1,
        ["CardData/Factories/YavimayaElderFactory.cs"] = 1,
        ["CardData/OracleActivatedAbilityBinder.cs"] = 1,
        ["CardData/OracleTriggeredAbilityBinder.cs"] = 2,
        ["CardData/SagaBinder.cs"] = 2,
        ["CardData/SpellTemplates/Templates/Bespoke/ExpressiveIterationTemplate.cs"] = 1,
        // "Put the rest into your hand" of a reveal: not a draw. The move was
        // there before #4710; it now stands next to its removal.
        ["CardData/SpellTemplates/Templates/Bespoke/RevealNPutAnyNumberOntoBattlefieldTemplate.cs"] = 1,
        ["CardData/SpellTemplates/Templates/Bespoke/RevealUntilNonlandToHandTemplate.cs"] = 1,
        ["CardData/SpellTemplates/Templates/Library/LibrarySpellFactory.cs"] = 1,
        ["CardData/SpellTemplates/Templates/Search/SearchSpellFactory.cs"] = 2,
        // Opening hands (CR 103.5) are dealt before the game starts; no
        // draw trigger, miracle or turn tally applies to them.
        ["Game/MulliganController.cs"] = 1,
        ["Keywords/TypedCyclingFactory.cs"] = 1,

        // The funnel itself.
        ["Primitives/Fx.cs"] = 1,
    };

    private static readonly Regex RemoveFromLibrary = new(@"Zones\.Library\.RemoveCard\((\w+)\)");

    [Fact]
    public void EveryHandWrittenLibraryToHandMove_IsNotADraw()
    {
        var root = CoreProjectRoot();
        var found = new Dictionary<string, int>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.StartsWith("bin/", StringComparison.Ordinal) || rel.StartsWith("obj/", StringComparison.Ordinal)) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var m = RemoveFromLibrary.Match(lines[i]);
                if (!m.Success) continue;
                var add = new Regex(@"Hand\.AddCard\(" + Regex.Escape(m.Groups[1].Value) + @"\)");
                if (!lines.Skip(i).Take(4).Any(add.IsMatch)) continue;
                found[rel] = found.GetValueOrDefault(rel) + 1;
            }
        }

        var unlisted = found.Where(kv => kv.Value > NotADraw.GetValueOrDefault(kv.Key))
            .Select(kv => $"{kv.Key} ({kv.Value})").ToList();
        unlisted.Should().BeEmpty(
            "a draw must go through Fx.CompleteDraw so its CardDrawnEvent is published (CR 121.1); " +
            "a library-to-hand move that is not a draw goes on the NotADraw list");
        var stale = NotADraw.Where(kv => found.GetValueOrDefault(kv.Key) < kv.Value)
            .Select(kv => $"{kv.Key} ({found.GetValueOrDefault(kv.Key)} of {kv.Value})").ToList();
        stale.Should().BeEmpty("a listed move is gone: lower or remove its entry");
    }

    [Fact]
    public void DrawCards_PublishesOneEventPerCardDrawn_InOrder()
    {
        var p = _game.Alice;
        var first = new Creature("Grizzly Bears", "{1}{G}", 2, 2);
        var second = new Instant("Lightning Bolt", "{R}");
        foreach (var c in new ICard[] { first, second })
        {
            c.SetOwner(p);
            _game.Place(p, c, ZoneType.Library);
        }
        var bus = _game.Services.EventBus;
        var seen = new List<CardDrawnEvent>();
        bus.Subscribe<CardDrawnEvent>(seen.Add);
        using var scope = EventBusRegistry.PushScope();
        EventBusRegistry.Set(p, bus);

        var drawn = Fx.DrawCards(p, 3);

        drawn.Should().HaveCount(2);
        seen.Select(e => e.Card).Should().Equal(drawn, "CR 121.2 — cards are drawn one at a time");
        seen.Should().OnlyContain(e => ReferenceEquals(e.Player, p));
        p.TriedToDrawFromEmptyLibrary.Should().BeTrue("the third draw found an empty library (CR 704.5b)");
    }

    private static string CoreProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.Core.Tests.csproj")))
        {
            dir = dir.Parent;
        }
        var testRoot = dir?.FullName
            ?? throw new InvalidOperationException("Could not locate Majik.Core.Tests project root.");
        return Path.Combine(Directory.GetParent(testRoot)!.FullName, "Majik.Core");
    }
}
