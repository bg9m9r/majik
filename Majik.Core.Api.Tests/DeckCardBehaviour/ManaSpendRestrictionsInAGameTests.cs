using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.Zones;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #4259 — mana whose source prints "Spend this mana only …" is spent only as
/// printed, for every source (CR 106.4, 106.6). The class: every playable card in
/// the pool with a restricted mana line. Its mana carries the line's restriction
/// (<see cref="PrintedSpendRestriction"/>) and the payment resolver withholds it
/// from anything else. Real games through <see cref="GameFacade"/>, deck-built
/// cards, a scripted seat.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class ManaSpendRestrictionsInAGameTests(ITestOutputHelper output)
{
    private static readonly EmbeddedCardRepository Repo = new();
    private static readonly Regex RestrictedLine = new(@"Spend this mana only", RegexOptions.IgnoreCase);

    /// <summary>
    /// One probe per source: the source (and what it needs) alone with a spell its
    /// restricted mana must not pay for; where a cheap one exists, a spell it may
    /// pay for, which is cast with that mana.
    /// </summary>
    public sealed record Probe(string[] Battlefield, string Forbidden, string[]? AllowedBattlefield = null, string? Allowed = null);

    public static readonly IReadOnlyDictionary<string, Probe> Probes = new Dictionary<string, Probe>(StringComparer.Ordinal)
    {
        // "a multicolored spell": not a colourless or a one-coloured spell.
        ["Pillar of the Paruns"] = new(["Pillar of the Paruns"], "Chromatic Star", ["Pillar of the Paruns", "Pillar of the Paruns"], "Lightning Helix"),
        // "artifact spells": its {C}{C}{C} pays no creature spell that is not one.
        ["Mishra's Workshop"] = new(["Mishra's Workshop"], "Matter Reshaper", ["Mishra's Workshop"], "Mind Stone"),
        ["Ancient Ziggurat"] = new(["Ancient Ziggurat"], "Shock", ["Ancient Ziggurat"], "Goblin Guide"),
        // Its {C} pays no {R}; its coloured mana pays a creature spell.
        ["Cavern of Souls"] = new(["Cavern of Souls"], "Shock", ["Cavern of Souls"], "Goblin Guide"),
        // Its {C}{C} pays only a colourless Eldrazi spell; its {C} alone is one short.
        ["Eldrazi Temple"] = new(["Eldrazi Temple"], "Mind Stone", ["Eldrazi Temple", "Wastes"], "Matter Reshaper"),
        ["Great Hall of the Biblioplex"] = new(["Great Hall of the Biblioplex"], "Goblin Guide", ["Great Hall of the Biblioplex"], "Shock"),
        ["Plaza of Heroes"] = new(["Plaza of Heroes"], "Goblin Guide", ["Plaza of Heroes"], "Isamaru, Hound of Konda"),
        // Its {C} and a Wastes make two, but Raise the Alarm's {W} needs the restricted {W}.
        ["Lupinflower Village"] = new(["Lupinflower Village", "Wastes"], "Raise the Alarm", ["Lupinflower Village"], "Thraben Inspector"),
        // An artifact built from its card definition (JSON): the same reading.
        ["Pillar of Origins"] = new(["Pillar of Origins"], "Shock", ["Pillar of Origins"], "Goblin Guide"),
        ["Unclaimed Territory"] = new(["Unclaimed Territory"], "Shock", ["Unclaimed Territory"], "Goblin Guide"),
        ["Secluded Courtyard"] = new(["Secluded Courtyard"], "Shock", ["Secluded Courtyard"], "Goblin Guide"),
        // Two mana of the chosen colour for land abilities only; its other line makes one.
        ["Sunken Citadel"] = new(["Sunken Citadel"], "Mind Stone"),
        // The Island's own {U} falls one short. Snowfall's bonus pays only cumulative upkeep.
        ["Snowfall"] = new(["Snowfall", "Snow-Covered Island"], "Mind Stone"),
        // Five Forests and the Castle make six unrestricted; Karn needs the six {G}.
        ["Castle Garenbrig"] = new(["Castle Garenbrig", "Forest", "Forest", "Forest", "Forest", "Forest"], "Karn Liberated",
            ["Castle Garenbrig", "Forest", "Forest", "Forest", "Forest"], "Primeval Titan"),
        ["Delighted Halfling"] = new(["Delighted Halfling"], "Shock", ["Delighted Halfling"], "Isamaru, Hound of Konda"),
        // Power 1: one mana, for a creature spell with mana value 4 or more or {X}.
        ["Helga, Skittish Seer"] = new(["Helga, Skittish Seer"], "Goblin Guide"),
    };

    /// <summary>
    /// Shrink-only: playable sources whose restriction is not yet honoured in a
    /// game, with the item that fixes each. Empty: every source is enforced.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    /// <summary>Every implemented card in the pool whose text has a restricted
    /// mana line. (A land with no factory is built from its text by the same
    /// binder; its restricted mana carries the sentence when it is read and pays
    /// for nothing when it is not, #4156 decides whether such lands are playable.)</summary>
    public static IReadOnlyList<string> Inventory() =>
        Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => e.OracleText is { } t && RestrictedLine.IsMatch(t))
            .Where(e => e.IsImplemented)
            .Select(e => e.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void EveryPlayableRestrictedSource_HasAProbe_OrIsKnown()
    {
        var inventory = Inventory();
        output.WriteLine($"{inventory.Count} playable sources with restricted mana: {string.Join(", ", inventory)}");
        inventory.Where(n => !Probes.ContainsKey(n) && !Known.ContainsKey(n))
            .Should().BeEmpty("a new source of restricted mana needs a real-game probe (or a Known entry citing its item)");
        Probes.Keys.Should().BeSubsetOf(inventory, "a probe names a source in the class");
        Known.Keys.Should().BeSubsetOf(inventory, "the Known list is shrink-only");
    }

    public static TheoryData<string> Sources()
    {
        var data = new TheoryData<string>();
        foreach (var name in Inventory()) data.Add(name);
        return data;
    }

    /// <summary>
    /// The deck path builds the source with its restriction on the mana of every
    /// restricted line, read from the printed sentence (or its factory's own).
    /// </summary>
    [Theory]
    [MemberData(nameof(Sources))]
    public void TheSourceBuiltForAGame_RestrictsTheManaOfItsRestrictedLines(string name)
    {
        if (Known.ContainsKey(name)) return;
        var entity = Repo.GetByName(name)!;
        var facade = GameFacade.Create("Alice", "Bob",
            new List<ICard> { DeckCardShellBuilder.Build(entity) }
                .Concat(Enumerable.Range(0, 39).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!))).ToList(),
            Enumerable.Range(0, 40).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Island")!)).ToList(),
            cardRepo: Repo);
        var card = facade.Alice.Zones.Library.GetCards().Single(c => c.Name == name);
        var mana = card.Abilities.OfType<ManaAbility>().ToList();
        output.WriteLine(string.Join("; ", mana.Select(a => $"{a.ManaGenerated}: {a.SpendRestriction?.Description ?? "-"}")));

        var restricted = mana.Select(a => a.SpendRestriction)
            .Concat(card.Abilities.OfType<TriggeredManaAbility>().Select(a => a.SpendRestriction))
            .OfType<SpendRestriction>().ToList();
        restricted.Should().NotBeEmpty($"{name}'s restricted line makes restricted mana (CR 106.4)");
        restricted.Should().NotContain(r => r.Description.StartsWith("nothing the engine can check"),
            "every implemented source's sentence is read");

        // A card whose every mana line is restricted makes no unrestricted mana.
        var otherLines = entity.OracleText!.Split('\n').Where(l => !RestrictedLine.IsMatch(l));
        if (mana.Count > 0 && !otherLines.Any(l => Regex.IsMatch(l, @":\s*Add\b", RegexOptions.IgnoreCase)))
            mana.Should().OnlyContain(a => a.SpendRestriction != null, $"all of {name}'s mana is restricted");
    }

    private static readonly Regex ManaRiderLine = new(
        @"Add [^\n]*(?:mana|\{[A-Z0-9]\})[^\n]*\b(?:spent|Spend)\b[^\n]*can't be countered", RegexOptions.IgnoreCase);

    /// <summary>#4299 — every implemented card whose mana line makes the spell it pays for
    /// uncounterable (CR 701.5b): Boseiju, Cavern of Souls, Delighted Halfling.</summary>
    public static IReadOnlyList<string> RiderNames() =>
        Repo.Search(null, implementedOnly: false, limit: int.MaxValue)
            .Where(e => e.IsImplemented && e.OracleText is { } t && ManaRiderLine.IsMatch(t))
            .Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    public static TheoryData<string> RiderSources()
    {
        var data = new TheoryData<string>();
        foreach (var name in RiderNames()) data.Add(name);
        return data;
    }

    [Fact]
    public void TheUncounterableManaRiderClass_IsTheKnownThree()
    {
        RiderNames().Should().BeEquivalentTo(
            ["Boseiju, Who Shelters All", "Cavern of Souls", "Delighted Halfling"],
            "a new source of mana that makes its spell uncounterable joins this list and the theory below");
    }

    /// <summary>The rider reaches the mana, whichever path builds the source.</summary>
    [Theory]
    [MemberData(nameof(RiderSources))]
    public void TheSourceBuiltForAGame_StampsTheSpellItPaysFor_WithItsRider(string name)
    {
        var entity = Repo.GetByName(name)!;
        var facade = GameFacade.Create("Alice", "Bob",
            new List<ICard> { DeckCardShellBuilder.Build(entity) }
                .Concat(Enumerable.Range(0, 39).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Wastes")!))).ToList(),
            Enumerable.Range(0, 40).Select(_ => DeckCardShellBuilder.Build(Repo.GetByName("Island")!)).ToList(),
            cardRepo: Repo);
        var card = facade.Alice.Zones.Library.GetCards().Single(c => c.Name == name);
        var riders = card.Abilities.OfType<ManaAbility>().Where(a => a.Rider is not null).ToList();
        riders.Should().NotBeEmpty($"{name}'s mana makes the spell it pays for uncounterable");
        // Every mana line that prints the rider is a restricted or conditioned line; its unrestricted {C} has none.
        riders.Count(a => a.SpendRestriction is not null).Should().Be(name == "Boseiju, Who Shelters All" ? 0 : riders.Count,
            "the rider rides only on the restricted lines' mana");
    }

    public static TheoryData<string> ProbedSources()
    {
        var data = new TheoryData<string>();
        foreach (var name in Probes.Keys) data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(ProbedSources))]
    public async Task TheRestrictedSourceAlone_DoesNotPayForASpellItsSentenceExcludes(string source)
    {
        var probe = Probes[source];
        var t = LiveTable.Create(
            new Seat(Hand: [probe.Forbidden], Battlefield: probe.Battlefield, Library: ["Island", "Island", "Island"]),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, probe.Forbidden);
        var permanent = (Permanent)t.In(t.Alice, ZoneType.Battlefield, source);
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(spell.InstanceId);
            return new CastSpellCommand(spell.InstanceId, Array.Empty<Guid>(), null, null);
        }, maxTurns: 1);
        foreach (var problem in t.Problems) output.WriteLine(problem);

        offered.Should().BeFalse($"{source}'s mana may not be spent on {probe.Forbidden} (CR 106.4, 106.6)");
        spell.Zone.Should().Be(ZoneType.Hand);
        permanent.IsTapped.Should().BeFalse("a refused cast taps nothing");
    }

    public static TheoryData<string> AllowedProbes()
    {
        var data = new TheoryData<string>();
        foreach (var (name, probe) in Probes)
            if (probe.Allowed is not null) data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllowedProbes))]
    public async Task TheRestrictedSource_PaysForASpellItsSentenceNames(string source)
    {
        var probe = Probes[source];
        var t = LiveTable.Create(
            new Seat(Hand: [probe.Allowed!], Battlefield: probe.AllowedBattlefield!, Library: ["Island", "Island", "Island"]),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, probe.Allowed!);
        var permanent = (Permanent)t.In(t.Alice, ZoneType.Battlefield, source);
        t.PreferTargets.Add(t.Bob.Id);
        bool? offered = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            offered = p.LegalActions?.CastableCardIds.Contains(spell.InstanceId);
            return new CastSpellCommand(spell.InstanceId, Array.Empty<Guid>(), null, null);
        }, maxTurns: 1);
        foreach (var problem in t.Problems) output.WriteLine(problem);

        offered.Should().BeTrue($"{source}'s mana may be spent on {probe.Allowed}");
        spell.Zone.Should().NotBe(ZoneType.Hand, $"{probe.Allowed} was cast: {string.Join("; ", t.Problems)}");
        permanent.IsTapped.Should().BeTrue($"{source}'s mana paid for it");
    }

    [Fact]
    public async Task PillarOfTheParuns_PaysForAMulticoloredSpell_NotAColorlessOne()
    {
        // The reported case (#4259): two Pillars, Mind Stone and Lightning Helix
        // in hand. Mind Stone is colourless, so not offered; Helix (red and white)
        // is cast with the Pillars' mana (CR 105.4, 106.4).
        var t = LiveTable.Create(
            new Seat(Hand: ["Mind Stone", "Lightning Helix"], Battlefield: ["Pillar of the Paruns", "Pillar of the Paruns"],
                Library: ["Island", "Island", "Island"]),
            new Seat());
        var stone = t.In(t.Alice, ZoneType.Hand, "Mind Stone");
        var helix = t.In(t.Alice, ZoneType.Hand, "Lightning Helix");
        t.PreferTargets.Add(t.Bob.Id);
        IReadOnlyCollection<Guid>? castable = null;
        var sent = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0 || sent) return null;
            sent = true;
            castable = p.LegalActions?.CastableCardIds.ToList();
            return new CastSpellCommand(helix.InstanceId, Array.Empty<Guid>(), null, null);
        }, maxTurns: 1);

        castable.Should().NotBeNull();
        castable!.Should().NotContain(stone.InstanceId, "Pillar mana pays only a multicolored spell");
        castable.Should().Contain(helix.InstanceId);
        t.Bob.LifeTotal.Should().Be(17);
        stone.Zone.Should().Be(ZoneType.Hand);
    }
}
