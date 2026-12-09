using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Api.Tests.DeckCardBehaviour;
using Majik.Core.CardData.Factories;
using Majik.Core.Players;
using Majik.Core.Game;
using Majik.Core.Zones;
using Xunit;

namespace Majik.Core.Api.Tests;

/// <summary>
/// #5196 — what a library-pick prompt carries in a real game: only the cards
/// the player may see (CR 401.2). A search shows the library searched (CR
/// 701.23a), also when it is another player's to decide (CR 720.1); looking at
/// cards shows those cards (CR 701.20e); a pick from the hand is no library pick.
/// </summary>
public class LibraryPickVisibilityInAGameTests
{
    private static string[] Of(int count, string name) => Enumerable.Repeat(name, count).ToArray();

    private sealed record Asked(PromptDto Prompt, Guid[] AliceLibrary, Guid[] BobLibrary);

    /// <summary>Alice casts <paramref name="spell"/>; every card-pick prompt of
    /// the game, with both libraries as they were then.</summary>
    private static async Task<List<Asked>> PlayAsync(LiveTable t, string spell, string? pick)
    {
        var asked = new List<Asked>();
        t.Observe = p =>
        {
            if (p.ExpectedKinds.Contains(nameof(ChooseLibraryPickCommand)) || p.ChoiceView is not null)
                asked.Add(new Asked(p, Ids(t.Alice), Ids(t.Bob)));
        };
        if (pick is not null) t.PreferNames.Add(pick);
        await t.RunAsync(t.InMain(() => LiveTable.Cast(t.In(t.Alice, ZoneType.Hand, spell))));
        t.Problems.Should().BeEmpty();
        return asked;
    }

    private static Guid[] Ids(Player p) => p.Zones.Library.GetCards().Select(c => c.InstanceId).ToArray();

    private static IEnumerable<Guid> Ids(IEnumerable<CardSnapshotDto>? cards) => cards!.Select(c => c.InstanceId);

    [Fact]
    public async Task LookingAtTheTopTwo_ShowsOnlyThose()
    {
        var t = LiveTable.Create(
            new Seat { Hand = ["Sea Gate Oracle"], Battlefield = Of(3, "Island") }, new Seat());

        var asked = (await PlayAsync(t, "Sea Gate Oracle", pick: null)).Should().ContainSingle().Subject;

        asked.Prompt.PlayerId.Should().Be(t.Alice.Id);
        Ids(asked.Prompt.LibraryView).Should().Equal(asked.AliceLibrary.Take(2));
        Ids(asked.Prompt.Candidates).Should().Equal(asked.AliceLibrary.Take(2));
        asked.Prompt.SearchedLibraryOf.Should().BeNull("nothing is searched");
    }

    [Fact]
    public async Task LookingForAnInstant_ShowsAllThreeLookedAt_AndOffersTheInstants()
    {
        var t = LiveTable.Create(
            new Seat { Hand = ["Augur of Bolas"], Battlefield = Of(2, "Island"), Library = Of(20, "Shock") },
            new Seat());

        var asked = (await PlayAsync(t, "Augur of Bolas", pick: null)).Should().ContainSingle().Subject;

        Ids(asked.Prompt.LibraryView).Should().Equal(asked.AliceLibrary.Take(3));
        Ids(asked.Prompt.Candidates).Should().BeSubsetOf(asked.AliceLibrary.Take(3));
        asked.Prompt.Candidates!.Should().OnlyContain(c => c.Name == "Shock");
        asked.Prompt.SearchedLibraryOf.Should().BeNull();
    }

    [Fact]
    public async Task ASearch_ShowsTheWholeLibrary()
    {
        var t = LiveTable.Create(
            new Seat { Hand = ["Grim Tutor"], Battlefield = Of(3, "Swamp") }, new Seat());

        var asked = (await PlayAsync(t, "Grim Tutor", pick: null)).Should().ContainSingle().Subject;

        asked.AliceLibrary.Length.Should().BeGreaterThan(3);
        Ids(asked.Prompt.LibraryView).Should().Equal(asked.AliceLibrary);
        asked.Prompt.SearchedLibraryOf.Should().Be(t.Alice.Id);
    }

    [Fact]
    public async Task ASearchByAControlledPlayer_ShowsTheControllerTheSearchedLibrary()
    {
        var t = LiveTable.Create(
            new Seat { Hand = ["Path to Exile"], Battlefield = Of(1, "Plains") },
            new Seat { Battlefield = ["Grizzly Bears"] });
        // CR 720.1 — Alice controls Bob.
        var control = t.Alice.Game!.Services.ControlPlayers;
        control.GrantControl(t.Alice, t.Bob);
        control.ConsumeControlFor(t.Bob, out _).Should().BeTrue();

        var asked = await PlayAsync(t, "Path to Exile", pick: null);

        var search = asked.Should().ContainSingle(a => a.Prompt.LibraryView != null).Subject;
        search.Prompt.PlayerId.Should().Be(t.Alice.Id, "she makes his choices");
        search.Prompt.SearchedLibraryOf.Should().Be(t.Bob.Id);
        Ids(search.Prompt.LibraryView).Should().Equal(search.BobLibrary);
        t.Prompts.Where(p => p.PlayerId == t.Bob.Id).Should().OnlyContain(p => p.LibraryView == null);
    }

    /// <summary>Tooth and Nail is refused in a game (Entwine, #4859), so its
    /// second mode resolves here against a facade seat.</summary>
    [Fact]
    public async Task ToothAndNailsSecondMode_PicksFromTheHand_AndShowsNoLibrary()
    {
        var t = LiveTable.Create(new Seat { Hand = ["Grizzly Bears"] }, new Seat());
        var bears = t.In(t.Alice, ZoneType.Hand, "Grizzly Bears");
        var agent = t.Facade.RemoteAgentOf(t.Alice.Id);
        var prompts = new List<PromptDto>();
        using var sub = t.Facade.SubscribePrompts(prompts.Add);
        var effect = ToothAndNailFactory.BuildDefinition(t.Alice)
            .EffectFactory(new ChosenSpellParams(
                ModeIndex: ToothAndNailFactory.ModeReanimateFromHand, X: null, Targets: [], Mana: null!))
            .Single();

        var resolving = effect.ExecuteAsync(ResolutionContext.For(t.Alice, agent, null, null)).AsTask();

        var prompt = prompts.Should().ContainSingle().Subject;
        prompt.LibraryView.Should().BeNull();
        prompt.ExpectedKinds.Should().NotContain(nameof(ChooseLibraryPickCommand));
        Ids(prompt.Candidates).Should().Equal(bears.InstanceId);
        agent.Submit(new ChoiceCommand(prompt.ChoiceView!.Kind, [bears.InstanceId]) { PlayerId = t.Alice.Id });
        await resolving;
        bears.Zone.Should().Be(ZoneType.Battlefield);
    }
}
