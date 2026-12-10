using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Definitions;

/// <summary>CR 603.6a, 707.2 — each bound trigger and optional attack cost is
/// carried once. A factory closure requiring another CLR kind is #5432's
/// inventory. A row names the actual entering face and the face it can copy.</summary>
[Trait("Category", "Guard")]
public sealed class CopiedTriggersGuardTests
{
    private const string Table = "Majik.Core.Tests/Definitions/copied-triggers-other-kind.tsv";

    private sealed record Copier(string Name, Type Kind, CardEntity Row, CopySources Sources)
    {
        public bool CanCopy(Permanent source, bool isFront) =>
            (Sources.Zone == ZoneType.Battlefield || isFront) && Sources.AnyOf.Any(k => k.Matches(source));
    }

    internal static IEnumerable<(string Name, Permanent Card)> Faces(TestGame game, CardEntity row)
    {
        var built = (Card)game.Game.CreateCard(game.Bob, row.Name);
        if (built is Permanent front) yield return (row.Faces.FirstOrDefault()?.Name ?? row.Name, front);

        if (built.MdfcState?.CastableBackFace is { } modal)
        {
            if (modal.BuildCard(game.Bob, game.Services.Replacements) is Permanent back)
                yield return (modal.Name, back);
        }
        else if (built is Permanent transforming && built.MdfcState is { } state)
        {
            state.TurnBackFaceUpToEnter();
            yield return (state.BackFaceName, transforming);
        }
    }

    private static List<Copier> Copiers(TestGame game, IEnumerable<CardEntity> pool)
    {
        var copiers = new List<Copier>();
        foreach (var row in pool)
        {
            var lines = row.Faces.Count == 0
                ? [(row.Name, row.OracleText)]
                : row.Faces.Select(f => (f.Name, f.OracleText));
            var readings = lines.Select(f => (f.Name, Line: EntersAsCopyBinder.Read(f.OracleText, f.Name)?.Line))
                .Where(r => r.Line is not null).DistinctBy(r => r.Name).ToDictionary(r => r.Name, r => r.Line!.Sources);
            if (readings.Count == 0) continue;
            foreach (var (face, host) in Faces(game, row))
                if (readings.TryGetValue(face, out var sources)) copiers.Add(new(face, host.GetType(), row, sources));
        }
        return copiers;
    }

    private static int MissingTriggers(Permanent source, Permanent bearer, string name)
    {
        // Faces() has just built the printed card. Exercise the same shared binding as the copy's template.
        var controller = bearer.Controller ?? bearer.Owner!;
        var binding = Majik.Core.Simulation.SimRebinder.ForCopiedAbility(source, bearer, source.Owner!, controller);
        var abilities = CopyEffects.BindPrinted(source, bearer, controller, binding).ToList();
        var copied = abilities.OfType<ITriggeredAbility>().ToArray();
        copied.Should().OnlyContain(t => ReferenceEquals(t.Source, bearer), name);
        var costs = source.Abilities.OfType<ExertAsItAttacksAbility>().Count();
        abilities.OfType<ExertAsItAttacksAbility>().Should().HaveCount(costs, name)
            .And.OnlyContain(a => ReferenceEquals(a.Permanent, bearer), name);

        var missing = source.Abilities.OfType<ITriggeredAbility>().Count() - copied.Length;
        if (missing == 0) return 0;
        bearer.GetType().Should().NotBe(source.GetType(), name);
        return missing;
    }

    [Fact]
    public async Task EveryCopierGetsEveryTriggerAndAttackCostExactlyOnceExceptListedConcreteCaptures()
    {
        var pool = EmbeddedCardRepository.Shared.Search(null, implementedOnly: false, limit: int.MaxValue).ToArray();
        using var hosts = new TestGame();
        var copiers = Copiers(hosts, pool).GroupBy(c => c.Kind).ToArray();
        copiers.SelectMany(g => g).Should().Contain(c => c.Name == "Clone");
        var results = await GuardSweep.SelectAsync(pool.Chunk(64), rows =>
        {
            using var game = new TestGame();
            var bearers = copiers.ToDictionary(g => g.Key, g => Faces(game, g.First().Row).First(f => f.Name == g.First().Name).Card);
            var gaps = new List<string>();
            foreach (var row in rows)
            foreach (var (name, source) in Faces(game, row))
            {
                if (!source.Abilities.Any(a => a is ITriggeredAbility or ExertAsItAttacksAbility)) continue;
                var isFront = name == (row.Faces.FirstOrDefault()?.Name ?? row.Name);
                foreach (var group in copiers)
                {
                    var eligible = group.Where(c => c.CanCopy(source, isFront)).ToArray();
                    if (eligible.Length == 0) continue;
                    var missing = MissingTriggers(source, bearers[group.Key], name);
                    if (missing > 0) gaps.AddRange(eligible.Select(c => $"{c.Name}\t{name}\t{missing}"));
                }
            }
            return Task.FromResult(gaps);
        });

        var found = results.SelectMany(g => g).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_COPIED_TRIGGERS") == "1")
            File.WriteAllLines(Path.Combine(Ratchet.RepoRoot(), Table),
                ["# Copier face, copied face, number of triggered abilities lost to a concrete factory capture (#5432).", .. found]);
        // Line-shape design 10.8: when a bounded set of copiers reaches the
        // gap, their copy lines cannot claim proof until all their pairs work.
        var affected = found.Select(line => line.Split('\t')[0]).ToHashSet(StringComparer.Ordinal);
        foreach (var copier in copiers.SelectMany(g => g).Where(c => affected.Contains(c.Name)))
        {
            CardImplementation.IsPlayable(copier.Row.Name, out _).Should().BeFalse(copier.Name);
            if (CardRecords.All.TryGetValue(copier.Row.Name, out var record))
                record.Lines.Where(l => EntersAsCopyBinder.Read(l.Text, copier.Name) is not null)
                    .Should().OnlyContain(l => !l.IsProved, copier.Name);
        }
        var listed = Ratchet.Working.Read(Table);
        Ratchet.Rows(listed).Select(r => string.Join('\t', r)).Should().Equal(found, GeneratedTables.HowToRegenerate("copy-triggers"));
        Ratchet.Rises("copy-triggers", tree => Ratchet.Rows(tree.Read(Table) ?? listed)
                .ToDictionary(r => r[0] + "\t" + r[1], r => int.Parse(r[2])))
            .Should().BeEmpty("incompatible copier and copied faces, and their missing triggers, can only decrease (#5432)");
    }
}
