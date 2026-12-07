using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Factories;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #3919 — CR 606.3 / 602.2b: a loyalty ability's targets are chosen as it is
/// activated, so a loyalty ability whose printed text says "target" must
/// declare its target requests (or a divided-damage spec); otherwise the
/// player is never asked and the ability targets nothing. The inventory reads
/// the card data: every implemented card with loyalty lines, each line mapped
/// in order to the built card's loyalty abilities.
/// </summary>
public class LoyaltyTargetsGuardTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();

    private static readonly Regex LoyaltyLine = new(@"(?m)^\s*\[?(?<sign>[+\-−]?)(?<n>\d+|X)\]?:\s*(?<body>[^\n]+)");
    private static readonly Regex Quoted = new("[\"“][^\"”]*[\"”]");
    private static readonly Regex Targets = new(@"\btargets?\b", RegexOptions.IgnoreCase);

    /// <summary>Loyalty abilities whose text says "target" but declare no
    /// target, as "Card|cost". Shrink-only: a fix removes its entry.</summary>
    private static readonly HashSet<string> KnownUntargeted = new(StringComparer.Ordinal)
    {
        // #3978 — the factory builds abilities that are not the printed ones.
        "Wrenn and Realmbreaker|+1",
    };

    /// <summary>The (card, line) pairs of the inventory: the built card's
    /// loyalty abilities in order beside the card data's loyalty lines.</summary>
    public static IEnumerable<(string Card, string Cost, string Text, LoyaltyAbility? Ability)> Inventory()
    {
        foreach (var name in ImplementedCardNames.All.Order(StringComparer.Ordinal))
        {
            var entity = Repo.GetByName(name);
            var text = entity?.OracleText;
            if (string.IsNullOrEmpty(text)) continue;
            // The front face only (a flip planeswalker's back face is bound on transform).
            var front = text.Split("//")[0];
            var lines = LoyaltyLine.Matches(front).ToList();
            if (lines.Count == 0 || !(entity!.TypeLine.Split("//")[0].Contains("Planeswalker"))) continue;

            using var scope = CastingRestrictions.PushScope();
            using var activation = ActivatedAbilityRestrictions.PushScope();
            var owner = new Player("Alice");
            var s = GameServices.Scratch(() => new[] { owner, new Player("Bob") });
            var card = DeckCardBuilder.Build(name, owner, Repo, s.Replacements, s.Effects,
                s.Triggers, s.Zones, s.EventBus, routeThroughNamedFactories: true, services: s);
            var abilities = ((Permanent)card).EffectiveAbilities.OfType<LoyaltyAbility>().ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                var m = lines[i];
                var cost = m.Groups["sign"].Value.Replace('-', '−') + m.Groups["n"].Value;
                yield return (name, cost, m.Groups["body"].Value.Trim(), i < abilities.Count ? abilities[i] : null);
            }
        }
    }

    /// <summary>A reflexive trigger ("When you do, ... target") chooses its
    /// target when the trigger is put on the stack, not as the loyalty
    /// ability is activated (CR 603.12): its text is not the ability's.</summary>
    private static readonly Regex Reflexive = new(@"\bWhen you do\b.*$", RegexOptions.IgnoreCase);

    public static bool SaysTarget(string text) => Targets.IsMatch(Reflexive.Replace(Quoted.Replace(text, ""), ""));

    public static bool DeclaresTarget(LoyaltyAbility? a) =>
        a != null && (a.TargetRequests.Count > 0 || a.DamageDivision != null);

    [Fact]
    public void EveryTargetedLoyaltyAbility_DeclaresItsTargets()
    {
        var all = Inventory().ToList();
        var targeted = all.Where(x => SaysTarget(x.Text)).ToList();
        var missing = targeted.Where(x => !DeclaresTarget(x.Ability)).Select(x => $"{x.Card}|{x.Cost}").ToList();

        output.WriteLine($"CLASS planeswalkers {all.Select(x => x.Card).Distinct().Count()}; loyalty lines {all.Count}; saying target {targeted.Count}; declaring none {missing.Count}; lines with no built ability {all.Count(x => x.Ability == null)}");
        foreach (var x in targeted)
            output.WriteLine($"{(DeclaresTarget(x.Ability) ? "OK  " : "MISS")} {x.Card} {x.Cost}: {x.Text}");

        missing.Except(KnownUntargeted).Should().BeEmpty("CR 606.3 / 602.2b — targets are chosen as the loyalty ability is activated");
        KnownUntargeted.Except(missing).Should().BeEmpty("a fixed ability leaves the shrink-only list");
    }
}
