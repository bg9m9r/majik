using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Simulation;

/// <summary>
/// #4148 — process-wide side tables (a static table keyed by an object, such
/// as a <see cref="ConditionalWeakTable{TKey,TValue}"/>) and simulated copies.
/// A table keyed by reference does not know a copy of its key.
/// <list type="bullet">
/// <item>Keyed by a behaviour object (an ability, a cost, a delegate): the
/// rebinder copies the key for each copy, so the entry is carried
/// (<see cref="SimSideTables"/>). A table not listed there fails.</item>
/// <item>Keyed by a card or a player: a copy has always been a new card, so
/// the copy misses the entry (a chosen colour, a "this turn" state). Listed
/// here, shrink-only, with the follow-up item.</item>
/// </list>
/// </summary>
public sealed class SideTablesFollowTheCopyTests(ITestOutputHelper output)
{
    /// <summary>Tables keyed by a card or player that a copy does not carry. Shrink-only (bg9m9r/majik#4180).</summary>
    private static readonly HashSet<string> KeyedByCardNotCarried = new(StringComparer.Ordinal)
    {
        "Majik.Core.CardData.ColorChoiceRegistry._choices",
        "Majik.Core.CardData.Factories.AdaptiveAutomatonFactory._chosenType",
        "Majik.Core.CardData.Factories.BannerOfKinshipFactory._chosenType",
        "Majik.Core.CardData.Factories.BomatCourierFactory._state",
        "Majik.Core.CardData.Factories.CavernOfSoulsFactory._chosenType",
        "Majik.Core.CardData.Factories.CloudKeyFactory._chosenType",
        "Majik.Core.CardData.Factories.DauntlessBodyguardFactory._chosen",
        "Majik.Core.CardData.Factories.DauthiVoidwalkerFactory._state",
        "Majik.Core.CardData.Factories.EmperorOfBonesFactory._state",
        "Majik.Core.CardData.Factories.EnduringTenacityFactory._pendingAmounts",
        "Majik.Core.CardData.Factories.EngineeredPlagueFactory._chosenType",
        "Majik.Core.CardData.Factories.FestivalOfEmbersFactory._gates",
        "Majik.Core.CardData.Factories.KavuPredatorFactory._pendingAmounts",
        "Majik.Core.CardData.Factories.LurrusOfTheDreamDenFactory._gates",
        "Majik.Core.CardData.Factories.MetallicMimicFactory._chosenType",
        "Majik.Core.CardData.Factories.PatchworkBannerFactory._chosenType",
        "Majik.Core.CardData.Factories.PlagueEngineerFactory._chosenType",
        "Majik.Core.CardData.Factories.SecludedCourtyardFactory._chosenType",
        "Majik.Core.CardData.Factories.SplinterTwinLifecycleAccessor._lifecycles",
        "Majik.Core.CardData.Factories.ThreeTreeCityFactory._chosenType",
        "Majik.Core.CardData.Factories.TrespassersCurseFactory._enchanted",
        "Majik.Core.CardData.Factories.UnclaimedTerritoryFactory._chosenType",
        "Majik.Core.CardData.Factories.ValgavothTerrorEaterFactory._state",
        "Majik.Core.CardData.Factories.VitoThornOfTheDuskRoseFactory._pendingAmounts",
        "Majik.Core.CardData.GraveyardExileBinder.Bound",
        "Majik.Core.CardData.OracleManaBinder._chosenColors",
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
        byCard.Except(KeyedByCardNotCarried).Should().BeEmpty("a new table keyed by a card is not carried to a simulated copy; carry it or list it with an item");
        KeyedByCardNotCarried.Except(byCard).Should().BeEmpty("the list is shrink-only: remove a table that is gone");
    }

    /// <summary>The key type of a reference-keyed table type, or null.</summary>
    private static Type? KeyOf(Type t)
    {
        if (!t.IsGenericType) return null;
        var g = t.GetGenericTypeDefinition();
        return g == typeof(ConditionalWeakTable<,>) ? t.GetGenericArguments()[0] : null;
    }
}
