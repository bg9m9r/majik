using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Zones;

/// <summary>
/// #4955 guard — a player's battlefield list is what that player controls (CR
/// 110.2), so code asking "the permanents you control" must ask the controller,
/// never the owner. Card code used to read the owner's list (the player the card
/// was built for), which is wrong as soon as the card changes control.
/// <para>Two more halves of the same class: nothing but <c>ControlEffects</c> makes
/// a layer 2 effect (a second one could leave the controller unchanged, #4265),
/// and the full-game gate's <c>CardZoneInvariant</c> checks the lists in play.</para>
/// <para>"You own" is not read from one list either: take every player's
/// battlefield and filter by <c>Owner</c>.</para>
/// </summary>
[Trait("Category", "Guard")]
public class ControlledBattlefieldGuardTests
{
    private const string Read = @"\s*\??\.Zones\s*\??\.Battlefield\s*\??\.(?:GetCards|CardsView|ContainsCard|Count)\b";

    /// <summary>A read (not an add or a remove) of the battlefield list of a
    /// player named as an owner, or of "the owner, else". <c>(x.Controller ??
    /// owner)</c> asks the controller and is allowed.</summary>
    private static readonly Regex[] OwnersList =
    [
        new(@"(?<!Controller\s*\?\?\s*)(?<!ctx\.Self\s*\?\?\s*)\b\w*[Oo]wner\w*!?\s*\)?" + Read, RegexOptions.Compiled),
        new(@"\.Owner\s*\?\?\s*[\w.]+\)" + Read, RegexOptions.Compiled),
    ];

    private static IEnumerable<Match> ReadsOfAnOwnersList(string code) =>
        OwnersList.SelectMany(pattern => pattern.Matches(code));

    [Theory]
    [InlineData("owner.Zones.Battlefield.GetCards()", true)]
    [InlineData("card.Owner!.Zones.Battlefield.ContainsCard(x)", true)]
    [InlineData("(card.Owner ?? you).Zones.Battlefield.CardsView", true)]
    [InlineData("targetOwner.Zones\n    .Battlefield\n    .Count", true)]
    [InlineData("(card.Controller ?? owner).Zones.Battlefield.GetCards()", false)]
    [InlineData("owner.Zones.Battlefield.AddCard(card)", false)]
    [InlineData("controller.Zones.Battlefield.GetCards()", false)]
    public void TheGuard_FindsAReadOfAnOwnersList(string code, bool found) =>
        ReadsOfAnOwnersList(code).Any().Should().Be(found);

    [Fact]
    public void NoCode_ReadsAnOwnersBattlefieldList()
    {
        var found = new List<string>();
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" })
        {
            foreach (var file in SourceFiles(project))
            {
                var code = WithoutComments(File.ReadAllText(file));
                foreach (var match in ReadsOfAnOwnersList(code))
                {
                    var line = code.AsSpan(0, match.Index).Count('\n') + 1;
                    found.Add($"{Path.GetFileName(file)}:{line}");
                }
            }
        }

        found.Should().BeEmpty(
            "a battlefield list is what its player controls (CR 110.2): read the controller's "
            + "(ResolutionContext.Controller, or card.Controller), or every list by Owner for \"you own\"");
    }

    [Fact]
    public void OnlyControlEffects_MakesALayerTwoEffect()
    {
        var making = SourceFiles("Majik.Core")
            .Where(f => Regex.IsMatch(WithoutComments(File.ReadAllText(f)), @"\bnew\s+LayerPart\.Control\b|\bLayer\s+Layer\s*=>\s*Layer\.Control\b"))
            .Select(Path.GetFileName);

        making.Should().Equal("ControlEffects.cs");
    }

    private static string WithoutComments(string source) =>
        Regex.Replace(source, @"//[^\n]*", string.Empty);

    private static IEnumerable<string> SourceFiles(string project)
    {
        var root = Path.Combine(RepositoryRoot(), project);
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f =>
            {
                var relative = Path.GetRelativePath(root, f).Replace('\\', '/');
                return !relative.StartsWith("bin/", StringComparison.Ordinal)
                    && !relative.StartsWith("obj/", StringComparison.Ordinal);
            });
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Majik.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries.");
    }
}
