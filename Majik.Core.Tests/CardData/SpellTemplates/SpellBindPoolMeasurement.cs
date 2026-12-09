using System.Diagnostics;
using System.Text;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards.Types;
using Majik.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData.SpellTemplates;

/// <summary>The tests that empty the process-wide template caches or read a
/// clock run with no other test beside them.</summary>
[CollectionDefinition(nameof(SpellBindTimeCollection), DisableParallelization = true)]
public class SpellBindTimeCollection;

/// <summary>
/// #4857 — the measurement behind the limits of <see cref="SpellBindTimeTests"/>,
/// opt-in (it returns at once without the variable). With
/// <c>MAJIK_BIND_MEASURE=&lt;directory&gt;</c> it binds every instant and
/// sorcery of the pool once, as a game does on the first cast
/// (<c>ScryfallCardFactory.LookupSpellDefinitionWithSource</c>), and writes
/// two files there:
/// <list type="bullet">
/// <item><c>bind-results.tsv</c>: per spell, where its definition came from,
/// the definition's shape, and what each template that matches its text
/// leaves unaccounted for. Two builds bind the pool alike when their files
/// are equal.</item>
/// <item><c>bind-times.tsv</c>: the time of each first bind, slowest first,
/// under a header with the pool total, the seed load and the registry
/// build.</item>
/// </list>
/// Run it alone, in its own process: the caches it measures are per process.
/// </summary>
[Collection(nameof(SpellBindTimeCollection))]
[Trait("NotAGuard", "a measurement, run by hand")]
public class SpellBindPoolMeasurement(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Measurement")]
    public void BindThePoolOnce_WriteResultsAndTimes()
    {
        var directory = Environment.GetEnvironmentVariable("MAJIK_BIND_MEASURE");
        if (string.IsNullOrEmpty(directory)) return;
        Directory.CreateDirectory(directory);

        // The seed is read once per process, and a test host has read it
        // before any test runs: read it again for the time.
        var read = typeof(EmbeddedCardRepository).GetMethod("LoadFromEmbeddedResource",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var loading = Stopwatch.StartNew();
        read.Invoke(null, null);
        var seedLoadMs = loading.Elapsed.TotalMilliseconds;
        var repo = new EmbeddedCardRepository();
        using var game = new TestGame();
        var caster = game.Alice;
        var services = game.Services;
        var factory = new ScryfallCardFactory(repo, services.Replacements, services.Effects,
            services.Triggers, services.EventBus, services.Zones, services.Players);
        var spells = repo.Search(null, false, int.MaxValue)
            .Where(e =>
            {
                var types = TypeLineParser.Parse(e.TypeLine).Types;
                return types.Contains(CardType.Instant) || types.Contains(CardType.Sorcery);
            })
            .OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

        // The registry's patterns are built before the clock starts: a
        // process pays for them once, on its first bind.
        loading.Restart();
        _ = OracleSpellBinder.Registry.OrderedTemplates.Count;
        var registryMs = loading.Elapsed.TotalMilliseconds;

        var results = new StringBuilder();
        var times = new List<(string Name, double Ms)>();
        var total = Stopwatch.StartNew();
        var binding = new Stopwatch();
        foreach (var e in spells)
        {
            var card = factory.Create(e.Name, caster);
            string outcome;
            binding.Restart();
            try
            {
                var (definition, source) = factory.LookupSpellDefinitionWithSource(e.Name, caster, o => o, services.Stack, card);
                binding.Stop();
                outcome = definition is null
                    ? source.ToString()
                    : $"{source}\tmodes={definition.Modes.Count}\ttargets={definition.TargetRequests.Count}\tx={definition.HasVariableX}";
            }
            catch (Exception ex)
            {
                binding.Stop();
                outcome = "threw " + ex.GetType().Name;
            }
            times.Add((e.Name, binding.Elapsed.TotalMilliseconds));
            results.Append(e.Name).Append('\t').Append(outcome).Append('\n');
        }
        total.Stop();

        // The reasons, after the clock: what each template that reads the
        // text leaves unaccounted for.
        foreach (var e in spells)
        {
            var ctx = SpellBindContext.For(e, caster, o => o, services);
            foreach (var t in OracleSpellBinder.Registry.OrderedTemplates)
            {
                string left;
                try
                {
                    if (!t.CanBind(ctx) || SpellTemplateBindHelper.CachedTryExtractParams(t, ctx.Text) is null) continue;
                    left = SpellTemplateCoverage.Unaccounted(t, ctx);
                }
                catch (Exception ex) { left = "threw " + ex.GetType().Name; }
                results.Append(e.Name).Append("\t~").Append(t.Name).Append('\t').Append(left).Append('\n');
            }
        }

        File.WriteAllText(Path.Combine(directory, "bind-results.tsv"), results.ToString());
        var slowest = times.OrderByDescending(t => t.Ms).ToList();
        var header = $"# spells={spells.Count} bindTotalMs={times.Sum(t => t.Ms):F0} wallMs={total.Elapsed.TotalMilliseconds:F0} slowest={slowest[0].Name} {slowest[0].Ms:F0}ms seedLoadMs={seedLoadMs:F0} registryBuildMs={registryMs:F0}";
        File.WriteAllLines(Path.Combine(directory, "bind-times.tsv"),
            new[] { header }.Concat(slowest.Select(t => $"{t.Ms:F1}\t{t.Name}")));
        output.WriteLine(header);
        foreach (var t in slowest.Take(10)) output.WriteLine($"{t.Ms:F0} ms  {t.Name}");
    }
}
