using System.Diagnostics;
using FluentAssertions;
using Majik.Bot.Decks;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3916 — the class guard. Alice plays real decks as a remote seat for
/// several turns, playing a land and casting what she is offered. At every
/// mana prompt: each permanent she controls that is not listed is named with
/// all listed sources and refused, naming it; when auto-pay is unavailable
/// and a named answer could pay, an empty answer is refused with the reason
/// the prompt shows; and the listed sources are then named and accepted.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class ManaPromptSourcesGuardTests(ITestOutputHelper output)
{
    public static TheoryData<string> Decks => new() { "Yawg", "Burn", "Affinity", "AzoriusBlink", "EldraziTron", "DomainZoo", "Prowess", "SultaiMidrange" };

    [Theory]
    [MemberData(nameof(Decks))]
    public async Task AtEveryManaPrompt_ListedSourcesAreAccepted_AndNoOtherIs(string deck)
    {
        // One basic of each kind in play from the start, so spells are cast
        // early and every prompt has sources the cost cannot use.
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Plains", "Island", "Swamp", "Mountain", "Forest", "Wastes" },
            Library: BotDeckCatalog.Get(deck).ToArray(), Wastes: 0), new Seat());
        var wrong = new List<string>();
        var prompts = 0;
        var tried = new HashSet<Guid>();
        var landTurn = -1;
        t.ManaAnswer = p =>
        {
            var view = p.ManaPayment!;
            prompts++;
            if (view.PayableSources is null) { wrong.Add($"{view.SourceName}: no list"); return null; }
            var listed = view.PayableSources.Select(s => s.PermanentId).ToList();
            foreach (var perm in t.Alice.Zones.Battlefield.GetCards().Where(c => !listed.Contains(c.InstanceId)).ToList())
            {
                var refusal = Probe(t, p, listed.Append(perm.InstanceId).ToList());
                if (refusal is null) { wrong.Add($"{view.SourceName} {view.TotalCost}: unlisted {perm.Name} was accepted"); return null; }
                if (!refusal.PermanentIds.Contains(perm.InstanceId))
                    wrong.Add($"{view.SourceName} {view.TotalCost}: the refusal for {perm.Name} does not name it: {refusal.Text}");
            }
            if (view.AutoPayAvailable != (view.AutoPayUnavailableReason is null))
                wrong.Add($"{view.SourceName} {view.TotalCost}: AutoPayAvailable={view.AutoPayAvailable} but reason={view.AutoPayUnavailableReason?.Text}");
            if (view.AutoPayUnavailableReason is { Kind: not ("NeedsChoice" or "TooFewSources") } why)
            {
                var empty = Probe(t, p, Array.Empty<Guid>());
                if (empty is null) { wrong.Add($"{view.SourceName} {view.TotalCost}: the empty answer was accepted though auto-pay is unavailable"); return null; }
                if (empty.Text != why.Text) wrong.Add($"{view.SourceName}: empty answer refused with '{empty.Text}', prompt said '{why.Text}'");
            }
            output.WriteLine($"{view.SourceName} {view.TotalCost}: [{string.Join(", ", view.PayableSources.Select(s => s.Name + (s.CostNote is null ? "" : $" ({s.CostNote})")))}]"
                + (view.AutoPayUnavailableReason is { } r ? $" no auto-pay: {r.Kind}: {r.Text}" : ""));
            return new ChooseManaCommand(listed);
        };

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || p.LegalActions is not { } legal) return null;
            if (landTurn != t.Facade.CurrentTurn && legal.PlayableLandIds.Count > 0)
            {
                landTurn = t.Facade.CurrentTurn;
                return new PlayLandCommand(legal.PlayableLandIds[0]);
            }
            var cast = legal.CastableCardIds.FirstOrDefault(id => !tried.Contains(id));
            if (cast == Guid.Empty) return null;
            tried.Add(cast);
            return new CastSpellCommand(cast, Array.Empty<Guid>(), null, null);
        }, maxTurns: 12);

        output.WriteLine($"{prompts} mana prompts; tried {tried.Count}; hand {t.Alice.Zones.Hand.Count}; battlefield {string.Join(",", t.Alice.Zones.Battlefield.GetCards().Select(c => c.Name))}; problems: {string.Join(" / ", t.Problems.Take(5))}");
        wrong.Should().BeEmpty();
        t.Problems.Where(s => s.StartsWith("ChooseManaCommand rejected")).Should().BeEmpty("the listed sources pay");
        prompts.Should().BeGreaterThan(0, $"{deck} cast spells that needed mana");
    }

    /// <summary>The cost condition: building the list is linear in the
    /// sources (one payment check with all of them, not one per source).
    /// Twelve lands, three Treasures and three Spawns, 2000 builds.</summary>
    [Fact]
    public void BuildingTheList_IsCheap()
    {
        var t = LiveTable.Create(new Seat(Battlefield: new[] { "Forest", "Forest", "Forest", "Swamp", "Swamp", "Swamp", "Mountain", "Mountain", "Island", "Island", "Plains", "Plains" }), new Seat());
        for (var i = 0; i < 3; i++)
        {
            foreach (var token in new ICard[] { TokenFactory.CreateTreasure(t.Alice), TokenFactory.CreateEldraziSpawn(t.Alice) })
                if (token.Zone != ZoneType.Battlefield) t.PlaceBuilt(t.Alice, token);
        }
        var resolver = new ManaPaymentResolver(t.Facade.ContinuousEffects);
        var cost = ValueObjects.ManaCost.Parse("{4}{B}{B}{G}");
        resolver.OptionsFor(t.Alice, cost, ManaSpendContext.None, exclude: null, autoAvailable: false).Sources.Should().HaveCount(18);

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 2000; i++) resolver.OptionsFor(t.Alice, cost, ManaSpendContext.None, exclude: null, autoAvailable: false);
        watch.Stop();
        output.WriteLine($"OptionsFor with 18 sources: {watch.Elapsed.TotalMilliseconds / 2000:F3} ms each");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "under 5 ms a prompt");
    }

    private static ManaPaymentProblemDto? Probe(LiveTable t, PromptDto p, IReadOnlyList<Guid> ids)
    {
        var task = t.Facade.SubmitAsync(new ChooseManaCommand(ids) { PlayerId = p.PlayerId });
        if (!task.IsFaulted) return null;
        return (task.Exception!.GetBaseException() as ManaPaymentRefusedException)?.Problem
            ?? new ManaPaymentProblemDto("NotARefusal", Array.Empty<Guid>(), task.Exception!.GetBaseException().Message);
    }
}
