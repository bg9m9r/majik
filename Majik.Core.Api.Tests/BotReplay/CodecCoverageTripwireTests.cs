using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Api.BotReplay;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Api.Tests.BotReplay;

/// <summary>
/// Coverage tripwire (the <c>MutableFieldTripwireTests</c> pattern): the
/// bot-decision codec registry must cover every PRIMITIVE
/// <see cref="IPlayerAgent"/> decision method, the 15 that
/// <c>BotPlayerAgent</c> answers itself. The recording and replaying agents
/// answer every other prompt through <c>BaselineAnswers</c>, which asks those
/// primitives of them, so codec coverage of the primitives covers the whole
/// prompt surface. Adding a decision method without registering a codec fails
/// here, naming the method.
/// </summary>
public class CodecCoverageTripwireTests
{
    /// <summary>
    /// The pinned primitive surface. If a recording agent answers another
    /// prompt itself, this list and the codec registry must be extended
    /// together.
    /// </summary>
    private static readonly string[] PinnedPrimitives =
    {
        nameof(IPlayerAgent.ChoosePriorityActionAsync),
        nameof(IPlayerAgent.ChooseMulliganAsync),
        nameof(IPlayerAgent.ChooseCardsToBottomAsync),
        nameof(IPlayerAgent.ChooseTargetsAsync),
        nameof(IPlayerAgent.ChooseXAsync),
        nameof(IPlayerAgent.ChooseModeAsync),
        nameof(IPlayerAgent.OrderTriggersAsync),
        nameof(IPlayerAgent.ChooseManaSourcesAsync),
        nameof(IPlayerAgent.DeclareAttackersAsync),
        nameof(IPlayerAgent.DeclareBlockersAsync),
        nameof(IPlayerAgent.ChooseScryDecisionAsync),
        nameof(IPlayerAgent.ChooseSurveilDecisionAsync),
        nameof(IPlayerAgent.ChooseLibraryPickAsync),
        nameof(IPlayerAgent.ChooseYesNoAsync),
        nameof(IPlayerAgent.ChooseAsync),
    };

    [Fact]
    public void EveryPinnedPrimitive_HasACodecRegistryEntry()
    {
        foreach (var method in PinnedPrimitives)
        {
            BotDecisionCodec.PrimitiveMethodKinds.Should().ContainKey(method,
                $"primitive IPlayerAgent decision method '{method}' must have a " +
                "registered bot-decision codec — recording a bot match would " +
                "silently skip this decision otherwise");
        }
    }

    /// <summary>Forms of a primitive question that the recording agents record
    /// as that primitive.</summary>
    private static readonly Dictionary<string, BotDecisionKind> RecordedAs = new()
    {
        [nameof(IPlayerAgent.ChooseManaSourcesForAsync)] = BotDecisionKind.ManaSources,
        [nameof(IPlayerAgent.ChooseToPayAsync)] = BotDecisionKind.YesNo,
    };

    [Theory]
    [InlineData("RecordingPlayerAgent.cs")]
    [InlineData("ScriptedPlayerAgent.cs")]
    public void EveryOtherPrompt_IsAnsweredThroughTheBaseline(string file)
    {
        // IPlayerAgent has no default implementation (#4610), so each agent
        // writes every method. A prompt that is not recorded is answered
        // through BaselineAnswers over `this`; an answer of its own would be
        // one that no log holds. A new prompt lands here first.
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "Majik.Core.Api", "BotReplay", file));
        var others = typeof(IPlayerAgent)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => typeof(Task).IsAssignableFrom(m.ReturnType) && !PinnedPrimitives.Contains(m.Name))
            .GroupBy(m => m.Name)
            .ToList();

        others.Should().NotBeEmpty();
        foreach (var prompt in others)
        {
            if (RecordedAs.TryGetValue(prompt.Key, out var kind))
            {
                source.Should().MatchRegex($@"{prompt.Key}\([^;]*BotDecisionKind\.{kind}\b",
                    $"{file} records '{prompt.Key}' as {kind}");
                continue;
            }
            Regex.Matches(source, $@"BaselineAnswers\.{prompt.Key}\(this,").Count.Should().BeGreaterThanOrEqualTo(
                prompt.Count(),
                $"{file} must forward every overload of '{prompt.Key}' to BaselineAnswers, or the prompt " +
                "is part of the primitive decision surface and needs a codec");
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output");
    }

    [Fact]
    public void RegistryCoversExactlyTheFifteenKinds()
    {
        BotDecisionCodec.PrimitiveMethodKinds.Should().HaveCount(PinnedPrimitives.Length);
        BotDecisionCodec.PrimitiveMethodKinds.Values.Should()
            .OnlyHaveUniqueItems("each primitive maps to its own decision kind");
        Enum.GetValues<BotDecisionKind>().Should().HaveCount(PinnedPrimitives.Length,
            "BotDecisionKind enumerates exactly the primitive decision surface");
    }
}
