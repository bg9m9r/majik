using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Payments;

/// <summary>
/// #4599 — a cast with no <c>CastPayment</c> charges no mana (a harness's
/// cast). Every cast the engine, the API, the bot and the server make says how
/// it is paid (CR 601.2f-h).
/// </summary>
[Trait("Category", "Guard")]
public sealed class CastPaymentGuardTests
{
    private static readonly string[] Projects = ["Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Server"];

    [Fact]
    public void EveryCastTheGameMakes_SaysHowItIsPaid()
    {
        var calls = Projects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(RepoRoot(), p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f)).GetRoot()
                .DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(i => i.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CastAsync" })
                .Select(i => (
                    Where: $"{Path.GetRelativePath(RepoRoot(), f)}:{i.GetLocation().GetLineSpan().StartLinePosition.Line + 1}",
                    Paid: i.ArgumentList.Arguments.Any(a => a.NameColon?.Name.Identifier.ValueText == "payment"))))
            .ToList();

        calls.Should().NotBeEmpty("the scan must find the casts it guards");
        calls.Where(c => !c.Paid).Select(c => c.Where).Should().BeEmpty(
            "pass payment: CastPayment.Asked(...) or CastPayment.InFlow(...)");
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
