using FluentAssertions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Layers;
using Majik.Core.Primitives;
using Majik.Core.Effects;
using Majik.Core.Keywords;
using Majik.Core.Zones;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>What an object was before the ability: its power and toughness, and whether it had each keyword the ability grants.</summary>
public sealed record ObjectBefore(int Power, int Toughness, IReadOnlyDictionary<string, bool> Keywords, string Rest)
{
    /// <summary>Whether the object has the keyword now: protection is an ability object that the protection rules read (CR 702.16), the rest are read by name.</summary>
    internal static bool Has(Permanent o, string keyword) =>
        keyword.StartsWith("protection from ", StringComparison.OrdinalIgnoreCase)
            ? o.Abilities.OfType<Majik.Core.Abilities.ProtectionAbility>().Any(p => p.IsCurrentlyActive
                && string.Equals(p.Quality, keyword["protection from ".Length..], StringComparison.OrdinalIgnoreCase))
            : o.HasEffectiveKeyword(keyword);

    /// <summary>What no node of the pilot changes on a permanent: who controls it, its name, colours, types and counters.</summary>
    internal static string RestOf(Permanent o) =>
        $"{o.Controller?.Name}:{o.GetEffectiveName()} colors={string.Join('+', o.GetEffectiveColors().Order())} types={string.Join('+', o.CardTypes.Order())} " +
        $"creature={o.IsEffectivelyCreature()} subtypes={string.Join('+', o.GetEffectiveSubtypes().Order())} supertypes={string.Join('+', o.GetEffectiveSupertypes().Order())} " +
        $"counters={string.Join('+', o.Counters.All.Where(c => c.Value > 0).Select(c => $"{c.Value} {c.Key}").Order(StringComparer.Ordinal))}";

    internal static ObjectBefore Of(Permanent o, IEnumerable<string> keywords) =>
        new(o.GetEffectivePower(), o.GetEffectiveToughness(), keywords.Distinct().ToDictionary(k => k, k => Has(o, k)), RestOf(o));
}

public sealed partial class AbilityRun
{
    /// <summary>The names of the keywords the tree grants.</summary>
    private IEnumerable<string> Granted => Vocabulary.Concat(_steps.Select(s => s.Effect).OfType<EffectDef.GrantKeywords>().SelectMany(g => g.Keywords).Select(k => k.Name))
        .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The keywords the pilot's grant can name: every object is watched for each, so one the tree did not name is a keyword gained that it did not give.</summary>
    private static readonly string[] Vocabulary =
    [
        "Flying", "First strike", "Double strike", "Deathtouch", "Haste", "Hexproof", "Indestructible", "Lifelink", "Menace", "Reach", "Trample",
        "Vigilance", "Shroud", "Fear", "Intimidate", "Defender", "Shadow", "Infect", "Wither", "Islandwalk", "Swampwalk", "Forestwalk", "Mountainwalk",
        "Plainswalk", "Protection from red", "Protection from white", "Protection from black", "Protection from blue", "Protection from green",
    ];

    private static int Eval(QuantityDef quantity, int x) => quantity switch
    {
        QuantityDef.Fixed f => f.Value,
        QuantityDef.Negated n => -Eval(n.Inner, x),
        QuantityDef.X => x,
        _ => throw new InvalidOperationException($"{quantity.GetType().Name} is no number the pilot proves."),
    };

    /// <summary>What must be true once the ability has happened, from the tree and the traits of the objects: each cost paid exactly, each
    /// step done to exactly the objects it names, nothing else changed, and the effects ended as the turn ends.</summary>
    public void Check()
    {
        if (_noLegalTarget) return; // refused in Play: nothing was activated
        Violations.Should().BeEmpty("the engine offers what the tree allows, and no more");
        if (_cardName is null)
        {
            var ability = (Majik.Core.Abilities.ActivatedAbility)Ability;
            ability.TargetRequests.Select(request => (request.Description, request.MinTargets, request.MaxTargets)).Should()
                .Equal(_tree.Targets.Select(spec => (spec.Description, spec.Min, spec.Max)),
                    "the target choice carries the printed target and count bounds (CR 601.2c)");
            var label = _tree.FlavorWord;
            if (_occurrence is { Section.Kind: CardText.SectionKind.None } occurrence)
            {
                label = occurrence.Printed;
                if (_tree.MaxSpeed)
                {
                    var grant = Source.AbilitiesOfEveryFace.OfType<ConditionalSelfGrant>()
                        .Should().ContainSingle(g => ReferenceEquals(g.Ability, ability)).Which;
                    grant.Text.Should().Be(occurrence.Printed, "the static grant displays the printed paragraph (CR 702.178a)");
                    label = occurrence.Printed[SpeedRules.MaxSpeedPrefix.Length..];
                }
            }
            ability.Label.Should().Be(label, "the activation displays its own text");
            // Aliases have identical rules meaning under CR 201.5 and 700.7. Check the spelling
            // carried by the materialized ability separately from the payments and game effects below.
            var played = (ActivatedAbilityDef)ability.Definition!;
            ReferencesOf(played).Should().Equal(ReferencesOf(_tree));
        }
        CheckCosts();
        CheckEffects();
        CheckOthers();
    }

    private static IEnumerable<string?> ReferencesOf(ActivatedAbilityDef tree) =>
        PilotReadings.Nodes(tree).Where(n => n is CostDef.SacrificeSelf or Affected.ThisObject or Affected.AttachedHost or DurationDef.Conditional)
            .Select(n => n switch
            {
                CostDef.SacrificeSelf cost => cost.PrintedReference,
                Affected.ThisObject subject => subject.PrintedReference,
                Affected.AttachedHost attached => attached.Attachment.ToString(),
                DurationDef.Conditional duration => duration.SourceWords,
                _ => throw new InvalidOperationException(),
            });

    private ZoneType Gone => Variant == Variant.Replaced ? ZoneType.Exile : ZoneType.Graveyard;

    private void CheckCosts()
    {
        foreach (var plan in _costs)
        {
            switch (plan.Cost)
            {
                case CostDef.Mana:
                    You.ManaPool.IsEmpty.Should().BeTrue($"the mana cost is paid exactly: none is left over (CR 118.3, 602.2b); left {You.ManaPool}");
                    break;
                case CostDef.TapSelf:
                    if (Variant != Variant.SourceLeaves && Source.Zone == ZoneType.Battlefield)
                        Source.IsTapped.Should().BeTrue("{T} is paid by tapping the source (CR 107.5, 602.2b)");
                    break;
                case CostDef.SacrificeSelf:
                    Source.Zone.Should().Be(Gone, "the source is sacrificed as a cost (CR 701.21a)");
                    break;
                case CostDef.Sacrifice sacrifice:
                {
                    if (_cardName is null)
                        Ability.Costs.Select(c => c.Description).Should().Contain($"sacrifice {sacrifice.Noun}", "the cost is told as the card prints it");
                    var matches = _sacrificeMatches[sacrifice];
                    var sacrificed = matches.Where(m => m.Object.Zone != ZoneType.Battlefield).ToList();
                    sacrificed.Should().ContainSingle("exactly one permanent the cost names is sacrificed (CR 701.21a)");
                    sacrificed[0].Object.Zone.Should().Be(Gone);
                    foreach (var (miss, _) in _misses)
                        miss.Zone.Should().Be(ZoneType.Battlefield, $"{miss.Name} is not what the cost names: it is not sacrificed");
                    if (!_costs.Any(c => c.Cost is CostDef.SacrificeSelf) && Variant != Variant.SourceLeaves)
                        Source.Zone.Should().Be(ZoneType.Battlefield, "a cost that says another permanent does not take the source");
                    break;
                }

                case CostDef.Discard:
                    _discarded!.Zone.Should().Be(Gone, "the card is discarded (CR 701.9a)");
                    You.Zones.Hand.GetCards().Should().BeEmpty();
                    break;
            }
        }
    }

    private static DurationDef? DurationOf(EffectDef effect) => effect switch
    {
        EffectDef.ModifyPt pump => pump.Duration,
        EffectDef.GrantKeywords grant => grant.Duration,
        _ => null,
    };

    private bool Holds(DurationDef duration) =>
        duration is not DurationDef.Conditional || Variant != Variant.SourceLeaves;

    private static bool TracksSourceTapped(DurationDef? duration) =>
        duration is DurationDef.Conditional condition
        && condition.Conditions.Any(c => c is { Object: DurationObject.Source, State: DurationState.Tapped });

    private void CheckEffects()
    {
        CheckEffectsAt(Holds, checkDeaths: true);

        Game.Services.Effects.ExpireEndOfTurn();
        CheckEffectsAt(duration => duration is DurationDef.Conditional && Holds(duration));

        if (!_steps.Any(s => TracksSourceTapped(DurationOf(s.Effect)))) return;
        if (Source.Zone == ZoneType.Battlefield && Source.IsTapped)
        {
            if (Variant == Variant.Replaced)
            {
                Source.Counters.Add(CounterType.Stun);
                Fx.Untap(Source).Should().BeFalse("a stun counter replaces the untap (CR 122.1d)");
                CheckEffectsAt(duration => duration is DurationDef.Conditional && Holds(duration));
            }
            Fx.Untap(Source);
        }
        CheckEffectsAt(duration => duration is DurationDef.Conditional && Holds(duration) && !TracksSourceTapped(duration));
        if (Source.Zone == ZoneType.Battlefield) Fx.Tap(Source, You);
        CheckEffectsAt(duration => duration is DurationDef.Conditional && Holds(duration) && !TracksSourceTapped(duration));
    }

    private void CheckEffectsAt(Func<DurationDef, bool> applies, bool checkDeaths = false)
    {
        var deltas = new Dictionary<Permanent, (int Power, int Toughness)>();
        var granted = new Dictionary<Permanent, HashSet<string>>();
        foreach (var step in _steps)
        {
            if (DurationOf(step.Effect) is not { } duration || !applies(duration)) continue;
            switch (step.Effect)
            {
                case EffectDef.ModifyPt pump:
                    foreach (var o in step.Affected)
                    {
                        var (p, t) = deltas.GetValueOrDefault(o);
                        deltas[o] = (p + Eval(pump.Power, X), t + Eval(pump.Toughness, X));
                    }

                    break;
                case EffectDef.GrantKeywords grant:
                    foreach (var o in step.Affected)
                    {
                        if (!granted.TryGetValue(o, out var set)) granted[o] = set = [];
                        foreach (var k in grant.Keywords) set.Add(k.Name);
                    }

                    break;
            }
        }

        // Nothing leaves but what was paid, what the scenario took and a creature whose toughness is 0 (CR 704.5f).
        var paid = _sacrificeMatches.Values.SelectMany(m => m).Select(m => m.Object).Where(o => o.Zone != ZoneType.Battlefield).ToHashSet();
        if (_costs.Any(c => c.Cost is CostDef.SacrificeSelf)) paid.Add(Source);
        foreach (var o in Universe.Select(u => u.Object).Where(o => checkDeaths && !_left.Contains(o) && !paid.Contains(o)))
        {
            var dies = o.IsEffectivelyCreature() && _before[o].Toughness + deltas.GetValueOrDefault(o).Toughness <= 0;
            o.Zone.Should().Be(dies ? Gone : ZoneType.Battlefield, $"{o.Name}: the ability moves nothing");
        }

        var objects = Universe.Concat(_late).Where(u => u.Object.Zone == ZoneType.Battlefield && !_left.Contains(u.Object)).Select(u => u.Object).ToList();
        foreach (var o in objects)
        {
            var before = _before[o];
            var (dp, dt) = deltas.GetValueOrDefault(o);
            // CR 208.3: a permanent that is no creature has no power or toughness to change; the keywords show that it was affected.
            if (!o.IsEffectivelyCreature()) (dp, dt) = (0, 0);
            o.GetEffectivePower().Should().Be(before.Power + dp, $"{o.Name}: power as the ability affects exactly the objects it names");
            o.GetEffectiveToughness().Should().Be(before.Toughness + dt, $"{o.Name}: toughness");
            ObjectBefore.RestOf(o).Should().Be(before.Rest, $"{o.Name}: the ability changes power, toughness and keywords and nothing else");
            foreach (var keyword in Granted)
                ObjectBefore.Has(o, keyword).Should().Be(before.Keywords[keyword] || granted.GetValueOrDefault(o)?.Contains(keyword, StringComparer.OrdinalIgnoreCase) == true,
                    $"{o.Name}: {keyword} is there exactly when the ability gave it");
        }

    }

    // CR 102.3, 800.4 — what a seat has that the ability did not touch is what it had.
    private void CheckOthers()
    {
        var after = Scene.Snapshot();
        // CR 119.4, 107.4f: the only life the ability takes is what its cost says.
        var yours = Game.Players.ToList().IndexOf(You);
        after[yours].Life.Should().Be(_snapshot![yours].Life - LifeLostToPay, "its controller pays what the cost says and no other life");
        after[yours].Library.Should().Be(_snapshot[yours].Library, "its controller draws nothing");
        for (var i = 0; i < after.Seats.Count; i++)
        {
            if (ReferenceEquals(Game.Players[i], You)) continue;
            after[i].Life.Should().Be(_snapshot![i].Life, $"{Game.Players[i].Name}'s life is not touched");
            after[i].Hand.Should().BeEquivalentTo(_snapshot[i].Hand, $"{Game.Players[i].Name}'s hand is not touched");
            after[i].Library.Should().Be(_snapshot[i].Library);
        }
    }
}
