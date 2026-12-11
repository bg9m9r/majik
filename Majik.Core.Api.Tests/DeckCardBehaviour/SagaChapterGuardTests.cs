using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Sagas;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Zones;
using Majik.TestSupport;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

[Trait("Category", "Guard")]
public sealed class SagaChapterGuardTests
{
    private const string Registry = "Majik.Core/CardData/SagaBinder.LegacyBodies.cs";

    [Fact]
    public void AHelperCannotEnqueueAChapterWithoutACounterEvent()
    {
        var table = LiveTable.Create(new Seat(Battlefield: ["Fable of the Mirror-Breaker"]), new Seat());
        var fable = (Permanent)table.In(table.Alice, ZoneType.Battlefield, "Fable of the Mirror-Breaker");
        var chapter = fable.EffectiveAbilities.OfType<ITriggeredAbility>()
            .First(a => a.Condition is SagaChapter);
        Action enqueue = () => table.Facade.Game.Services.Triggers.EnqueuePending(chapter);
        enqueue.Should().Throw<InvalidOperationException>().WithMessage("*lore*");
    }

    [Fact]
    public void EveryBoundPoolChapterComesFromTheRegistry()
    {
        var registered = SagaBinder.LegacyBodyNames.ToHashSet(StringComparer.Ordinal);
        var found = BoundFaces(EmbeddedCardRepository.Shared.Search(null, false, int.MaxValue));
        Unexpected(found, registered).Should().BeEmpty("a chapter body outside the registry was built");
        registered.Should().BeSubsetOf(found);
    }

    private static HashSet<string> BoundFaces(IEnumerable<CardEntity> rows, Action<Permanent, CardEntity>? mutate = null)
    {
        using var game = new TestGame();
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!row.Print.Faces.Any(f => f.Printed.Subtypes.Contains(CardSubtype.Saga))) continue;
            // Some back-face Sagas have an instant or sorcery on the front. Exercise
            // the printed-face binder with a permanent bearer for those faces too.
            var shell = DeckCardShellBuilder.Build(row) as Permanent ?? new Enchantment(row.Name, "")
            { PrintedDefinition = row.Print };
            shell.SetOwner(game.Alice);
            shell.SetController(game.Alice);
            SagaBinder.Bind(shell, row);
            mutate?.Invoke(shell, row);
            for (var ordinal = 0; ordinal < row.Print.Faces.Count; ordinal++)
            {
                var face = row.Print.Faces[ordinal].Printed;
                var chapters = shell.PrintedAbilitiesOnFace(ordinal).OfType<ITriggeredAbility>()
                    .Where(a => a.Condition is SagaChapter).ToList();
                if (chapters.Count != 0) found.Add(face.Name);
            }
        }
        return found;
    }

    [Fact]
    public void RemovedLegacyBodiesCannotReturn()
    {
        if (Ratchet.Base is not { } baseline) return;
        // The first delivery moves the five arms from main to the registry. After that,
        // the previous registry on main is the baseline, including an empty registry.
        var registry = baseline.Read(Registry);
        var previous = registry != null
            ? Regex.Matches(registry, @"\[""([^""]+)""\]\s*=").Select(m => m.Groups[1].Value)
            : Regex.Matches(baseline.Read("Majik.Core/CardData/SagaBinder.cs") ?? "", @"(?m)^\s*""([^""]+)""\s*(?:or |=>)")
                .Select(m => m.Groups[1].Value);
        Unexpected(SagaBinder.LegacyBodyNames, previous).Should().BeEmpty();
    }

    private static IEnumerable<string> Unexpected(IEnumerable<string> actual, IEnumerable<string> permitted) =>
        actual.Except(permitted, StringComparer.Ordinal);

    [Fact]
    public void RestoringARemovedRegistrationIsDetected()
    {
        string[] previous = ["A remaining Saga"];
        string[] mutated = [.. previous, "A retired Saga"];
        Unexpected(mutated, previous).Should().Equal("A retired Saga");
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("if")]
    [InlineData("dictionary")]
    [InlineData("helper")]
    public void ABoundBodyOutsideTheRegistryIsDetectedRegardlessOfDispatch(string form)
    {
        const string addition = "History of Benalia";
        static bool Helper(string name) => name == addition;
        var dictionary = new Dictionary<string, int> { [addition] = 1 };
        bool MutantBuilds(string name)
        {
            if (form == "if" && name == addition) return true;
            return form switch
            {
                "switch" => name switch { addition => true, _ => false },
                "dictionary" => dictionary.ContainsKey(name),
                "helper" => Helper(name),
                _ => false,
            };
        }
        var row = EmbeddedCardRepository.Shared.GetByName(addition)!;
        var found = BoundFaces([row], (card, entity) =>
        {
            if (MutantBuilds(entity.Name))
                new Majik.Core.Definitions.FrameBuildContext(card, 0).Add(
                    SagaState.Chapter(card, card.Owner!, 1, static (_, _) => ValueTask.CompletedTask));
        });
        Unexpected(found, SagaBinder.LegacyBodyNames).Should().Equal(addition);
    }

    [Fact]
    public void DirectChapterCreationAndEnqueueHaveNoOtherCaller()
    {
        var tree = Ratchet.Working;
        var sites = tree.Files("Majik.Core").Where(p => p.EndsWith(".cs", StringComparison.Ordinal))
            .Select(p => (Path: p, Source: tree.Read(p)!)).ToArray();
        sites.Where(f => Regex.IsMatch(f.Source, @"\bnew\s+SagaChapter\s*\(")).Select(f => f.Path)
            .Should().Equal("Majik.Core/CardData/Sagas/SagaState.cs");
        sites.Where(f => Regex.IsMatch(f.Source, @"\bSagaState\s*\.\s*Chapter\b")).Select(f => f.Path)
            // The legacy bodies, and the definition's chapter data (effects the grammar read, never a body by name).
            .Should().Equal("Majik.Core/CardData/SagaBinder.cs", "Majik.Core/Definitions/Frames/ChapterDef.cs");
        sites.SelectMany(f => DirectEnqueues(f.Source).Select(_ => f.Path)).Should().BeEquivalentTo([
            "Majik.Core/Abilities/ReflexiveTrigger.cs", "Majik.Core/Combat/Declarations/AttackDeclaring.cs"]);
    }

    private static MatchCollection DirectEnqueues(string source) => Regex.Matches(source, @"\.\s*EnqueuePending\b");

    [Fact]
    public void CallingEnqueueFromASeparateHelperIsDetected() =>
        DirectEnqueues("void Fire(TriggerManager t, ITriggeredAbility a) { t.EnqueuePending(a); }").Count.Should().Be(1);
}
