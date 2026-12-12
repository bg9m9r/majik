using FluentAssertions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit;

namespace Majik.Core.Tests.CardText;

[Trait("Category", "Guard")]
public sealed class ShortSelfReferenceTests
{
    private static readonly Lazy<IReadOnlyDictionary<string, CardEntity>> PrintedFaces = new(() =>
        new EmbeddedCardRepository().Search(null, implementedOnly: false, limit: int.MaxValue)
            .SelectMany(card => new[] { card }.Concat(card.Faces.Select(face => new CardEntity
            {
                Name = face.Name,
                TypeLine = face.TypeLine ?? "",
                OracleText = face.OracleText,
            })))
            .GroupBy(card => card.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal));

    [Fact]
    public void The124GenuineTitleShortNames_AreReadInTheirPrintedContext_CR201_5c()
    {
        var cases = Excerpts.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        cases.Should().HaveCount(124);
        foreach (var example in cases)
        {
            var fields = example.Split('|');
            var card = PrintedFaces.Value[fields[0]];
            var printed = fields[2].Replace("~", fields[1], StringComparison.Ordinal);
            card.OracleText.Should().Contain(printed, card.Name);
            SelfReference.Normalise(card.OracleText!, card).Should().Contain(fields[2], card.Name);
        }
    }

    [Theory]
    [InlineData("Gideon of the Trials", "a Gideon planeswalker")]
    [InlineData("Magnus the Red", "Blade of Magnus — Whenever ~ deals")]
    [InlineData("Tuktuk the Explorer", "create Tuktuk the Returned")]
    public void ATypeAnotherObjectsNameAndAnAbilityWordKeepTheirPrintedRole(string name, string expected)
    {
        var card = PrintedFaces.Value[name];
        SelfReference.Normalise(card.OracleText!, card).Should().Contain(expected);
    }

    [Theory]
    [InlineData("Gideon of the Trials", "Gideon")]
    [InlineData("Gideon the Oathless", "Gideon")]
    [InlineData("Kiora of Fire and Ashes", "Kiora")]
    [InlineData("Liliana the Repentant", "Liliana")]
    [InlineData("Narset of the Ancient Way", "Narset")]
    [InlineData("Nissa of Shadowed Boughs", "Nissa")]
    [InlineData("Sarkhan the Mad", "Sarkhan")]
    [InlineData("Sorin of House Markov", "Sorin")]
    [InlineData("Sorin the Mirthless", "Sorin")]
    [InlineData("Vraska the Unseen", "Vraska")]
    public void TheSameWordCanBeASubtypeAndASource(string name, string shortName)
    {
        var card = PrintedFaces.Value[name];
        var line = $"If you control a {shortName} planeswalker, {shortName} deals 1 damage.";
        SelfReference.Normalise(line, card).Should().Be($"If you control a {shortName} planeswalker, ~ deals 1 damage.");
    }

    private const string Excerpts = """
            Acererak the Archlich|Acererak|When ~ enters, if
            Agatha of the Vile Cauldron|Agatha|is ~'s power. This
            Aisha of Sparks and Smoke|Aisha|Whenever ~ deals combat
            Arcanis the Omnipotent|Arcanis|Return ~ to its
            Ashcoat of the Shadow Swarm|Ashcoat|Whenever ~ attacks or
            Ashling the Pilgrim|Ashling|on ~. If this
            Asmodeus the Archfiend|Asmodeus|with ~ to their
            Balefang the Unslayable|Balefang|When ~ enters, target
            Balthor the Defiled|Balthor|Exile ~: Each player
            Barrowin of Clan Undurr|Barrowin|When ~ enters, venture
            Batroc the Leaper|Batroc|~ enters with
            Beregond of the Guard|Beregond|Whenever ~ or another
            Bladewing the Risen|Bladewing|When ~ enters, you
            Bolg of the North|Bolg|When ~ enters, you
            Bontu the Glorified|Bontu|~ can't attack
            Braulios of Pheres Band|Braulios|~'s power and
            Jaraku the Interloper|Jaraku|from ~: Counter target
            Carth the Lion|Carth|Whenever ~ enters or
            Catti-brie of Mithral Hall|Catti-brie|Whenever ~ attacks, put
            Celeborn the Wise|Celeborn|scry, ~ gets +1/+1
            Crovax the Cursed|Crovax|~ enters with
            Círdan the Shipwright|Círdan|Whenever ~ enters or
            Daghatar the Adamant|Daghatar|~ enters with
            Daxos of Meletis|Daxos|~ can't be
            Durnan of the Yawning Portal|Durnan|Whenever ~ attacks, look
            Dáin of the Ancient Halls|Dáin|Whenever ~ attacks, he
            Ellivere of the Wild Court|Ellivere|Whenever ~ enters or
            Elrond of the White Council|Elrond|When ~ enters, each
            Eron the Relentless|Eron|Regenerate ~.
            Fumiko the Lowblood|Fumiko|~ has bushido
            Fíli the Pathfinder|Fíli|Whenever ~ or another
            Galadriel of Lothlórien|Galadriel|than ~ as your
            Gandalf the Grey|Gandalf|• ~ deals 3
            General Kudro of Drannith|General Kudro|Whenever ~ or another
            Gideon of the Trials|Gideon|turn, ~ becomes a
            Gideon the Oathless|Gideon|enters, ~ deals 1
            Gimli of the Glittering Caves|Gimli|on ~.
            Gollum the Abandoned|Gollum|~ can't block.
            Gorm the Great|Gorm|~ must be
            Grakk the Pacifist|Grakk|~ can't attack
            Hakbal of the Surging Soul|Hakbal|Whenever ~ attacks, you
            Haktos the Unscarred|Haktos|~ attacks each
            Hazduhr the Abbot|Hazduhr|to ~ instead.
            Hazoret the Fervent|Hazoret|~ can't attack
            Hivis of the Scale|Hivis|untap ~ during your
            Hraesvelgr of the First Brood|Hraesvelgr|When ~ enters and
            Hythonia the Cruel|Hythonia|When ~ becomes monstrous,
            Goka the Unjust|Goka|{T}: ~ deals 4
            Isareth the Awakener|Isareth|Whenever ~ attacks, you
            Isperia the Inscrutable|Isperia|Whenever ~ deals combat
            Isu the Abominable|Isu|on ~.
            Iwamori of the Open Fist|Iwamori|When ~ enters, each
            Jedit Ojanen of Efrava|Jedit Ojanen|Whenever ~ attacks or
            Ka-Zar of the Savage Land|Ka-Zar|When ~ enters, create
            Kaalia of the Vast|Kaalia|Whenever ~ attacks an
            Kaervek the Merciless|Kaervek|spell, ~ deals damage
            Kang the Conqueror|Kang|on ~. Take an
            Karlov of the Ghost Council|Karlov|on ~.
            Kefnet the Mindful|Kefnet|~ can't attack
            Kiora of Fire and Ashes|Kiora|When ~ enters, create
            Kresh the Bloodbraided|Kresh|on ~, where X
            Krond the Dawn-Clad|Krond|Whenever ~ attacks, if
            Krydle of Baldur's Gate|Krydle|Whenever ~ deals combat
            Lavinia of the Tenth|Lavinia|When ~ enters, detain
            Liliana the Repentant|Liliana|on ~. Activate only
            Loran of the Third Path|Loran|When ~ enters, destroy
            Lucky the Pizza Dog|Lucky|on ~.
            Mageta the Lion|Mageta|for ~. Those creatures
            Mangara of Corondor|Mangara|Exile ~ and target
            Maraxus of Keld|Maraxus|~'s power and
            Medomai the Ageless|Medomai|Whenever ~ deals combat
            Mirri the Cursed|Mirri|Whenever ~ deals combat
            Moritte of the Frost|Moritte|have ~ enter as
            Namor the Sub-Mariner|Namor|~'s power is
            Narset of the Ancient Way|Narset|way, ~ deals damage
            Nissa of Shadowed Boughs|Nissa|on ~.
            Norin the Wary|Norin|exile ~. Return it
            Oketra the True|Oketra|~ can't attack
            Olinda the Oblivious|Olinda|Whenever ~ enters or
            Phage the Untouchable|Phage|When ~ enters, if
            Purraj of Urborg|Purraj|~ has first
            Radagast the Brown|Radagast|Whenever ~ or another
            Rakdos the Defiler|Rakdos|Whenever ~ attacks, sacrifice
            Rashka the Slayer|Rashka|Whenever ~ blocks one
            Rhonas the Indomitable|Rhonas|~ can't attack
            Rhys the Exiled|Rhys|Whenever ~ attacks, you
            Riku of Many Paths|Riku|on ~. It gains
            Rohgahh of Kher Keep|Rohgahh|tap ~ and all
            Rosie Cotton of South Lane|Rosie Cotton|When ~ enters, create
            Ruhan of the Fomori|Ruhan|random. ~ attacks that
            Sakashima of a Thousand Faces|Sakashima|have ~ enter as
            Samwise the Stouthearted|Samwise|When ~ enters, choose
            Sarkhan the Mad|Sarkhan|hand. ~ deals damage
            Saskia the Unyielding|Saskia|As ~ enters, choose
            Sharae of Numbing Depths|Sharae|When ~ enters, tap
            Sharuum the Hegemon|Sharuum|When ~ enters, you
            Shimatsu the Bloodcloaked|Shimatsu|As ~ enters, sacrifice
            Sidar Jabari of Zhalfir|Sidar Jabari|if ~ is in
            Smaug the Impenetrable|Smaug|Whenever ~ is dealt
            Smaug the Magnificent|Smaug|Whenever ~ attacks, he
            Sol'Kanar the Tainted|Sol'Kanar|• ~ deals 3
            Sorin of House Markov|Sorin|exile ~, then return
            Sorin the Mirthless|Sorin|−7: ~ deals 13
            Starke of Rath|Starke|of ~. (This effect
            Svyelun of Sea and Sky|Svyelun|~ has indestructible
            Thrakkus the Butcher|Thrakkus|Whenever ~ attacks, double
            Tivadar of Thorn|Tivadar|When ~ enters, destroy
            Tor Wauki the Younger|Tor Wauki|spell, ~ deals 2
            Trazyn the Infinite|Trazyn|as ~ is on
            Tuvasa the Sunlit|Tuvasa|~ gets +1/+1
            Uglúk of the White Hand|Uglúk|on ~. If that
            Ultron the Annihilator|Ultron|Whenever ~ enters or
            Ureni of the Unwritten|Ureni|Whenever ~ enters or
            Vela the Night-Clad|Vela|Whenever ~ or another
            Veldrane of Sengir|Veldrane|{1}{B}{B}: ~ gets -3/-0
            Verdeloth the Ancient|Verdeloth|When ~ enters, if
            Vial Smasher the Fierce|Vial Smasher|random. ~ deals damage
            Virtus the Veiled|Virtus|Whenever ~ deals combat
            Volrath the Fallen|Volrath|card: ~ gets +X/+X
            Vraska the Unseen|Vraska|to ~, destroy that
            Zo-Zu the Punisher|Zo-Zu|enters, ~ deals 2
            Zur the Enchanter|Zur|Whenever ~ attacks, you
            Éomer of the Riddermark|Éomer|Whenever ~ attacks, if
            Óin the Brave|Óin|story, ~ gets +1/+0
            """;
}
