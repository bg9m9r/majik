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
/// <item>The inventory is read from the card data (<see cref="Inventory"/>);
/// <see cref="ResolutionPaymentReachGuardTests"/> casts every implemented card in
/// it in a real game and observes the offer, or lists it.</item>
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

    private const string ItsOwnCost = "a mana ability's or an activated ability's own cost, paid as it is activated";
    private const string CastCost = "a cost paid while casting a spell (CR 601.2g-h)";

    /// <summary>
    /// Every engine call that pays or checks against the floating pool alone,
    /// with its role. None of them is a payment asked during resolution.
    /// </summary>
    private static readonly Dictionary<string, (int Count, string Role)> PoolOnlySites = new(StringComparer.Ordinal)
    {
        ["Majik.Core/Abilities/EquipActivatedAbility.cs"] = (3, ItsOwnCost),
        ["Majik.Core/Abilities/ManaAbility.cs"] = (1, ItsOwnCost),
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
        ["Majik.Core/Costs/ActivationMana.cs"] = (5, "the activation's own mana step (CR 602.2b), the pool check of the shared mana step the resolution payment uses, and the refusal check of an answer naming Phyrexian life pips (#3885): does the floating mana pay the rest"),
        ["Majik.Core/Costs/BuybackAdditionalCost.cs"] = (1, CastCost),
        ["Majik.Core/Costs/DiscardACardOrPayManaAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/EscalateManaAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/KickerAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/ManaColorSubstitutableManaCost.cs"] = (3, CastCost),
        ["Majik.Core/Costs/ManaPaymentResolver.cs"] = (4, "the payment rule itself"),
        ["Majik.Core/Costs/MultikickerAdditionalCost.cs"] = (1, CastCost),
        ["Majik.Core/Costs/OffspringAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/SacrificeCreatureOrPayManaAdditionalCost.cs"] = (2, CastCost),
        ["Majik.Core/Costs/SpliceOntoArcaneCost.cs"] = (2, CastCost),
        ["Majik.Core/Game/AbilityActivationFlow.cs"] = (1, ItsOwnCost),
        ["Majik.Core/Game/SpellCastFlow.cs"] = (1, CastCost),
        ["Majik.Core/Game/TurnDriver.cs"] = (3, CastCost),
        ["Majik.Core/Primitives/ResolutionPayment.cs"] = (2, "the helper itself: the pool check with no seat to ask, and before auto-pay"),
        ["Majik.Core/Keywords/CyclingAbility.cs"] = (1, ItsOwnCost),
        ["Majik.Core/Abilities/ManaAbilityCost.cs"] = (1, ItsOwnCost),
        ["Majik.Core/CardData/OracleManaBinder.cs"] = (2, ItsOwnCost),
        ["Majik.Core/CardData/Factories/ChromaticStarFactory.cs"] = (2, ItsOwnCost),
        ["Majik.Core/Costs/ManaPaymentCostedSources.cs"] = (1, "whether the floating pool already pays a cast cost before auto-pay is asked (#4023; not a payment)"),
        ["Majik.Core/Rules/RulesEngine.cs"] = (1, ItsOwnCost),
    };

    private static readonly Regex PoolOnly = new(
        @"\.PayMana\(|ManaPool\.CanPay\(|ManaPool\.Pay\(|new\s+(?:[\w.]+\.)?ManaCostCost\([^;]*?\)\.(?:CanPay|Pay)\(|SpendablePool\([^;]*?\)\.(?:CanPay|Pay)\(");

    /// <summary>
    /// The class inventory, read from the card data: every implemented card
    /// whose text asks for a payment during resolution, with the wordings it
    /// has. <see cref="ResolutionPaymentReachGuardTests"/> proves each one
    /// reaches the helper in a real game, or lists it.
    /// </summary>
    public static SortedDictionary<string, List<string>> Inventory()
    {
        var inClass = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var card in new EmbeddedCardRepository().Search(null, implementedOnly: true, int.MaxValue))
        {
            var kinds = KindsOf(card.OracleText ?? "");
            if (kinds.Count > 0) inClass[card.Name] = kinds;
        }
        return inClass;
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

    [Theory]
    [InlineData("if (!new ManaCostCost(mana).CanPay(payer)) return false;")]
    [InlineData("if (!new Majik.Core.Costs.ManaCostCost(mana).CanPay(payer)) return false;")]
    [InlineData("payer.PayMana(cost);")]
    [InlineData("var ok = Majik.Core.Mana.ManaPool.CanPay(pool, cost);")]
    public void APoolOnlyPayment_IsRecognised_HoweverItIsQualified(string code) =>
        PoolOnly.IsMatch(code).Should().BeTrue();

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
