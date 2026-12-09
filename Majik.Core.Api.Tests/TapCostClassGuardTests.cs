using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Keywords;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #4485 — the class guard for costs that tap untapped permanents the player
/// chooses: every card in the pool that prints crew or saddle, and every
/// implemented card with another such cost, is offered at a priority prompt when
/// the cost can be paid and not offered when it cannot.
/// </summary>
[Trait("Category", "Guard")]
public sealed class TapCostClassGuardTests
{
    private static readonly EmbeddedCardRepository Repo = new();

    // Not implemented cards the keyword is not bound on:
    // Unlicensed Hearse — its power and toughness are a characteristic-defining
    // ability the engine does not have, so there is nothing to crew it into.
    // Luxurious Locomotive — "Crew 1. Activate only once each turn."
    private static readonly HashSet<string> Unbound = ["Unlicensed Hearse", "Luxurious Locomotive"];

    private static IEnumerable<(string Name, string Keyword, int Number, CardEntity Entity)> CrewAndSaddleCards() =>
        from entity in Repo.Search(null, implementedOnly: false, int.MaxValue)
        let match = Regex.Match(entity.OracleText ?? "", @"^(Crew|Saddle) (\d+)\b", RegexOptions.Multiline)
        // A row a data refresh added with no definition is refused: no game uses it.
        where match.Success && (entity.JoinedPool is null || CardImplementation.IsImplementedInFull(entity.Name, out _))
        select (entity.Name, match.Groups[1].Value, int.Parse(match.Groups[2].Value), entity);

    private static Func<PromptDto, GameCommand?> InMain(LiveTable t, params Func<PromptDto, GameCommand?>[] steps)
    {
        var next = 0;
        return p =>
        {
            if (next >= steps.Length || !t.AliceTurn || !t.IsMain || t.StackCount > 0
                || t.Facade.LiveStack.BeingCast.Count > 0) return null;
            return steps[next++](p);
        };
    }

    [Fact]
    public async Task Rule702_122_702_171_EveryVehicleAndMountIsOfferedWhenPayable_AndResolves()
    {
        var failures = new List<string>();
        var cards = CrewAndSaddleCards().Where(c => !Unbound.Contains(c.Name)).ToList();
        cards.Should().HaveCountGreaterThan(150, "the pool has Vehicles and Mounts");

        foreach (var (name, keyword, number, entity) in cards)
        {
            var label = $"{keyword} {number}";

            // Unpayable: one power short.
            var shortTable = LiveTable.Create(
                new Seat(Battlefield: [name, .. Enumerable.Repeat("Memnite", number - 1)]), new Seat());
            var shortCard = (Permanent)shortTable.In(shortTable.Alice, ZoneType.Battlefield, name);
            var shortAbility = shortCard.Abilities.OfType<ActivatedAbility>().FirstOrDefault(a => a.Label == label);
            if (shortAbility is null) { failures.Add($"{name}: no {label} ability"); continue; }
            var offeredShort = false;
            await shortTable.RunAsync(InMain(shortTable, p =>
            {
                offeredShort = Offers(p, shortCard, shortAbility);
                return null;
            }));
            if (offeredShort) failures.Add($"{name}: {label} offered with {number - 1} power");

            // Payable: activate it and see what it became.
            var t = LiveTable.Create(new Seat(Battlefield: [name, "Craw Wurm", "Craw Wurm"]), new Seat());
            var card = (Permanent)t.In(t.Alice, ZoneType.Battlefield, name);
            // A position's permanents are placed, not entered: a printed 0/0
            // that enters with counters needs one to stay.
            if (entity.Toughness == "0") card.Counters.Add(CounterType.PlusOnePlusOne, 1);
            var ability = card.Abilities.OfType<ActivatedAbility>().First(a => a.Label == label);
            var offered = false;
            string? outcome = null;
            await t.RunAsync(InMain(t,
                p =>
                {
                    offered = Offers(p, card, ability);
                    return offered ? new ActivateAbilityCommand(card.InstanceId, ability.Id) : null;
                },
                _ =>
                {
                    if (t.Alice.Zones.Battlefield.GetCards().Count(c => c is Permanent { IsTapped: true }) == 0)
                        outcome = "nothing was tapped";
                    else if (keyword == "Saddle")
                        outcome = CrewAndSaddle.IsSaddled(card) ? null : "not saddled";
                    else if (!t.Facade.ContinuousEffects.EffectiveTypes(card).Contains(CardType.Creature))
                        outcome = "not a creature";
                    else if (int.TryParse(entity.Power, out var power) && card.GetEffectivePower() != power)
                        outcome = $"power {card.GetEffectivePower()}, printed {power}";
                    return null;
                }));
            if (!offered) failures.Add($"{name}: {label} not offered with 12 power");
            else if (outcome is not null) failures.Add($"{name}: {outcome}");
            failures.AddRange(t.Problems.Select(x => $"{name}: {x}"));
        }

        failures.Should().BeEmpty();
    }

    private static bool Offers(PromptDto p, Permanent card, ActivatedAbility ability) =>
        p.LegalActions!.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == ability.Id);

    /// <summary>A card with another tap cost: a board on which it can be paid,
    /// and one on which it is one permanent short.</summary>
    private sealed record TapCard(string Name, string[] Payable, string[] Short);

    private static readonly TapCard[] Activated =
    [
        new("Ghirapur Aether Grid", ["Memnite", "Memnite"], ["Memnite"]),
        new("Persistent Petitioners", ["Persistent Petitioners", "Persistent Petitioners", "Persistent Petitioners"],
            ["Persistent Petitioners", "Persistent Petitioners"]),
        new("Shacklegeist", ["Shacklegeist"], []),
        new("Tyvar, the Pummeler", ["Memnite"], []),
        new("Warden of the Inner Sky", ["Memnite", "Memnite"], ["Memnite"]),
        new("Whirler Rogue", ["Memnite", "Memnite"], ["Memnite"]),
    ];

    // Mana abilities are listed once per permanent, so these are read off the
    // ability itself.
    private static readonly TapCard[] Mana =
    [
        new("Springleaf Drum", ["Memnite"], []),
        new("Holdout Settlement", ["Memnite"], []),
        new("Survivors' Encampment", ["Memnite"], []),
        new("Heritage Druid", ["Llanowar Elves", "Llanowar Elves"], ["Llanowar Elves"]),
        new("Urza, Lord High Artificer", ["Memnite"], []),
    ];

    // Tap costs paid to cast a spell; proven in their own real-game tests.
    private static readonly HashSet<string> SpellCosts = ["Battle Screech"];

    [Fact]
    public void EveryImplementedCardWithATapCostIsListed()
    {
        var found = Repo.Search(null, implementedOnly: true, int.MaxValue)
            .Where(c => (c.OracleText ?? "").Split('\n').Any(IsTapCostLine))
            .Select(c => c.Name)
            .ToList();

        found.Except(Activated.Concat(Mana).Select(c => c.Name)).Except(SpellCosts).Should().BeEmpty(
            "a new card that taps untapped permanents as a cost is added to this guard");
    }

    private static bool IsTapCostLine(string line)
    {
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        var cost = colon >= 0 ? line[..colon]
            : line.StartsWith("Flashback", StringComparison.Ordinal)
              || line.StartsWith("As an additional cost", StringComparison.Ordinal) ? line : "";
        return Regex.IsMatch(cost, @"\btap (an?|another|two|three|four|five|x|any number of) (other )?untapped\b",
            RegexOptions.IgnoreCase);
    }

    [Fact]
    public async Task EveryActivatedTapCostIsOfferedOnlyWhenItCanBePaid()
    {
        var failures = new List<string>();
        foreach (var card in Activated)
        {
            foreach (var (board, expected) in new[] { (card.Payable, true), (card.Short, false) })
            {
                var t = Table(card.Name, board);
                var source = (Permanent)t.In(t.Alice, ZoneType.Battlefield, card.Name);
                var ids = source.Abilities.OfType<ActivatedAbility>()
                    .Where(a => a.Costs.OfType<ITapChoiceCost>().Any())
                    .Select(a => a.Id)
                    .ToHashSet();
                bool? offered = null;
                await t.RunAsync(InMain(t, p =>
                {
                    offered = p.LegalActions!.ActivatableAbilities.Any(a =>
                        a.PermanentInstanceId == source.InstanceId && ids.Contains(a.AbilityId));
                    return null;
                }));
                if (offered != expected)
                    failures.Add($"{card.Name}: offered={offered} with [{string.Join(", ", board)}]");
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task EveryManaAbilityTapCostCanBeActivatedOnlyWhenItCanBePaid()
    {
        var failures = new List<string>();
        foreach (var card in Mana)
        {
            foreach (var (board, expected) in new[] { (card.Payable, true), (card.Short, false) })
            {
                var t = Table(card.Name, board);
                var source = (Permanent)t.In(t.Alice, ZoneType.Battlefield, card.Name);
                bool? usable = null;
                await t.RunAsync(InMain(t, _ =>
                {
                    usable = source.Abilities.OfType<ManaAbility>()
                        .Any(a => a.ExtraCost?.Other?.StartsWith("Taps", StringComparison.Ordinal) == true && a.CanActivate());
                    return null;
                }));
                if (usable != expected)
                    failures.Add($"{card.Name}: usable={usable} with [{string.Join(", ", board)}]");
            }
        }

        failures.Should().BeEmpty();
    }

    private static LiveTable Table(string card, string[] board) =>
        LiveTable.Create(new Seat(Battlefield: [card, .. board]), new Seat(Battlefield: ["Grizzly Bears"]));
}
