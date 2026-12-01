using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Random;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Bot.Tests;

/// <summary>
/// #4249 — CR 106.4 / 106.6 / 601.2g: a bot answers a mana prompt under the
/// spend context the engine pays with. Cavern of Souls' coloured mana pays only
/// a creature spell of the chosen type, so it does not pay Lay of the Land
/// (Ancient Stirrings is not playable: #3941, #4156):
/// the bot names Cavern's {C} and Chromatic Star (which makes {G}) instead of
/// answering auto-pay and having the cast reversed (CR 732.1).
/// </summary>
public sealed class BotPaysUnderTheSpendContextTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static List<ICard> Deck(params (string Name, int Count)[] cards) =>
        cards.SelectMany(c => Enumerable.Range(0, c.Count)
                .Select(_ => DeckCardShellBuilder.Build(Repo.GetByName(c.Name)
                    ?? throw new InvalidOperationException($"no card named {c.Name}"))))
            .ToList();

    [Fact]
    public async Task ABot_WithCavernAndChromaticStar_CastsLayOfTheLand_AndItResolves()
    {
        // Alice's only lands are Caverns and Wastes (Lay of the Land's basic):
        // her only {G} is a Star's, paid for
        // with a Cavern's {C}.
        var facade = GameFacade.Create("Alice", "Bob",
            Deck(("Cavern of Souls", 16), ("Wastes", 4), ("Chromatic Star", 10), ("Lay of the Land", 10)),
            Deck(("Island", 40)), cardRepo: Repo);
        facade.ReplaceAliceAgent(BotSeat.Create(facade.Alice, "Default", 1));
        facade.ReplaceBobAgent(BotSeat.Create(facade.Bob, "Default", 2));
        var onStack = new List<ICard>();
        int reversed = 0, resolved = 0;
        facade.EventBus.Subscribe<CardMovedEvent>(e =>
        {
            if (e.Card.Name != "Lay of the Land") return;
            lock (onStack)
            {
                if (e.ToZone == ZoneType.Stack) onStack.Add(e.Card);
                else if (e.FromZone == ZoneType.Stack && onStack.Remove(e.Card))
                {
                    if (e.ToZone == ZoneType.Hand) reversed++;
                    else if (e.ToZone == ZoneType.Graveyard) resolved++;
                }
            }
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await facade.StartFullGameAsync(firstPlayerSlot: 0, maxTurns: 12, ct: cts.Token, rng: new GameRandom(7));
        await facade.FullGameTask!;

        reversed.Should().Be(0, "the bot does not answer auto-pay with Cavern's creature-only mana for a sorcery");
        resolved.Should().BeGreaterThan(0, "Cavern's {C} pays the Star's {1} and the Star's {G} pays Lay of the Land");
    }

    /// <summary>Every engine site that asks a seat for mana states the spend
    /// it pays with on the subject.</summary>
    [Fact]
    public void EveryManaPaymentSubjectTheEngineBuilds_StatesItsSpend()
    {
        var root = RepoRoot();
        var missing = new List<string>();
        foreach (var dir in new[] { "Majik.Core", "Majik.Core.Api" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"new\s+(?:[\w.]+\.)?ManaPaymentSubject\s*\("))
            {
                // The object initializer that follows the constructor call.
                var open = text.IndexOf('{', m.Index);
                var close = open < 0 ? -1 : text.IndexOf("};", open, StringComparison.Ordinal);
                var init = open < 0 || close < 0 || text[m.Index..open].Contains(';') ? "" : text[open..close];
                if (!Regex.IsMatch(init, @"\bSpend\s*="))
                    missing.Add($"{Path.GetRelativePath(root, file)}:{text[..m.Index].Count(c => c == '\n') + 1}");
            }
        }
        missing.Should().BeEmpty("a seat that answers for itself decides under the spend the payment uses");
    }

    /// <summary>An agent that passes mana prompts on to another agent passes
    /// the subject on too: one that forwards only the subject-less overload
    /// drops the spend.</summary>
    [Fact]
    public void EveryAgentAnsweringManaPrompts_AlsoAnswersThemWithTheirSubject()
    {
        var assemblies = new[] { typeof(IPlayerAgent).Assembly, typeof(GameFacade).Assembly, typeof(BotPlayerAgent).Assembly };
        var lacking = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t.IsClass && !t.IsAbstract && typeof(IPlayerAgent).IsAssignableFrom(t))
            .Where(t => t.GetMethod(nameof(IPlayerAgent.ChooseManaSourcesAsync), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is not null)
            .Where(t => t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Any(f => typeof(IPlayerAgent).IsAssignableFrom(f.FieldType)))
            .Where(t => t.GetMethod(nameof(IPlayerAgent.ChooseManaSourcesForAsync), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is null)
            .Select(t => t.FullName)
            .ToList();
        lacking.Should().BeEmpty("a forwarding agent passes the payment's subject (and its spend) on");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
