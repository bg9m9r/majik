using System.Reflection;
using FluentAssertions;
using Majik.Core.Players.Agents;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #4613 — a new direct prompt call fails the build
/// (<c>CountedBans.Decisions.txt</c>). A list entry that names no member bans
/// nothing and says nothing about it, so every prompt method of the interface
/// must be listed under its own signature.
/// </summary>
[Trait("Category", "Guard")]
public sealed class PromptCallBanTests
{
    [Fact]
    public void EveryPromptMethodOfTheAgent_IsBannedOutsideTheChannel()
    {
        var listed = File.ReadAllLines(Path.Combine(RepoRoot(), "Majik.Core.Analyzers", "CountedBans.Decisions.txt"))
            .Where(line => line.StartsWith("M:", StringComparison.Ordinal))
            .Select(line => line.Split(';')[0])
            .Where(id => id.Contains(".IPlayerAgent.", StringComparison.Ordinal))
            .ToList();

        var prompts = typeof(IPlayerAgent).GetMethods()
            .Where(m => !m.IsSpecialName && typeof(Task).IsAssignableFrom(m.ReturnType))
            .Select(DocumentationId)
            .ToList();

        listed.Should().BeEquivalentTo(prompts);
    }

    private static string DocumentationId(MethodInfo method) =>
        $"M:{method.DeclaringType!.FullName}.{method.Name}({string.Join(",", method.GetParameters().Select(p => Name(p.ParameterType)))})";

    private static string Name(Type type) => type.IsGenericType
        ? $"{type.Namespace}.{type.Name.Split('`')[0]}{{{string.Join(",", type.GetGenericArguments().Select(Name))}}}"
        : type.FullName!.Replace('+', '.');

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output.");
    }
}
