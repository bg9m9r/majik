using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;
using Majik.TestSupport;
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
/// <item><c>Majik.Core/CardData/uncalled-overload-losses.tsv</c> — cards seen to get less from the
/// deck route than from one of their own overloads
/// (<see cref="UncalledOverloadScan"/>).</item>
/// <item><c>uncalled-overload-factories.txt</c> — factories without the context
/// entry point that declare a parameter no game passes. The scan cannot see
/// text that is only a closure over such a parameter ("on an opponent's turn",
/// "once each turn"), so no new factory may have one.</item>
/// </list>
/// <para>Owner decision, 2026-12-07 (#4885, #4887): every card in
/// <c>uncalled-overload-losses.tsv</c> is refused until it is built with all
/// its text. <see cref="UncalledOverloadLosses"/> embeds the file, so the
/// refusal is the list; the tests below hold that every card the scan reports
/// is refused, or is in <see cref="NotALoss"/> with where the game applies the
/// text.</para>
/// <para>Regenerate after fixing cards with
/// <c>MAJIK_UPDATE_UNCALLED_OVERLOADS=1</c>; the test then refuses to add
/// lines.</para>
/// </summary>
[Trait("Category", "Guard")]
public sealed class UncalledOverloadGuardTests
{
    private const string UpdateVariable = "MAJIK_UPDATE_UNCALLED_OVERLOADS";
    // The losses list lives in Majik.Core, which embeds it and refuses its
    // cards (#4887): the engine does not build from a file of its tests.
    private static readonly string LossesFile =
        Path.Combine("..", "..", "Majik.Core", "CardData", "uncalled-overload-losses.tsv");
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

    /// <summary>
    /// #4887 — every card the scan reports is refused or proved: it is in
    /// <see cref="NotALoss"/> (the game applies the text another way), or
    /// <see cref="CardImplementation"/> refuses it, by name and as the card a
    /// game builds (a two-faced card is built under its front face's name).
    /// A card refused for this reason says what is missing and names its item.
    /// </summary>
    [Fact]
    public void EveryCardTheScanReports_IsRefused_OrIsNotALoss()
    {
        var offered = new List<string>();
        using var game = new TestGame();
        foreach (var loss in UncalledOverloadScan.Run().Where(l => !NotALoss.ContainsKey(l.Card)))
        {
            if (CardImplementation.IsImplementedInFull(loss.Card, out _)) offered.Add($"{loss.Card} (by name)");
            if (CardImplementation.IsPlayable(game.Game.CreateCard(game.Alice, loss.Card), out _)) offered.Add($"{loss.Card} (as built)");
        }

        offered.Should().BeEmpty(
            "a card a game builds with less than its factory gives is refused until it is built in full (owner decision, #4885)");
    }

    /// <summary>
    /// #4887 — the refusal reads the guard's file itself: the rows embedded in
    /// the engine are the rows on disk, each refuses its card, and what a
    /// player is shown says what is missing without naming the card or an item.
    /// </summary>
    [Fact]
    public void EveryRowOfTheLossesFile_RefusesItsCard_AndSaysWhatIsMissing()
    {
        var rows = File.ReadAllLines(Path.Combine(Here(), LossesFile))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('	')).ToList();

        UncalledOverloadLosses.Cards.Keys.Should().BeEquivalentTo(rows.Select(r => r[0]),
            "the engine embeds the file as it stands: rebuild Majik.Core after regenerating it");
        rows.Should().NotBeEmpty("when the last card is built in full, delete the list and its refusal");
        NotALoss.Keys.Where(UncalledOverloadLosses.Cards.ContainsKey).Should().BeEmpty("a card that is not a loss is not refused for one");
        foreach (var row in rows)
        {
            var name = row[0];
            CardImplementation.IsPlayable(name, out var reason).Should().BeFalse(name);
            reason.Should().StartWith(name, "a reason names its card");
            UncalledOverloadLosses.TryGet(name, out var loss).Should().BeTrue(name);
            loss.Missing.Should().BeEquivalentTo(row[1].Split(" | "), name);
            CardImplementation.CitedItems().Should().ContainKey(loss.Issue, $"{name}'s item is checked for being open");
            UncalledOverloadLosses.Reason(name).Should().Contain($"#{loss.Issue}").And.StartWith($"{name} is not implemented in full");
            var summary = CardImplementation.RefusalOf(name)!.Reason == UncalledOverloadLosses.Reason(name)
                ? CardImplementation.RefusalOf(name)!.Summary // what a client shows (NotPlayableSummary)
                : UncalledOverloadLosses.Summary(name);
            summary.Should().StartWith("Part of this card is not supported yet: ").And.EndWith(".")
                .And.NotContain(name).And.NotContain("#").And.NotContain(";").And.NotContain("Effect").And.NotContain("Event");
        }
    }

    /// <summary>What a player is shown, for each kind the scan reports.</summary>
    [Theory]
    [InlineData("Kird Ape", "a continuous effect it prints is not applied, text that applies while it is on the battlefield is not applied")]
    [InlineData("Ledger Shredder", "text that counts or resets each turn does not work")]
    [InlineData("Mox Diamond", "a replacement effect it prints is not applied")]
    [InlineData("Null Rod", "a restriction it prints is not enforced, text that applies while it is on the battlefield is not applied")]
    [InlineData("Thing in the Ice", "an ability it prints is missing, it does not have defender")]
    public void TheSummary_SaysWhatIsMissing_InPlainWords(string name, string missing)
    {
        if (!UncalledOverloadLosses.TryGet(name, out _)) return; // built in full since: its row is gone
        UncalledOverloadLosses.Summary(name).Should().Be($"Part of this card is not supported yet: {missing}.");
    }

    /// <summary>
    /// #4887 — in a real game a listed card is not cast (CR 601.2, #4156),
    /// while a card with the same cost that is built in full is.
    /// </summary>
    [Fact]
    public async Task AListedCard_IsNotCast_InAGame()
    {
        var listed = UncalledOverloadLosses.Cards.Keys.Order(StringComparer.Ordinal)
            .First(n => EmbeddedCardRepository.Shared.GetByName(n) is { ManaCost: "{R}" or "{G}" or "{W}" or "{U}" or "{B}", TypeLine: var type }
                        && type.Contains("Creature", StringComparison.Ordinal));
        var mana = EmbeddedCardRepository.Shared.GetByName(listed)!.ManaCost!.Trim('{', '}');
        using var game = new TestGame();
        var card = game.Place(game.Alice, listed, ZoneType.Hand);
        game.SetTurn(game.Alice);
        game.AddMana(game.Alice, mana);

        (await game.CastAsync(game.Alice, card)).Should().BeFalse($"{listed} is built with less than its factory gives");
        card.Zone.Should().Be(ZoneType.Hand);
        game.Services.Stack.Count.Should().Be(0);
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

    [Fact]
    public void UnavailableServiceInventory_IsCurrentAndOnlyShrinks()
    {
        const string servicesFile = "Majik.Core.Tests/CardData/uncalled-overload-services.tsv";
        const string busFile = "Majik.Core.Tests/CardData/uncalled-overload-bus.tsv";
        var inventory = UncalledOverloadScan.ServiceInventory();
        var serviceKeys = inventory.Select(row => (row.Key, row.Service)).ToList();
        serviceKeys.Should().OnlyHaveUniqueItems();

        // The first PR establishes the inventories. Once they are on main,
        // compare identities before writing as well as when checking it.
        var main = Ratchet.Base;
        var previousServices = main?.Read(servicesFile);
        var previousBus = main?.Read(busFile);
        if (previousServices is not null || previousBus is not null)
        {
            var onMain = Ratchet.Rows(previousServices).Concat(Ratchet.Rows(previousBus)).Select(r => (r[0], r[1]));
            NewServiceDependencies(serviceKeys, onMain).Should().BeEmpty(
                "a live factory must get its services through CardBuildContext (#4206, #3819)");
        }

        CheckInventory(servicesFile, inventory.Where(row => row.Service != nameof(IEventBus)));
        CheckInventory(busFile, inventory.Where(row => row.Service == nameof(IEventBus)));
    }

    private static void CheckInventory(string file, IEnumerable<UncalledOverloadScan.ServiceRow> rows)
    {
        var actual = "# Selected key\tUnavailable service\tDeck route\tBuilt-in decks\tMeasured deficits\n"
            + string.Concat(rows.Select(row => $"{row.Key}\t{row.Service}\t{row.Route}\t{row.Decks}\t{row.Deficits}\n"));
        if (Environment.GetEnvironmentVariable("MAJIK_UPDATE_UNCALLED_OVERLOAD_SERVICES") == "1")
        {
            File.WriteAllText(Path.Combine(Ratchet.RepoRoot(), file), actual);
            return;
        }

        Ratchet.Working.Read(file)?.ReplaceLineEndings("\n").Should().Be(actual,
            GeneratedTables.HowToRegenerate("overload-services"));
    }

    private static IEnumerable<string> NewServiceDependencies(
        IEnumerable<(string Key, string Service)> current, IEnumerable<(string Key, string Service)> onMain) =>
        current.Except(onMain).Select(row => $"{row.Key}: {row.Service}");

    [Fact]
    public void OptionalNullBusOverload_CannotReplaceAnotherServiceLoss()
    {
        const string key = "Existing factory card";
        var now = UncalledOverloadScan.ServiceKeys(key, typeof(OptionalBusFactory), suppliesEffects: false);
        (string Key, string Service)[] onMain = [(key, nameof(ReplacementBus))];

        now.Should().HaveCount(onMain.Length);
        NewServiceDependencies(now, onMain).Should().ContainSingle().Which.Should()
            .Contain(key).And.Contain(nameof(IEventBus));
    }

    [Fact]
    public void PreviouslySafeFactory_CannotGainAPrivateCapturedService()
    {
        const string key = "Previously safe card";
        var before = UncalledOverloadScan.ServiceKeys(key, typeof(SafeFactory), suppliesEffects: true);
        var now = UncalledOverloadScan.ServiceKeys(key, typeof(PrivateServiceFactory), suppliesEffects: true);
        var onMain = before.Append(("Repaired card", nameof(TurnState))).ToList();

        before.Should().BeEmpty();
        now.Should().HaveCount(onMain.Count);
        NewServiceDependencies(now, onMain).Should().ContainSingle().Which.Should()
            .Contain(key).And.Contain(nameof(TurnState));
    }

    private static class OptionalBusFactory
    {
        public static Card Create(Player owner, IEventBus? eventBus = null)
        {
            var card = new Creature("Existing factory card", "1G", 2, 2);
            eventBus?.Subscribe<TurnStartedEvent>(static _ => { });
            return card;
        }
    }

    private static class SafeFactory
    {
        public static Card Create(Player owner, ContinuousEffectsService effects) => new Creature("Previously safe card", "1G", 2, 2);
    }

    private static class PrivateServiceFactory
    {
        public static Card Create(Player owner, ContinuousEffectsService effects) => Create(owner, turnState: null);

        private static Card Create(Player owner, Func<TurnState>? turnState)
        {
            var card = new Creature("Previously safe card", "1G", 2, 2);
            var effect = Effect.WithContext("Gain 1 life if you have cast two spells this turn", _ =>
            {
                if (turnState?.Invoke().SpellsCastByPlayer(owner) >= 2) Fx.GainLife(owner, 1);
            });
            card.AddAbility(new ActivatedAbility(card, owner, effects: [effect]));
            return card;
        }
    }

    private const string ValueInputsFile = "Majik.Core.Tests/CardData/factory-value-inputs.tsv";

    private static readonly HashSet<string> ServiceTypes = new(StringComparer.Ordinal)
    {
        "ContinuousEffectsService", "ReplacementBus", "TriggerManager", "IEventBus", "EventBus",
        "ZoneService", "Stack", "TurnManager", "GameRandom", "LandDropTracker", "GameServices",
    };

    [Fact]
    public void FactoryValueInputsOnlyShrink()
    {
        var actual = UncalledOverloadScan.Factories()
            .SelectMany(factory => factory.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.Name == "Create" && typeof(ICard).IsAssignableFrom(m.ReturnType))
                .Select(m => m.GetParameters())
                .Where(ps => ps is [var owner, _, ..] && owner.ParameterType == typeof(Player))
                .SelectMany(ps => ps.Skip(1))
                .Where(p => !ServiceTypes.Contains(p.ParameterType.Name) && p.ParameterType != typeof(string[])
                    && !(p.Position == 1 && p.ParameterType == typeof(string)))
                .SelectMany(p => factory.GetCustomAttributes<CardNameAttribute>().Select(a => (a.Name, p.Name!))))
            .ToHashSet();

        var rows = Ratchet.Rows(Ratchet.Working.Read(ValueInputsFile)).ToList();
        rows.Should().OnlyContain(r => r.Length == 3 && !string.IsNullOrWhiteSpace(r[2]));
        var allowed = rows.Select(r => (r[0], r[1])).ToHashSet();
        actual.Should().BeEquivalentTo(allowed, "every value an overload takes is accounted for by name and parameter");
        rows.Count.Should().Be(allowed.Count, "each exception is unique");
        actual.Should().NotContain(row => row.Item2 == "xValueProvider"
            || row.Item2 == "treasureXValueProvider" || row.Item2 == "attackerLookup");

        // The initial inventory is established by #4100. Once it is on main,
        // the comparison rejects new rows even if the count falls overall.
        if (Ratchet.Base?.Read(ValueInputsFile) is { } baseline)
        {
            allowed.Should().BeSubsetOf(Ratchet.Rows(baseline).Select(r => (r[0], r[1])));
        }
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
            $"these are fixed: remove them from {Path.GetFileName(file)} so they cannot come back; {GeneratedTables.HowToRegenerate("overloads")}");
    }

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
