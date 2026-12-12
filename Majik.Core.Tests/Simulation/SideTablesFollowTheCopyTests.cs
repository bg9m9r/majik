using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #4148 — process-wide side tables (a static table keyed by an object, such
/// as a <see cref="ConditionalWeakTable{TKey,TValue}"/>) and simulated copies.
/// A table keyed by reference does not know a copy of its key.
/// <list type="bullet">
/// <item>Keyed by a behaviour object (an ability, a cost, a delegate): the
/// rebinder copies the key for each copy, so the entry is carried
/// (<see cref="SimSideTables"/>). A table not listed there fails.</item>
/// <item>Keyed by a card or a player: the copy misses it, so only wiring,
/// caches and a trigger's scratch value may be kept that way: listed here,
/// shrink-only, with the follow-up item. What a card chose or exiled is part
/// of the object and of the game, and is copied with them.</item>
/// </list>
/// </summary>
[Trait("Category", "Guard")]
public sealed class SideTablesFollowTheCopyTests(ITestOutputHelper output)
{
    /// <summary>Tables keyed by a card or player that a copy does not carry. Shrink-only (Majik-Gaming-LLC/majik#4180).</summary>
    private static readonly HashSet<string> KeyedByCardNotCarried = new(StringComparer.Ordinal)
    {
        "Majik.Core.CardData.GraveyardExileBinder.Bound",
        "Majik.Core.Cards.HandReveals.Lists",
        "Majik.Core.Effects.ContinuousEffectsService.ReportedReentry",
        "Majik.Core.Game.SplitCards.Halves",
        "Majik.Core.Game.SplitCards.References",
    };

    [Fact]
    public void EveryStaticTableKeyedByAnObject_IsCarriedToACopy_OrListed()
    {
        var byBehaviour = new SortedSet<string>(StringComparer.Ordinal);
        var byCard = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var t in typeof(SimRebinder).Assembly.GetTypes())
        {
            if (t.ContainsGenericParameters) continue;
            foreach (var f in t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (KeyOf(f.FieldType) is not { } key) continue;
                var name = $"{t.FullName}.{f.Name}";
                if (typeof(ICard).IsAssignableFrom(key) || typeof(Player).IsAssignableFrom(key)) byCard.Add(name);
                else if (SimRebinder.Classify(key) is SimRebinder.Kind.Copy or SimRebinder.Kind.Delegate)
                {
                    if (!SimSideTables.Tables.Any(x => x.Key.IsAssignableFrom(key) || key.IsAssignableFrom(x.Key)))
                        byBehaviour.Add($"{name} (key {key.Name})");
                }
            }
        }
        foreach (var n in byCard) output.WriteLine($"BYCARD {n}");
        foreach (var n in byBehaviour) output.WriteLine($"UNCARRIED {n}");
        byBehaviour.Should().BeEmpty("a table keyed by an object the rebinder copies carries its entry to the copy (SimSideTables)");
        byCard.Except(KeyedByCardNotCarried).Should().BeEmpty("a table keyed by a card is not carried to a simulated copy; keep per-object state on the object");
        KeyedByCardNotCarried.Except(byCard).Should().BeEmpty("the list is shrink-only: remove a table that is gone");
    }

    [Fact]
    public void APrivateHandLookFollowsTheObjectAndViewerIntoTheFork()
    {
        using var game = new TestGame(carol: new TestSeat());
        var card = game.Place(game.Alice, "Grizzly Bears", Majik.Core.Zones.ZoneType.Hand);
        var scope = HandReveals.ShowTo(game.Bob, [card]);
        var copy = GameStateCloner.Clone(game.Players);
        var copiedCard = copy.Players[0].Zones.Hand.GetCards().Single();
        scope.Dispose();

        HandReveals.IsVisibleTo(card, game.Bob).Should().BeFalse();
        HandReveals.IsVisibleTo(copiedCard, copy.Players[1]).Should().BeTrue();
        HandReveals.IsVisibleTo(copiedCard, copy.Players[2]).Should().BeFalse();
        HandReveals.IsVisibleTo(copiedCard, game.Bob).Should().BeFalse();
    }

    /// <summary>
    /// A simulation sees the creature type a live card chose (#4174): Plague
    /// Engineer's named type is on the object, so the copy has it, as the copy's
    /// own choice: choosing again in the copy leaves the live game's choice alone.
    /// </summary>
    [Fact]
    public void AChosenCreatureType_IsCarriedToACopy_AsTheCopysOwnChoice()
    {
        using var game = new TestGame();
        var engineer = (Creature)game.Place(game.Alice, "Plague Engineer");
        new CreatureTypeChoice(engineer).Choose("Goblin");

        var copy = GameStateCloner.Clone([game.Alice, game.Bob]);
        var copyEngineer = (Creature)copy.Players[0].Zones.Battlefield.GetCards().Single();

        PlagueEngineerFactory.GetChosenType(copyEngineer).Should().Be(CardSubtype.Goblin, "the copy's Plague Engineer names the type the live one named");
        CreatureTypes.ChosenFor(copyEngineer).Should().Be("Goblin");

        new CreatureTypeChoice(copyEngineer).Choose("Elf");
        PlagueEngineerFactory.GetChosenType(engineer).Should().Be(CardSubtype.Goblin, "a choice made in the copy stays in the copy");
        CreatureTypes.ChosenFor(engineer).Should().Be("Goblin");
        CreatureTypes.ChosenFor(copyEngineer).Should().Be("Elf");
    }

    /// <summary>The key type of a reference-keyed table type, or null.</summary>
    private static Type? KeyOf(Type t)
    {
        if (!t.IsGenericType) return null;
        var g = t.GetGenericTypeDefinition();
        return g == typeof(ConditionalWeakTable<,>) ? t.GetGenericArguments()[0] : null;
    }
}
