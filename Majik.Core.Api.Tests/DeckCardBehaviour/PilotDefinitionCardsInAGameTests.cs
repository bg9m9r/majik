using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckValidation;
using Majik.Core.Cards;
using Majik.Core.StateMachine;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// L5 (#4623) — the 20 pilot cards, each a <see cref="Majik.Core.Definitions.CardDefinition"/> (data)
/// and built by the one path, played in real games: a deck-built card on the battlefield, its
/// ability activated through the facade, its cost paid by the game and its effect read as it
/// resolves and after the turn ends (CR 514.2). One theory over the cards' data, no per-card code:
/// a row says what the board holds, what is paid and what the affected creature is while the effect
/// lasts. A cost that cannot be paid is refused (CR 602.2b, 118.3).
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class PilotDefinitionCardsInAGameTests
{
    private static string[] Names(string? list) => (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    [Theory]
    [Validates("Fiery Hellhound", 1)]
    [Validates("Wall of Fire", 2)]
    [Validates("Char-Rumbler", 2)]
    [Validates("Dreadwing", 1)]
    [Validates("Viscid Lemures", 1)]
    [Validates("Relentless Hunter", 1)]
    [Validates("Boa Constrictor", 1)]
    [Validates("Ghost Warden", 1)]
    [Validates("Akki Drillmaster", 1)]
    [Validates("Kabuto Moth", 2)]
    [Validates("Atog", 1)]
    [Validates("Megatog", 1)]
    [Validates("Bloodthrone Vampire", 1)]
    [Validates("Dross Hopper", 1)]
    [Validates("Aven Trooper", 2)]
    [Validates("Fledgling Imp", 1)]
    [Validates("Krosan Archer", 2)]
    [Validates("Cackling Witch", 1)]
    // name, the rest of the battlefield, the hand, the creature the ability targets, X (-1: none), then the
    // creature it affects (the target, else the card itself) while the effect lasts: power, toughness, keyword;
    // what was sacrificed (battlefield), what was discarded (hand), whether the card was tapped for it.
    [InlineData("Fiery Hellhound", "Mountain", "", null, -1, 3, 2, null, null, null, false)]
    [InlineData("Wall of Fire", "Mountain", "", null, -1, 1, 5, null, null, null, false)]
    [InlineData("Char-Rumbler", "Mountain", "", null, -1, 0, 3, null, null, null, false)]
    [InlineData("Dreadwing", "Island,Mountain,Mountain", "", null, -1, 4, 1, "Flying", null, null, false)]
    [InlineData("Viscid Lemures", "", "", null, -1, 3, 3, "Swampwalk", null, null, false)]
    [InlineData("Relentless Hunter", "Mountain,Mountain,Forest", "", null, -1, 4, 4, "Trample", null, null, false)]
    [InlineData("Boa Constrictor", "", "", null, -1, 6, 6, null, null, null, true)]
    [InlineData("Ghost Warden", "Grizzly Bears", "", "Grizzly Bears", -1, 3, 3, null, null, null, true)]
    [InlineData("Akki Drillmaster", "Grizzly Bears", "", "Grizzly Bears", -1, 2, 2, "Haste", null, null, true)]
    [InlineData("Kabuto Moth", "Grizzly Bears", "", "Grizzly Bears", -1, 3, 4, null, null, null, true)]
    [InlineData("Atog", "Ornithopter", "", null, -1, 3, 4, null, "Ornithopter", null, false)]
    [InlineData("Megatog", "Ornithopter", "", null, -1, 6, 7, "Trample", "Ornithopter", null, false)]
    [InlineData("Bloodthrone Vampire", "Grizzly Bears", "", null, -1, 3, 3, null, "Grizzly Bears", null, false)]
    [InlineData("Dross Hopper", "Grizzly Bears", "", null, -1, 2, 1, "Flying", "Grizzly Bears", null, false)]
    [InlineData("Aven Trooper", "Plains,Plains,Plains", "Grizzly Bears", null, -1, 2, 3, null, null, "Grizzly Bears", false)]
    [InlineData("Fledgling Imp", "Swamp", "Grizzly Bears", null, -1, 2, 2, "Flying", null, "Grizzly Bears", false)]
    [InlineData("Krosan Archer", "Forest", "Grizzly Bears", null, -1, 2, 5, null, null, "Grizzly Bears", false)]
    [InlineData("Cackling Witch", "Grizzly Bears,Swamp,Wastes,Wastes", "Hill Giant", "Grizzly Bears", 2, 4, 2, null, null, "Hill Giant", true)]
    public async Task TheAbility_PaysItsCost_DoesWhatItSays_UntilEndOfTurn(
        string name, string? others, string? hand, string? target, int x, int power, int toughness, string? keyword,
        string? sacrificed, string? discarded, bool tapped)
    {
        var t = LiveTable.Create(
            new Seat(Hand: Names(hand), Battlefield: Names(others).Prepend(name).ToArray()), new Seat());
        var card = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        var affected = target is null ? card : (Creature)t.In(t.Alice, ZoneType.Battlefield, target);
        if (target is not null) t.PreferTargets.Add(affected.InstanceId);
        var fodder = sacrificed is null ? null : t.In(t.Alice, ZoneType.Battlefield, sacrificed);
        if (fodder is not null) t.PreferTargets.Add(fodder.InstanceId);
        var discard = discarded is null ? null : t.In(t.Alice, ZoneType.Hand, discarded);
        if (x >= 0) t.XAnswer = x;
        var before = Read(affected, keyword);
        var seen = before;

        await t.RunAsync(t.InMain(
            () => Activate(card),
            () => { seen = Read(affected, keyword); return null; }));

        t.Problems.Should().BeEmpty();
        before.Keyword.Should().BeFalse("the keyword is the ability's, not the card's");
        seen.Should().Be((power, toughness, keyword is not null), "the ability's effect, as it resolved");
        Read(affected, keyword).Should().Be(before, "the effect ended with the turn (CR 514.2)");
        if (fodder is not null) fodder.Zone.Should().Be(ZoneType.Graveyard);
        if (discard is not null) discard.Zone.Should().Be(ZoneType.Graveyard);
        if (tapped) card.IsTapped.Should().BeTrue("{T} is part of the cost");
    }

    private static (int Power, int Toughness, bool Keyword) Read(Creature creature, string? keyword) =>
        (creature.Power, creature.Toughness, keyword is not null && creature.HasEffectiveKeyword(keyword));

    /// <summary>CR 602.2b, 118.3 — a cost that cannot be paid is not paid in part: the activation is
    /// refused and nothing happens.</summary>
    [Theory]
    [Validates("Fiery Hellhound", 1)]
    [Validates("Wall of Fire", 2)]
    [Validates("Char-Rumbler", 2)]
    [Validates("Dreadwing", 1)]
    [Validates("Relentless Hunter", 1)]
    [Validates("Atog", 1)]
    [Validates("Megatog", 1)]
    [Validates("Aven Trooper", 2)]
    [Validates("Fledgling Imp", 1)]
    [Validates("Krosan Archer", 2)]
    [Validates("Cackling Witch", 1)]
    // the board and hand hold everything but one part of the cost: its mana (the wrong colour), the artifact, the card.
    [InlineData("Fiery Hellhound", "Plains", "")]
    [InlineData("Wall of Fire", "Plains", "")]
    [InlineData("Char-Rumbler", "Plains", "")]
    [InlineData("Dreadwing", "Island,Island", "")]
    [InlineData("Relentless Hunter", "Mountain,Mountain,Mountain", "")]
    [InlineData("Atog", "Grizzly Bears", "")]
    [InlineData("Megatog", "Grizzly Bears", "")]
    [InlineData("Aven Trooper", "Plains,Plains", "Grizzly Bears")]
    [InlineData("Aven Trooper", "Plains,Plains,Plains", "")]
    [InlineData("Fledgling Imp", "Swamp", "")]
    [InlineData("Fledgling Imp", "Plains", "Grizzly Bears")]
    [InlineData("Krosan Archer", "Forest", "")]
    [InlineData("Krosan Archer", "Plains", "Grizzly Bears")]
    [InlineData("Cackling Witch", "Grizzly Bears,Swamp,Wastes,Wastes", "")]
    [InlineData("Cackling Witch", "Grizzly Bears,Plains,Wastes,Wastes", "Hill Giant")]
    public async Task TheAbility_IsRefusedWhenItsCostCannotBePaid(string name, string others, string hand)
    {
        var t = LiveTable.Create(
            new Seat(Hand: Names(hand), Battlefield: Names(others).Prepend(name).ToArray()), new Seat());
        var card = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        t.PreferTargets.AddRange(t.Alice.Zones.Battlefield.GetCards().Select(c => c.InstanceId));
        var board = t.Alice.Zones.Battlefield.GetCards().Count();
        var power = card.Power;
        var after = (card.Power, card.Toughness);

        await t.RunAsync(t.InMain(
            () => Activate(card),
            () => { after = (card.Power, card.Toughness); return null; }));

        t.Problems.Should().ContainSingle().Which.Should().StartWith("ActivateAbilityCommand rejected");
        after.Should().Be((power, card.Toughness), "nothing was paid and nothing happened");
        t.Alice.Zones.Hand.GetCards().Count().Should().Be(Names(hand).Length, "no card was discarded");
        t.Alice.Zones.Battlefield.GetCards().Count().Should().Be(board, "nothing was sacrificed");
    }

    /// <summary>CR 602.5a, 302.6 — {T} is a cost the card pays itself, once: a tapped creature cannot pay it.</summary>
    [Theory]
    [Validates("Boa Constrictor", 1)]
    [Validates("Ghost Warden", 1)]
    [Validates("Akki Drillmaster", 1)]
    [Validates("Kabuto Moth", 2)]
    [InlineData("Boa Constrictor")]
    [InlineData("Ghost Warden")]
    [InlineData("Akki Drillmaster")]
    [InlineData("Kabuto Moth")]
    public async Task ATapAbility_IsRefusedTheSecondTime_ForTheCardIsTapped(string name)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
        var card = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);
        t.PreferTargets.Add(card.InstanceId);

        await t.RunAsync(t.InMain(() => Activate(card), () => Activate(card), () => null));

        t.Problems.Should().ContainSingle().Which.Should().StartWith("ActivateAbilityCommand rejected");
        card.IsTapped.Should().BeTrue();
    }

    /// <summary>CR 701.21a — "Sacrifice a creature" may name the card itself; it is gone before the
    /// ability resolves, so there is nothing for "this creature" to be (CR 400.7, 608.2b).</summary>
    [Theory]
    [Validates("Bloodthrone Vampire", 1)]
    [Validates("Dross Hopper", 1)]
    [InlineData("Bloodthrone Vampire")]
    [InlineData("Dross Hopper")]
    public async Task SacrificeACreature_MayBeTheCardItself_AndThenTheAbilityDoesNothing(string name)
    {
        var t = LiveTable.Create(new Seat(Battlefield: [name]), new Seat());
        var card = (Creature)t.In(t.Alice, ZoneType.Battlefield, name);

        await t.RunAsync(t.InMain(() => Activate(card), () => null));

        t.Problems.Should().BeEmpty();
        card.Zone.Should().Be(ZoneType.Graveyard);
    }

    // ---------------------------------------------------------------------------------------------------
    // Dauntless Bodyguard: a linked pair (CR 607.2d). Its two lines are proved only together.
    // ---------------------------------------------------------------------------------------------------

    /// <summary>CR 614.12, 607.2d, 113.7a — as it enters its controller chooses another creature
    /// they control (the Bodyguard itself and an opponent's are not offered); sacrificed as the
    /// cost, the Bodyguard's ability still gives that creature indestructible until end of turn.</summary>
    [Fact]
    [Validates("Dauntless Bodyguard", 1)]
    [Validates("Dauntless Bodyguard", 2)]
    public async Task DauntlessBodyguard_ChoosesAnotherCreatureAsItEnters_AndTheSacrificeProtectsIt()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dauntless Bodyguard"], Battlefield: ["Plains", "Grizzly Bears", "Hill Giant"]),
            new Seat(Battlefield: ["Serra Angel"]));
        var guard = (Creature)t.In(t.Alice, ZoneType.Hand, "Dauntless Bodyguard");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var giant = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Hill Giant");
        t.PreferTargets.Add(bears.InstanceId);
        var offered = new List<string>();
        t.Observe = p => { if (p.ChoiceOptions is { } options) offered.AddRange(options.Select(o => o.Label)); };
        (bool Bears, bool Giant, bool Guard) seen = default;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(guard),
            () => Activate(guard),
            () =>
            {
                seen = (bears.HasEffectiveKeyword("Indestructible"), giant.HasEffectiveKeyword("Indestructible"),
                    guard.Zone == ZoneType.Graveyard);
                return null;
            }));

        t.Problems.Should().BeEmpty();
        offered.Should().BeEquivalentTo(["Grizzly Bears", "Hill Giant"], "another creature you control: not the Bodyguard, not an opponent's");
        seen.Should().Be((true, false, true), "the chosen creature, and only it, is indestructible once the sacrifice resolves");
        bears.HasEffectiveKeyword("Indestructible").Should().BeFalse("until end of turn");
    }

    /// <summary>CR 614.12 — with no other creature there is nothing to choose: nothing is asked, nothing is
    /// chosen, and the sacrifice gives nothing to a creature that came later.</summary>
    [Fact]
    [Validates("Dauntless Bodyguard", 1)]
    [Validates("Dauntless Bodyguard", 2)]
    public async Task DauntlessBodyguard_WithNoOtherCreature_ChoosesNothing_AndGivesNothing()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Dauntless Bodyguard", "Grizzly Bears"], Battlefield: ["Plains", "Forest", "Forest"]),
            new Seat());
        var guard = (Creature)t.In(t.Alice, ZoneType.Hand, "Dauntless Bodyguard");
        var bears = (Creature)t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var asked = false;
        t.Observe = p => asked |= p.ChoiceOptions is { Count: > 0 };

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(guard),
            () => LiveTable.Cast(bears),
            () => Activate(guard),
            () => null));

        t.Problems.Should().BeEmpty();
        asked.Should().BeFalse("no candidate: no question");
        guard.Zone.Should().Be(ZoneType.Graveyard, "the sacrifice is a cost, paid whatever was chosen");
        bears.Zone.Should().Be(ZoneType.Battlefield);
        bears.HasEffectiveKeyword("Indestructible").Should().BeFalse();
    }

    // ---------------------------------------------------------------------------------------------------
    // Buccaneer's Bravado: a modal spell (CR 700.2).
    // ---------------------------------------------------------------------------------------------------

    /// <summary>CR 700.2, 700.2c, 514.2 — each mode has its own target; the chosen mode's effects are done
    /// as the spell resolves and end with the turn.</summary>
    [Theory]
    [Validates("Buccaneer's Bravado", 1)]
    [Validates("Buccaneer's Bravado", 2)]
    [Validates("Buccaneer's Bravado", 3)]
    [InlineData(0, "Grizzly Bears", "First strike", 3, 3)]
    [InlineData(1, "Swab Goblin", "Double strike", 3, 3)]
    public async Task BuccaneersBravado_TheChosenMode_PumpsItsTarget_AndGivesItsKeyword(int mode, string target, string keyword, int power, int toughness)
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Buccaneer's Bravado"], Battlefield: ["Mountain", "Mountain", "Grizzly Bears", "Swab Goblin"]),
            new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, "Buccaneer's Bravado");
        var chosen = (Creature)t.In(t.Alice, ZoneType.Battlefield, target);
        var other = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().Single(c => c != chosen);
        t.PreferTargets.Add(chosen.InstanceId);
        t.ModeAnswer = mode;
        var before = (chosen.Power, chosen.Toughness, other.Power);
        var seen = (0, 0, false, 0);

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(spell),
            () => { seen = (chosen.Power, chosen.Toughness, chosen.HasEffectiveKeyword(keyword), other.Power); return null; }));

        t.Problems.Should().BeEmpty();
        spell.Zone.Should().Be(ZoneType.Graveyard);
        seen.Should().Be((power, toughness, true, other.Power), "the mode's own target gets +1/+1 and its keyword, and nothing else does");
        (chosen.Power, chosen.Toughness, other.Power).Should().Be(before, "until end of turn");
        chosen.HasEffectiveKeyword(keyword).Should().BeFalse("until end of turn");
    }

    /// <summary>CR 700.2a — a mode with no legal target cannot be chosen: with no Pirate, the second mode is not offered.</summary>
    [Fact]
    [Validates("Buccaneer's Bravado", 1)]
    [Validates("Buccaneer's Bravado", 3)]
    public async Task BuccaneersBravado_WithNoPirate_TheSecondModeCannotBeChosen()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Buccaneer's Bravado"], Battlefield: ["Mountain", "Mountain", "Grizzly Bears"]), new Seat());
        var spell = t.In(t.Alice, ZoneType.Hand, "Buccaneer's Bravado");
        IReadOnlyList<ModeOptionDto>? modes = null;
        t.Observe = p => modes ??= p.ModeOptions;

        await t.RunAsync(t.InMain(() => LiveTable.Cast(spell), () => null));

        t.Problems.Should().BeEmpty();
        modes.Should().NotBeNull();
        modes!.Where(m => m.IsChoosable).Select(m => m.Index).Should().Equal(0);
        modes.Single(m => m.Index == 1).IsChoosable.Should().BeFalse("there is no Pirate to target");
    }

    // ---------------------------------------------------------------------------------------------------
    // A copy (CR 707.2): the copy's ability is its own.
    // ---------------------------------------------------------------------------------------------------

    /// <summary>CR 707.2, 400.7 — a token that is a copy of Fiery Hellhound has the Hellhound's ability, and
    /// "this creature" is the token: the token gets +1/+0 and the original does not (#3703).</summary>
    [Fact]
    public async Task ATokenCopyOfFieryHellhound_PumpsItself_AndNotTheOriginal()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Cackling Counterpart"], Battlefield: ["Fiery Hellhound", "Island", "Island", "Mountain", "Mountain", "Mountain", "Mountain"]),
            new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Fiery Hellhound");
        t.PreferTargets.Add(original.InstanceId);
        Creature? token = null;
        (int, int)? seen = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, "Cackling Counterpart")),
            () =>
            {
                token = t.Alice.Zones.Battlefield.GetCards().OfType<Creature>().FirstOrDefault(c => c.IsToken);
                return token?.Abilities.OfType<ActivatedAbility>().SingleOrDefault() is null ? null : Activate(token);
            },
            () => { seen = (token!.Power, original.Power); return null; }));

        t.Problems.Should().BeEmpty();
        token.Should().NotBeNull("Cackling Counterpart made a token copy of the Hellhound");
        seen.Should().NotBeNull();
        seen!.Value.Item2.Should().Be(2, "the original's ability was never the token's to use");
        seen.Should().Be((3, 2), "the token's own ability gave the token +1/+0");
    }

    /// <summary>CR 707.2, 613.2a — a permanent that enters as a copy of Fiery Hellhound (Phantasmal Image) has the
    /// Hellhound's activated ability as its own: the copy effect re-sources the definition's ability to the copy
    /// (<c>CopyEffects.DefaultAbilityRebind</c>), so "this creature" is the Image, which gets +1/+0, and the
    /// original does not.</summary>
    [Fact]
    public async Task APermanentEnteringAsACopyOfFieryHellhound_PumpsItself_AndNotTheOriginal()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Phantasmal Image"], Battlefield: ["Fiery Hellhound", "Island", "Island", "Mountain"]),
            new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Fiery Hellhound");
        var image = (Creature)t.In(t.Alice, ZoneType.Hand, "Phantasmal Image");
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == "Fiery Hellhound").Id]);
        };
        (int Image, int Original)? seen = null;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(image),
            () => Activate(image),
            () => { seen = (t.Facade.ContinuousEffects.Compute(image).Power, original.Power); return null; }));

        t.Problems.Should().BeEmpty();
        image.Zone.Should().Be(ZoneType.Battlefield);
        image.Abilities.OfType<ActivatedAbility>().Single().Definition
            .Should().BeSameAs(original.Abilities.OfType<ActivatedAbility>().Single().Definition, "the copy's ability is the same record");
        seen.Should().Be((3, 2), "the copy's ability pumped the copy, not the Hellhound it copied");
    }

    /// <summary>CR 707.2, 614.12, 607.2d — a permanent that enters as a copy of Dauntless Bodyguard makes the
    /// Bodyguard's as-enters choice itself (another creature it controls, the original included), and its
    /// sacrifice gives that creature indestructible: the original's choice is not the copy's.</summary>
    [Fact]
    public async Task APermanentEnteringAsACopyOfDauntlessBodyguard_MakesItsOwnChoice_AndItsSacrificeProtectsThatCreature()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Phantasmal Image"], Battlefield: ["Dauntless Bodyguard", "Grizzly Bears", "Island", "Island"]),
            new Seat());
        var original = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Dauntless Bodyguard");
        var bears = (Creature)t.In(t.Alice, ZoneType.Battlefield, "Grizzly Bears");
        var image = (Creature)t.In(t.Alice, ZoneType.Hand, "Phantasmal Image");
        var questions = new List<string[]>();
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            questions.Add([.. options.Select(o => o.Label).OrderBy(l => l)]);
            // First what to copy, then whom the copy protects.
            var label = questions.Count == 1 ? "Dauntless Bodyguard" : "Grizzly Bears";
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First(o => o.Label == label).Id]);
        };
        (bool Bears, bool Original) seen = default;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(image),
            () => Activate(image),
            () =>
            {
                seen = (bears.HasEffectiveKeyword("Indestructible"), original.HasEffectiveKeyword("Indestructible"));
                return null;
            }));

        t.Problems.Should().BeEmpty();
        questions.Should().HaveCount(2, "what to copy, then the copy's own as-enters choice");
        questions[1].Should().BeEquivalentTo(["Dauntless Bodyguard", "Grizzly Bears"], "another creature Alice controls than the copy");
        image.Zone.Should().Be(ZoneType.Graveyard, "the copy sacrificed itself");
        seen.Should().Be((true, false), "the creature the copy chose, and only it, is indestructible");
    }

    /// <summary>CR 707.2, 614.12 — a copy effect that ends takes its choice with it: Phantasmal Image back in
    /// play as itself asks nothing of the Bodyguard it once copied.</summary>
    [Fact]
    public async Task TheChoiceReplacementOfACopyOfDauntlessBodyguard_EndsWithTheCopy()
    {
        var t = LiveTable.Create(
            new Seat(Hand: ["Phantasmal Image"], Battlefield: ["Dauntless Bodyguard", "Grizzly Bears", "Island", "Island"]),
            new Seat());
        var image = (Creature)t.In(t.Alice, ZoneType.Hand, "Phantasmal Image");
        var bus = t.Alice.Game!.Services.Replacements;
        var before = bus.Count;
        t.ChoiceAnswer = p =>
        {
            var options = p.ChoiceOptions?.Select(o => (o.Id, o.Label)).ToList()
                ?? p.Candidates!.Select(c => (Id: c.InstanceId, Label: c.Name)).ToList();
            return new ChoiceCommand(p.ChoiceView!.Kind, [options.First().Id]);
        };
        (int During, int After) seen = default;

        await t.RunAsync(t.InMain(
            () => LiveTable.Cast(image),
            () => { seen.During = bus.Count; return Activate(image); },
            () => { seen.After = bus.Count; return null; }));

        t.Problems.Should().BeEmpty();
        image.Zone.Should().Be(ZoneType.Graveyard);
        seen.During.Should().Be(before + 1, "the copy made the Bodyguard's as-enters choice for itself");
        seen.After.Should().Be(before, "the choice replacement the copy made is gone with the copy");
    }

    private static ActivateAbilityCommand Activate(ICard card) =>
        new(card.InstanceId, card.Abilities.OfType<ActivatedAbility>().Single().Id);
}
