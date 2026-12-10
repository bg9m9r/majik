using FluentAssertions;
using Majik.TestSupport;
using Xunit;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.Api.Tests.LayerMatrix;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4056 — the class guard. Every card in the pool whose front face is a
/// Vehicle, however it is built, is a noncreature artifact (CR 301.7) until
/// crew makes it an artifact creature with its printed power and toughness
/// (CR 702.122a, 301.7a).
/// </summary>
[Trait("Category", "Guard")]
public sealed class EveryVehicleInThePoolTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly IReadOnlyList<CardEntity> Vehicles = Repo
        .Search(null, implementedOnly: false, int.MaxValue)
        .Where(c => c.TypeLine.Split(" // ")[0].Contains("Vehicle", StringComparison.Ordinal))
        .OrderBy(c => c.Name, StringComparer.Ordinal)
        .ToList();

    [Fact]
    public void Rule301_7_NoVehicleIsBuiltAsACreature()
    {
        Vehicles.Count.Should().BeGreaterThan(100, "the pool's Vehicles were found");
        var owner = new TestGame().Alice;
        var wrong = new List<string>();

        foreach (var entity in Vehicles)
        {
            var built = new List<(string Path, ICard Card)> { ("deck", DeckCardShellBuilder.Build(entity)) };
            if (entity.IsImplemented && ImplementedCardNames.All.Contains(entity.Name))
                built.Add(("factory", NamedCardFactory.Create(entity.Name, owner)));

            foreach (var (path, card) in built)
            {
                if (card is Creature || card.HasType(CardType.Creature))
                    wrong.Add($"{entity.Name} ({path}): a creature");
                if (int.TryParse(entity.Power, out var power) && int.TryParse(entity.Toughness, out var toughness)
                    && (card as Permanent)?.PrintedPowerToughness != (power, toughness))
                    wrong.Add($"{entity.Name} ({path}): lost its printed {power}/{toughness}");
            }
        }

        wrong.Should().BeEmpty();
    }

    [Fact]
    public async Task Rule702_122a_EveryVehicleWithCrewBecomesAnArtifactCreatureOnlyWhenCrewed()
    {
        var wrong = new List<string>();
        var withoutCrew = new List<string>();

        // A row a data refresh added with no definition is refused: no game uses it.
        foreach (var batch in Vehicles
            .Where(v => !v.Name.Contains(" // ", StringComparison.Ordinal))
            .Where(v => v.JoinedPool is null || CardImplementation.IsImplementedInFull(v.Name, out _))
            .Chunk(6))
        {
            var t = LiveTable.Create(
                new Seat(Battlefield: [.. batch.Select(v => v.Name), .. Look.Of("Colossal Dreadmaw", 18)]),
                new Seat());
            var placed = batch.Select(v => (Entity: v, Card: (Permanent)t.In(t.Alice, ZoneType.Battlefield, v.Name))).ToList();
            var before = new Dictionary<string, CardSnapshotDto>();
            var after = new Dictionary<string, CardSnapshotDto>();
            var crewed = new List<(CardEntity Entity, Permanent Card)>();
            var steps = new List<Func<GameCommand?>>();

            foreach (var (entity, card) in placed)
            {
                var crew = card.Abilities.OfType<ActivatedAbility>()
                    .FirstOrDefault(a => a.Label?.StartsWith("Crew ", StringComparison.Ordinal) == true);
                if (crew is null) { withoutCrew.Add(entity.Name); continue; }
                crewed.Add((entity, card));
                steps.Add(() => new ActivateAbilityCommand(card.InstanceId, crew.Id));
            }
            // A step that sends nothing passes priority, so everything uncrewed
            // is read in the first step, before the first activation.
            var first = steps.Count > 0 ? steps[0] : () => null;
            if (steps.Count > 0) steps.RemoveAt(0);
            steps.Insert(0, () =>
            {
                foreach (var (entity, card) in placed) before[entity.Name] = Look.At(t, card);
                return first();
            });
            steps.Add(() =>
            {
                foreach (var (entity, card) in crewed) after[entity.Name] = Look.At(t, card);
                return null;
            });

            await t.RunAsync(Look.InMain(t, [.. steps]));

            wrong.AddRange(t.Problems.Select(p => $"{string.Join(", ", batch.Select(v => v.Name))}: {p}"));
            foreach (var (name, seen) in before)
                if (seen.Types.Contains("Creature") || seen.Power is not null)
                    wrong.Add($"{name}: uncrewed but {string.Join(" ", seen.Types)} {seen.Power}/{seen.Toughness}");
            foreach (var (entity, _) in crewed)
            {
                if (!after.TryGetValue(entity.Name, out var seen)) { wrong.Add($"{entity.Name}: never read after crewing"); continue; }
                if (!seen.Types.Contains("Creature") || !seen.Types.Contains("Artifact") || seen.Power is null)
                    wrong.Add($"{entity.Name}: crewed but {string.Join(" ", seen.Types)} {seen.Power}/{seen.Toughness}");
                else if (int.TryParse(entity.Power, out var power) && int.TryParse(entity.Toughness, out var toughness)
                         && (seen.Power, seen.Toughness) != (power, toughness))
                    wrong.Add($"{entity.Name}: crewed {seen.Power}/{seen.Toughness}, prints {power}/{toughness}");
            }
        }

        string.Join(Environment.NewLine, wrong).Should().BeEmpty();
        withoutCrew.Should().BeEquivalentTo(WithoutCrew);
    }

    // #4558 — no "Crew N" ability: a different or an unimplemented cost, or a "*"
    // power and toughness with no defining ability implemented.
    private static readonly string[] WithoutCrew =
    [
        "Dermotaxi", "Honeymoon Hearse", "Invasion Submersible", "Luxurious Locomotive",
        "Phantom Train", "Tangle Tumbler", "Unlicensed Hearse", "Weatherlight Compleated",
    ];
}
