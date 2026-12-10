using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Layers;

/// <summary>
/// #4585 — one timestamp source (CR 613.7). A <see cref="Timestamp"/> can be
/// made in one place, <see cref="TimestampAuthority"/>, and the build holds it:
/// its constructor is a banned member of the engine with that one file as its
/// funnel. These tests hold the ban itself and the places outside its reach.
/// </summary>
[Trait("Category", "LayerEngine")]
[Trait("Category", "Guard")]
public sealed class TimestampAuthorityGuardTests
{
    private const string Authority = "Game/TimestampAuthority.cs";

    /// <summary>The compiler refuses a timestamp made anywhere else in the engine or its API
    /// target-typed <c>new</c> included, and no file has a count of allowed uses.</summary>
    [Fact]
    public void MakingATimestamp_IsBannedInTheEngine_ExceptInTheAuthority()
    {
        var banned = Ratchet.Working.Read("Majik.Core.Analyzers/BannedSymbols.txt")!;
        banned.Should().Contain("M:Majik.Core.Layers.Timestamp.#ctor(System.Int64);");
        banned.Should().Contain("M:Majik.Core.Cards.Card.TakeStamp(Majik.Core.Layers.Timestamp);");

        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api" })
        {
            Rows(project + "/BannedApiBaseline.tsv").Where(IsAStamp).Should().BeEmpty(
                $"{project} has no counted use of the timestamp constructor: there is nothing to work down");
        }
        Rows("Majik.Core.Api/BannedApiFunnels.tsv").Where(IsAStamp).Should().BeEmpty();
        Rows("Majik.Core/BannedApiFunnels.tsv").Where(IsAStamp).Select(r => r[1]).Distinct()
            .Should().Equal([Authority], "the authority is the one way through");

        static bool IsAStamp(string[] row) => row[0] is "new Timestamp" or "Card.TakeStamp(Timestamp)";
    }

    /// <summary>Outside the engine nothing can make one: the constructor is not public, and
    /// neither is the authority's, so no host builds an authority on a clock of its own.</summary>
    [Fact]
    public void ATimestampAndAnAuthority_HaveNoPublicConstructor()
    {
        typeof(Timestamp).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty();
        typeof(TimestampAuthority).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty();
        typeof(Timestamp).GetProperty(nameof(Timestamp.Order))!.SetMethod.Should().BeNull("a stamp is not changed");
    }

    /// <summary>The engine's friends the ban does not cover (the bot, the console, the legacy
    /// server and the probes) make no timestamp either.</summary>
    [Fact]
    public void NoOtherProductionProject_MakesATimestamp()
    {
        var making = new Regex(@"\bnew\s+(Majik\.Core\.Layers\.)?Timestamp\s*\(|\bTimestamp\s+\w+\s*=\s*new\s*\(");
        string[] projects = ["Majik.Bot", "Majik.Bot.Probes", "Majik.Console", "Majik.Server", "Majik.Core.SourceGen"];
        var found = projects.SelectMany(Ratchet.Working.Files)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => making.IsMatch(Ratchet.Working.Read(f) ?? string.Empty))
            .ToList();

        found.Should().BeEmpty("only the game's timestamp authority makes a timestamp (CR 613.7)");
    }

    /// <summary>
    /// What the layer system orders by holds a <see cref="Timestamp"/>, not a clock value of
    /// its own: no member of an object, a counter bag, a continuous effect or the layer
    /// engine's types is a <see cref="DateTime"/> or a bare number named as a stamp.
    /// </summary>
    [Fact]
    public void WhatTheLayersOrderBy_IsATimestamp()
    {
        Type[] ordered =
        [
            typeof(Card), typeof(Permanent), typeof(PermanentState), typeof(CounterCollection),
            typeof(ContinuousEffect), typeof(StaticAbilityEffect),
            typeof(BoardObject), typeof(CounterOnObject), typeof(ActiveEffect), typeof(AbilityInstance),
        ];
        const BindingFlags declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var stampLike = new Regex("stamp|since|createdat|enteredat", RegexOptions.IgnoreCase);

        var wrong = ordered.SelectMany(t => t.GetFields(declared)
                .Where(f => stampLike.IsMatch(f.Name))
                .Where(f => !Holds(f.FieldType))
                .Select(f => $"{t.Name}.{f.Name}: {f.FieldType.Name}"))
            .ToList();

        wrong.Should().BeEmpty("a timestamp of the layer system is a Timestamp from the authority (CR 613.7)");

        static bool Holds(Type type) =>
            type == typeof(Timestamp)
            || (type.IsGenericType && type.GetGenericArguments().Contains(typeof(Timestamp)))
            // The hook a counter bag asks for its game's authority.
            || type == typeof(Func<TimestampAuthority>);
    }

    /// <summary>The scattered stamps the authority replaced stay gone: the battlefield-entry
    /// stamp each factory set by hand, and the layer system's reads of the clock.</summary>
    [Fact]
    public void TheOldTimestampSources_AreGone()
    {
        typeof(Permanent).GetMethod("MarkEnteredBattlefield", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Should().BeNull("an object is stamped by the zone change itself (CR 613.7d)");
        typeof(Permanent).GetProperty("EnteredBattlefieldTimestamp").Should().BeNull();
        typeof(ContinuousEffect).GetProperty(nameof(ContinuousEffect.Timestamp))!.PropertyType.Should().Be<Timestamp>();

        string[] layerSystem =
        [
            "Majik.Core/Effects/ContinuousEffect.cs", "Majik.Core/Effects/ContinuousEffectsService.cs",
            "Majik.Core/Effects/StaticAbilityEffect.cs", "Majik.Core/Cards/Permanent.cs", "Majik.Core/Cards/PermanentState.cs",
            "Majik.Core/Counters/CounterCollection.cs", "Majik.Core/Layers/Legacy/LegacyBoard.cs",
        ];
        var clockReads = layerSystem
            .Where(f => Regex.IsMatch(Ratchet.Working.Read(f) ?? string.Empty, @"LogicalClock|DateTime\.(Utc)?Now|NextTimestamp|NextOrder"))
            .ToList();
        clockReads.Should().BeEmpty("the layer system asks the timestamp authority, never the clock");

        var authority = Ratchet.Working.Read("Majik.Core/" + Authority)!;
        Regex.Matches(authority, @"NextOrder\(\)").Count.Should().Be(1, "the authority reads the clock in one place");
    }

    private static IEnumerable<string[]> Rows(string file) =>
        (Ratchet.Working.Read(file) ?? string.Empty)
            .Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'));
}
