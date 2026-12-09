using FluentAssertions;
using Majik.Core.CardData;
using Xunit;

namespace Majik.Core.Tests.CardData;

/// <summary>
/// #5194 — every pool card that makes something enter as a copy is read whole by
/// <see cref="EntersAsCopyBinder"/>, or is listed here with the item that reads
/// the rest. The lists only shrink.
/// </summary>
[Trait("Category", "Guard")]
public sealed class EntersAsCopyPoolGuardTests
{
    // #5222 — what may be copied, or when, is not read: the line is not bound.
    private static readonly string[] NotBound =
    [
        "Activated Sleeper", "Deceptive Frostkite", "Essence of the Wild", "Ezri Dax, Newly Joined",
        "Infinite Reflection", "Mockingbird", "Protean Raider", "Sakashima's Protege",
        "The Fourteenth Doctor", "The Master, Formed Anew", "The Mimeoplasm",
    ];

    // #5223 — bound, but a clause or a following sentence is not read.
    private static readonly string[] ReadInPart =
    [
        "Altered Ego", "Auton Soldier", "Callidus Assassin", "Colossal Clone Master", "Copycrook",
        "Dack's Duplicate", "Dominion Saboteur", "Estrid's Invocation", "Evil Twin", "Flesh Duplicate",
        "Gigantoplasm", "Hulking Metamorph", "Imposter Mech", "Lazotep Convert", "Machine God's Effigy",
        "Mercurial Pretender", "Mocking Doppelganger", "Moritte of the Frost", "Omni-Changeling",
        "Phantasmal Image", "Pirated Copy", "Progenitor Mimic", "Sakashima of a Thousand Faces",
        "Sakashima the Impostor", "Superior Spider-Man", "Undercover Operative", "Vesuvan Doppelganger",
        "Vizier of Many Faces", "Wall of Stolen Identity",
    ];

    private static readonly IReadOnlyDictionary<string, EntersAsCopyBinder.Reading> Pool = Read();

    private static Dictionary<string, EntersAsCopyBinder.Reading> Read()
    {
        var readings = new Dictionary<string, EntersAsCopyBinder.Reading>(StringComparer.Ordinal);
        foreach (var card in EmbeddedCardRepository.Shared.Search(q: null, implementedOnly: false, limit: int.MaxValue))
        {
            var texts = card.Faces.Count > 0
                ? card.Faces.Select(f => (f.Name, f.OracleText))
                : [(card.Name, card.OracleText)];
            foreach (var (name, text) in texts)
                if (EntersAsCopyBinder.Read(text, name) is { } reading) readings[name] = reading;
        }

        return readings;
    }

    [Fact]
    public void APoolLineThatIsNotBound_IsListed() =>
        Pool.Where(p => p.Value.Line is null).Select(p => p.Key)
            .Should().BeEquivalentTo(NotBound, "a line whose sources are read is bound; one that is not has an item");

    [Fact]
    public void APoolLineReadInPart_IsListed() =>
        Pool.Where(p => p.Value is { Line: not null, Unread.Count: > 0 }).Select(p => p.Key)
            .Should().BeEquivalentTo(ReadInPart,
                string.Join("; ", Pool.Where(p => p.Value.Unread.Count > 0).Select(p => $"{p.Key}: {string.Join(" / ", p.Value.Unread)}")));

    /// <summary>The permanents offered are the ones the line names, for every
    /// bound line of the pool: zone, whose, and each kind ("n" is nonland).</summary>
    [Fact]
    public void EveryBoundLineOfThePool_NamesItsSources()
    {
        var sources = Pool.Where(p => p.Value.Line is not null).ToDictionary(
            p => p.Key,
            p =>
            {
                var s = p.Value.Line!.Sources;
                var kinds = s.AnyOf.Select(k =>
                    $"{(k.Nonland ? "n " : "")}{k.Subtype?.ToString()}{(k.Subtype is not null && k.Type is not null ? " " : "")}{k.Type?.ToString() ?? (k.Subtype is null ? "Permanent" : "")}");
                return $"{s.Zone}/{s.From}: {string.Join('|', kinds)}";
            });

        foreach (var (name, line) in sources.OrderBy(s => s.Key, StringComparer.Ordinal))
            line.Should().Be(Expected.GetValueOrDefault(name, "Battlefield/Anyone: Creature"), name);
    }

    // Every bound line that names other than "any creature on the battlefield".
    private static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["Body Double"] = "Graveyard/Anyone: Creature",
        ["Chameleon, Master of Disguise"] = "Battlefield/You: Creature",
        ["Clever Impersonator"] = "Battlefield/Anyone: n Permanent",
        ["Copy Artifact"] = "Battlefield/Anyone: Artifact",
        ["Copy Enchantment"] = "Battlefield/Anyone: Enchantment",
        ["Copy Land"] = "Battlefield/Anyone: Land",
        ["Dominion Saboteur"] = "Battlefield/Anyone: Artifact|Creature",
        ["Echoing Deeps"] = "Graveyard/Anyone: Land",
        ["Estrid's Invocation"] = "Battlefield/You: Enchantment",
        ["Glasspool Mimic"] = "Battlefield/You: Creature",
        ["Hulking Metamorph"] = "Battlefield/You: Artifact|Creature",
        ["Imposter Mech"] = "Battlefield/Opponent: Creature",
        ["Jwari Shapeshifter"] = "Battlefield/Anyone: Ally Creature",
        ["Lazotep Convert"] = "Graveyard/Anyone: Creature",
        ["Malleable Impostor"] = "Battlefield/Opponent: Creature",
        ["Masterwork of Ingenuity"] = "Battlefield/Anyone: Equipment",
        ["Mercurial Pretender"] = "Battlefield/You: Creature",
        ["Mirror Image"] = "Battlefield/You: Creature",
        ["Mirrormade"] = "Battlefield/Anyone: Artifact|Enchantment",
        ["Mocking Doppelganger"] = "Battlefield/Opponent: Creature",
        ["Moritte of the Frost"] = "Battlefield/You: Permanent",
        ["Phyrexian Metamorph"] = "Battlefield/Anyone: Artifact|Creature",
        ["Sakashima of a Thousand Faces"] = "Battlefield/You: Creature",
        ["Sculpting Steel"] = "Battlefield/Anyone: Artifact",
        ["Spark Double"] = "Battlefield/You: Creature|Planeswalker",
        ["Superior Spider-Man"] = "Graveyard/Anyone: Creature",
        ["Vesuva"] = "Battlefield/Anyone: Land",
        ["Visage Bandit"] = "Battlefield/You: Creature",
        ["Voq, Torchbearer"] = "Graveyard/Anyone: Creature",
        ["Waxen Shapethief"] = "Battlefield/You: Artifact|Creature",
    };
}
