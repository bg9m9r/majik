using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3724 — CR 602.5c / 605.1a. A mana ability is an activated ability:
/// Stony Silence ("Activated abilities of artifacts can't be activated")
/// stops artifact mana abilities too, while Pithing Needle ("... unless
/// they're mana abilities") stops the named card's other activated abilities
/// and leaves its mana abilities alone. Real games through
/// <see cref="GameFacade"/>, deck-built cards.
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ActivationRestrictionsInAGameTests
{
    private static bool Listed(PromptDto p, ICard card, string kind) =>
        p.LegalActions?.ActivatableAbilities.Any(a => a.PermanentInstanceId == card.InstanceId && a.Kind == kind) == true;

    [Fact]
    public async Task StonySilence_StopsMindStonesManaAbility()
    {
        // Alice floats {W}{W} from her Plains, casts Stony Silence from the
        // pool, then looks at Mind Stone ("{T}: Add {C}").
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Stony Silence" }, Battlefield: new[] { "Plains", "Plains", "Mind Stone" }),
            new Seat());
        var silence = t.In(t.Alice, ZoneType.Hand, "Stony Silence");
        var stone = (Permanent)t.In(t.Alice, ZoneType.Battlefield, "Mind Stone");
        var plains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Plains").ToList();
        bool? before = null, after = null;
        var forced = false;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (silence.Zone == ZoneType.Hand)
            {
                before ??= Listed(p, stone, PriorityLegalActions.ManaKind);
                if (plains.FirstOrDefault(c => !((Permanent)c).IsTapped) is { } untapped)
                    return new ActivateManaAbilityCommand(untapped.InstanceId, "W");
                return LiveTable.Cast(silence);
            }
            if (silence.Zone != ZoneType.Battlefield) return null;
            after ??= Listed(p, stone, PriorityLegalActions.ManaKind);
            if (forced) return null;
            // Sent anyway, the activation is refused (CR 602.5c).
            forced = true;
            return new ActivateManaAbilityCommand(stone.InstanceId, "C");
        }, maxTurns: 1);

        before.Should().BeTrue("control: Mind Stone's mana ability is offered without Stony Silence");
        silence.Zone.Should().Be(ZoneType.Battlefield);
        after.Should().BeFalse("CR 605.1a — a mana ability is an activated ability of an artifact");
        stone.IsTapped.Should().BeFalse("the refused activation did not tap Mind Stone");
        t.Problems.Should().ContainSingle(s => s.Contains(nameof(ActivateManaAbilityCommand)),
            "only the forced Mind Stone activation is refused");
    }

    [Fact]
    public async Task StonySilence_MindStoneCannotPayForASpell()
    {
        // With Stony Silence in play and only Mind Stone for mana, a {1}
        // spell is not castable.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Stony Silence", "Pithing Needle" }, Battlefield: new[] { "Plains", "Plains", "Mind Stone" }),
            new Seat());
        var silence = t.In(t.Alice, ZoneType.Hand, "Stony Silence");
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var plains = t.Alice.Zones.Battlefield.GetCards().Where(c => c.Name == "Plains").ToList();
        bool? castableBefore = null, castableAfter = null;

        await t.RunAsync(p =>
        {
            if (!t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
            if (silence.Zone == ZoneType.Hand)
            {
                castableBefore ??= p.LegalActions?.CastableCardIds.Contains(needle.InstanceId);
                if (plains.FirstOrDefault(c => !((Permanent)c).IsTapped) is { } untapped)
                    return new ActivateManaAbilityCommand(untapped.InstanceId, "W");
                return LiveTable.Cast(silence);
            }
            if (silence.Zone == ZoneType.Battlefield)
                castableAfter ??= p.LegalActions?.CastableCardIds.Contains(needle.InstanceId);
            return null;
        }, maxTurns: 1);

        castableBefore.Should().BeTrue("control: Mind Stone pays {1}");
        castableAfter.Should().BeFalse("Mind Stone's mana ability can't be activated, so nothing pays {1}");
        needle.Zone.Should().Be(ZoneType.Hand);
    }

    [Fact]
    public async Task PithingNeedle_NamingMutavault_StopsItsAnimation_ButNotItsManaAbility()
    {
        // Alice casts Pithing Needle on turn 1 and names Bob's Mutavault. On
        // his turn 2 Bob has a Mountain to pay the {1} animation cost.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Pithing Needle" }, Battlefield: new[] { "Mountain" }),
            new Seat(Battlefield: new[] { "Mutavault", "Mountain" }));
        var needle = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var mutavault = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Mutavault");
        t.PreferNames.Add("Mutavault");
        bool animateBefore = false, animateAfter = false, manaAfter = false;
        var tapped = false;

        await t.RunAsync(
            t.InMain(() => LiveTable.Cast(needle)),
            p =>
            {
                var animate = Listed(p, mutavault, PriorityLegalActions.ActivatedKind);
                if (needle.Zone != ZoneType.Battlefield) { animateBefore |= animate; return null; }
                if (t.AliceTurn || !t.IsMain || t.StackCount > 0) return null;
                animateAfter |= animate;
                manaAfter |= Listed(p, mutavault, PriorityLegalActions.ManaKind);
                if (tapped) return null;
                tapped = true;
                return new ActivateManaAbilityCommand(mutavault.InstanceId, "C");
            },
            maxTurns: 2);

        animateBefore.Should().BeTrue("control: Bob can animate Mutavault before the Needle resolves");
        needle.Zone.Should().Be(ZoneType.Battlefield);
        t.BobHadATurn.Should().BeTrue();
        animateAfter.Should().BeFalse("CR 602.5c — the named card's activated ability can't be activated");
        manaAfter.Should().BeTrue("CR 605.1a — '... unless they're mana abilities'");
        mutavault.IsTapped.Should().BeTrue("Bob tapped Mutavault for mana under the Needle");
        t.Problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PithingNeedle_NamingAPlaneswalker_StopsItsLoyaltyAbilities(bool needle)
    {
        // CR 606.3, 602.5 — a loyalty ability is an activated ability and not a mana ability, so the
        // Needle stops it. Alice casts the Needle naming Karn; on his turn Bob's Karn offers nothing.
        // The control (no Needle cast) offers Karn's abilities on the same turn.
        var t = LiveTable.Create(
            new Seat(Hand: new[] { "Pithing Needle" }, Battlefield: new[] { "Wastes" }),
            new Seat(Battlefield: new[] { "Karn, the Great Creator" }));
        var pithing = t.In(t.Alice, ZoneType.Hand, "Pithing Needle");
        var karn = (Permanent)t.In(t.Bob, ZoneType.Battlefield, "Karn, the Great Creator");
        t.PreferNames.Add("Karn, the Great Creator");
        bool? offered = null;

        await t.RunAsync(
            needle ? t.InMain(() => LiveTable.Cast(pithing)) : _ => null,
            p =>
            {
                if (t.AliceTurn || !t.IsMain || t.StackCount > 0 || offered is not null) return null;
                offered = Listed(p, karn, PriorityLegalActions.LoyaltyKind);
                return null;
            },
            maxTurns: 2);

        t.Problems.Should().BeEmpty();
        t.BobHadATurn.Should().BeTrue();
        if (needle)
        {
            pithing.Zone.Should().Be(ZoneType.Battlefield);
            offered.Should().BeFalse("CR 602.5: the named planeswalker's loyalty abilities can't be activated");
        }
        else offered.Should().BeTrue("the control: Karn's loyalty abilities are offered on Bob's turn");
    }
}
