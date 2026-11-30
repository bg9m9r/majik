using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Xunit;
using Xunit.Abstractions;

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
    public void EveryManaAbilityWithACostBeyondTapping_DeclaresIt_AsPrinted()
    {
        var undeclared = new SortedSet<string>(StringComparer.Ordinal);
        var misbound = new SortedSet<string>(StringComparer.Ordinal);
        var unbound = new SortedSet<string>(StringComparer.Ordinal);
        var inventory = new SortedDictionary<string, string>(StringComparer.Ordinal);
        int lines = 0, unbuildable = 0, unparsed = 0;

        foreach (var entity in Repo.Search(null, implementedOnly: false, limit: int.MaxValue))
        {
            var text = entity.OracleText ?? "";
            var costed = CostedManaLine.Matches(text)
                .Where(m => m.Groups["cost"].Value.Trim() != "{T}" && m.Groups["cost"].Value.Contains("{T}")
                    || m.Groups["cost"].Value.Contains("Pay") || ManaSymbol.IsMatch(m.Groups["cost"].Value))
                .Where(m => !m.Groups["cost"].Value.TrimStart().StartsWith('+') && !m.Groups["cost"].Value.TrimStart().StartsWith('−'))
                .ToList();
            if (costed.Count == 0) continue;
            lines += costed.Count;

            ICard card;
            using (CastingRestrictions.PushScope())
            using (ActivatedAbilityRestrictions.PushScope())
            {
                var owner = new Player("Alice");
                var s = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
                try
                {
                    card = DeckCardBuilder.Build(entity.Name, owner, Repo, s.Replacements, s.Effects,
                        s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
                }
                catch
                {
                    unbuildable++;
                    continue;
                }
            }
            var abilities = card.Abilities.OfType<IManaAbility>().ToList();

            foreach (var a in abilities.Where(a => a.HasAdditionalCost && a.ExtraCost is null && !a.CostSacrificesOrDiscards))
                undeclared.Add($"{entity.Name}: {a.ManaGenerated.ToBraceString()}");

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
                using var castingScope = CastingRestrictions.PushScope();
                using var activatedScope = ActivatedAbilityRestrictions.PushScope();
                var owner = new Player("Alice");
                var s = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
                ICard card;
                try
                {
                    card = DeckCardBuilder.Build(entity.Name, owner, Repo, s.Replacements, s.Effects,
                        s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
                }
                catch
                {
                    break;
                }
                var costed = card.Abilities.OfType<IManaAbility>().Where(a => a.ExtraCost?.Mana is { IsZero: false }).ToList();
                if (index >= costed.Count || card is not Permanent perm) break;
                owner.Zones.Battlefield.AddCard(card);
                card.SetZone(Majik.Core.Zones.ZoneType.Battlefield);
                card.SetController(owner);
                if (perm is Creature creature) creature.ClearSummoningSickness();
                else perm.HasSummoningSickness = false;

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
}
