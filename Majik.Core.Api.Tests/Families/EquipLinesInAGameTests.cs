using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Api.Tests.Families;

/// <summary>
/// #5000 — the family of the printed line that is wholly "Equip [mana
/// cost]" (CR 702.6a: "[Cost]: Attach this permanent to target creature you
/// control. Activate only as a sorcery."). Every card with a definition that
/// prints the line is played in real games: in its controller's main phase
/// the cost is paid, the ability uses the stack and the Equipment becomes
/// attached to the creature targeted; activated again at another creature,
/// it moves there and is attached to one creature only (CR 301.5c). With the
/// creature targeted gone as it resolves, nothing moves (CR 608.2b). The
/// targets the game offers are its controller's creatures and nothing else,
/// no opponent's creature and no permanent that is no creature (CR 702.6a,
/// 301.5). It is refused with the cost one mana short. "Activate only as a
/// sorcery": the game offers the ability in its controller's main phase
/// with the stack empty, and at no time a sorcery could not be cast (in its
/// controller's upkeep, on an opponent's turn, with a spell on the stack),
/// when it says why. What the Equipment gives the creature is its other
/// lines' proof. The mechanism is proved once
/// (<c>KeywordEnforcement.EquipAbility</c>, Bonesplitter); the citation is
/// <c>family:equip({2})</c>.
/// <para>The timing is read from the offer
/// (<see cref="PriorityLegalActions"/>), the actions a client shows and the
/// bot chooses among; the engine's activation path does not check it a
/// second time (#5038), and this family does not claim it does.</para>
/// <para>Activation by a controller who does not own the Equipment is not
/// covered: every activated ability of the engine still keeps the owner
/// (#5026), whose fix must re-prove this family.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
[Trait("Category", "Guard")]
public sealed class EquipLinesInAGameTests
{
    /// <summary>Cards whose line does not hold yet in these games, sorted by
    /// name, each value starting with its open item. They are not claimed.</summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet = new Dictionary<string, string>(StringComparer.Ordinal)
    {
    };

    public static readonly LineFamily Family = new("equip", (_, text) => Read(text), NotYet);

    private static readonly Regex Shape = new(@"^Equip ((?:\{[^{}]+\})+)$", RegexOptions.CultureInvariant);

    /// <summary>The cost as printed ("{2}") of a line that is wholly "Equip
    /// [mana cost]"; else null.</summary>
    public static string? Read(string text) =>
        Shape.Match(KeywordLines.Bare(text)) is { Success: true } m ? m.Groups[1].Value : null;

    public static TheoryData<string> Cards() => Family.Cards();

    // Creatures with power 3 or more and toughness 4 or more: an Equipment
    // that asks for the one or takes from the other still goes on them.
    private const string First = "Siege Mastodon";
    private const string Second = "Scaled Wurm";

    [Theory]
    [MemberData(nameof(Cards))]
    public async Task EveryEquipLine_AttachesItsEquipmentToACreatureItsControllerControls_AtSorcerySpeed(string name)
    {
        var line = Family.LinesOf(name).Should().ContainSingle($"{name} prints the line once").Subject;
        var mana = KeywordLines.Mana(line.Parameters);

        // Paid for in its controller's main phase, it attaches; activated again, it moves.
        using (var game = new TestGame())
        {
            var (card, first, second, _) = Arrange(game, name);
            var equip = Equip(card, line.Parameters);
            KeywordLines.Give(game, game.Alice, mana);
            KeywordLines.Offer(game, game.Alice).ActivatableAbilities.Should().Contain(
                a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == equip.Id,
                $"the game offers {name}'s equip in its controller's main phase with the stack empty (CR 702.6a)");

            (await game.ActivateAsync(game.Alice, equip, first)).Should().BeTrue(
                $"{name} is on the battlefield in its controller's main phase with {line.Parameters} to pay (CR 702.6a)");
            game.Alice.ManaPool.IsEmpty.Should().BeTrue($"{line.Parameters} is paid");
            game.Services.Stack.GetAll().Should().ContainSingle("equip is an activated ability: it uses the stack (CR 602.2a)");
            card.AttachedTo.Should().BeNull("nothing is attached until the ability resolves");
            await game.ResolveAsync();
            card.AttachedTo.Should().BeSameAs(first, $"{name} becomes attached to the creature targeted (CR 702.6a, 701.3a)");
            card.Zone.Should().Be(ZoneType.Battlefield);

            KeywordLines.Give(game, game.Alice, mana);
            (await game.ActivateAsync(game.Alice, equip, second)).Should().BeTrue($"{name} is activated again at another creature");
            await game.ResolveAsync();
            card.AttachedTo.Should().BeSameAs(second, $"{name} moves to the new creature: it is attached to one only (CR 301.5c, 701.3b)");
            first.Zone.Should().Be(ZoneType.Battlefield);
        }

        // The creature targeted is gone as the ability resolves: nothing is
        // attached, and no other creature takes its place (CR 608.2b).
        foreach (var alreadyOnAnother in new[] { false, true })
        {
            using var game = new TestGame();
            var (card, first, second, _) = Arrange(game, name);
            var third = (Permanent)game.Place(game.Alice, First);
            var equip = Equip(card, line.Parameters);
            if (alreadyOnAnother)
            {
                KeywordLines.Give(game, game.Alice, mana);
                (await game.ActivateAsync(game.Alice, equip, second)).Should().BeTrue();
                await game.ResolveAsync();
                card.AttachedTo.Should().BeSameAs(second);
            }
            KeywordLines.Give(game, game.Alice, mana);
            (await game.ActivateAsync(game.Alice, equip, first)).Should().BeTrue();
            var boomerang = game.Place(game.Bob, "Boomerang", ZoneType.Hand);
            game.AddMana(game.Bob, "UU");
            (await game.CastAsync(game.Bob, boomerang, first)).Should().BeTrue("the creature is returned in response");
            await game.ResolveAsync();
            first.Zone.Should().Be(ZoneType.Hand);
            if (alreadyOnAnother)
                card.AttachedTo.Should().BeSameAs(second, $"{name} stays where it was: the ability's one target is illegal (CR 608.2b)");
            else
                card.AttachedTo.Should().BeNull($"{name} is attached to no creature: the ability's one target is illegal (CR 608.2b)");
            third.Zone.Should().Be(ZoneType.Battlefield);
        }

        // "Target creature you control": its controller's creatures and nothing
        // else; not an opponent's creature, and not a permanent that is no
        // creature (CR 702.6a, 301.5).
        using (var game = new TestGame())
        {
            var (card, first, second, bobs) = Arrange(game, name);
            var land = game.Place(game.Alice, "Forest");
            KeywordLines.Give(game, game.Alice, mana);
            var offered = await KeywordLines.TargetsOffered(
                game, () => game.ActivateAsync(game.Alice, Equip(card, line.Parameters), first));
            offered.Should().HaveCount(2, $"{name} equips only a creature its controller controls (CR 702.6a)")
                .And.Contain(first).And.Contain(second)
                .And.NotContain(bobs).And.NotContain(land);
        }

        // One mana short (CR 602.2b).
        if (KeywordLines.OneShort(mana) is { } less)
        {
            using var game = new TestGame();
            var (card, first, _, _) = Arrange(game, name);
            KeywordLines.Give(game, game.Alice, less);
            (await game.ActivateAsync(game.Alice, Equip(card, line.Parameters), first)).Should().BeFalse($"{name}'s equip cost is one mana short");
            await game.ResolveAsync();
            card.AttachedTo.Should().BeNull();
        }

        // "Activate only as a sorcery" (CR 702.6a, 307.1): with the mana to
        // pay and a creature to target, the game does not offer it in its
        // controller's upkeep, on an opponent's turn or with a spell on the stack.
        foreach (var when in new[] { "in its controller's upkeep", "on an opponent's turn", "with a spell on the stack" })
        {
            using var game = new TestGame();
            if (when == "in its controller's upkeep") game.SetTurn(game.Alice, StepStateType.Upkeep, turn: 2);
            if (when == "on an opponent's turn") game.SetTurn(game.Bob, StepStateType.PreCombatMain, turn: 2);
            var (card, _, _, _) = Arrange(game, name);
            if (when == "with a spell on the stack")
            {
                var bolt = game.Place(game.Alice, "Lightning Bolt", ZoneType.Hand);
                game.AddMana(game.Alice, "R");
                (await game.CastAsync(game.Alice, bolt, game.Bob)).Should().BeTrue("Lightning Bolt is cast first");
            }
            var equip = Equip(card, line.Parameters);
            KeywordLines.Give(game, game.Alice, mana);
            var offer = KeywordLines.Offer(game, game.Alice);
            offer.ActivatableAbilities.Should().NotContain(
                a => a.PermanentInstanceId == card.InstanceId && a.AbilityId == equip.Id,
                $"{name}'s equip is activated only as a sorcery: not {when} (CR 702.6a)");
            offer.UnavailableAbilities.Should().Contain(
                u => u.PermanentInstanceId == card.InstanceId && u.AbilityId == equip.Id && u.Reason == "Only as a sorcery",
                $"the game says why {name}'s equip is not offered {when}");
        }
    }

    /// <summary>The mechanism's other illegal target: an opponent gains
    /// control of the creature in response, so it is no "creature you control"
    /// as the ability resolves (CR 608.2b, 702.6a). Once for every Equipment:
    /// they share the ability.</summary>
    [Fact]
    public async Task TheTargetedCreatureStolenInResponse_NothingIsAttached()
    {
        using var game = new TestGame();
        var (card, first, second, _) = Arrange(game, "Bonesplitter");
        var equip = card.Abilities.OfType<EquipActivatedAbility>().Single();
        game.AddMana(game.Alice, "1");
        (await game.ActivateAsync(game.Alice, equip, first)).Should().BeTrue();
        // A continuous effect gives it to Bob while the ability waits.
        using (game.Game.EnterScope())
            game.Services.Effects.Register(ControlEffects.GainUntilEndOfTurn(first, game.Bob));

        await game.ResolveAsync();

        first.Controller.Should().Be(game.Bob);
        card.AttachedTo.Should().BeNull("the ability's one target is illegal: it does nothing, to that creature or to any other");
        second.Zone.Should().Be(ZoneType.Battlefield);
    }

    private static (Permanent Card, Permanent First, Permanent Second, Permanent Bobs) Arrange(TestGame game, string name) =>
        ((Permanent)game.Place(game.Alice, name), (Permanent)game.Place(game.Alice, First),
            (Permanent)game.Place(game.Alice, Second), (Permanent)game.Place(game.Bob, First));

    /// <summary>The Equipment's one equip ability, with the printed cost.</summary>
    private static EquipActivatedAbility Equip(Permanent card, string cost)
    {
        var equip = card.Abilities.OfType<EquipActivatedAbility>().Should().ContainSingle($"{card.Name} has one equip ability").Subject;
        equip.EquipCost.Should().Be(ManaCost.Parse(KeywordLines.Mana(cost)), $"{card.Name} prints Equip {cost}");
        return equip;
    }
}
