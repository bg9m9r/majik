using System.Collections;
using System.Reflection;
using Majik.Bot.Decks;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// Measurement for #3654, on demand and not a gate: for every named factory
/// that still has a public Create overload the generated dispatcher can never
/// call, build the card both ways inside a live game, put it onto the
/// battlefield through the ZoneService, and compare what each build
/// registered. A factory migrated to Create(CardBuildContext) keeps its rich
/// overloads non-public, so it drops out of the table.
///
/// Run with MAJIK_OVERLOAD_OUT=&lt;path.tsv&gt; and
/// --filter "Category=FactoryOverloadMeasure"; without the variable the
/// test does nothing.
/// </summary>
[Trait("Category", "FactoryOverloadMeasure")]
[Trait("NotAGuard", "a measurement, run by hand")]
public sealed class FactoryOverloadMeasureTests
{
    private static readonly ICardRepository Repo = new EmbeddedCardRepository();

    [Fact]
    public void Measure()
    {
        var outPath = Environment.GetEnvironmentVariable("MAJIK_OVERLOAD_OUT");
        if (outPath is null) return;
        var deckNames = BotDeckCatalog.AllArchetypes
            .SelectMany(a => BotDeckCatalog.Get(a).Concat(BotDeckCatalog.GetSideboard(a)))
            .ToHashSet(StringComparer.Ordinal);
        var rows = new List<string> { "factory\tcard\tinDeck\tresult\tlost\tparams" };
        var factories = typeof(NamedCardFactory).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes<CardNameAttribute>().Any())
            .OrderBy(t => t.Name, StringComparer.Ordinal);
        foreach (var type in factories)
        {
            var rich = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "Create" && m.GetParameters() is { Length: > 0 } ps
                            && ps[0].ParameterType == typeof(Player) && !Dispatchable(ps))
                .OrderByDescending(m => m.GetParameters().Length).FirstOrDefault();
            if (rich is null) continue;
            var attr = type.GetCustomAttributes<CardNameAttribute>().First();
            var name = attr.Name;
            var pnames = string.Join(",", rich.GetParameters().Skip(1).Select(p => TypeName(p.ParameterType)));
            var inDeck = type.GetCustomAttributes<CardNameAttribute>().Any(a => deckNames.Contains(a.Name)) ? "deck" : "";
            string result, lost = "";
            try
            {
                if (Repo.GetByName(name) is null) { rows.Add($"{type.Name}\t{name}\t{inDeck}\tno-card-row\t\t{pnames}"); continue; }
                var live = Weigh(name, null);
                var full = Weigh(name, rich);
                if (full is null) { result = "unsupplied"; }
                else
                {
                    var diffs = full.Where(kv => kv.Value > (live!.TryGetValue(kv.Key, out var v) ? v : 0))
                        .Select(kv => $"{kv.Key}+{kv.Value - (live!.TryGetValue(kv.Key, out var v) ? v : 0)}").ToList();
                    var extraLive = live!.Where(kv => kv.Value > (full.TryGetValue(kv.Key, out var v) ? v : 0))
                        .Select(kv => $"{kv.Key}-{kv.Value - (full.TryGetValue(kv.Key, out var v) ? v : 0)}").ToList();
                    result = diffs.Count > 0 ? "LOSES" : "same";
                    lost = string.Join(" ", diffs.Concat(extraLive));
                }
            }
            catch (Exception ex)
            {
                result = "error";
                lost = (ex.InnerException ?? ex).GetType().Name + ": " + (ex.InnerException ?? ex).Message.Replace('\t', ' ').Replace('\n', ' ');
                if (lost.Length > 160) lost = lost[..160];
            }
            rows.Add($"{type.Name}\t{name}\t{inDeck}\t{result}\t{lost}\t{pnames}");
        }
        File.WriteAllLines(outPath, rows);
    }

    /// <summary>The generator's dispatchable shapes (NamedCardFactoryGenerator).</summary>
    private static bool Dispatchable(ParameterInfo[] ps)
    {
        if (ps.Length == 2 && ps[1].ParameterType == typeof(string[])) return true;
        if (ps.Length == 2 && ps[1].ParameterType.Name == "ContinuousEffectsService") return true;
        if (ps.Skip(1).All(p => p.HasDefaultValue)) return true;
        if (ps.Length >= 2 && ps[1].ParameterType == typeof(string) && ps.Skip(2).All(p => p.HasDefaultValue)) return true;
        return false;
    }

    /// <summary>
    /// Build <paramref name="name"/> in a fresh live game: through the deck
    /// path (<paramref name="rich"/> null) or by calling the rich overload with
    /// the game's own services, then move it onto the battlefield and weigh
    /// every registration store. Null when a parameter cannot be supplied.
    /// </summary>
    private static Dictionary<string, int>? Weigh(string name, MethodInfo? rich)
    {
        var facade = GameFacade.Create("Alice", "Bob",
            new[] { DeckCardShellBuilder.Build(Repo.GetByName(name)!) }, Array.Empty<ICard>(), cardRepo: Repo);
        var alice = facade.Alice;
        var services = Services(facade);
        var card = alice.Zones.Library.GetCards().Single();
        if (rich is not null)
        {
            var args = new List<object?> { alice };
            foreach (var p in rich.GetParameters().Skip(1))
            {
                var svc = services.FirstOrDefault(s => p.ParameterType.IsInstanceOfType(s));
                if (svc is not null) { args.Add(svc); continue; }
                if (p.ParameterType == typeof(Func<IReadOnlyList<Player>>)) { args.Add((Func<IReadOnlyList<Player>>)(() => new[] { facade.Alice, facade.Bob })); continue; }
                if (p.HasDefaultValue) { args.Add(p.DefaultValue); continue; }
                if (!p.ParameterType.IsValueType) { args.Add(null); continue; }
                return null;
            }
            alice.Zones.Library.RemoveCard(card);
            card = (ICard)rich.Invoke(null, args.ToArray())!;
            facade.Place(alice, card, ZoneType.Library);
        }
        var zones = services.OfType<ZoneService>().Single();
        if (card is Permanent) zones.MoveCard(card, ZoneType.Library, ZoneType.Battlefield, alice);
        else zones.MoveCard(card, ZoneType.Library, ZoneType.Hand, alice);
        var after = Snapshot(services);
        // Registrations at build time count too: compare the whole store.
        var weights = after.ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var g in card.Abilities.GroupBy(a => a switch
                 {
                     ActivatedAbility => "activated",
                     ITriggeredAbility => "triggered",
                     _ => a.GetType().Name,
                 }))
            weights["ability:" + g.Key] = g.Count();
        return weights;
    }

    private static List<object> Services(GameFacade facade)
    {
        var found = new List<object>();
        void Collect(object owner, int depth)
        {
            foreach (var f in owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                var v = f.GetValue(owner);
                if (v is null || v is string || f.FieldType.IsValueType || v is Delegate) continue;
                var ns = v.GetType().Namespace ?? "";
                if (!ns.StartsWith("Majik.Core", StringComparison.Ordinal)) continue;
                if (v is Player || v is ICard) continue;
                if (found.Any(x => ReferenceEquals(x, v))) continue;
                found.Add(v);
                if (depth < 2) Collect(v, depth + 1);
            }
        }
        Collect(facade, 0);
        return found;
    }

    /// <summary>Sum of collection sizes held directly by each service.</summary>
    private static Dictionary<string, int> Snapshot(List<object> services)
    {
        var d = new Dictionary<string, int>();
        foreach (var s in services)
        {
            var total = 0;
            foreach (var f in s.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (f.GetValue(s) is not ICollection c) continue;
                total += c.Count;
                if (c is IDictionary dict)
                    foreach (var v in dict.Values) if (v is ICollection inner) total += inner.Count;
            }
            var key = s.GetType().Name;
            d[key] = (d.TryGetValue(key, out var prev) ? prev : 0) + total;
        }
        return d;
    }

    private static string TypeName(Type t) =>
        t.IsGenericType ? t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(TypeName)) + ">" : t.Name;
}
