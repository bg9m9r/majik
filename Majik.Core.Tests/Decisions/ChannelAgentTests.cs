using System.Reflection;
using FluentAssertions;
using Majik.Core.Abilities;
using Majik.Core.Combat;
using Majik.Core.Decisions;
using Majik.Core.Payments;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// The adapter between <see cref="IPlayerAgent"/> and the decisions channel
/// (#4609), held for every prompt method of the interface, found by
/// reflection: a method added to the interface fails here until it has a
/// decision record, a route and a sample.
/// <list type="bullet">
/// <item>A prompt asked through <see cref="ChannelAgent"/> is one decision of
/// the channel, for the seat, and reaches the agent's same method with the
/// same arguments; the agent's answer comes back.</item>
/// <item>The same decision asked natively (no <see cref="Decision.Via"/>)
/// reaches that method too, the three overloads that are one question apart.</item>
/// <item>The decision's fallback is an answer its own check allows.</item>
/// </list>
/// </summary>
[Trait("Category", "Guard")]
public sealed class ChannelAgentTests : IDisposable
{
    private readonly TestGame _game = new();
    private readonly Card _bears;
    private readonly Card _bolt;
    private readonly Permanent _wall;
    private readonly CancellationTokenSource _cancel = new();

    public ChannelAgentTests()
    {
        _bears = _game.Place(_game.Alice, "Grizzly Bears");
        _wall = (Permanent)_game.Place(_game.Alice, "Wall of Omens");
        _bolt = _game.Place(_game.Alice, "Lightning Bolt", ZoneType.Hand);
    }

    public void Dispose()
    {
        _cancel.Dispose();
        _game.Dispose();
    }

    /// <summary>Every method of the interface that asks a question.</summary>
    private static readonly MethodInfo[] Prompts = typeof(IPlayerAgent).GetMethods()
        .Where(m => typeof(Task).IsAssignableFrom(m.ReturnType))
        .OrderBy(m => m.ToString(), StringComparer.Ordinal)
        .ToArray();

    public static IEnumerable<object[]> PromptMethods() => Prompts.Select(m => new object[] { m.ToString()! });

    private static MethodInfo Prompt(string signature) => Prompts.Single(m => m.ToString() == signature);

    /// <summary>The overloads that ask a question another method asks: asked
    /// natively, the question goes to that other method.</summary>
    private static readonly Dictionary<PromptMethod, PromptMethod> SameQuestionAs = new()
    {
        // A "you may": the method engine code calls for it (#4134).
        [PromptMethod.ChooseYesNoNamed] = PromptMethod.ChooseOptional,
        [PromptMethod.ChooseYesNoByIntent] = PromptMethod.ChooseOptional,
        // A card name: the overload the engine calls (#3983).
        [PromptMethod.ChooseCardNameAmongSuggested] = PromptMethod.ChooseCardNameByRequest,
    };

    [Fact]
    public void NoMemberOfTheInterface_HasADefaultImplementation()
    {
        // #4610 — a prompt nobody answers is a compile error, not a quiet pick.
        typeof(IPlayerAgent)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => !m.IsAbstract)
            .Select(m => m.Name).Should().BeEmpty();
    }

    [Fact]
    public void TheChannelAgent_ImplementsEveryMemberOfTheInterfaceItself()
    {
        // A member left to its interface default would be answered by the
        // default, on the channel agent, and never reach the agent behind it.
        var map = typeof(ChannelAgent).GetInterfaceMap(typeof(IPlayerAgent));
        map.TargetMethods.Where(m => m.DeclaringType != typeof(ChannelAgent))
            .Select(m => m.Name).Should().BeEmpty();
    }

    [Fact]
    public async Task EveryPromptMethod_HasItsOwnRoute()
    {
        var routes = new List<PromptMethod>();
        foreach (var method in Prompts) routes.Add((await AskAsync(method)).Decision.Via!.Value);

        routes.Should().OnlyHaveUniqueItems();
        routes.Should().BeEquivalentTo(Enum.GetValues<PromptMethod>());
    }

    [Theory]
    [MemberData(nameof(PromptMethods))]
    public async Task APromptAskedThroughTheChannel_ReachesTheAgentsSameMethodWithTheSameArguments(string signature)
    {
        var method = Prompt(signature);

        var asked = await AskAsync(method);

        var call = asked.Agent.Calls.Should().ContainSingle().Subject;
        call.Method.Should().BeSameAs(method);
        call.Arguments.Should().Equal(asked.Arguments, (actual, expected) => SameArgument(actual, expected));
        asked.Returned.Should().Be(asked.Answer, "the agent's answer comes back as it gave it");
    }

    [Theory]
    [MemberData(nameof(PromptMethods))]
    public async Task APromptAskedThroughTheChannel_IsOneDecisionOfTheChannel_ForTheSeat(string signature)
    {
        var asked = await AskAsync(Prompt(signature));

        asked.Entries.Should().ContainSingle();
        asked.Decision.For.Should().BeSameAs(_game.Alice);
        asked.Entries[0].Origin.Should().Be(AnswerOrigin.Decider);
        asked.Entries[0].Describe().Should().Contain("seat 0").And.Contain(asked.Decision.GetType().Name.Split('`')[0]);
    }

    [Theory]
    [MemberData(nameof(PromptMethods))]
    public async Task TheSameDecisionAskedNatively_ReachesTheSameMethodWithTheSameArguments(string signature)
    {
        var asked = await AskAsync(Prompt(signature));
        var via = asked.Decision.Via!.Value;
        var native = asked.Decision with { Via = null };

        var route = AgentDecider.RouteOf(native);

        if (SameQuestionAs.TryGetValue(via, out var other))
        {
            route.Should().Be(other);
            return;
        }
        route.Should().Be(via);

        var agent = NewAgent();
        await DecideAsync(new AgentDecider((IPlayerAgent)(object)agent), native);
        var call = agent.Calls.Should().ContainSingle().Subject;
        call.Method.Should().BeSameAs(Prompt(signature));
        call.Arguments.Should().Equal(asked.Arguments, (actual, expected) => SameArgument(actual, expected));
    }

    [Theory]
    [MemberData(nameof(PromptMethods))]
    public async Task TheFallbackOfTheDecision_IsAnAnswerItsOwnCheckAllows(string signature)
    {
        var decision = (await AskAsync(Prompt(signature))).Decision;

        decision.CheckAnswer(decision.FallbackAnswer).Should().Be(DecisionCheck.Legal);
        // And so is it for the same question asked natively.
        var native = decision with { Via = null };
        native.CheckAnswer(native.FallbackAnswer).Should().Be(DecisionCheck.Legal);
    }

    [Fact]
    public async Task EveryDecisionRecord_IsWhatSomePromptMethodAsks()
    {
        var asked = new HashSet<Type>();
        foreach (var method in Prompts) asked.Add(Shape((await AskAsync(method)).Decision.GetType()));

        var records = typeof(Decision).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false } && typeof(Decision).IsAssignableFrom(t))
            .Select(Shape)
            .ToHashSet();

        records.Should().BeEquivalentTo(asked);
        records.Should().HaveCount(16, "the decision records are few: a new kind of question is rarely a new record");

        static Type Shape(Type record) => record.IsGenericType ? record.GetGenericTypeDefinition() : record;
    }

    [Fact]
    public void WhatIsNotAQuestion_GoesStraightToTheAgent()
    {
        var agent = NewAgent();
        var through = _game.Services.Decisions.Through(_game.Alice, (IPlayerAgent)(object)agent);
        var asked = new List<DecisionLogEntry>();
        _game.Services.Decisions.Decided += asked.Add;

        through.WantsSynthesizedTargetCandidates.Should().BeTrue();
        through.RepromptsAfterReversal.Should().BeTrue();
        through.NotifyActionReversed("why");

        agent.Calls.Select(c => c.Method.Name).Should().Equal(
            "get_WantsSynthesizedTargetCandidates", "get_RepromptsAfterReversal", "NotifyActionReversed");
        asked.Should().BeEmpty();
    }

    [Fact]
    public void AnAgentAlreadyAskedThroughTheChannel_IsNotWrappedAgain_AndASeatKeepsItsOne()
    {
        var agent = (IPlayerAgent)(object)NewAgent();
        var channel = _game.Services.Decisions;

        var through = channel.Through(_game.Alice, agent);

        channel.Through(_game.Alice, through).Should().BeSameAs(through);
        channel.Through(_game.Alice, agent).Should().BeSameAs(through);
        channel.Through(_game.Bob, agent).Should().NotBeSameAs(through, "a decision names the seat it is for");
    }

    // ── Asking one prompt through the channel ───────────────────────────

    private sealed record Asked(
        RecordingAgent Agent, object?[] Arguments, object? Answer, object? Returned, IReadOnlyList<DecisionLogEntry> Entries)
    {
        public Decision Decision => Entries[0].Decision;
    }

    private async Task<Asked> AskAsync(MethodInfo method)
    {
        var agent = NewAgent();
        var answer = SampleAnswerTo(method);
        agent.Answers[method] = answer;
        var entries = new List<DecisionLogEntry>();
        var channel = _game.Services.Decisions;
        channel.Decided += entries.Add;
        try
        {
            var through = channel.Through(_game.Alice, (IPlayerAgent)(object)agent);
            var arguments = method.GetParameters().Select(Sample).ToArray();
            var returned = await ResultOf((Task)method.Invoke(through, arguments)!);
            return new Asked(agent, arguments, answer, returned, entries);
        }
        finally
        {
            channel.Decided -= entries.Add;
        }
    }

    private async Task DecideAsync(IDecider decider, Decision decision)
    {
        var decide = typeof(IDecider).GetMethod(nameof(IDecider.Decide))!.MakeGenericMethod(decision.AnswerType);
        await (Task)decide.Invoke(decider, [decision, _cancel.Token])!;
    }

    private static async Task<object?> ResultOf(Task task)
    {
        await task;
        return task.GetType().GetProperty(nameof(Task<int>.Result))!.GetValue(task);
    }

    private RecordingAgent NewAgent()
    {
        var agent = (RecordingAgent)(object)DispatchProxy.Create<IPlayerAgent, RecordingAgent>();
        // A prompt nobody set an answer for answers with its sample.
        agent.AnswerFor = method => SampleAnswer(method.ReturnType.GetGenericArguments()[0]);
        return agent;
    }

    /// <summary>CR 508.1, 509.1 — the view a declaration question is asked
    /// with carries the declaration; it is otherwise the asker's view.</summary>
    private static bool SameArgument(object? actual, object? expected) =>
        actual is GameContext { AttackDeclaration: not null } or GameContext { BlockDeclaration: not null }
            && actual is GameContext a && expected is GameContext e
            ? ReferenceEquals(a.Self, e.Self) && a.CurrentPhase == e.CurrentPhase && a.AllPlayers.SequenceEqual(e.AllPlayers)
            : Equals(actual, expected);

    /// <summary>An argument for <paramref name="parameter"/>: a value that is
    /// not the parameter's default, so that passing it on is seen.</summary>
    private object? Sample(ParameterInfo parameter)
    {
        var type = parameter.ParameterType;
        if (type == typeof(GameContext)) return _game.Context(_game.Alice);
        if (type == typeof(CancellationToken)) return _cancel.Token;
        if (type == typeof(int)) return 2 + parameter.Position;
        if (type == typeof(bool)) return true;
        if (type == typeof(string)) return $"{parameter.Name} text";
        if (type == typeof(BotIntent)) return BotIntent.Removal;
        if (type == typeof(ManaColor)) return ManaColor.Green;
        if (type == typeof(Player)) return _game.Bob;
        if (type == typeof(ICard)) return parameter.Name == "revealedCard" ? _bolt : _bears;
        if (type == typeof(ManaCost)) return ManaCost.Parse("{1}{G}");
        if (type == typeof(IReadOnlyList<ICard>)) return new List<ICard> { _bolt, _bears };
        if (type == typeof(IReadOnlyList<Permanent>)) return new List<Permanent> { _wall };
        if (type == typeof(IReadOnlyList<Player>)) return new List<Player> { _game.Alice, _game.Bob };
        if (type == typeof(IReadOnlyList<object>)) return new List<object> { _bears, _game.Bob };
        if (type == typeof(IReadOnlyList<BotIntent>)) return new List<BotIntent> { BotIntent.Removal, BotIntent.None, BotIntent.Draw };
        if (type == typeof(IReadOnlyList<ITriggeredAbility>)) return new List<ITriggeredAbility>();
        if (type == typeof(IReadOnlyList<string>))
        {
            return parameter.Name == "unavailableReasons"
                ? new List<string?> { null, "no legal target", null }
                : (object)new List<string> { "one", "two", "three" };
        }
        if (type == typeof(TargetRequest)) return new TargetRequest("target creature", 1, 1, new object[] { _bears });
        if (type == typeof(ChoiceRequest)) return new ChoiceRequest(ChoiceKind.PickOne, "pick one", 1, 1, new object[] { _bears });
        if (type == typeof(CardNameRequest)) return new CardNameRequest("Name a card", new[] { "Island", "Shock" }, true, "Pithing Needle");
        if (type == typeof(PaymentRequest)) return TestPayments.Request(_game.Alice, "{2}", _bears, Guid.NewGuid());
        if (type == typeof(PaymentOffer)) return PaymentOffer.MayPay(_game.Alice, ManaCost.Parse("{2}"), _bears, "draw a card", BotIntent.Draw);
        if (type == typeof(CombatDamageChoice))
            return new CombatDamageChoice(_wall, 3, new[] { new CombatDamageRecipient(_bears, 2) }, Trample: false);
        throw new NotSupportedException($"No sample argument for {type} ({parameter.Member.Name}.{parameter.Name}).");
    }

    /// <summary>
    /// The answer the agent gives to <paramref name="method"/>'s sample
    /// question: one that question allows, and not the one the channel would
    /// take itself. The channel judges every answer (#4610), so an answer the
    /// question does not allow would not come back.
    /// </summary>
    private object? SampleAnswerTo(MethodInfo method) => method.Name switch
    {
        // 3 damage, one recipient.
        nameof(IPlayerAgent.ChooseCombatDamageAssignmentAsync) => new List<int> { 3 },
        // 4 damage among two targets, at least 1 each (CR 601.2d).
        nameof(IPlayerAgent.ChooseDamageDivisionAsync) => new List<int> { 1, 3 },
        // As many modes as asked for: all three.
        nameof(IPlayerAgent.ChooseModesAsync) => new List<int> { 2, 0, 1 },
        // The second mode has no legal target (CR 700.2).
        nameof(IPlayerAgent.ChooseModesAmongAsync) => new List<int> { 2, 0 },
        nameof(IPlayerAgent.ChooseModeAmongAsync) => 2,
        // Both cards are asked for.
        nameof(IPlayerAgent.ChooseCardsToBottomAsync)
            or nameof(IPlayerAgent.ChooseAndOrderFromHandAsync)
            or nameof(IPlayerAgent.ChooseSubsetToSacrificeAsync) => (IReadOnlyList<ICard>)new List<ICard> { _bears, _bolt },
        _ => SampleAnswer(method.ReturnType.GetGenericArguments()[0]),
    };

    /// <summary>An answer of type <paramref name="type"/> that is not the type's default.</summary>
    private object? SampleAnswer(Type type)
    {
        IReadOnlyList<ICard> some = new List<ICard> { _bolt };
        IReadOnlyList<ICard> rest = new List<ICard> { _bears };
        if (type == typeof(PriorityAction)) return PriorityAction.Pass;
        if (type == typeof(MulliganDecision)) return MulliganDecision.Mulligan;
        if (type == typeof(IReadOnlyList<ICard>)) return some;
        if (type == typeof(IReadOnlyList<object>)) return new List<object> { _bears };
        if (type == typeof(IReadOnlyList<int>)) return new List<int> { 1, 0 };
        if (type == typeof(IReadOnlyList<ITriggeredAbility>)) return new List<ITriggeredAbility>();
        if (type == typeof(Player)) return _game.Bob;
        if (type == typeof(int)) return 1;
        if (type == typeof(bool)) return true;
        if (type == typeof(string)) return "Shock";
        if (type == typeof(ManaColor)) return ManaColor.Black;
        if (type == typeof(ICard)) return _bolt;
        if (type == typeof(PaymentAnswer)) return PaymentAnswer.Cancelled;
        if (type == typeof(CombatPlan)) return new CombatPlan(new[] { new Majik.Core.Players.Agents.AttackerDeclaration(_wall, _game.Bob) });
        if (type == typeof(BlockPlan)) return new BlockPlan(new List<Majik.Core.Players.Agents.BlockerDeclaration>());
        if (type == typeof(ScryAction.ScryDecision)) return new ScryAction.ScryDecision(ToBottom: rest, TopOrder: some);
        if (type == typeof(SurveilAction.SurveilDecision)) return new SurveilAction.SurveilDecision(ToGraveyard: rest, TopOrder: some);
        if (type == typeof((IReadOnlyList<ICard>, IReadOnlyList<ICard>))) return (some, rest);
        throw new NotSupportedException($"No sample answer of type {type}.");
    }
}

/// <summary>An <see cref="IPlayerAgent"/> that records each call made to it and answers what it is told to.</summary>
public class RecordingAgent : DispatchProxy
{
    public List<(MethodInfo Method, object?[] Arguments)> Calls { get; } = new();

    public Dictionary<MethodInfo, object?> Answers { get; } = new();

    public Func<MethodInfo, object?> AnswerFor { get; set; } = _ => null;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var method = targetMethod!;
        // What kind of seat it is, is no prompt: it is read by the channel to
        // know how an answer of this seat is judged.
        if (method.ReturnType == typeof(SeatKind)) return SeatKind.Bot;
        Calls.Add((method, args ?? []));
        if (method.ReturnType == typeof(void)) return null;
        if (method.ReturnType == typeof(bool)) return true;
        var answer = Answers.TryGetValue(method, out var set) ? set : AnswerFor(method);
        return typeof(Task).GetMethod(nameof(Task.FromResult))!
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0])
            .Invoke(null, [answer]);
    }
}
