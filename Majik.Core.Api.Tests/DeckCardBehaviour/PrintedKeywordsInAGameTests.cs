using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3839 — every card has the keyword abilities it prints (CR 702), read from
/// the card data. On main the embedded card data carried no keyword list, so
/// a card without a factory had no keywords at all and a factory that forgot
/// one (Sprite Dragon's haste, Phoenix of Ash's flying) left it off.
/// </summary>
public class PrintedKeywordsInAGameTests
{
    /// <summary>CR 702.10b — Raging Goblin has no factory; its printed haste
    /// lets it attack the turn it is cast.</summary>
    [Fact]
    public async Task RagingGoblin_WithoutAFactory_AttacksTheTurnItIsCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Raging Goblin"], Battlefield: ["Mountain"]),
            new Seat());
        var goblin = t.In(t.Alice, ZoneType.Hand, "Raging Goblin");
        t.Attack.Add(goblin.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(goblin)));

        t.Problems.Should().BeEmpty();
        goblin.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(19, "haste: the 1/1 attacked the turn it was cast");
    }

    /// <summary>CR 702.10b — Sprite Dragon's factory gave it flying but not its
    /// printed haste; from the card data it attacks the turn it is cast.</summary>
    [Fact]
    public async Task SpriteDragon_AttacksTheTurnItIsCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Sprite Dragon"], Battlefield: ["Island", "Mountain"]),
            new Seat());
        var dragon = t.In(t.Alice, ZoneType.Hand, "Sprite Dragon");
        t.Attack.Add(dragon.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(dragon)));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(19, "haste: the 1/1 attacked the turn it was cast");
    }

    /// <summary>CR 702.108a — Jeskai Student has no factory; its printed
    /// prowess gives it +1/+1 when Alice casts Lightning Bolt.</summary>
    [Fact]
    public async Task JeskaiStudent_WithoutAFactory_GetsPlusOneWhenANoncreatureSpellIsCast()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Jeskai Student", "Lightning Bolt"], Battlefield: ["Plains", "Plains", "Mountain"]),
            new Seat());
        var student = (Creature)t.In(t.Alice, ZoneType.Hand, "Jeskai Student");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        int? power = null, toughness = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(student),
            () => LiveTable.Cast(bolt),
            () =>
            {
                var c = t.Facade.ContinuousEffects.Compute(student);
                power = c.Power;
                toughness = c.Toughness;
                return null;
            }));

        t.Problems.Should().BeEmpty();
        t.Bob.LifeTotal.Should().Be(17);
        power.Should().Be(2, "prowess: 1/3 gets +1/+1 until end of turn");
        toughness.Should().Be(4);
    }

    /// <summary>CR 702.108a — Monastery Mentor's factory wires its prowess;
    /// the card data's prowess must not add a second trigger.</summary>
    [Fact]
    public async Task MonasteryMentor_GetsPlusOneOnce()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Monastery Mentor", "Lightning Bolt"], Battlefield: ["Plains", "Plains", "Plains", "Mountain"]),
            new Seat());
        var mentor = (Creature)t.In(t.Alice, ZoneType.Hand, "Monastery Mentor");
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        int? power = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(mentor),
            () => LiveTable.Cast(bolt),
            () => { power = t.Facade.ContinuousEffects.Compute(mentor).Power; return null; }));

        t.Problems.Should().BeEmpty();
        power.Should().Be(3, "one prowess trigger: 2/2 gets +1/+1 once");
        mentor.Abilities.OfType<TriggeredAbility>().Count(a => a.KeywordName == "Prowess").Should().Be(1);
    }

    /// <summary>CR 702.108a — Abbot of Keral Keep and Emberheart Challenger
    /// built their prowess on a throwaway layers service when the game gave
    /// them none, and that dead trigger stopped the binder wiring the live one
    /// (#3871). Cast, each gets +1/+1 exactly once from Lightning Bolt.</summary>
    [Theory]
    [InlineData("Abbot of Keral Keep", 2, 1)]
    [InlineData("Emberheart Challenger", 2, 2)]
    // Emberheart Challenger is refused while a game builds it with less than its factory gives (#4787, #4887); its row runs as written once it is built in full.
    public Task AFactoryWithoutALiveService_StillGetsPlusOneOnce_WhenCast(string name, int power, int toughness) =>
        Majik.TestSupport.RefusedCard.WhileRefusedAsync(name, () => AFactoryWithoutALiveService_StillGetsPlusOneOnce(name, power, toughness));

    private async Task AFactoryWithoutALiveService_StillGetsPlusOneOnce(string name, int power, int toughness)
    {
        var t = LiveTable.Create(
            new Seat(Hand: [name, "Lightning Bolt"], Battlefield: ["Mountain", "Mountain", "Mountain"]),
            new Seat());
        var creature = (Creature)t.In(t.Alice, ZoneType.Hand, name);
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        int? p = null, tough = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(creature),
            () => LiveTable.Cast(bolt),
            () =>
            {
                var c = t.Facade.ContinuousEffects.Compute(creature);
                p = c.Power;
                tough = c.Toughness;
                return null;
            }));

        t.Problems.Should().BeEmpty();
        creature.Zone.Should().Be(ZoneType.Battlefield);
        t.Bob.LifeTotal.Should().Be(17, "Lightning Bolt resolved");
        p.Should().Be(power + 1, "one prowess trigger: +1/+1 once");
        tough.Should().Be(toughness + 1);
        creature.Abilities.OfType<TriggeredAbility>().Count(a => a.KeywordName == "Prowess").Should().Be(1);
    }

    /// <summary>CR 702.88a — rebound is modelled only in part (the exile, not
    /// the upkeep recast). Faithless Salvaging's rebound marker comes from the
    /// card data, not a factory that opted into that partial behaviour, so it
    /// goes to the graveyard as it did before #3839 instead of being exiled
    /// and never cast again (#3871).</summary>
    [Fact(Skip = "Not playable until #3936: its template drops \"Discard a card, then\" (#4156)")]
    public async Task FaithlessSalvaging_ReboundFromTheCardData_GoesToTheGraveyard()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Faithless Salvaging", "Mountain"], Battlefield: ["Mountain", "Mountain"]),
            new Seat());
        var salvaging = t.In(t.Alice, ZoneType.Hand, "Faithless Salvaging");
        var library = 0;

        await t.RunAsync(t.InMain(
            () => { library = t.Alice.Zones.Library.GetCards().Count(); return LiveTable.Cast(salvaging); }));

        t.Problems.Should().BeEmpty();
        salvaging.Abilities.OfType<KeywordAbility>().Should().Contain(k => k.Keyword == "Rebound" && k.FromCardData);
        salvaging.Zone.Should().Be(ZoneType.Graveyard, "a partial rebound reader does not act on a marker from the card data");
        t.Alice.Zones.Library.GetCards().Count().Should().Be(library - 1, "it resolved: Alice drew a card");
    }

    /// <summary>CR 702.9, 702.43 (modular), 702.21 (ward), 702.16 — the
    /// printed keywords reach the client with their parameters: Phoenix of
    /// Ash's flying (its factory left it off), Arcbound Ravager's Modular 1,
    /// Tolarian Terror's ward and Baneslayer Angel's protection. Modular is
    /// proven (#3963); ward is unproven until a real-game test proves it (#3967).</summary>
    [Fact]
    public async Task PrintedKeywords_AreOnTheCards_WithTheirParameters()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Arcbound Ravager"],
                Battlefield: ["Mountain", "Mountain", "Phoenix of Ash", "Tolarian Terror", "Baneslayer Angel"]),
            new Seat());
        var ravagerInHand = t.In(t.Alice, ZoneType.Hand, "Arcbound Ravager");
        GameStateDto? state = null;
        // Cast, not placed: modular puts its +1/+1 counter on it as it enters.
        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(ravagerInHand),
            () => { state = t.Facade.GetStateFor(t.Alice.Id); return null; }));

        t.Problems.Should().BeEmpty();
        state.Should().NotBeNull();
        CardSnapshotDto Card(string name) =>
            state!.Players.Single(p => p.Id == t.Alice.Id).Battlefield.Cards.SingleOrDefault(c => c.Name == name)
            ?? throw new InvalidOperationException($"{name} not in [{string.Join(", ", state!.Players.Single(p => p.Id == t.Alice.Id).Battlefield.Cards.Select(c => c.Name))}]");

        var phoenix = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Phoenix of Ash");
        phoenix.HasEffectiveKeyword("Flying").Should().BeTrue();
        Card("Phoenix of Ash").Keywords.Should().Contain(new[] { "Flying", "Haste" });
        // #3963 — modular is proven; ward reaches the client, with its
        // parameter, as unproven.
        Card("Arcbound Ravager").Keywords.Should().Contain("Modular 1");
        Card("Tolarian Terror").UnprovenKeywords.Should().Contain("Ward 2");
        var ravager = t.In(t.Alice, ZoneType.Battlefield, "Arcbound Ravager");
        ravager.Abilities.OfType<KeywordAbility>().Single(k => k.Keyword == "Modular").Arg.Should().Be(1);
        Card("Baneslayer Angel").Keywords.Should().Contain(new[] { "Flying", "First strike", "Lifelink" })
            .And.ContainSingle(k => k.StartsWith("Protection from"), "the printed protection, listed once");
    }
}
