using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.Effects;
using Majik.Core.Players;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4729 / #4753 (class of #3654) — a card must not have text only in a factory
/// <c>Create</c> overload no game calls. A game calls
/// <c>Create(CardBuildContext)</c>, else <c>Create(Player)</c>, with the card's
/// name or the continuous-effects service where the overload asks for exactly
/// that. Anything else is passed by nobody.
///
/// <para>Two shrink-only baselines hold what was already wrong when the guard
/// was made; a factory leaves them by taking <c>Create(CardBuildContext)</c> and
/// registering through it. Never add a line.</para>
/// <list type="bullet">
/// <item><c>uncalled-overload-losses.tsv</c> — cards seen to get less from the
/// deck route than from one of their own overloads
/// (<see cref="UncalledOverloadScan"/>).</item>
/// <item><c>uncalled-overload-factories.txt</c> — factories without the context
/// entry point that declare a parameter no game passes. The scan cannot see
/// text that is only a closure over such a parameter ("on an opponent's turn",
/// "once each turn"), so no new factory may have one.</item>
/// </list>
/// <para>Regenerate after fixing cards with
/// <c>MAJIK_UPDATE_UNCALLED_OVERLOADS=1</c>; the test then refuses to add
/// lines.</para>
/// </summary>
public sealed class UncalledOverloadGuardTests
{
    private const string UpdateVariable = "MAJIK_UPDATE_UNCALLED_OVERLOADS";
    private const string LossesFile = "uncalled-overload-losses.tsv";
    private const string FactoriesFile = "uncalled-overload-factories.txt";

    /// <summary>What the scan reports that is not lost text.</summary>
    private static readonly Dictionary<string, string> NotALoss = new(StringComparer.Ordinal)
    {
        ["Alms of the Vein"] = Madness,
        ["Asylum Visitor"] = Madness,
        ["Call to the Netherworld"] = Madness,
        ["Fiery Temper"] = Madness,
        ["Muck Drubb"] = Madness,
        ["Drannith Magistrate"] = Restriction,
        ["Eidolon of Rhetoric"] = Restriction,
        ["Ethersworn Canonist"] = Restriction,
        ["Hope of Ghirapur"] = Restriction,
        ["Meddling Mage"] = Restriction,
        ["Sanctum Prelate"] = Restriction,
        ["Teferi, Time Raveler"] = Restriction,
        ["Void Winnower"] = Restriction,
    };

    private const string Madness = "CR 702.35 — the discard funnel applies madness from MadnessCatalog";
    private const string Restriction =
        "the context build wires the restriction from the card's zone; the old overload listens for the move";

    [Fact]
    public void NoCardGetsLessFromADeckThanFromItsFactory()
    {
        var found = UncalledOverloadScan.Run()
            .Where(l => !NotALoss.ContainsKey(l.Card))
            .Select(l => $"{l.Card}\t{string.Join(" | ", l.Missing)}")
            .ToList();

        Check(found, LossesFile, line => line.Split('\t')[0], (now, before) =>
            now.Split('\t')[1].Split(" | ").Except(before.Split('\t')[1].Split(" | ")).Any());
    }

    [Fact]
    public void NoFactoryGainsAParameterNoGamePasses()
    {
        var found = UncalledOverloadScan.Factories()
            .Where(HasParameterNoGamePasses)
            .Select(t => t.Name)
            .ToList();

        Check(found, FactoriesFile, line => line, (_, _) => false);
    }

    private static bool HasParameterNoGamePasses(Type factory)
    {
        var creates = factory.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == "Create")
            .Select(m => m.GetParameters().Select(p => p.ParameterType).ToArray())
            .ToList();
        if (creates.Any(p => p is [var only] && only == typeof(CardBuildContext))) return false;

        return creates.Any(p => p.Length > 0 && p[0] == typeof(Player) && !Passed(p));
    }

    /// <summary>The generated dispatcher's shapes.</summary>
    private static bool Passed(Type[] parameters) =>
        parameters.Length == 1
        || parameters.Length == 2
        && (parameters[1] == typeof(string)
            || parameters[1] == typeof(string[])
            || parameters[1] == typeof(ContinuousEffectsService));

    private static void Check(
        List<string> found, string file, Func<string, string> key, Func<string, string, bool> grew)
    {
        var path = Path.Combine(Here(), file);
        var listed = File.Exists(path)
            ? File.ReadAllLines(path).Where(l => l.Length > 0 && l[0] != '#').ToDictionary(key, StringComparer.Ordinal)
            : [];

        var added = found
            .Where(line => !listed.TryGetValue(key(line), out var before) || grew(line, before))
            .ToList();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            if (listed.Count > 0) added.Should().BeEmpty("a baseline only falls");
            var header = File.Exists(path) ? File.ReadAllLines(path).TakeWhile(l => l.StartsWith('#')) : [];
            File.WriteAllLines(path, header.ToList().Concat(found.Order(StringComparer.Ordinal)));
            return;
        }

        added.Should().BeEmpty(
            "a game calls Create(CardBuildContext), else Create(Player): register the card's text through "
            + "Create(CardBuildContext) instead of an overload nothing calls (#4729)");
        listed.Keys.Except(found.Select(key)).Should().BeEmpty(
            $"these are fixed: remove them from {file} (set {UpdateVariable}=1) so they cannot come back");
    }

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
