using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Xunit;
using Xunit.Abstractions;
using Majik.TestSupport;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #4023 / #3949 — the class guard and inventory. Every card in the pool whose
/// text has a mana ability that costs more than {T} (mana, life, a counter,
/// energy, another permanent, a sacrifice) is built as a deck builds it, and
/// each of its mana abilities with such a cost declares it
/// (<see cref="IManaAbility.ExtraCost"/>, or the sacrifice flag), so the
/// mana prompt's list, auto-pay and the payment can all read it. A line whose
/// cost is mana or life is checked against the text: the abilities that make
/// that line's mana carry exactly that cost (CR 605.1, 107.4e, 119.4).
/// </summary>
[Trait("Category", "Guard")]
public sealed class ManaAbilityCostsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    // "<cost>: Add <mana>." with a cost that is more than {T}.
    private static readonly Regex CostedManaLine = new(
        @"^(?<cost>[^:\r\n""]+?)\s*:\s*Add\s+(?<out>[^.\r\n]+)\.", RegexOptions.Multiline);

    private static readonly Regex ManaSymbol = new(@"\{(?:\d+|[WUBRGC](?:/[WUBRGCP])?)\}");
    private static readonly Regex PayLife = new(@"Pay (?<n>\d+) life", RegexOptions.IgnoreCase);

    /// <summary>Cards whose costed mana line is not bound as printed. The list is
    /// exact and may only shrink.</summary>
    private static readonly HashSet<string> KnownMisbound = new(StringComparer.Ordinal)
    {
    };

    [Fact]
    public void GeneratedManaTokensDeclareTheirActivationAndOutputReads()
    {
        using var game = new TestGame();
        var tokens = PredefinedToken.All.Where(t => t.MakesMana)
            .SelectMany(t => TokenFactory.CreatePredefined(t, game.Alice))
            .Append(TokenFactory.CreateEldraziSpawn(game.Alice))
            .Append(EldraziSkyspawnerFactory.CreateEldraziScionToken(game.Alice));
        foreach (var token in tokens)
        {
            var abilities = token.Abilities.OfType<ManaAbility>();
            abilities.Should().NotBeEmpty().And.OnlyContain(a => !a.HasOpaqueCondition && !a.HasOpaqueOutput,
                "the payment transition must know what each mana ability of {0} reads", token.Name);
        }
    }

    [Fact]
    public void EveryManaAbilityWithACostBeyondTapping_DeclaresIt_AsPrinted()
    {
        var undeclared = new SortedSet<string>(StringComparer.Ordinal);
        var misbound = new SortedSet<string>(StringComparer.Ordinal);
        var unbound = new SortedSet<string>(StringComparer.Ordinal);
        var inventory = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var reads = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var opaqueReads = new SortedSet<string>(StringComparer.Ordinal);
        var callbackOnly = new SortedSet<string>(StringComparer.Ordinal);
        int lines = 0, unbuildable = 0, unparsed = 0;

        foreach (var entity in Repo.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            if (RefreshedCards.IsRefused(entity)) continue;
            var text = entity.OracleText ?? "";
            var costed = CostedManaLine.Matches(text)
                .Where(m => m.Groups["cost"].Value.Trim() != "{T}")
                .Where(m => !m.Groups["cost"].Value.TrimStart().StartsWith('+') && !m.Groups["cost"].Value.TrimStart().StartsWith('−'))
                .ToList();
            lines += costed.Count;

            ICard card;
            using (var game = new TestGame())
            {
                var owner = game.Alice;
                try
                {
                    card = game.Game.CreateCard(owner, entity.Name);
                }
                catch
                {
                    unbuildable++;
                    continue;
                }
            }
            var abilities = card.Abilities.OfType<IManaAbility>().ToList();

            var allFaces = card is Card concrete ? concrete.AbilitiesOfEveryFace.OfType<IManaAbility>() : abilities;
            foreach (var a in allFaces.OfType<ManaAbility>())
            {
                if (a.ConditionRead is { } gate) Record($"Condition / {gate.From}");
                if (a.OutputRead is { } amount) Record($"Output / {amount.From}");
                void Record(string key)
                {
                    if (!reads.TryGetValue(key, out var names)) reads.Add(key, names = new(StringComparer.Ordinal));
                    names.Add(entity.Name);
                }
                if (a.HasOpaqueCondition) opaqueReads.Add($"{entity.Name} | condition");
                if (a.HasOpaqueOutput) opaqueReads.Add($"{entity.Name} | production");
            }
            foreach (var a in allFaces.Where(Majik.Core.Payments.ManaPaymentState.IsOpaque))
            {
                if (a.ExtraCost?.Other is { } note) callbackOnly.Add($"{entity.Name} | {note}");
                else undeclared.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()}");
            }

            foreach (Match line in costed)
            {
                var cost = line.Groups["cost"].Value;
                var outputs = OracleManaBinder.ManaAndTapOutputs(line.Groups["out"].Value);
                if (outputs is null)
                {
                    unparsed++;
                    continue;
                }
                var printedMana = string.Concat(ManaSymbol.Matches(cost).Select(m => m.Value).Where(v => v != "{T}"));
                var printedLife = PayLife.Match(cost) is { Success: true } life ? int.Parse(life.Groups["n"].Value) : 0;
                if (printedMana.Length == 0 && printedLife == 0) continue;
                var expectedMana = printedMana.Length == 0 ? null : ManaCost.Parse(printedMana);
                // The abilities that make this line's mana and are not another,
                // free line of the card ("{T}: Add {C}." beside a filter).
                var matching = abilities.Where(a => outputs.Contains(a.ManaGenerated)).ToList();
                if (matching.Count == 0)
                {
                    // Not bound at all: the card simply lacks the ability (never
                    // free mana). Listed, not a failure of this class.
                    unbound.Add($"{entity.Name}: {cost}: Add {line.Groups["out"].Value}");
                    continue;
                }
                var ok = outputs.All(o => matching.Any(a => a.ManaGenerated == o
                    && Equals(a.ExtraCost?.Mana, expectedMana) && ManaAbilityCosts.LifeCost(a) == printedLife));
                // No ability may make the line's mana free while the text has no free line for it.
                var freeLines = CostedManaLine.Matches(text).Where(m => m.Groups["cost"].Value.Trim() == "{T}")
                    .SelectMany(m => OracleManaBinder.ManaAndTapOutputs(m.Groups["out"].Value) ?? Array.Empty<ManaCost>()).ToList();
                var freeLeak = matching.Any(a => a.ExtraCost is null && !a.HasAdditionalCost && !freeLines.Contains(a.ManaGenerated));
                var entry = $"{cost}: Add {line.Groups["out"].Value} -> " + string.Join(", ", matching.Select(a =>
                    $"{a.ManaGenerated.ToBraceString()}[{a.ExtraCost?.Note ?? (a.HasAdditionalCost ? "undeclared" : "free")}]"));
                inventory[entity.Name] = inventory.TryGetValue(entity.Name, out var prior) ? prior + " | " + entry : entry;
                if (!ok || freeLeak) misbound.Add($"{entity.Name}: {entry}");
            }
        }

        output.WriteLine($"CLASS mana lines costing more than {{T}}: {lines}; cards checked: {inventory.Count}; not buildable alone: {unbuildable}; outputs not a plain list (not checked): {unparsed}; lines with no ability bound: {unbound.Count}");
        foreach (var (name, entry) in inventory) output.WriteLine($"INVENTORY {name}: {entry}");
        foreach (var u in undeclared) output.WriteLine($"UNDECLARED {u}");
        foreach (var m in misbound) output.WriteLine($"MISBOUND {m}");
        foreach (var u in unbound) output.WriteLine($"UNBOUND {u}");

        foreach (var (key, names) in reads)
            output.WriteLine($"READ {key} ({names.Count} cards): {string.Join(" | ", names)}");
        opaqueReads.Should().BeEquivalentTo(new[]
        {
            "Crypt of Agadeem | production",
            "Fellwar Stone | condition", "Helga, Skittish Seer | production", "Marwyn, the Nurturer | production",
            "Reflecting Pool | condition",
        }, "every callback-only mana read is inventoried");
        foreach (var entry in callbackOnly) output.WriteLine($"CALLBACK {entry}");
        callbackOnly.Should().BeEquivalentTo(new[]
        {
            "Arena of Glory | Costs {R} from your mana pool; exerts it",
            "Simian Spirit Guide | Exiles it from your hand",
        }, "every callback-only cost or rider must be accounted for in the planner inventory");
        undeclared.Should().BeEmpty("every mana ability with a cost beyond {T} declares it (ManaAbilityCosts)");
        misbound.Where(m => !KnownMisbound.Contains(m.Split(':')[0])).Should().BeEmpty(
            "the abilities that make a costed line's mana carry exactly its printed mana and life cost");
        KnownMisbound.Where(k => !misbound.Any(m => m.StartsWith(k + ":", StringComparison.Ordinal))).Should().BeEmpty(
            "a fixed card leaves the known list");
    }
    /// <summary>
    /// The declaration is only half of it: activating every mana ability that
    /// declares a mana cost takes exactly that cost from the pool (CR 605.1,
    /// 107.4e: a hybrid pip by one mana). A declared cost whose payer pays
    /// nothing (a filter land that filters for free) fails here.
    /// </summary>
    [Fact]
    public void EveryDeclaredManaCost_IsTakenFromThePool_WhenTheAbilityIsActivated()
    {
        var wrong = new SortedSet<string>(StringComparer.Ordinal);
        var checkedAbilities = 0;
        foreach (var entity in Repo.Search(null, implementedOnly: true, limit: int.MaxValue))
        {
            // A fresh card for each ability: one that sacrifices its source
            // (Chromatic Star) leaves the others unusable.
            for (var index = 0; ; index++)
            {
                using var game = new TestGame();
                var owner = game.Alice;
                ICard card;
                try
                {
                    card = game.Game.CreateCard(owner, entity.Name);
                }
                catch
                {
                    break;
                }
                var costed = card.Abilities.OfType<IManaAbility>().Where(a => a.ExtraCost?.Mana is { IsZero: false }).ToList();
                if (index >= costed.Count || card is not Permanent perm) break;
                game.Place(owner, perm); // untapped and not summoning sick

                var a = costed[index];
                owner.AddManaToPool(ManaCost.Parse("{3}{W}{W}{U}{U}{B}{B}{R}{R}{G}{G}{C}{C}"));
                var before = owner.ManaPool.Total;
                var cost = a.ExtraCost!.Mana!;
                if (!a.CanActivate())
                {
                    wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} cannot be activated with {cost.ToBraceString()} floating");
                    continue;
                }
                a.Activate();
                checkedAbilities++;
                var paid = before - owner.ManaPool.Total;
                if (paid != cost.CheapestTotal)
                    wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} declares {cost.ToBraceString()} but took {paid} mana");
            }
        }
        output.WriteLine($"mana abilities with a declared mana cost, activated: {checkedAbilities}");
        foreach (var w in wrong) output.WriteLine($"WRONG {w}");
        checkedAbilities.Should().BeGreaterThan(20);
        wrong.Should().BeEmpty("a declared mana cost is paid from the pool by the ability that declares it");
    }

    /// <summary>
    /// #4492 — CR 601.2h, 602.2b, 605.3, 732.1: a mana cost that is not paid
    /// reverses the activation. For every mana ability that declares a mana
    /// cost, the payment is refused (a player who has lost pays nothing, though
    /// the pool still holds the mana, so the activation check lets it through):
    /// activating throws and changes nothing. A payer that ignores the refusal
    /// and goes on to tap, sacrifice, draw or add mana fails here.
    /// </summary>
    [Fact]
    public void ARefusedManaCost_AbortsTheActivation_WithNothingChanged()
    {
        var wrong = new SortedSet<string>(StringComparer.Ordinal);
        var checkedAbilities = 0;
        foreach (var entity in Repo.Search(null, implementedOnly: true, limit: int.MaxValue))
        {
            for (var index = 0; ; index++)
            {
                using var game = new TestGame();
                var owner = game.Alice;
                ICard card;
                try
                {
                    card = game.Game.CreateCard(owner, entity.Name);
                }
                catch
                {
                    break;
                }
                var costed = card.Abilities.OfType<IManaAbility>().Where(a => a.ExtraCost?.Mana is { IsZero: false }).ToList();
                if (index >= costed.Count || card is not Permanent perm) break;
                game.Place(owner, perm); // untapped and not summoning sick
                game.Place(owner, new Land("Wastes"), Majik.Core.Zones.ZoneType.Library);
                owner.AddManaToPool(ManaCost.Parse("{3}{W}{W}{U}{U}{B}{B}{R}{R}{G}{G}{C}{C}"));
                owner.MarkLost();

                var a = costed[index];
                var before = State();
                var threw = false;
                try { a.Activate(); }
                catch (InvalidOperationException) { threw = true; }
                checkedAbilities++;
                if (!threw) wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} made its mana without being paid for");
                else if (State() != before) wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} changed {before} to {State()}");

                (int Pool, bool Tapped, Majik.Core.Zones.ZoneType Zone, int Hand, int Library, int Life) State() =>
                    (owner.ManaPool.Total, perm.IsTapped, perm.Zone, owner.Zones.Hand.GetCards().Count(),
                        owner.Zones.Library.GetCards().Count(), owner.LifeTotal);
            }
        }
        output.WriteLine($"mana abilities with a declared mana cost, refused: {checkedAbilities}");
        foreach (var w in wrong) output.WriteLine($"WRONG {w}");
        checkedAbilities.Should().BeGreaterThan(20);
        wrong.Should().BeEmpty("an unpaid cost reverses the activation (CR 601.2h, 732.1)");
    }

    /// <summary>
    /// #4094 — the class guard for restricted mana: mana that may be spent
    /// only on a spell never pays a mana ability's cost (CR 106.4, 106.6,
    /// 605.3a). For every mana ability that declares a mana cost: with only
    /// such mana floating it cannot be activated; with unrestricted mana
    /// floating as well, activating it takes its cost from that mana and
    /// leaves the restricted mana in the pool. A payer that charges the pool
    /// without the restriction, or a check that counts the spell's mana,
    /// fails here.
    /// </summary>
    [Fact]
    public void ManaRestrictedToASpell_NeverPaysAManaAbilitysCost()
    {
        var spellOnly = new Majik.Core.Mana.SpendRestriction("creature spell", _ => true);
        var all = ManaCost.Parse("{W}{W}{U}{U}{B}{B}{R}{R}{G}{G}{C}{C}{C}{C}{C}");
        var wrong = new SortedSet<string>(StringComparer.Ordinal);
        var checkedAbilities = 0;
        foreach (var entity in Repo.Search(null, implementedOnly: true, limit: int.MaxValue))
        {
            for (var index = 0; ; index++)
            {
                using var game = new TestGame();
                if (!Built(game, entity.Name, index, out var card, out var a, out var owner)) break;
                var cost = a!.ExtraCost!.Mana!;
                owner!.AddManaToPool(all, restriction: spellOnly);
                if (a.CanActivate())
                {
                    wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} can be activated with only mana restricted to a spell floating");
                    continue;
                }

                // A fresh card: the same mana restricted to a spell, and unrestricted mana too.
                using var second = new TestGame();
                Built(second, entity.Name, index, out card, out a, out owner);
                owner!.AddManaToPool(all, restriction: spellOnly);
                owner!.AddManaToPool(all);
                var restrictedBefore = owner!.SpendablePool(Majik.Core.Mana.ManaSpendContext.None);
                if (!a!.CanActivate())
                {
                    wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} cannot be activated with unrestricted mana floating");
                    continue;
                }
                var totalBefore = owner.ManaPool.Total;
                a.Activate();
                checkedAbilities++;
                var unrestrictedTaken = restrictedBefore.Total - owner.SpendablePool(Majik.Core.Mana.ManaSpendContext.None).Total;
                var taken = totalBefore - owner.ManaPool.Total;
                if (taken != cost.CheapestTotal || unrestrictedTaken != taken)
                    wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} took {taken} mana, {taken - unrestrictedTaken} of it restricted to a spell");

                // A generic cost, with restricted {W} floating beside unrestricted
                // {G}: an unscoped payment spends {W} first for generic
                // (ManaPool.PayPlain's order), so only the scope keeps it.
                if (!System.Text.RegularExpressions.Regex.IsMatch(cost.ToBraceString(), @"^\{\d+\}$")) continue;
                using var third = new TestGame();
                Built(third, entity.Name, index, out card, out a, out owner);
                var n = cost.CheapestTotal;
                owner!.AddManaToPool(ManaCost.Parse(string.Concat(Enumerable.Repeat("{W}", n))), restriction: spellOnly);
                owner!.AddManaToPool(ManaCost.Parse(string.Concat(Enumerable.Repeat("{G}", n))));
                a!.Activate();
                var restrictedLeft = owner!.ManaPool.Total - owner.SpendablePool(Majik.Core.Mana.ManaSpendContext.None).Total;
                if (restrictedLeft < n)
                    wrong.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()} spent {n - restrictedLeft} restricted {{W}} on its generic cost");
            }
        }
        output.WriteLine($"mana abilities with a declared mana cost, activated: {checkedAbilities}");
        foreach (var w in wrong) output.WriteLine($"WRONG {w}");
        checkedAbilities.Should().BeGreaterThan(20);
        wrong.Should().BeEmpty("mana restricted to a spell may not be spent on a mana ability's cost (CR 106.4)");

        static bool Built(TestGame game, string name, int index, out ICard? card, out IManaAbility? ability, out Player? owner)
        {
            card = null; ability = null;
            owner = game.Alice;
            try
            {
                card = game.Game.CreateCard(owner, name);
            }
            catch
            {
                return false;
            }
            var costed = card.Abilities.OfType<IManaAbility>().Where(a => a.ExtraCost?.Mana is { IsZero: false }).ToList();
            if (index >= costed.Count || card is not Permanent perm) return false;
            game.Place(owner, perm); // untapped and not summoning sick
            ability = costed[index];
            return true;
        }
    }
}
