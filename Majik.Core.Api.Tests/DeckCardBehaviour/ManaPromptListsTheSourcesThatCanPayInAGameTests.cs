using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Tokens;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests.DeckCardBehaviour;

/// <summary>
/// #3916 — the mana prompt lists the permanents the engine accepts as sources
/// (<see cref="ManaPaymentViewDto.PayableSources"/>), says why auto-pay is
/// unavailable (<see cref="ManaPaymentViewDto.AutoPayUnavailableReason"/>), and
/// a refused answer says which source and why
/// (<see cref="ManaPaymentRefusedException"/>). Real games through
/// <see cref="GameFacade"/>, deck-built cards, a remote seat.
///
/// <para>At each mana prompt, every permanent Alice controls that is not
/// listed is named together with all listed sources, and is refused, naming
/// that permanent. Then the listed sources are named and the payment is
/// accepted: every listed source is accepted, and no unlisted one is.</para>
/// </summary>
[Trait("Category", "DeckCardBehaviour")]
public sealed class ManaPromptListsTheSourcesThatCanPayInAGameTests
{
    [Fact]
    public async Task AColourNeed_ListsOnlySourcesOfThatColour()
    {
        var (t, run) = Table(new[] { "Kalonian Tusker" }, new[] { "Forest", "Forest", "Island", "Swamp", "Grizzly Bears" });
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tusker)), maxTurns: 1);

        var view = run.Single();
        Names(t, view.Listed).Should().BeEquivalentTo("Forest", "Forest");
        Names(t, view.Refused.Keys).Should().BeEquivalentTo("Island", "Swamp", "Grizzly Bears");
        view.Refused.Values.Should().OnlyContain(r => r.Kind == "SourceCannotPay");
        view.Refused[Id(t, "Island")].Text.Should().Contain("no mana that {G}{G} still needs");
        view.Prompt.AutoPayAvailable.Should().BeTrue();
        view.Prompt.AutoPayUnavailableReason.Should().BeNull();
        tusker.Zone.Should().Be(ZoneType.Battlefield, "the listed Forests were named and paid: " + string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task HybridPips_ListSourcesOfEitherHalf()
    {
        var (t, run) = Table(new[] { "Boros Reckoner" }, new[] { "Mountain", "Plains", "Plains", "Forest" });
        var reckoner = t.In(t.Alice, ZoneType.Hand, "Boros Reckoner");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(reckoner)), maxTurns: 1);

        var view = run.Single();
        Names(t, view.Listed).Should().BeEquivalentTo("Mountain", "Plains", "Plains");
        Names(t, view.Refused.Keys).Should().BeEquivalentTo("Forest");
        reckoner.Zone.Should().Be(ZoneType.Battlefield, string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task ATappedLand_IsNotListed()
    {
        var (t, run) = Table(new[] { "Grizzly Bears" }, new[] { "Forest", "Forest", "Mountain" });
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var tapped = (Permanent)t.Alice.Zones.Battlefield.GetCards().First(c => c.Name == "Forest");

        await t.RunAsync(t.InMain(() => { tapped.Tap(); return LiveTable.Cast(bears); }), maxTurns: 1);

        var view = run.Single();
        Names(t, view.Listed).Should().BeEquivalentTo("Forest", "Mountain");
        view.Listed.Should().NotContain(tapped.InstanceId);
        view.Refused[tapped.InstanceId].Text.Should().Be("Forest is tapped.");
        bears.Zone.Should().Be(ZoneType.Battlefield, string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task DelightedHalfling_ItsColourlessManaIsListed_ItsRestrictedColoursAreNot()
    {
        var (t, run) = Table(new[] { "Grizzly Bears", "Kalonian Tusker" }, new[] { "Forest", "Forest", "Forest", "Delighted Halfling" });
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var tusker = t.In(t.Alice, ZoneType.Hand, "Kalonian Tusker");
        var halfling = t.In(t.Alice, ZoneType.Battlefield, "Delighted Halfling");

        await t.RunAsync(t.InMain(() => LiveTable.Cast(tusker), () => LiveTable.Cast(bears)), maxTurns: 1);

        run.Should().HaveCount(2);
        // Kalonian Tusker {G}{G}: the Halfling's {C} pays no part of it, and its
        // any-colour mana is only for a legendary spell.
        Names(t, run[0].Listed).Should().BeEquivalentTo("Forest", "Forest", "Forest");
        run[0].Refused[halfling.InstanceId].Text.Should().Be(
            "Delighted Halfling's coloured mana can be spent only on a legendary spell, not on this (CR 106.4).");
        // Grizzly Bears {1}{G} with one Forest left: the Halfling's {C} pays the {1}.
        run[1].Prompt.PayableSources!.Single(s => s.PermanentId == halfling.InstanceId).Produces.Should().Equal("{C}");
        bears.Zone.Should().Be(ZoneType.Battlefield, string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task CavernOfSouls_ItsColoursAreNotListedForANoncreatureSpell()
    {
        var (t, run) = Table(new[] { "Lightning Bolt" }, new[] { "Mountain", "Cavern of Souls" }, bob: new[] { "Grizzly Bears" });
        var bolt = t.In(t.Alice, ZoneType.Hand, "Lightning Bolt");
        var cavern = t.In(t.Alice, ZoneType.Battlefield, "Cavern of Souls");
        var bears = t.In(t.Bob, ZoneType.Battlefield, "Grizzly Bears");
        t.PreferTargets.Add(bears.InstanceId);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(bolt)), maxTurns: 1);

        var view = run.Single();
        Names(t, view.Listed).Should().BeEquivalentTo("Mountain");
        view.Refused[cavern.InstanceId].Text.Should().Contain("only on a creature spell");
        bears.Zone.Should().Be(ZoneType.Graveyard, string.Join("; ", t.Problems));
    }

    [Fact]
    public async Task ThePermanentAnAbilityTaps_IsNotListed_ForItsOwnCost()
    {
        var (t, run) = Table(Array.Empty<string>(), new[] { "Castle Locthwain", "Swamp", "Swamp", "Swamp" },
            library: new[] { "Swamp", "Swamp" });
        var castle = t.In(t.Alice, ZoneType.Battlefield, "Castle Locthwain");
        var handBefore = 0;

        await t.RunAsync(t.InMain(() =>
        {
            handBefore = t.Alice.Zones.Hand.Count;
            var ability = ((Permanent)castle).EffectiveAbilities.OfType<IActivatedAbility>().First(a => a is not IManaAbility);
            return new ActivateAbilityCommand(castle.InstanceId, ability.Id);
        }), maxTurns: 1);

        var view = run.Single();
        Names(t, view.Listed).Should().BeEquivalentTo("Swamp", "Swamp", "Swamp");
        view.Refused[castle.InstanceId].Kind.Should().Be("SourceSpentByCost");
        t.Alice.Zones.Hand.Count.Should().Be(handBefore + 1, "the Castle's ability was paid and drew a card: " + string.Join("; ", t.Problems));
    }

    // #3915 — the Yawgmoth deck's Spawn: auto-pay is unavailable and says so,
    // naming the Spawn; the Spawn is listed and marked as sacrificed.
    [Theory]
    [InlineData("Badgermole Cub", new[] { "Forest" })]
    [InlineData("Yawgmoth, Thran Physician", new[] { "Swamp", "Swamp", "Swamp" })]
    public async Task OnlyASpawnCompletesTheCost_TheReasonNamesTheSpawn(string spell, string[] lands)
    {
        var (t, run) = Table(new[] { spell }, lands);
        var card = t.In(t.Alice, ZoneType.Hand, spell);
        var spawn = TokenFactory.CreateEldraziSpawn(t.Alice);
        if (spawn.Zone != ZoneType.Battlefield) t.PlaceBuilt(t.Alice, spawn);

        await t.RunAsync(t.InMain(() => LiveTable.Cast(card)), maxTurns: 1);

        var view = run.Single();
        view.Prompt.AutoPayAvailable.Should().BeFalse();
        var why = view.Prompt.AutoPayUnavailableReason!;
        why.Kind.Should().Be("WouldSacrifice");
        why.PermanentIds.Should().Equal(spawn.InstanceId);
        why.Text.Should().Be("Auto-pay will not sacrifice Eldrazi Spawn; name it to pay with it.");
        var listedSpawn = view.Prompt.PayableSources!.Single(s => s.PermanentId == spawn.InstanceId);
        listedSpawn.SpendsPermanent.Should().BeTrue();
        listedSpawn.CostNote.Should().Be("Sacrifices Eldrazi Spawn");
        view.Prompt.PayableSources!.Where(s => s.PermanentId != spawn.InstanceId).Should().OnlyContain(s => !s.SpendsPermanent && s.CostNote == null);
        view.EmptyAnswerRefusal.Should().BeEquivalentTo(why, "an empty (auto-pay) answer is refused with the same reason");
        card.Zone.Should().Be(ZoneType.Battlefield, "the listed sources, Spawn included, paid: " + string.Join("; ", t.Problems));
        spawn.Zone.Should().NotBe(ZoneType.Battlefield);
    }

    private sealed record Seen(
        ManaPaymentViewDto Prompt,
        IReadOnlyList<Guid> Listed,
        Dictionary<Guid, ManaPaymentProblemDto> Refused,
        ManaPaymentProblemDto? EmptyAnswerRefusal);

    /// <summary>A table whose mana answer probes the prompt: names each
    /// unlisted permanent with every listed source (and, when only a source
    /// auto-pay does not use can pay, nothing), records the refusals, then pays with the listed
    /// sources.</summary>
    private static (LiveTable T, List<Seen> Run) Table(string[] hand, string[] battlefield, string[]? bob = null, string[]? library = null)
    {
        var t = LiveTable.Create(
            new Seat(Hand: hand, Battlefield: battlefield, Library: library ?? new[] { "Wastes", "Wastes", "Wastes" }),
            new Seat(Battlefield: bob ?? Array.Empty<string>()));
        foreach (var c in t.Alice.Zones.Battlefield.GetCards().OfType<Creature>()) c.ClearSummoningSickness();
        var run = new List<Seen>();
        t.ManaAnswer = p =>
        {
            var view = p.ManaPayment!;
            view.PayableSources.Should().NotBeNull("a remote seat is given the list");
            var listed = view.PayableSources!.Select(s => s.PermanentId).ToList();
            var refused = new Dictionary<Guid, ManaPaymentProblemDto>();
            foreach (var perm in t.Alice.Zones.Battlefield.GetCards().Where(c => !listed.Contains(c.InstanceId)))
            {
                var problem = Refusal(t, p, listed.Append(perm.InstanceId).ToList());
                problem.Should().NotBeNull($"{perm.Name} is not listed, so naming it is refused");
                problem!.PermanentIds.Should().Contain(perm.InstanceId, "the refusal names the source it is about");
                refused[perm.InstanceId] = problem;
            }
            // An empty answer goes on to payment when the payment holds a choice
            // (a Phyrexian pip) or nothing can pay; otherwise it is refused.
            var empty = view.AutoPayUnavailableReason is { Kind: not ("NeedsChoice" or "TooFewSources") }
                ? Refusal(t, p, Array.Empty<Guid>()) : null;
            lock (run) run.Add(new Seen(view, listed, refused, empty));
            return new ChooseManaCommand(listed);
        };
        return (t, run);
    }

    /// <summary>Submits a probe answer; a refusal is synchronous and leaves the
    /// prompt open. Null when it was accepted.</summary>
    private static ManaPaymentProblemDto? Refusal(LiveTable t, PromptDto p, IReadOnlyList<Guid> ids)
    {
        var task = t.Facade.SubmitAsync(new ChooseManaCommand(ids) { PlayerId = p.PlayerId });
        task.IsFaulted.Should().BeTrue($"the probe [{ids.Count} sources] must be refused at once, not accepted");
        return (task.Exception!.GetBaseException() as ManaPaymentRefusedException)?.Problem;
    }

    private static Guid Id(LiveTable t, string name) => t.In(t.Alice, ZoneType.Battlefield, name).InstanceId;

    private static IEnumerable<string> Names(LiveTable t, IEnumerable<Guid> ids) =>
        ids.Select(id => t.Alice.Zones.Battlefield.GetCards().First(c => c.InstanceId == id).Name);
}
