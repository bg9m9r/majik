using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Game;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #3952 — the class "a player is asked to pay a cost while a spell or ability
/// resolves" (CR 118.3, 605.3a): "counter ... unless its controller pays",
/// "unless you pay", "pay {N}. If you don't", "you may pay {N}. If you do",
/// echo, cumulative upkeep, ward. Every such payment goes through
/// <see cref="Majik.Core.Primitives.ResolutionPayment"/> (directly, or through
/// the primitives built on it), so the payer may pay from untapped sources and
/// is asked only when they can pay.
/// <list type="number">
/// <item>The inventory is read from the card data: every implemented card with
/// the wording is wired to the helper, or is in <see cref="NotThroughTheHelper"/>
/// (shrink-only, with the reason).</item>
/// <item>No engine code checks the floating pool alone except the classified
/// sites below (a mana ability's or an activated ability's own cost, a cast
/// cost, the resolver itself); a new site fails until it is classified.</item>
/// <item>A seat that renders yes/no prompts (overrides the wire yes/no) also
/// answers <see cref="IPlayerAgent.ChooseToPayAsync"/>: it is never left to the
/// intent default.</item>
/// </list>
/// </summary>
public sealed class ResolutionPaymentClassGuardTests
{
    private static readonly (string Kind, Regex Pattern)[] Wordings =
    {
        ("counter-unless", new Regex(@"counter (?:target|that|it|each|up to)[^.]*unless (?:its|that (?:spell|ability)'s|their) controllers? pays?")),
        ("unless-pays", new Regex(@"unless (?:you|that player|they|its controller|their controller|he or she|any player) pays? ")),
        ("pay-if-you-don't", new Regex(@"pay \{[^.]*\}\. if (?:you|that player|they|he or she) (?:do not|don't)")),
        ("may-pay", new Regex(@"(?:you|that player|they|its controller|any player|that spell's controller|an opponent|each opponent) may pay ")),
        ("echo", new Regex(@"(?m)^echo\b")),
        ("cumulative-upkeep", new Regex(@"cumulative upkeep")),
        ("ward", new Regex(@"(?m)^ward\b")),
    };

    /// <summary>A "may pay" sentence about casting is a cost of the cast
    /// (kicker, an alternative cost), and "as this land enters, you may pay
    /// 2 life" is a replacement effect's choice (CR 614.12): neither is a
    /// payment during resolution.</summary>
    private static readonly Regex CastCostSentence = new(@"additional|rather than|as you cast|as an additional cost|without paying|\bas [^.]*enters\b");

    /// <summary>The helper and the primitives built on it.</summary>
    private static readonly string[] Routes =
    {
        "ResolutionPayment", "PayUnlessCounterRider", "UpkeepPayUnlessConsequence", "RepeatableManaPayment",
        "WardTriggerWiring", "EchoFactory",
        "AttackTaxPaywallBuilder", // attack taxes: CombatFlow asks, then ActivationMana pays (#3757)
    };

    /// <summary>Shrink-only: implemented cards with the wording whose payment
    /// is not made through the helper, and why.</summary>
    private static readonly Dictionary<string, string> NotThroughTheHelper = new(StringComparer.Ordinal)
    {
        ["Amalia Benavides Aguirre"] = "ward is printed but no ward trigger is built (#3967)",
        ["Cackling Prowler"] = "ward is printed but no ward trigger is built (#3967)",
        ["Spinewoods Armadillo"] = "ward is printed but no ward trigger is built (#3967)",
        ["Conspiracy Theorist"] = "its attack trigger (pay {1} and discard, draw) is not built (#3968)",
        ["Phoenix Chick"] = "its graveyard trigger (pay {R}{R}, return attacking) is not built (#3968)",
        ["Asmoranomardicadaistinaculdacar"] = "the wording is an alternative cost of casting it, not a payment during resolution",
        ["Leonin Arbiter"] = "a special action any player may take (CR 116.2), not a payment during resolution",
        ["Necrodominance"] = "pays any amount of life (the player chooses the amount), not a fixed cost (#3992)",
        ["Galvanic Discharge"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
        ["Glint-Sleeve Siphoner"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
        ["Guide of Souls"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
        ["Harnessed Lightning"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
        ["Static Prison"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
        ["Voltaic Brawler"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
        ["Wrath of the Skies"] = "pays energy, a counter on the player, not a cost the mana rule pays (#3992)",
    };

    private const string ItsOwnCost = "a mana ability's or an activated ability's own cost, paid as it is activated";
    private const string CastCost = "a cost paid while casting a spell (CR 601.2g-h)";

    /// <summary>
    /// Every engine call that pays or checks against the floating pool alone,
    /// with its role. None of them is a payment asked during resolution.
    /// </summary>
    private static readonly Dictionary<string, (int Count, string Role)> PoolOnlySites = new(StringComparer.Ordinal)
    {
        ["Majik.Core/Abilities/EquipActivatedAbility.cs"] = (3, ItsOwnCost),
        ["Majik.Core/CardData/Definitions/CardDefRuntime.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/ArenaOfGloryFactory.cs"] = (1, ItsOwnCost),
        ["Majik.Core/CardData/Factories/AvatarRokuFactory.cs"] = (1, "removes unspent firebending mana at end of combat (not a payment)"),
        ["Majik.Core/CardData/Factories/CabalCoffersFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/CabalStrongholdFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/CascadingCataractsFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/CastleGarenbrigFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/CaveOfTemptationFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/ChromaticSphereFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/CryptOfAgadeemFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/DimirSignetFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/EnergyRefractorFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/FilterLandCycleFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/MagusOfTheCoffersFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/NykthosShrineToNyxFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/PaintedBluffsFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/PteramanderFactory.cs"] = (3, ItsOwnCost),
        ["Majik.Core/CardData/Factories/RakdosSignetFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/ShimmeringGrottoFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/SignetCycleFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/TerrarionFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/ThreeTreeCityFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/ThreeTreeMascotFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/UnknownShoresFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/Costs/ActivationMana.cs"] = (1, "the activation's own mana step (CR 602.2b)"),
        ["Majik.Core/Costs/BuybackAdditionalCost.cs"] = (1, CastCost),
        ["Majik.Core/Costs/DiscardACardOrPayManaAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/EscalateManaAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/KickerAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/ManaColorSubstitutableManaCost.cs"] = (3, CastCost),
        ["Majik.Core/Costs/ManaPaymentResolver.cs"] = (2, "the payment rule itself"),
        ["Majik.Core/Costs/MultikickerAdditionalCost.cs"] = (1, CastCost),
        ["Majik.Core/Costs/OffspringAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/SacrificeCreatureOrPayManaAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/SpliceOntoArcaneCost.cs"] = (2, CastCost),
        ["Majik.Core/Game/AbilityActivationFlow.cs"] = (1, ItsOwnCost),
        ["Majik.Core/Game/SpellCastFlow.cs"] = (1, CastCost),
        ["Majik.Core/Keywords/CyclingAbility.cs"] = (1, ItsOwnCost),
        ["Majik.Core/Rules/RulesEngine.cs"] = (1, ItsOwnCost),
    };

    private static readonly Regex PoolOnly = new(@"\.PayMana\(|ManaPool\.CanPay\(|ManaPool\.Pay\(");

    [Fact]
    public void EveryImplementedCardInTheClass_PaysThroughTheHelper()
    {
        var root = RepoRoot();
        var factoryFiles = FactoryFilesByCardName(root);
        var jsonOptional = JsonCardsWithOptionalMana(root);
        var repo = new EmbeddedCardRepository();

        var inClass = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var unrouted = new List<string>();
        foreach (var card in repo.Search(null, implementedOnly: true, int.MaxValue))
        {
            var kinds = KindsOf(card.OracleText ?? "");
            if (kinds.Count == 0) continue;
            var route = RouteOf(card.Name, factoryFiles, jsonOptional);
            inClass[card.Name] = $"{string.Join(",", kinds)} -> {route ?? "none"}";
            if (route is null && !NotThroughTheHelper.ContainsKey(card.Name))
                unrouted.Add($"{card.Name} ({string.Join(",", kinds)})");
        }

        unrouted.Should().BeEmpty(
            "every implemented card asking for a payment during resolution pays through ResolutionPayment (CR 605.3a); "
            + "wire it, or list it in NotThroughTheHelper with the reason");

        var stale = NotThroughTheHelper.Keys
            .Where(n => !inClass.TryGetValue(n, out var r) || !r.EndsWith("-> none"))
            .ToList();
        stale.Should().BeEmpty("NotThroughTheHelper is shrink-only: remove a card that is now wired or no longer in the class");

        // The inventory as of #3952 (lower bounds: implementing cards grows it).
        inClass.Count.Should().BeGreaterThanOrEqualTo(70);
    }

    [Fact]
    public void NoEngineCode_PaysFromThePoolAlone_ExceptTheClassifiedSites()
    {
        var root = RepoRoot();
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core"), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            var n = 0;
            foreach (var line in File.ReadLines(path))
            {
                var code = line.TrimStart();
                if (code.StartsWith("//")) continue;
                if (Regex.IsMatch(code, @"^(public|private|internal|protected)\b")) continue; // a definition
                n += PoolOnly.Matches(code).Count;
            }
            if (n > 0) found[rel] = n;
        }

        found.Should().BeEquivalentTo(PoolOnlySites.ToDictionary(e => e.Key, e => e.Value.Count),
            "a payment asked during resolution goes through ResolutionPayment, never the pool alone (#3952); "
            + "classify any other pool-only site here with its role");
    }

    [Fact]
    public void EverySeatThatRendersYesNo_AnswersThePaymentQuestionItself()
    {
        var wire = typeof(IPlayerAgent).GetMethod(nameof(IPlayerAgent.ChooseYesNoAsync),
            new[] { typeof(GameContext), typeof(string), typeof(string), typeof(CancellationToken) })!;
        var pay = typeof(IPlayerAgent).GetMethod(nameof(IPlayerAgent.ChooseToPayAsync))!;
        var assemblies = new[] { typeof(IPlayerAgent).Assembly, typeof(GameFacade).Assembly, typeof(Majik.Bot.BotSeat).Assembly };

        var missing = new List<string>();
        foreach (var type in assemblies.SelectMany(SafeTypes)
                     .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IPlayerAgent).IsAssignableFrom(t)))
        {
            var map = type.GetInterfaceMap(typeof(IPlayerAgent));
            bool Declares(MethodInfo m) => map.TargetMethods[Array.IndexOf(map.InterfaceMethods, m)].DeclaringType == type;
            if (Declares(wire) && !Declares(pay)) missing.Add(type.FullName!);
        }

        missing.Should().BeEmpty(
            "a seat that shows yes/no prompts must show the payment question too, not leave it to the intent default");
    }

    private static List<string> KindsOf(string oracle)
    {
        var t = oracle.ToLowerInvariant();
        var kinds = new List<string>();
        foreach (var (kind, pattern) in Wordings)
        {
            foreach (Match m in pattern.Matches(t))
            {
                var open = t.LastIndexOf('(', m.Index);
                if (kind != "ward" && open >= 0 && open > t.LastIndexOf(')', m.Index)) continue; // reminder text
                if (kind == "may-pay")
                {
                    var a = t.LastIndexOf('.', m.Index) + 1;
                    var b = t.IndexOf('.', m.Index + m.Length);
                    if (CastCostSentence.IsMatch(t[a..(b > 0 ? b : t.Length)])) continue;
                }
                kinds.Add(kind);
                break;
            }
        }
        return kinds;
    }

    private static string? RouteOf(string name, Dictionary<string, List<string>> factoryFiles, HashSet<string> jsonOptional)
    {
        if (jsonOptional.Contains(name)) return "card definition (optional mana)";
        if (!factoryFiles.TryGetValue(name, out var files)) return null;
        // A spell whose body is bound at cast time from its oracle text by a
        // bespoke template (Dazzling Denial): the template is part of the card.
        var pascal = Regex.Replace(name, @"[^A-Za-z0-9]", "");
        var template = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Majik.Core", "CardData", "SpellTemplates"),
            pascal + "Template.cs", SearchOption.AllDirectories);
        foreach (var f in files.Concat(template))
        {
            var text = File.ReadAllText(f);
            var hit = Routes.FirstOrDefault(r => text.Contains(r, StringComparison.Ordinal));
            if (hit is not null) return hit;
        }
        return null;
    }

    private static Dictionary<string, List<string>> FactoryFilesByCardName(string root)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var attr = new Regex(@"\[CardName\(""((?:[^""\\]|\\.)*)""\)\]");
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core"), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            foreach (Match m in attr.Matches(File.ReadAllText(path)))
            {
                if (!map.TryGetValue(m.Groups[1].Value, out var list)) map[m.Groups[1].Value] = list = new List<string>();
                list.Add(path);
            }
        }
        return map;
    }

    private static HashSet<string> JsonCardsWithOptionalMana(string root)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Majik.Core", "CardData", "Cards"), "*.json"))
        {
            var text = File.ReadAllText(path);
            if (!text.Contains("\"optionalManaCost\"", StringComparison.Ordinal)) continue;
            var name = Regex.Match(text, @"""name""\s*:\s*""((?:[^""\\]|\\.)*)""").Groups[1].Value;
            if (name.Length > 0) set.Add(name);
        }
        return set;
    }

    private static IEnumerable<Type> SafeTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }
}
